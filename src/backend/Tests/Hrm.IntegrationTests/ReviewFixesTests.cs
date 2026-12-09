extern alias worker;
using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Security;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>Регресії за рев'ю зрізу 1: видимість, файли після злиття, журнал доступу, закриття вакансії, поля заявки.</summary>
[Collection("hrm")]
public class ReviewFixesTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int as \"Value\" from {sql}");

    // ---- Створення кандидата й додавання за контактом ----

    [Fact]
    public async Task Creating_a_candidate_with_a_foreign_contact_answers_with_a_neutral_conflict_and_by_contact_attaches_the_existing_one()
    {
        var s = await Slice1Scenario.Create(fx);
        var eastVacancy = await s.OpenVacancy();
        var westVacancy = await s.OpenVacancy(west: true);
        var email = Slice1Scenario.UniqueEmail("foreign");
        var digits = Slice1Scenario.RandomPhoneDigits();
        var existing = await s.NewCandidate(s.RecruiterEast, "Чужий Кандидат", email, [digits]);
        await s.Apply(s.RecruiterEast, eastVacancy, existing);
        var west = s.RecruiterWest;
        (await west.Get($"{Api}/candidates/{existing}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Дубль за email чи телефоном: однакова нейтральна відповідь без даних.
        foreach (var body in new object[]
                 {
                     new { fullName = "Інша Людина", email, phones = Array.Empty<string>(), sourceCode = "work.ua", consentGivenOn = "2026-12-01" },
                     new { fullName = "Інша Людина", phones = new[] { digits }, sourceCode = "work.ua", consentGivenOn = "2026-12-01" }
                 })
        {
            var response = await west.Post($"{Api}/candidates", body);
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await response.Code()).ShouldBe("candidate_possible_duplicate");
            var text = await response.Content.ReadAsStringAsync();
            text.ShouldContain("Кандидат з такими контактами може вже бути в базі. Додайте його на вакансію за email або телефоном.");
            text.ShouldNotContain(existing.ToString());
            text.ShouldNotContain("Чужий");
        }

        // Невідомий контакт — 404; без контакту й чужа вакансія — 400/404.
        (await west.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { email = Slice1Scenario.UniqueEmail("none") })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await west.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { email = "не-пошта" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await west.Post($"{Api}/vacancies/{eastVacancy}/applications/by-contact", new { email })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Manager.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { email })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Точний збіг (email у іншому регістрі) додає наявного кандидата на вакансію західного підрозділу: тепер він видимий.
        var attached = await west.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { email = email.ToUpperInvariant() });
        attached.StatusCode.ShouldBe(HttpStatusCode.Created);
        var application = await west.Read<JsonNode>(attached);
        application["candidateId"]!.GetValue<Guid>().ShouldBe(existing);
        application["vacancyId"]!.GetValue<Guid>().ShouldBe(westVacancy);
        var card = await west.Read<JsonNode>(await west.Get($"{Api}/candidates/{existing}"));
        card["fullName"]!.GetValue<string>().ShouldBe("Чужий Кандидат");
        card["applications"]!.AsArray().Select(a => a!["vacancyId"]!.GetValue<Guid>()).ShouldBe([westVacancy]);

        // Повторно — вже додано; а за телефоном знаходиться той самий кандидат.
        (await west.Post($"{Api}/vacancies/{westVacancy}/applications/by-contact", new { phone = "+38" + digits })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ---- Злиття: область й файли ----

    [Fact]
    public async Task Merge_requires_the_merge_scope_to_cover_every_department_of_both_candidates()
    {
        var s = await Slice1Scenario.Create(fx);
        var eastVacancy = await s.OpenVacancy();
        var westVacancy = await s.OpenVacancy(west: true);
        var a = await s.NewCandidate(s.RecruiterEast, "Злиття Перший");
        var b = await s.NewCandidate(s.RecruiterEast, "Злиття Другий");
        await s.Apply(s.RecruiterEast, eastVacancy, a);
        var otherEast = await s.OpenVacancy();
        await s.Apply(s.RecruiterEast, otherEast, b);
        await s.Apply(s.Hr, westVacancy, b);

        // Другий кандидат має заявку й у західному підрозділі, якого область рекрутера Схід не покриває.
        var denied = await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b });
        denied.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await denied.Code()).ShouldBe("candidate_not_found");
        (await s.RecruiterEast.Post($"{Api}/candidates/{b}/merge", new { sourceId = a })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"recruit.candidate where id = '{b}' and merged_into_id is not null")).ShouldBe(0);

        // Область «все» покриває обидва підрозділи.
        (await s.Hr.Post($"{Api}/candidates/{a}/merge", new { sourceId = b })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Files_of_the_merged_source_stay_readable_through_the_target_for_a_subtree_recruiter()
    {
        var s = await Slice1Scenario.Create(fx);
        var v1 = await s.OpenVacancy();
        var v2 = await s.OpenVacancy();
        // Джерело створив HR Admin: після злиття (без заявок) рекрутер Схід джерело вже не бачить.
        var source = await s.NewCandidate(s.Hr, "Файловий Дублікат");
        await s.Apply(s.Hr, v1, source);
        var target = await s.NewCandidate(s.RecruiterEast, "Файловий Основний");
        await s.Apply(s.RecruiterEast, v2, target);
        var file = await s.UploadResume(s.RecruiterEast, source, "cv джерела");
        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await s.RecruiterEast.Post($"{Api}/candidates/{target}/merge", new { sourceId = source })).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await fx.Sql<Guid>($"select owner_id as \"Value\" from files.file where id = '{file}'")).ShouldBe(target);
        (await s.RecruiterEast.Get($"{Api}/candidates/{source}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var served = await s.RecruiterEast.Get($"/api/v1/files/{file}");
        served.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await served.Content.ReadAsByteArrayAsync()).ShouldBe(Slice1Scenario.Pdf("cv джерела"));
        (await s.RecruiterWest.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Якщо owner у Files не оновився (збій після коміту), політика знаходить кандидата за прив'язкою candidate_file.
        await fx.Exec($"update files.file set owner_id = '{source}' where id = '{file}'");
        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterWest.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Parallel_apply_and_merge_never_leave_an_application_on_a_merged_candidate()
    {
        var s = await Slice1Scenario.Create(fx);
        for (var i = 0; i < 6; i++)
        {
            var anchor = await s.OpenVacancy();
            var late = await s.OpenVacancy();
            var target = await s.NewCandidate(s.RecruiterEast, $"Гонка Основний{i}");
            var source = await s.NewCandidate(s.RecruiterEast, $"Гонка Джерело{i}");
            await s.Apply(s.RecruiterEast, anchor, target);

            var results = await Task.WhenAll(
                s.RecruiterEast.Post($"{Api}/vacancies/{late}/applications", new { candidateId = source }),
                s.RecruiterEast.Post($"{Api}/candidates/{target}/merge", new { sourceId = source }));

            results.ShouldAllBe(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Created || r.StatusCode == HttpStatusCode.Conflict);
            results[1].StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Count("recruit.application a join recruit.candidate c on c.id = a.candidate_id where c.merged_into_id is not null")).ShouldBe(0);
        }
    }

    // ---- Журнал доступу й тогл у політиці файлів ----

    [Fact]
    public async Task File_download_is_logged_in_the_insert_only_access_log_and_honours_the_candidates_toggle()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Журнальний Кандидат");
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        var file = await s.UploadResume(s.RecruiterEast, candidate);
        (await Count($"audit.access_log where entity_id = '{file}'")).ShouldBe(0);

        (await s.RecruiterWest.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"audit.access_log where entity_id = '{file}'")).ShouldBe(0);

        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<string>($"select user_id as \"Value\" from audit.access_log where entity_id = '{file}'")).ShouldBe(s.RecruiterEastUser.Id.ToString());
        (await fx.Sql<string>($"select entity_type || '/' || action as \"Value\" from audit.access_log where entity_id = '{file}'")).ShouldBe("File/download");
        (await fx.Sql<bool>($"select occurred_at > now() - interval '1 minute' as \"Value\" from audit.access_log where entity_id = '{file}'")).ShouldBeTrue();

        // Журнал лише на вставку (тригер).
        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"update audit.access_log set action = 'view' where entity_id = '{file}'"));
        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"delete from audit.access_log where entity_id = '{file}'"));
        (await Count($"audit.access_log where entity_id = '{file}'")).ShouldBe(1);

        // Тогл recruiting.candidates вимкнено: файл не віддається.
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.candidates'");
        try
        {
            (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.Hr.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.candidates'"); }
        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"audit.access_log where entity_id = '{file}'")).ShouldBe(2);
    }

    // ---- Листи, SLA ----

    [Fact]
    public async Task Letter_sent_in_history_reflects_the_letters_toggle()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Листовий Кандидат");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.letters'");
        Guid application;
        try
        {
            application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: true);
            await s.MoveOk(s.RecruiterEast, application, "hr_interview", sendLetter: true);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.letters'"); }

        var card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{application}"));
        card["stages"]!.AsArray().ShouldAllBe(t => !t!["letterSent"]!.GetValue<bool>());

        await s.MoveOk(s.RecruiterEast, application, "offer", sendLetter: true);
        card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{application}"));
        card["stages"]!.AsArray().Last()!["letterSent"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Sla_job_skips_an_application_changed_concurrently_instead_of_failing_the_batch()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var first = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Прострочений Перший"));
        var second = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Прострочений Другий"));
        await fx.Exec($"update recruit.application set sla_due_at = '2000-01-01Z' where id = '{first}'");
        await fx.Exec($"update recruit.application set sla_due_at = '2000-01-02Z' where id = '{second}'");
        // Оновлення першої заявки «зачіпає» другу (зміна xmin між читанням пачки й записом), як паралельний перехід.
        await fx.Exec($"""
            create or replace function recruit.test_bump_second() returns trigger language plpgsql as $$
            begin
              update recruit.application set updated_at = now() where id = '{second}';
              return new;
            end $$;
            create trigger test_bump_second after update on recruit.application for each row
              when (new.id = '{first}' and old.sla_notified_at is null and new.sla_notified_at is not null)
              execute function recruit.test_bump_second();
            """);
        try
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<IRecruitingJobs>();

            var notified = await jobs.NotifyOverdueApplications();

            notified.ShouldBeGreaterThanOrEqualTo(1);
            (await fx.Sql<bool>($"select sla_notified_at is not null as \"Value\" from recruit.application where id = '{first}'")).ShouldBeTrue();
            (await fx.Sql<bool>($"select sla_notified_at is null as \"Value\" from recruit.application where id = '{second}'")).ShouldBeTrue();
        }
        finally { await fx.Exec("drop trigger if exists test_bump_second on recruit.application; drop function if exists recruit.test_bump_second();"); }

        await using var again = fx.Factory.Services.CreateAsyncScope();
        await again.ServiceProvider.GetRequiredService<IRecruitingJobs>().NotifyOverdueApplications();
        (await fx.Sql<bool>($"select sla_notified_at is not null as \"Value\" from recruit.application where id = '{second}'")).ShouldBeTrue();
    }

    [Fact]
    public async Task Sla_job_ignores_applications_of_a_closed_vacancy()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var app = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Закрита Вакансія"));
        await fx.Exec($"update recruit.application set sla_due_at = '2000-01-01Z' where id = '{app}'");
        await fx.Exec($"update recruit.vacancy set status = 'closed' where id = '{vacancy}'");

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IRecruitingJobs>().NotifyOverdueApplications();

        (await fx.Sql<bool>($"select sla_notified_at is null as \"Value\" from recruit.application where id = '{app}'")).ShouldBeTrue();
        (await s.Move(s.RecruiterEast, app, "screening")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Applications_and_candidate_files_are_not_deleted_by_cascade()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Каскадний Кандидат");
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        await s.UploadResume(s.RecruiterEast, candidate);

        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"delete from recruit.candidate where id = '{candidate}'"));
        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"delete from recruit.vacancy where id = '{vacancy}'"));
        (await Count($"recruit.application where candidate_id = '{candidate}'")).ShouldBe(1);
    }

    // ---- Заявка на підбір: поля БВ-1 і картка найму ----

    [Fact]
    public async Task Requisition_fields_are_validated_stored_and_only_the_public_text_reaches_the_hiring_card_and_publication()
    {
        var s = await Slice1Scenario.Create(fx);
        object Fields(object? type = null, object? date = null, object? description = null) => new Dictionary<string, object?>
        {
            ["description"] = description ?? "Продаж зернових", ["responsibilities"] = new[] { "Пошук клієнтів" }, ["requirements"] = new[] { "Досвід від 2 років" },
            ["conditions"] = "Офіс у Києві", ["vacancyType"] = type, ["expectedReturnDate"] = date, ["reservationNeeded"] = true,
            ["reason"] = "Внутрішня причина", ["salaryNote"] = "Оклад 32000"
        };
        Task<HttpResponseMessage> Create(object fields) =>
            s.Manager.Post($"{Api}/requisitions", new { staffingUnitId = s.Org.EastUnit, headcount = 1, fields });

        (await Create(Fields(type: "unknown"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Create(Fields(type: "maternity"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // потрібна дата
        (await Create(Fields(type: "temporary", date: "31.12.2027"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Create(Fields(description: new[] { 1, 2 }))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Create(Fields(description: new string('я', 4001)))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var invalid = await Create(new { reservationNeeded = "так" });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var created = await s.Manager.Read<JsonNode>(await Create(Fields(type: "replacement_of_mobilized", date: "2027-06-30")));
        var fields = created["fields"]!;
        fields["vacancyType"]!.GetValue<string>().ShouldBe("replacement_of_mobilized");
        fields["expectedReturnDate"]!.GetValue<string>().ShouldBe("2027-06-30");
        fields["reservationNeeded"]!.GetValue<bool>().ShouldBeTrue();
        var requisitionId = created["id"]!.GetValue<Guid>();
        var detail = await s.Manager.Read<JsonNode>(await s.Manager.Get($"{Api}/requisitions/{requisitionId}"));
        detail["fields"]!["description"]!.GetValue<string>().ShouldBe("Продаж зернових");

        (await s.Manager.Post($"{Api}/requisitions/{requisitionId}/submit")).EnsureSuccessStatusCode();
        (await s.Hr.Post($"{Api}/requisitions/{requisitionId}/approve")).EnsureSuccessStatusCode();
        var vacancy = (await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/vacancies"))).AsArray()
            .First(v => v!["requisitionId"]!.GetValue<Guid>() == requisitionId)!["id"]!.GetValue<Guid>();
        var application = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Картка Вимог"));

        // Картка найму: лише дозволені текстові поля.
        var card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{application}"));
        var requirements = card["requirements"]!.AsObject();
        requirements.Select(p => p.Key).Order().ShouldBe(["conditions", "description", "requirements", "responsibilities"]);
        requirements["requirements"]![0]!.GetValue<string>().ShouldBe("Досвід від 2 років");
        card.ToJsonString().ShouldNotContain("Внутрішня причина");
        card.ToJsonString().ShouldNotContain("32000");
        card.ToJsonString().ShouldNotContain("replacement_of_mobilized");

        // Текст публікації: ті самі поля.
        var text = (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}/publication-text")))["text"]!.GetValue<string>();
        text.ShouldContain("Продаж зернових");
        text.ShouldContain("- Пошук клієнтів");
        text.ShouldContain("Офіс у Києві");
        text.ShouldNotContain("Внутрішня причина");
        text.ShouldNotContain("32000");
    }
}
