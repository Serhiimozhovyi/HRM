using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Web;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class CandidateTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static JsonArray Arr(JsonNode node) => node.AsArray();

    private async Task<JsonArray> Match(ApiClient client, object body) =>
        Arr(await client.Read<JsonNode>(await client.Post($"{Api}/candidates/match", body)));

    [Fact]
    public async Task Migrations_are_idempotent_and_seed_stages_sources_and_pg_trgm()
    {
        await MigrationRunner.Run(fx.Factory.Services);

        (await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.pipeline_stage")).ShouldBe(9);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.candidate_source")).ShouldBe(10);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from pg_extension where extname = 'pg_trgm'")).ShouldBe(1);
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var stages = Arr(await hr.Read<JsonNode>(await hr.Get($"{Api}/stages")));
        stages.Select(s => s!["code"]!.GetValue<string>()).ShouldBe(
            ["received", "screening", "hr_interview", "manager_interview", "security_check", "psych_check", "offer", "hired", "rejected"]);
        stages.Select(s => s!["slaDays"]?.GetValue<int>()).ShouldBe([2, 3, 5, 5, 5, 5, 3, null, null]);
        stages.Single(s => s!["code"]!.GetValue<string>() == "manager_interview")!["notifyManager"]!.GetValue<bool>().ShouldBeTrue();
        stages.Where(s => s!["isTerminal"]!.GetValue<bool>()).Select(s => s!["code"]!.GetValue<string>()).ShouldBe(["hired", "rejected"]);
        var sourceCodes = Arr(await hr.Read<JsonNode>(await hr.Get($"{Api}/sources"))).Select(s => s!["code"]!.GetValue<string>()).ToList();
        sourceCodes.ShouldContain("work.ua");
        sourceCodes.ShouldContain("referral");
    }

    [Fact]
    public async Task Matches_by_email_phone_and_ua_en_name_but_not_by_a_different_person()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var email = Slice1Scenario.UniqueEmail("match");
        var digits = Slice1Scenario.RandomPhoneDigits();
        var id = await s.NewCandidate(s.RecruiterEast, "Щербина Олександр Іванович", email, [$"+38 ({digits[..3]}) {digits[3..6]}-{digits[6..8]}-{digits[8..]}"]);
        await s.Apply(s.RecruiterEast, vacancy, id);

        // Той самий email в іншому регістрі.
        var byEmail = await Match(s.RecruiterEast, new { email = email.ToUpperInvariant() });
        byEmail.Count.ShouldBe(1);
        byEmail[0]!["id"]!.GetValue<Guid>().ShouldBe(id);
        byEmail[0]!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["email"]);

        // Телефон у різних форматах.
        foreach (var phone in new[] { digits, "38" + digits, "+38" + digits, "8" + digits, digits[1..] })
        {
            var byPhone = await Match(s.RecruiterEast, new { phones = new[] { phone } });
            byPhone.Select(m => m!["id"]!.GetValue<Guid>()).ShouldBe([id], $"телефон {phone}");
            byPhone[0]!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["phone"]);
        }

        // ПІБ: кирилиця і латиниця, обидва порядки слів.
        foreach (var name in new[] { "Олександр Щербина", "Oleksandr Shcherbyna", "Shcherbyna Oleksandr", "щербина олександр", "Щербина Олександр Іванович" })
        {
            var byName = await Match(s.RecruiterEast, new { fullName = name });
            byName.Select(m => m!["id"]!.GetValue<Guid>()).ShouldContain(id, $"ПІБ {name}");
            var hit = byName.Single(m => m!["id"]!.GetValue<Guid>() == id)!;
            hit["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["name"]);
            hit["nameSimilarity"]!.GetValue<double>().ShouldBeGreaterThanOrEqualTo(0.6);
        }

        // Усе разом: причини об'єднуються.
        var all = await Match(s.RecruiterEast, new { fullName = "Oleksandr Shcherbyna", email });
        all.Single(m => m!["id"]!.GetValue<Guid>() == id)!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["email", "name"]);

        // Інша людина й інший email/телефон — без збігів.
        (await Match(s.RecruiterEast, new { fullName = "Oleksandr Shevchenko", email = Slice1Scenario.UniqueEmail(), phones = new[] { Slice1Scenario.RandomPhoneDigits() } }))
            .Where(m => m!["id"]!.GetValue<Guid>() == id).ShouldBeEmpty();

        // Рекрутер чужого підрозділу не бачить кандидата й у збігах.
        (await Match(s.RecruiterWest, new { email, fullName = "Oleksandr Shcherbyna" })).ShouldBeEmpty();
        // Але той самий email не дозволяє створити другого кандидата; відповідь нейтральна й нічого не розкриває.
        var duplicate = await s.RecruiterWest.Post($"{Api}/candidates", new
        {
            fullName = "Інший", email, phones = Array.Empty<string>(), sourceCode = "work.ua", consentGivenOn = "2026-12-01"
        });
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await duplicate.Code()).ShouldBe("candidate_possible_duplicate");
        var body = await duplicate.Content.ReadAsStringAsync();
        body.ShouldContain("Кандидат з такими контактами може вже бути в базі. Додайте його на вакансію за email або телефоном.");
        body.ShouldNotContain(id.ToString());
        body.ShouldNotContain("Щербина");
        body.ShouldNotContain(email);
    }

    [Fact]
    public async Task Create_validates_input_and_requires_a_known_source_and_consent_date()
    {
        var s = await Slice1Scenario.Create(fx);
        object Body(string? name = "Іван Тестовий", string? email = "ok@example.test", string[]? phones = null, string source = "work.ua", string consent = "2026-12-01") =>
            new { fullName = name, email, phones = phones ?? [], sourceCode = source, consentGivenOn = consent };

        (await s.RecruiterEast.Post($"{Api}/candidates", Body(name: ""))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: "не-email"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: null, phones: ["12"]))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: Slice1Scenario.UniqueEmail(), source: "nope"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: Slice1Scenario.UniqueEmail(), consent: "0001-01-01"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/candidates", Body(email: Slice1Scenario.UniqueEmail(), consent: "2099-01-01"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var created = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", Body(email: "  Mixed.Case@Example.TEST ", phones: ["050 123 45 67"])));
        created["email"]!.GetValue<string>().ShouldBe("mixed.case@example.test");
        created["phones"]!.AsArray().Select(p => p!.GetValue<string>()).ShouldBe(["380501234567"]);
        created["sourceCode"]!.GetValue<string>().ShouldBe("work.ua");
        created["consentGivenOn"]!.GetValue<string>().ShouldBe("2026-12-01");
    }

    [Fact]
    public async Task Hiring_manager_and_other_roles_cannot_create_candidates()
    {
        var s = await Slice1Scenario.Create(fx);
        var body = new { fullName = "Тест", email = Slice1Scenario.UniqueEmail(), phones = Array.Empty<string>(), sourceCode = "work.ua", consentGivenOn = "2026-12-01" };

        (await s.Manager.Post($"{Api}/candidates", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Manager.Post($"{Api}/candidates/match", new { email = "a@b.ua" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Manager.Get($"{Api}/candidates")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null));
        (await security.Get($"{Api}/candidates")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fx.Anonymous().Get($"{Api}/candidates")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Merge_moves_applications_files_and_identities_and_marks_the_source()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy1 = await s.OpenVacancy();
        var vacancy2 = await s.OpenVacancy();
        var emailA = Slice1Scenario.UniqueEmail("a");
        var emailB = Slice1Scenario.UniqueEmail("b");
        var a = await s.NewCandidate(s.RecruiterEast, "Олександр Щербина", emailA);
        var b = await s.NewCandidate(s.RecruiterEast, "Oleksandr Shcherbyna", emailB);
        var appA = await s.Apply(s.RecruiterEast, vacancy1, a);
        var appB = await s.Apply(s.RecruiterEast, vacancy2, b);
        var fileB = await s.UploadResume(s.RecruiterEast, b, "b");

        // HRM підказує, що це може бути той самий кандидат.
        (await Match(s.RecruiterEast, new { fullName = "Oleksandr Shcherbyna", email = emailB }))
            .Select(m => m!["id"]!.GetValue<Guid>()).ShouldBe([a, b], ignoreOrder: true);

        // Рекрутер чужого підрозділу не може об'єднати: 404; сам із собою — 400.
        (await s.RecruiterWest.Post($"{Api}/candidates/{a}/merge", new { sourceId = b })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = a })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var merged = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b }));
        merged["id"]!.GetValue<Guid>().ShouldBe(a);
        merged["applications"]!.AsArray().Select(x => x!["vacancyId"]!.GetValue<Guid>()).ShouldBe([vacancy1, vacancy2], ignoreOrder: true);
        merged["files"]!.AsArray().Select(x => x!["fileId"]!.GetValue<Guid>()).ShouldBe([fileB]);

        var source = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates/{b}"));
        source["mergedIntoId"]!.GetValue<Guid>().ShouldBe(a);
        source["applications"]!.AsArray().ShouldBeEmpty();
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{appB}")))["application"]!["candidateId"]!.GetValue<Guid>().ShouldBe(a);

        // Ключі перенесено: за email джерела тепер знаходиться основний запис; джерело зі збігів зникло.
        var after = await Match(s.RecruiterEast, new { email = emailB, fullName = "Oleksandr Shcherbyna" });
        after.Select(m => m!["id"]!.GetValue<Guid>()).ShouldBe([a]);
        Arr((await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates")))["items"]!).Select(x => x!["id"]!.GetValue<Guid>())
            .ShouldNotContain(b);

        // Повторно об'єднати вже об'єднаного не можна.
        var again = await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Злиття видно в аудиті: джерело, заявка й файл.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'Candidate' and entity_id = '{b}' and action = 'update' and changes ? 'MergedIntoId'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'JobApplication' and entity_id = '{appB}' and action = 'update' and changes ? 'CandidateId'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'CandidateFile' and action = 'update' and changes ? 'CandidateId' and entity_id in (select id from recruit.candidate_file where file_id = '{fileB}')")).ShouldBe(1);
        appA.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Merge_of_two_candidates_with_the_same_vacancy_is_a_conflict_and_changes_nothing()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var a = await s.NewCandidate(s.RecruiterEast, "Петро Іваненко");
        var b = await s.NewCandidate(s.RecruiterEast, "Petro Ivanenko");
        await s.Apply(s.RecruiterEast, vacancy, a);
        var appB = await s.Apply(s.RecruiterEast, vacancy, b);

        var response = await s.RecruiterEast.Post($"{Api}/candidates/{a}/merge", new { sourceId = b });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Code()).ShouldBe("merge_same_vacancy");
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates/{b}")))["mergedIntoId"].ShouldBeNull();
        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/applications/{appB}")))["application"]!["candidateId"]!.GetValue<Guid>().ShouldBe(b);
    }

    [Fact]
    public async Task Candidate_and_application_of_another_department_are_not_found_for_a_foreign_recruiter()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Марія Коваленко");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate);
        var file = await s.UploadResume(s.RecruiterEast, candidate);
        var west = s.RecruiterWest;

        (await west.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Get($"{Api}/applications/{application}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Move(west, application, "screening")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Get($"{Api}/applications/{application}/letter-preview?stage=screening")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Post($"{Api}/applications/{application}/comments", new { text = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Get($"{Api}/vacancies/{vacancy}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Get($"{Api}/vacancies/{vacancy}/board")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Post($"{Api}/vacancies/{vacancy}/applications", new { candidateId = candidate })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.PostUpload($"{Api}/candidates/{candidate}/files", Slice1Scenario.Pdf(), "cv.pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await west.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        Arr((await west.Read<JsonNode>(await west.Get($"{Api}/candidates")))["items"]!).ShouldBeEmpty();

        // Свій підрозділ і область «все» бачать.
        (await s.RecruiterEast.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Hr.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Manager.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Candidate_without_applications_is_visible_only_to_the_author_or_scope_all()
    {
        var s = await Slice1Scenario.Create(fx);
        var candidate = await s.NewCandidate(s.RecruiterEast, "Самотній Кандидат");
        var colleague = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.East));

        (await s.RecruiterEast.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Hr.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await colleague.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Get($"{Api}/candidates/{candidate}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Candidate_list_searches_by_name_in_both_scripts_and_paginates_with_a_cursor()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = new List<Guid>();
        foreach (var name in new[] { "Андрій Мельник", "Andrii Melnyk", "Богдан Мельниченко" })
        {
            var id = await s.NewCandidate(s.RecruiterEast, name);
            await s.Apply(s.RecruiterEast, vacancy, id);
            ids.Add(id);
        }

        var found = Arr((await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates?search=melnyk")))["items"]!);
        found.Select(x => x!["id"]!.GetValue<Guid>()).ShouldBe([ids[0], ids[1]], ignoreOrder: true);
        Arr((await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates?search={Uri.EscapeDataString("Мельник")}")))["items"]!)
            .Select(x => x!["id"]!.GetValue<Guid>()).ShouldBe([ids[0], ids[1]], ignoreOrder: true);

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates?limit=2{(cursor is null ? "" : $"&cursor={cursor}")}"));
            seen.AddRange(Arr(page["items"]!).Select(x => x!["id"]!.GetValue<Guid>()));
            cursor = page["nextCursor"]?.GetValue<string>();
            pages++;
        } while (cursor is not null);
        pages.ShouldBe(2);
        seen.ShouldBe(Enumerable.Reverse(ids).ToList());
    }

    [Fact]
    public async Task Personal_data_never_reaches_the_audit_log_and_events_carry_no_name_or_email()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var token = "Zxq" + Guid.NewGuid().ToString("N")[..8];
        var email = $"{token.ToLowerInvariant()}@example.test";
        var id = await s.NewCandidate(s.RecruiterEast, $"Іван {token}", email, ["+380509998877"]);
        var application = await s.Apply(s.RecruiterEast, vacancy, id);
        await s.Move(s.RecruiterEast, application, "screening", "Приватний коментар " + token);

        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where changes::text ilike '%{token}%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where changes::text like '%380509998877%'")).ShouldBe(0);
        (await fx.Sql<bool>($"select (changes->'FullName'->>'masked')::bool as \"Value\" from audit.change_log where entity_type = 'Candidate' and entity_id = '{id}' and action = 'create'")).ShouldBeTrue();
        (await fx.Sql<bool>($"select (changes->'Email'->>'masked')::bool as \"Value\" from audit.change_log where entity_type = 'Candidate' and entity_id = '{id}' and action = 'create'")).ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where payload::text ilike '%{token}%'")).ShouldBe(0);
        (await fx.Sql<string>($"select type as \"Value\" from platform.outbox_message where payload->>'ApplicationId' = '{application}' order by created_at limit 1"))
            .ShouldBe("recruiting.application-stage-changed");
        _ = IntegrationEventRegistry.Resolve("recruiting.application-stage-changed");
    }
}
