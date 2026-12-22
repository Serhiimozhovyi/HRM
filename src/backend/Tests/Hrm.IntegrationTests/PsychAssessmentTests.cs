using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 2, PR 1: черга кандидатів на етапі «Перевірка психолога», картки психодіагностики й співбесід, журнал доступу,
/// ретенція й імена за запитом (TDD candidate-assessments, «Перевірка», інтеграційні 1–4, 11, 12; критерії 1, 2). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychAssessmentTests(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/assessments";
    private const string CommentText = "ТЕСТ-КОМЕНТАР-ПСИХОЛОГА-313";
    private const string NotesText = "ТЕСТ-РЕКОМЕНДАЦІЇ-АДАПТАЦІЇ-414";

    /// <summary>Заявки, створені цим тестом: після тесту знімаються з черги, щоб черга (до 200 найстаріших) не накопичувала їх.</summary>
    private readonly List<Guid> _applications = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await fx.Exec("""
            update settings.feature_toggle set enabled = true where key = 'psych.assessments';
            update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand';
            grant select, insert on psych.access_log to hrm_psych;
            """);
        if (_applications.Count > 0)
            await fx.Exec($"update recruit.application set status = 'Withdrawn' where id in ({string.Join(",", _applications.Select(a => $"'{a}'"))}) and status = 'Active'");
    }

    private static DateOnly KyivToday => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private static string Yesterday => KyivToday.AddDays(-1).ToString("yyyy-MM-dd");

    private sealed record Applicant(Guid Application, Guid Candidate, Guid Vacancy, string Name);

    /// <summary>Вакансія й заявки вигаданих кандидатів, переведені на етап psych_check рекрутером.</summary>
    private async Task<(Slice1Scenario S, List<Applicant> Applicants)> AtPsychCheck(int count)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: count);
        var list = new List<Applicant>();
        for (var i = 0; i < count; i++)
        {
            var name = $"Кандидат{s.Tag}{i} Вигаданий";
            var candidate = await s.NewCandidate(s.RecruiterEast, name);
            var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
            _applications.Add(application);
            await s.MoveOk(s.RecruiterEast, application, "psych_check", sendLetter: false);
            list.Add(new Applicant(application, candidate, vacancy, name));
        }
        return (s, list);
    }

    /// <summary>
    /// Черга — до 200 найстаріших за входом на етап і спільна для всіх тестів (інші класи теж ставлять заявки на psych_check). Щоб власні
    /// заявки гарантовано потрапили в чергу, вхід на етап зсувається на <paramref name="days"/> днів назад (дні на етапі — відповідно).
    /// </summary>
    private Task MakeOldest(IEnumerable<Applicant> applicants, int days = 3650) =>
        fx.Exec($"update recruit.application set stage_entered_at = stage_entered_at - interval '{days} days' where id in ({string.Join(",", applicants.Select(a => $"'{a.Application}'"))})");

    private async Task<JsonNode> QueueRow(ApiClient client, Guid application) =>
        (await Ok(await client.Get($"{B}/queue"))).AsArray().Single(r => r!["applicationId"]!.GetValue<Guid>() == application)!;

    private static Task<HttpResponseMessage> Create(ApiClient client, Guid application, string activity = "diagnostics", string? consent = "psychologist_written") =>
        client.Post(B, new { applicationId = application, activityType = activity, heldOn = Yesterday, consent = consent is null ? null : new { source = consent } });

    private static async Task<JsonNode> CreateOk(ApiClient client, Guid application, string activity = "diagnostics")
    {
        var response = await Create(client, application, activity);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await client.Read<JsonNode>(response));
    }

    /// <summary>JSON без \u-екранування кирилиці: рядкова перевірка відсутності ПІБ.</summary>
    private static string Plain(string json) => JsonNode.Parse(json)!.ToJsonString(
        new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static uint V(JsonNode card) => card["version"]!.GetValue<uint>();

    private static async Task<JsonNode> Ok(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task Fails(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        (await response.Code()).ShouldBe(code);
    }

    private Task<int> LogRows(string action, Guid id, Guid? user = null) =>
        fx.Sql<int>($"select count(*)::int from psych.access_log where action = '{action}' and entity_type = 'assessment' and '{id}' = any(entity_ids)"
                    + (user is { } u ? $" and user_id = '{u}'" : ""));

    // ---- Черга, створення, дублікат (інтеграційний 1, критерій 1) ----

    [Fact]
    public async Task Queue_lists_applications_at_psych_check_with_cards_and_a_second_card_of_the_same_kind_is_a_conflict()
    {
        var (s, applicants) = await AtPsychCheck(3);
        var p = await _psych.NewPsychologist();
        var draft = await CreateOk(p.Client, applicants[0].Application);
        var draftId = draft["id"]!.GetValue<Guid>();
        draft["status"]!.GetValue<string>().ShouldBe("draft");
        draft["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
        draft["candidate"]!["fullName"]!.GetValue<string>().ShouldBe(applicants[0].Name);
        draft["fromRecruiting"]!.GetValue<bool>().ShouldBeTrue();
        draft["consent"]!["source"]!.GetValue<string>().ShouldBe("psychologist_written");

        await MakeOldest(applicants);
        var queue = await Ok(await p.Client.Get($"{B}/queue"));
        var mine = queue.AsArray().Where(r => applicants.Any(a => a.Application == r!["applicationId"]!.GetValue<Guid>())).ToList();
        mine.Count.ShouldBe(3);
        var withCard = mine.Single(r => r!["applicationId"]!.GetValue<Guid>() == applicants[0].Application)!;
        withCard["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(draftId);
        withCard["assessments"]!.AsArray().Single()!["status"]!.GetValue<string>().ShouldBe("draft");
        withCard["queueCode"]!.GetValue<string>().ShouldMatch("^PD-[0-9A-F]{8}$");
        withCard["daysOnStage"]!.GetValue<int>().ShouldBeInRange(3649, 3651);
        withCard["isOverdue"]!.GetValue<bool>().ShouldBeFalse();
        mine.Count(r => r!["assessments"]!.AsArray().Count == 0).ShouldBe(2);

        // Рядок list (assessment_queue): лише id карток, жодного id заявки.
        var logged = await fx.Sql<string>($"""
            select array_to_string(entity_ids, ',') from psych.access_log
            where user_id = '{p.User.Id}' and action = 'list' and entity_type = 'assessment_queue' order by occurred_at desc limit 1
            """);
        logged.ShouldContain(draftId.ToString());
        foreach (var a in applicants) logged.ShouldNotContain(a.Application.ToString());

        // Головна: дві заявки без картки щонайменше (черга спільна для служби), одна власна чернетка.
        var counts = (await Ok(await p.Client.Get($"{PsychHarness.Base}/dashboard")))["assessments"]!;
        counts["awaiting"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
        counts["myDrafts"]!.GetValue<int>().ShouldBe(1);
        counts["finalizedThisMonth"]!.GetValue<int>().ShouldBe(0);

        // Друга процедура того самого виду (навіть від іншого психолога) — 409 з id картки; співбесіда додається до тієї самої картки.
        var other = await _psych.NewPsychologist();
        var duplicate = await Create(other.Client, applicants[0].Application);
        await Fails(duplicate, HttpStatusCode.Conflict, "assessment_exists");
        JsonNode.Parse(await duplicate.Content.ReadAsStringAsync())!["assessmentId"]!.GetValue<Guid>().ShouldBe(draftId);
        var interview = await CreateOk(other.Client, applicants[0].Application, "interview");
        interview["id"]!.GetValue<Guid>().ShouldBe(draftId);
        interview["procedures"]!.AsArray().Select(x => x!["activityType"]!.GetValue<string>()).ShouldBe(["diagnostics", "interview"]);
        (await LogRows("create", draftId, p.User.Id)).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log l join psych.assessment_procedure p on p.id = any(l.entity_ids) where l.action = 'create' and l.user_id = '{other.User.Id}' and p.assessment_id = '{draftId}' and p.activity_type = 'interview'"))
            .ShouldBe(1);
    }

    // ---- F-701: черга психслужби без ПІБ кандидата й рекрутера ----

    [Fact]
    public async Task Queue_has_no_candidate_or_recruiter_names_for_any_reader_while_recruiter_still_sees_them()
    {
        var (s, applicants) = await AtPsychCheck(2);
        var p = await _psych.NewPsychologist();
        await CreateOk(p.Client, applicants[0].Application);
        await MakeOldest(applicants);
        var readers = new[] { ("психолог", p.Client), ("головний психолог", await _psych.Lead()) };
        var colleague = await _psych.NewPsychologist();
        readers = [.. readers, ("колега-психолог", colleague.Client)];
        var cardId = (await Ok(await p.Client.Get($"{B}?staffId={p.StaffId}")))["items"]!.AsArray()[0]!["id"]!.GetValue<Guid>();
        var codes = new List<string>();
        foreach (var (who, client) in readers)
        {
            var response = await client.Get($"{B}/queue");
            var text = Plain(await response.Content.ReadAsStringAsync());
            response.StatusCode.ShouldBe(HttpStatusCode.OK, who);
            foreach (var a in applicants) text.ShouldNotContain(a.Name, customMessage: who);
            text.ShouldNotContain(s.RecruiterEastUser.Name, customMessage: who);
            var rows = JsonNode.Parse(text)!.AsArray().Where(r => applicants.Any(a => a.Application == r!["applicationId"]!.GetValue<Guid>())).ToList();
            rows.Count.ShouldBe(2, who);
            foreach (var row in rows)
            {
                var obj = row!.AsObject();
                foreach (var field in new[] { "candidateFullName", "recruiterName", "candidateName", "fullName", "recruiter" })
                    obj.ContainsKey(field).ShouldBeFalse($"{who}: {field}");
                codes.Add(obj["queueCode"]!.GetValue<string>());
            }
            var dashboard = Plain(await (await client.Get($"{PsychHarness.Base}/dashboard")).Content.ReadAsStringAsync());
            foreach (var a in applicants) dashboard.ShouldNotContain(a.Name, customMessage: who);
            var list = Plain(await (await client.Get($"{B}?staffId={p.StaffId}")).Content.ReadAsStringAsync());
            list.ShouldNotContain(applicants[0].Name, customMessage: who);
            list.ShouldNotContain("candidateFullName", customMessage: who);
        }
        // Картка: колезі — без кандидата; автору й головному — ПІБ (картку вже створено, перегляд у журналі).
        var seenByColleague = Plain(await (await colleague.Client.Get($"{B}/{cardId}")).Content.ReadAsStringAsync());
        seenByColleague.ShouldNotContain(applicants[0].Name);
        seenByColleague.ShouldNotContain(s.RecruiterEastUser.Name);
        (await Ok(await (await _psych.Lead()).Get($"{B}/{cardId}")))["candidate"]!["fullName"]!.GetValue<string>().ShouldBe(applicants[0].Name);
        // Код стабільний між читачами й різний для різних заявок.
        codes.Take(2).ShouldBe(codes.Skip(2).Take(2), ignoreOrder: true);
        codes.Take(2).Distinct().Count().ShouldBe(2);

        // Автор бачить кандидата в картці; історія й коментарі — без ПІБ.
        (await Ok(await p.Client.Get($"{B}/{cardId}")))["candidate"]!["fullName"]!.GetValue<string>().ShouldBe(applicants[0].Name);
        foreach (var (who, client) in readers)
        {
            var history = Plain(await (await client.Get($"{B}/{cardId}/history")).Content.ReadAsStringAsync());
            history.ShouldNotContain(applicants[0].Name, customMessage: who);
        }
        var card = await Ok(await p.Client.Get($"{B}/{cardId}"));
        await Ok(await p.Client.Put($"{B}/{cardId}/comment", new { comment = CommentText, adaptationNotes = NotesText, version = V(card) }));
        var comment = Plain(await (await p.Client.Post($"{B}/{cardId}/comment/read", new { })).Content.ReadAsStringAsync());
        comment.ShouldNotContain(applicants[0].Name);
        comment.ShouldNotContain(s.RecruiterEastUser.Name);

        // Рядок черги ідентифікує applicationId (для створення картки) і queueCode; вакансія — без тоглу, підрозділ загрублено до підприємства.
        var queued = (await Ok(await p.Client.Get($"{B}/queue"))).AsArray().First(r => r!["applicationId"]!.GetValue<Guid>() == applicants[1].Application)!.AsObject();
        queued.ContainsKey("departmentName").ShouldBeFalse();
        queued["vacancyTitle"].ShouldNotBeNull();

        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.names-on-demand'");
        try
        {
            foreach (var (who, client) in readers)
            {
                var hidden = (await Ok(await client.Get($"{B}/queue"))).AsArray().Where(r => applicants.Any(a => a.Application == r!["applicationId"]!.GetValue<Guid>())).ToList();
                hidden.Count.ShouldBe(2, who);
                hidden.ShouldAllBe(r => r!["vacancyTitle"] == null && r["enterpriseName"] == null && r["queueCode"] != null, who);
            }
            await Fails(await colleague.Client.Post($"{B}/{cardId}/candidate/read"), HttpStatusCode.NotFound, "not_found");
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand'"); }

        // Рекрутинг не змінено: рекрутер і далі бачить ПІБ кандидата (список і карта найму з рекрутером).
        var candidates = Plain(await (await s.RecruiterEast.Get("/api/v1/recruiting/candidates")).Content.ReadAsStringAsync());
        candidates.ShouldContain(applicants[0].Name);
        var hiring = await Ok(await s.RecruiterEast.Get($"/api/v1/recruiting/applications/{applicants[0].Application}"));
        Plain(hiring.ToJsonString()).ShouldContain(applicants[0].Name);
        hiring["recruiterName"]!.GetValue<string>().ShouldBe(s.RecruiterEastUser.Name);
    }

    [Fact]
    public async Task Creation_validates_the_application_consent_date_and_source()
    {
        var (s, applicants) = await AtPsychCheck(2);
        var p = await _psych.NewPsychologist();
        await Fails(await p.Client.Post(B, new { applicationId = Guid.NewGuid(), activityType = "diagnostics", heldOn = Yesterday, consent = new { source = "psychologist_oral" } }),
            HttpStatusCode.NotFound, "not_found");
        await Fails(await Create(p.Client, applicants[0].Application, consent: null), HttpStatusCode.UnprocessableEntity, "consent_required");
        await Fails(await Create(p.Client, applicants[0].Application, consent: "self"), HttpStatusCode.UnprocessableEntity, "consent_required");
        var tomorrow = DateOnly.Parse(Yesterday).AddDays(2).ToString("yyyy-MM-dd");
        await Fails(await p.Client.Post(B, new { applicationId = applicants[0].Application, activityType = "diagnostics", heldOn = tomorrow, consent = new { source = "psychologist_oral" } }),
            HttpStatusCode.UnprocessableEntity, "held_on_in_future");
        await Fails(await Create(p.Client, applicants[0].Application, activity: "therapy"), HttpStatusCode.UnprocessableEntity, "validation");
        await Fails(await p.Client.Post(B, new { activityType = "diagnostics", heldOn = Yesterday, consent = new { source = "psychologist_oral" } }),
            HttpStatusCode.UnprocessableEntity, "validation");

        // Дата старша за строк ретенції (psych.retention.years = 3) — 422 held_on_too_old.
        await Fails(await p.Client.Post(B, new { applicationId = applicants[0].Application, activityType = "diagnostics",
                heldOn = KyivToday.AddYears(-3).AddDays(-1).ToString("yyyy-MM-dd"), consent = new { source = "psychologist_oral" } }),
            HttpStatusCode.UnprocessableEntity, "held_on_too_old");

        await s.MoveOk(s.RecruiterEast, applicants[1].Application, "rejected", sendLetter: false, rejectReason: "Вигадана причина відмови");
        await Fails(await Create(p.Client, applicants[1].Application), HttpStatusCode.UnprocessableEntity, "application_closed");

        // Заявка, що ніколи не була на «Перевірці психолога», — 422 application_not_in_psych_check без даних заявки.
        var vacancy = await s.OpenVacancy(headcount: 2);
        var outsiderName = $"Поза{s.Tag} Психологом";
        var outsider = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, outsiderName), sendLetter: false);
        _applications.Add(outsider);
        var notInCheck = await Create(p.Client, outsider);
        (await notInCheck.Content.ReadAsStringAsync()).ShouldNotContain(outsiderName);
        await Fails(notInCheck, HttpStatusCode.UnprocessableEntity, "application_not_in_psych_check");
        (await fx.Sql<int>("select count(*)::int from psych.access_log where action = 'create' and entity_type = 'assessment' and occurred_at > now() - interval '1 minute' " +
                           $"and user_id = '{p.User.Id}'")).ShouldBe(0);
        // Пройшла етап і пішла далі — картку створити можна.
        await s.MoveOk(s.RecruiterEast, outsider, "psych_check", sendLetter: false);
        await s.MoveOk(s.RecruiterEast, outsider, "manager_interview", sendLetter: false);
        (await CreateOk(p.Client, outsider))["status"]!.GetValue<string>().ShouldBe("draft");

        // Ручна картка: без заявки, висновок нікуди не виходить; дата народження не зберігається.
        var manual = await Ok(await p.Client.Post(B, new
        {
            manualCandidate = new { fullName = "Ручний Кандидат Вигаданий", birthDate = "1990-04-05", enterprise = "Вигадане ТОВ", department = "Відділ", vacancy = "Агроном" },
            activityType = "interview", heldOn = Yesterday, consent = new { source = "psychologist_oral" }
        }));
        manual["fromRecruiting"]!.GetValue<bool>().ShouldBeFalse();
        manual["candidate"]!["source"]!.GetValue<string>().ShouldBe("manual");
        var id = manual["id"]!.GetValue<Guid>();
        (await fx.Sql<string?>($"select application_hash from psych.assessment where id = '{id}'")).ShouldBeNull();
        (await fx.Sql<string>($"select row_to_json(a)::text from psych.assessment a where id = '{id}'")).ShouldNotContain("1990");
    }

    // ---- Шифрування й відсутність відкритих id (інтеграційні 2, 10) ----

    [Fact]
    public async Task Sensitive_fields_are_ciphertext_and_no_psych_column_holds_the_application_candidate_or_vacancy_id()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var a = applicants[0];
        var p = await _psych.NewPsychologist();
        var card = await CreateOk(p.Client, a.Application);
        var id = card["id"]!.GetValue<Guid>();
        await Ok(await p.Client.Put($"{B}/{id}/comment", new { comment = CommentText, adaptationNotes = NotesText, version = V(card) }));
        await Ok(await p.Client.Get($"{B}/queue"));
        await Ok(await p.Client.Get($"{B}/{id}"));

        foreach (var (column, plain) in new[]
                 {
                     ("candidate_name_protected", a.Name), ("identity_protected", a.Application.ToString()), ("snapshot_protected", "recruiting"),
                     ("comment_protected", CommentText), ("adaptation_notes_protected", NotesText)
                 })
        {
            var table = column is "comment_protected" or "adaptation_notes_protected" ? "assessment_procedure" : "assessment";
            var raw = await fx.Sql<string>($"select {column} from psych.{table} where id = '{id}'");
            raw.ShouldNotBeNullOrEmpty();
            raw.ShouldNotContain(plain);
            raw.ShouldStartWith("v");
        }

        // Перебір усіх колонок схеми psych: відкритих id заявки, кандидата й вакансії немає ніде (зокрема в access_log.entity_ids).
        // Явний виняток ADR-0024 (PR 2): assessment.responsibility_by і access_log.user_id з staff_kind = recruiting — відкритий id
        // рекрутера чи керівника; це не ПД кандидата, тому не хешується (тут не шукаємо).
        var columns = await Columns();
        columns.Count.ShouldBeGreaterThan(20);
        foreach (var (table, column) in columns)
        foreach (var value in new[] { a.Application, a.Candidate, a.Vacancy })
            (await fx.Sql<int>($"select count(*)::int from psych.\"{table}\" where \"{column}\"::text ilike '%{value}%'"))
                .ShouldBe(0, $"psych.{table}.{column} містить відкритий id {value}");

        // psych.change_log — лише назви полів; audit.change_log карток не бачить.
        var log = await fx.Sql<string>($"select coalesce(string_agg(changes::text, ' '), '') from psych.change_log where entity_id = '{id}'");
        log.ShouldNotContain(CommentText);
        log.ShouldNotContain(a.Name);
        log.ShouldNotContain("v1:");
        (await fx.Sql<int>($"select count(*)::int from audit.change_log where entity_id = '{id}'")).ShouldBe(0);
    }

    private async Task<List<(string Table, string Column)>> Columns()
    {
        var text = await fx.Sql<string>("""
            select string_agg(c.table_name || '.' || c.column_name, ',') from information_schema.columns c
            join information_schema.tables t on t.table_schema = c.table_schema and t.table_name = c.table_name and t.table_type = 'BASE TABLE'
            where c.table_schema = 'psych' and c.data_type in ('uuid', 'text', 'character varying', 'ARRAY', 'jsonb', 'json')
            """);
        return text.Split(',').Select(x => x.Split('.')).Select(x => (x[0], x[1])).ToList();
    }

    // ---- Права (інтеграційний 3) ----

    [Fact]
    public async Task Metadata_is_for_every_psychologist_while_comments_and_changes_are_for_the_author_and_the_lead_with_a_reason()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var author = await _psych.NewPsychologist();
        var colleague = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var card = await CreateOk(author.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await author.Client.Put($"{B}/{id}/comment", new { comment = CommentText, adaptationNotes = NotesText, version = V(card) }));

        var seen = await Ok(await colleague.Client.Get($"{B}/{id}"));
        seen["isMine"]!.GetValue<bool>().ShouldBeFalse();
        seen["hasComment"]!.GetValue<bool>().ShouldBeTrue();
        seen.ToJsonString().ShouldNotContain(CommentText);
        await Fails(await colleague.Client.Post($"{B}/{id}/comment/read", new { reason = "Колега хоче подивитися" }), HttpStatusCode.NotFound, "not_found");
        await Fails(await colleague.Client.Put($"{B}/{id}", new { activityType = "interview", version = V(card) }), HttpStatusCode.NotFound, "not_found");
        await Fails(await colleague.Client.Post($"{B}/{id}/finalize", new { version = V(card) }), HttpStatusCode.NotFound, "not_found");
        await Fails(await colleague.Client.Delete($"{B}/{id}?version={V(card)}"), HttpStatusCode.NotFound, "not_found");
        (await colleague.Client.Get($"{B}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var own = await Ok(await author.Client.Post($"{B}/{id}/comment/read", new { }));
        own["comment"]!.GetValue<string>().ShouldBe(CommentText);
        own["adaptationNotes"]!.GetValue<string>().ShouldBe(NotesText);

        await Fails(await lead.Post($"{B}/{id}/comment/read", new { }), HttpStatusCode.UnprocessableEntity, "reason_required");
        await Fails(await lead.Post($"{B}/{id}/comment/read", new { reason = "коротко" }), HttpStatusCode.UnprocessableEntity, "reason_required");
        var leadUser = await _psych.LeadUser();
        var before = await LogRows("view_notes", id, leadUser.Id);
        (await Ok(await lead.Post($"{B}/{id}/comment/read", new { reason = "Скарга кандидата на процедуру" })))["comment"]!.GetValue<string>().ShouldBe(CommentText);
        (await LogRows("view_notes", id, leadUser.Id)).ShouldBe(before + 1);
        (await fx.Sql<string>($"select reason from psych.access_log where action = 'view_notes' and user_id = '{leadUser.Id}' and '{id}' = any(entity_ids) order by occurred_at desc limit 1"))
            .ShouldBe("Скарга кандидата на процедуру");

        // Ролі поза службою: 403 (дозволу немає); роль психолога без рядка складу — 404.
        foreach (var role in new[] { "recruiter", "hiring_manager", "hr_admin", "it_admin", "hrbp", "psych_lead" })
        {
            var outsider = fx.ClientFor(await fx.CreateUser(role, ScopeKind.All, null));
            foreach (var url in new[] { $"{B}/queue", B, $"{B}/{id}" })
            {
                var response = await outsider.Get(url);
                response.StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], $"{role} {url}");
                (await response.Content.ReadAsStringAsync()).ShouldNotContain(applicants[0].Name);
            }
            (await outsider.Post($"{B}/{id}/comment/read", new { reason = "Стороння цікавість до картки" })).StatusCode
                .ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], role);
        }
        var noRow = fx.ClientFor(await fx.CreateUser("psychologist", ScopeKind.All, null));
        (await noRow.Get($"{B}/queue")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Життєвий цикл (критерій 2) ----

    [Fact]
    public async Task Finalize_requires_a_conclusion_and_a_comment_for_negative_ones_and_amend_creates_a_new_revision()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var card = await CreateOk(p.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();

        await Fails(await p.Client.Post($"{B}/{id}/finalize", new { version = V(card) }), HttpStatusCode.UnprocessableEntity, "conclusion_required");
        await Fails(await p.Client.Put($"{B}/{id}", new { conclusion = "maybe", version = V(card) }), HttpStatusCode.UnprocessableEntity, "validation");
        card = await Ok(await p.Client.Put($"{B}/{id}", new { conclusion = "not_recommended", version = V(card) }));
        card["conclusion"]!.GetValue<string>().ShouldBe("not_recommended");
        await Fails(await p.Client.Post($"{B}/{id}/finalize", new { version = V(card) }), HttpStatusCode.UnprocessableEntity, "comment_required");
        await Fails(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "recommended", reason = "Помилка в чернетці висновку", version = V(card) }),
            HttpStatusCode.Conflict, "assessment_not_final");

        var stale = V(card);
        card = await Ok(await p.Client.Put($"{B}/{id}/comment", new { comment = CommentText, version = V(card) }));
        await Fails(await p.Client.Post($"{B}/{id}/finalize", new { version = stale }), HttpStatusCode.Conflict, "concurrency");
        card = await Ok(await p.Client.Post($"{B}/{id}/finalize", new { version = V(card) }));
        card["status"]!.GetValue<string>().ShouldBe("final");
        card["revision"]!.GetValue<int>().ShouldBe(1);
        card["finalizedAt"].ShouldNotBeNull();
        (await LogRows("finalize", id, p.User.Id)).ShouldBe(1);

        await Fails(await p.Client.Put($"{B}/{id}", new { activityType = "interview", version = V(card) }), HttpStatusCode.Conflict, "assessment_final");
        await Fails(await p.Client.Put($"{B}/{id}/comment", new { comment = "інше", version = V(card) }), HttpStatusCode.Conflict, "assessment_final");
        await Fails(await p.Client.Delete($"{B}/{id}?version={V(card)}"), HttpStatusCode.Conflict, "assessment_final");

        await Fails(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "conditional", version = V(card) }), HttpStatusCode.UnprocessableEntity, "reason_required");
        // Редакція без змін (той самий висновок, рекомендацій немає) — 422 nothing_changed, нової редакції немає.
        await Fails(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "not_recommended", reason = "Повторна передача без змін", version = V(card) }),
            HttpStatusCode.UnprocessableEntity, "nothing_changed");
        card = await Ok(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "conditional", adaptationNotes = NotesText, reason = "Уточнення після повторної бесіди", version = V(card) }));
        card["revision"]!.GetValue<int>().ShouldBe(2);
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        card["amendedAt"].ShouldNotBeNull();
        card["hasAdaptationNotes"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<string>($"select reason from psych.access_log where action = 'amend' and '{id}' = any(entity_ids)")).ShouldBe("Уточнення після повторної бесіди");
        // Ті самі висновок і рекомендації — теж без змін; рядка amend не додається.
        await Fails(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "conditional", adaptationNotes = NotesText, reason = "Повторна передача без змін", version = V(card) }),
            HttpStatusCode.UnprocessableEntity, "nothing_changed");
        (await Ok(await p.Client.Get($"{B}/{id}")))["revision"]!.GetValue<int>().ShouldBe(2);
        (await LogRows("amend", id)).ShouldBe(1);

        // Головний теж може змінити висновок колеги.
        card = await Ok(await lead.Post($"{B}/{id}/amend", new { conclusion = "recommended", reason = "Рішення головного психолога", version = V(card) }));
        card["revision"]!.GetValue<int>().ShouldBe(3);
        card["isMine"]!.GetValue<bool>().ShouldBeFalse();

        var counts = (await Ok(await p.Client.Get($"{PsychHarness.Base}/dashboard")))["assessments"]!;
        counts["finalizedThisMonth"]!.GetValue<int>().ShouldBe(1);
        counts["myDrafts"]!.GetValue<int>().ShouldBe(0);

        // Чернетку видаляє автор: рядок delete у журналі, картки немає.
        var (_, more) = await AtPsychCheck(1);
        var draftCard = await CreateOk(p.Client, more[0].Application);
        var draft = draftCard["id"]!.GetValue<Guid>();
        // Видалення з версією, як і інші дії: стара версія — 409 concurrency, картка лишається.
        var changed = await Ok(await p.Client.Put($"{B}/{draft}", new { conclusion = "recommended", version = V(draftCard) }));
        await Fails(await p.Client.Delete($"{B}/{draft}?version={V(draftCard)}"), HttpStatusCode.Conflict, "concurrency");
        (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{draft}'")).ShouldBe(1);
        (await p.Client.Delete($"{B}/{draft}?version={V(changed)}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{draft}'")).ShouldBe(0);
        (await LogRows("delete", draft, p.User.Id)).ShouldBe(1);
    }

    // ---- Дві процедури однієї картки (БВ-18, Q-313) ----

    [Fact]
    public async Task Two_procedures_share_a_card_but_each_psychologist_edits_and_reads_only_their_own()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var first = await _psych.NewPsychologist();
        var second = await _psych.NewPsychologist();
        var card = await CreateOk(first.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        await Ok(await first.Client.Put($"{B}/{id}/comment", new { comment = CommentText, version = V(card) }));

        // Чужу картку не розширити напряму (404), лише через заявку з черги.
        const string amendReason = "Вигадана причина зміни діагностики";
        var body = new { activityType = "interview", heldOn = Yesterday, consent = new { source = "psychologist_oral" }, version = V(card) };
        await Fails(await second.Client.Post($"{B}/{id}/procedures", body), HttpStatusCode.NotFound, "not_found");
        card = await CreateOk(second.Client, applicants[0].Application, "interview");
        card["isMine"]!.GetValue<bool>().ShouldBeTrue();
        card["status"]!.GetValue<string>().ShouldBe("draft");

        // Без виду процедури дія неоднозначна; чужа процедура — 404, коментар колеги не читається й не змінюється.
        await Fails(await second.Client.Put($"{B}/{id}", new { conclusion = "recommended", version = V(card) }), HttpStatusCode.UnprocessableEntity, "procedure_required");
        await Fails(await second.Client.Put($"{B}/{id}", new { conclusion = "recommended", procedure = "diagnostics", version = V(card) }), HttpStatusCode.NotFound, "not_found");
        await Fails(await second.Client.Put($"{B}/{id}/comment", new { comment = "чуже", procedure = "diagnostics", version = V(card) }), HttpStatusCode.NotFound, "not_found");
        await Fails(await second.Client.Post($"{B}/{id}/comment/read", new { procedure = "diagnostics", reason = "Хочу прочитати коментар колеги" }), HttpStatusCode.NotFound, "not_found");
        await Fails(await second.Client.Post($"{B}/{id}/finalize", new { procedure = "diagnostics", version = V(card) }), HttpStatusCode.NotFound, "not_found");
        await Fails(await second.Client.Delete($"{B}/{id}?version={V(card)}&procedure=diagnostics"), HttpStatusCode.NotFound, "not_found");
        await Fails(await second.Client.Put($"{B}/{id}", new { activityType = "diagnostics", procedure = "interview", version = V(card) }), HttpStatusCode.Conflict, "assessment_exists");
        (await Ok(await first.Client.Post($"{B}/{id}/comment/read", new { procedure = "diagnostics" })))["comment"]!.GetValue<string>().ShouldBe(CommentText);

        // Зміна самого лише коментаря підвищує версію всієї картки: стара версія в колеги — 409.
        var stale = V(card);
        await Ok(await second.Client.Put($"{B}/{id}/comment", new { comment = NotesText, procedure = "interview", version = stale }));
        await Fails(await first.Client.Put($"{B}/{id}", new { conclusion = "recommended", procedure = "diagnostics", version = stale }), HttpStatusCode.Conflict, "concurrency");

        card = await Ok(await first.Client.Get($"{B}/{id}"));
        card = await Ok(await first.Client.Put($"{B}/{id}", new { conclusion = "conditional", procedure = "diagnostics", version = V(card) }));
        card = await Ok(await first.Client.Post($"{B}/{id}/finalize", new { procedure = "diagnostics", version = V(card) }));
        card["status"]!.GetValue<string>().ShouldBe("final");
        // Передана діагностика не закриває чернетку співбесіди: її автор працює далі й може прибрати.
        card = await Ok(await second.Client.Put($"{B}/{id}", new { conclusion = "not_recommended", procedure = "interview", version = V(card) }));
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        card["revision"]!.GetValue<int>().ShouldBe(1);
        (await Ok(await second.Client.Get($"{B}?status=draft&staffId={card["procedures"]!.AsArray()[1]!["staffId"]!.GetValue<Guid>()}")))["items"]!.AsArray().Count.ShouldBe(1);
        (await second.Client.Delete($"{B}/{id}?version={V(card)}&procedure=interview")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        card = await Ok(await first.Client.Get($"{B}/{id}"));
        card["procedures"]!.AsArray().Count.ShouldBe(1);
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        await Ok(await first.Client.Post($"{B}/{id}/amend", new { conclusion = "recommended", reason = amendReason, version = V(card) }));
        // Після видалення своєї процедури психолог знову не бачить ПІБ кандидата.
        (await Ok(await second.Client.Get($"{B}/{id}")))["candidate"].ShouldBeNull();
    }

    [Fact]
    public async Task The_access_log_names_the_procedure_and_hides_the_colleagues_reasons()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var first = await _psych.NewPsychologist();
        var second = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var card = await CreateOk(first.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await first.Client.Put($"{B}/{id}/comment", new { comment = CommentText, version = V(card) }));
        card = await CreateOk(second.Client, applicants[0].Application, "interview");
        await Ok(await second.Client.Put($"{B}/{id}/comment", new { comment = NotesText, procedure = "interview", version = V(card) }));
        const string aboutFirst = "Вигадана причина про діагностику", aboutSecond = "Вигадана причина про співбесіду";
        await Ok(await lead.Post($"{B}/{id}/comment/read", new { procedure = "diagnostics", reason = aboutFirst }));
        await Ok(await lead.Post($"{B}/{id}/comment/read", new { procedure = "interview", reason = aboutSecond }));

        async Task<List<string?>> Reasons(ApiClient client) =>
            (await Ok(await client.Get($"{PsychHarness.Base}/access-log?entityId={id}&entityType=assessment"))).AsArray()
                .Where(x => x!["action"]!.GetValue<string>() == "view_notes").Select(x => x!["reason"]?.GetValue<string>()).ToList();
        (await Reasons(lead)).ShouldBe([aboutFirst, aboutSecond], ignoreOrder: true);
        (await Reasons(first.Client)).ShouldBe([aboutFirst]);
        (await Reasons(second.Client)).ShouldBe([aboutSecond]);
        // Дії над самою карткою (перегляд) видно обом.
        await Ok(await lead.Get($"{B}/{id}"));
        foreach (var client in new[] { first.Client, second.Client })
            (await Ok(await client.Get($"{PsychHarness.Base}/access-log?entityId={id}&entityType=assessment"))).AsArray()
                .ShouldContain(x => x!["action"]!.GetValue<string>() == "view");
        // Після передачі діагностики перелік «чернетки першого» не показує картку через чернетку колеги.
        var procedures = (await Ok(await first.Client.Get($"{B}/{id}")))["procedures"]!.AsArray();
        card = await Ok(await first.Client.Get($"{B}/{id}"));
        card = await Ok(await first.Client.Put($"{B}/{id}", new { conclusion = "recommended", procedure = "diagnostics", version = V(card) }));
        await Ok(await first.Client.Post($"{B}/{id}/finalize", new { procedure = "diagnostics", version = V(card) }));
        (await Ok(await first.Client.Get($"{B}?status=draft&staffId={procedures[0]!["staffId"]!.GetValue<Guid>()}")))["items"]!.AsArray().Count.ShouldBe(0);
        // Записи про видалену процедуру лишаються в журналі картки.
        card = await Ok(await second.Client.Get($"{B}/{id}"));
        (await second.Client.Delete($"{B}/{id}?version={V(card)}&procedure=interview")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Reasons(lead)).ShouldBe([aboutFirst, aboutSecond], ignoreOrder: true);
        (await Reasons(first.Client)).ShouldBe([aboutFirst]);
    }

    [Fact]
    public async Task Parallel_creation_for_one_application_ends_with_one_card()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var first = await _psych.NewPsychologist();
        var second = await _psych.NewPsychologist();
        await first.Client.EnsureAntiforgery();
        await second.Client.EnsureAntiforgery();
        var responses = await Task.WhenAll(Create(first.Client, applicants[0].Application), Create(second.Client, applicants[0].Application, "interview"));
        foreach (var response in responses) response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var ids = new List<Guid>();
        foreach (var response in responses) ids.Add(JsonNode.Parse(await response.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>());
        ids.Distinct().Count().ShouldBe(1);
        (await Ok(await first.Client.Get($"{B}/{ids[0]}")))["procedures"]!.AsArray().Count.ShouldBe(2);
    }

    [Fact]
    public async Task The_author_adds_the_second_procedure_and_retention_drops_only_its_abandoned_draft()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var card = await CreateOk(p.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await p.Client.Put($"{B}/{id}", new { conclusion = "recommended", version = V(card) }));
        card = await Ok(await p.Client.Post($"{B}/{id}/finalize", new { version = V(card) }));
        await Fails(await p.Client.Post($"{B}/{id}/procedures", new { activityType = "interview", heldOn = Yesterday, version = V(card) }),
            HttpStatusCode.UnprocessableEntity, "consent_required");
        card = await Ok(await p.Client.Post($"{B}/{id}/procedures",
            new { activityType = "interview", heldOn = Yesterday, consent = new { source = "psychologist_oral" }, version = V(card) }));
        card["procedures"]!.AsArray()[1]!["consent"]!["source"]!.GetValue<string>().ShouldBe("psychologist_oral");
        card["status"]!.GetValue<string>().ShouldBe("final");

        await fx.Exec($"update psych.assessment_procedure set created_at = now() - interval '120 days', updated_at = null where assessment_id = '{id}' and activity_type = 'interview'");
        (await _psych.Jobs(j => j.RunRetention(CancellationToken.None))).AssessmentDrafts.ShouldBeGreaterThanOrEqualTo(1);
        card = await Ok(await p.Client.Get($"{B}/{id}"));
        card["procedures"]!.AsArray().Single()!["activityType"]!.GetValue<string>().ShouldBe("diagnostics");
        card["conclusion"]!.GetValue<string>().ShouldBe("recommended");
    }

    [Fact]
    public async Task Update_is_partial_and_the_conclusion_is_cleared_only_explicitly()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var card = await CreateOk(p.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await p.Client.Put($"{B}/{id}", new { conclusion = "conditional", version = V(card) }));
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");

        // Без conclusion і heldOn — збережені значення лишаються.
        card = await Ok(await p.Client.Put($"{B}/{id}", new { activityType = "interview", version = V(card) }));
        card["activityType"]!.GetValue<string>().ShouldBe("interview");
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        card["heldOn"]!.GetValue<string>().ShouldBe(Yesterday);
        var twoDaysAgo = KyivToday.AddDays(-2).ToString("yyyy-MM-dd");
        card = await Ok(await p.Client.Put($"{B}/{id}", new { heldOn = twoDaysAgo, version = V(card) }));
        card["heldOn"]!.GetValue<string>().ShouldBe(twoDaysAgo);
        card["activityType"]!.GetValue<string>().ShouldBe("interview");
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");

        await Fails(await p.Client.Put($"{B}/{id}", new { conclusion = "recommended", clearConclusion = true, version = V(card) }),
            HttpStatusCode.UnprocessableEntity, "validation");
        await Fails(await p.Client.Put($"{B}/{id}", new { heldOn = KyivToday.AddYears(-4).ToString("yyyy-MM-dd"), version = V(card) }),
            HttpStatusCode.UnprocessableEntity, "held_on_too_old");
        card = await Ok(await p.Client.Put($"{B}/{id}", new { clearConclusion = true, version = V(card) }));
        card["conclusion"].ShouldBeNull();
        card["activityType"]!.GetValue<string>().ShouldBe("interview");
    }

    [Fact]
    public async Task With_names_on_demand_the_queue_shows_card_ids_only_for_cards_the_caller_may_open()
    {
        var (_, applicants) = await AtPsychCheck(2);
        await MakeOldest(applicants);
        var author = await _psych.NewPsychologist();
        var colleague = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var foreign = (await CreateOk(author.Client, applicants[0].Application))["id"]!.GetValue<Guid>();
        var own = (await CreateOk(colleague.Client, applicants[1].Application))["id"]!.GetValue<Guid>();

        // Без тогла — id і код видно всім психологам.
        (await QueueRow(colleague.Client, applicants[0].Application))["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(foreign);

        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.names-on-demand'");
        try
        {
            // Колега бачить у чужому рядку лише вид і стан: інакше ПІБ черги зв'язало б кандидата з кодом картки.
            var hidden = (await QueueRow(colleague.Client, applicants[0].Application))["assessments"]!.AsArray().Single()!;
            hidden["id"].ShouldBeNull();
            hidden["code"].ShouldBeNull();
            hidden["status"]!.GetValue<string>().ShouldBe("draft");
            hidden["activityType"]!.GetValue<string>().ShouldBe("diagnostics");
            var mine = (await QueueRow(colleague.Client, applicants[1].Application))["assessments"]!.AsArray().Single()!;
            mine["id"]!.GetValue<Guid>().ShouldBe(own);
            mine["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
            (await QueueRow(author.Client, applicants[0].Application))["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(foreign);
            // Головний відкриває будь-яку картку — бачить усі id.
            (await QueueRow(lead, applicants[0].Application))["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(foreign);
            (await QueueRow(lead, applicants[1].Application))["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(own);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand'"); }
    }

    [Fact]
    public async Task List_pages_by_cursor_from_the_latest_without_gaps_or_repeats()
    {
        var p = await _psych.NewPsychologist();
        var created = new List<Guid>();
        for (var i = 0; i < 52; i++)
            created.Add((await Ok(await p.Client.Post(B, new
            {
                manualCandidate = new { fullName = $"Сторінковий{i} Кандидат Вигаданий" },
                activityType = "diagnostics", heldOn = KyivToday.AddDays(-1 - i % 5).ToString("yyyy-MM-dd"), consent = new { source = "psychologist_oral" }
            })))["id"]!.GetValue<Guid>());

        var first = await Ok(await p.Client.Get($"{B}?staffId={p.StaffId}"));
        var firstItems = first["items"]!.AsArray();
        firstItems.Count.ShouldBe(50);
        var cursor = first["nextCursor"]!.GetValue<string>();
        cursor.ShouldNotBeNullOrEmpty();
        var second = await Ok(await p.Client.Get($"{B}?staffId={p.StaffId}&cursor={Uri.EscapeDataString(cursor)}"));
        var secondItems = second["items"]!.AsArray();
        secondItems.Count.ShouldBe(2);
        second["nextCursor"].ShouldBeNull();

        var all = firstItems.Concat(secondItems).Select(i => (Id: i!["id"]!.GetValue<Guid>(), HeldOn: DateOnly.Parse(i["heldOn"]!.GetValue<string>()))).ToList();
        all.Select(x => x.Id).ShouldBe(created, ignoreOrder: true);
        all.Select(x => x.HeldOn).ShouldBe(all.Select(x => x.HeldOn).OrderByDescending(d => d));
        await Fails(await p.Client.Get($"{B}?cursor=не-курсор"), HttpStatusCode.UnprocessableEntity, "validation");
    }

    // ---- Історія, список, імена за запитом (інтеграційний 12) ----

    [Fact]
    public async Task History_links_cards_of_the_same_candidate_and_names_on_demand_hide_names_until_the_author_reads_them()
    {
        var p = await _psych.NewPsychologist();
        var colleague = await _psych.NewPsychologist();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var name = $"Історичний{tag} Кандидат";
        async Task<Guid> Manual(string fullName, string activity) => (await Ok(await p.Client.Post(B, new
        {
            manualCandidate = new { fullName, birthDate = "1991-02-03", vacancy = "Вигадана вакансія" },
            activityType = activity, heldOn = Yesterday, consent = new { source = "psychologist_written" }
        })))["id"]!.GetValue<Guid>();
        var first = await Manual(name, "diagnostics");
        var second = await Manual($"  {name.ToUpperInvariant()} ", "interview");
        var stranger = await Manual($"Інший{tag} Кандидат", "diagnostics");

        var history = (await Ok(await colleague.Client.Get($"{B}/{second}/history"))).AsArray();
        history.Select(h => h!["id"]!.GetValue<Guid>()).ShouldBe([first]);
        history[0]!.ToJsonString().ShouldNotContain(name);
        (await LogRows("list", first, colleague.User.Id)).ShouldBe(1);
        _ = stranger;

        var page = await Ok(await p.Client.Get($"{B}?staffId={p.StaffId}"));
        page["items"]!.AsArray().Count.ShouldBe(3);
        page["items"]!.ToJsonString().ShouldNotContain(name);
        page["items"]!.AsArray().ShouldAllBe(i => !i!.AsObject().ContainsKey("candidateFullName") && i["code"]!.GetValue<long>() > 0);

        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.names-on-demand'");
        try
        {
            var hidden = await p.Client.Get($"{B}?staffId={p.StaffId}");
            var text = await hidden.Content.ReadAsStringAsync();
            hidden.StatusCode.ShouldBe(HttpStatusCode.OK, text);
            text.ShouldNotContain(name);
            JsonNode.Parse(text)!["items"]!.AsArray().ShouldAllBe(i => i!["code"]!.GetValue<long>() > 0);
            (await Ok(await p.Client.Get($"{B}/{first}")))["candidate"].ShouldBeNull();

            var read = await Ok(await p.Client.Post($"{B}/{first}/candidate/read"));
            read["fullName"]!.GetValue<string>().ShouldBe(name);
            (await LogRows("view_name", first, p.User.Id)).ShouldBe(1);
            await Fails(await colleague.Client.Post($"{B}/{first}/candidate/read"), HttpStatusCode.NotFound, "not_found");
            (await LogRows("view_name", first, colleague.User.Id)).ShouldBe(0);
            (await (await _psych.Lead()).Post($"{B}/{first}/candidate/read")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand'"); }
        (await p.Client.Post($"{B}/{first}/candidate/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Журнал fail-closed (інтеграційний 4), тогл ----

    [Fact]
    public async Task Queue_card_comment_and_history_return_nothing_when_the_access_log_write_fails()
    {
        var (_, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var card = await CreateOk(p.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        await Ok(await p.Client.Put($"{B}/{id}/comment", new { comment = CommentText, version = V(card) }));
        // Картка в переліку «до видалення за 30 днів», щоб /retention/pending мав що показати (і що записати в журнал).
        await fx.Exec($"update psych.assessment set held_on = '{KyivToday.AddYears(-3).AddDays(10):yyyy-MM-dd}' where id = '{id}'");

        await fx.Exec("""
            revoke insert on psych.access_log from hrm_psych;
            update settings.feature_toggle set enabled = true where key = 'psych.names-on-demand';
            """);
        try
        {
            foreach (var (client, method, url) in new[]
                     {
                         (p.Client, "GET", $"{B}/queue"), (p.Client, "GET", $"{B}/{id}"), (p.Client, "POST", $"{B}/{id}/comment/read"),
                         (p.Client, "GET", $"{B}/{id}/history"), (p.Client, "GET", B), (p.Client, "POST", $"{B}/{id}/candidate/read"),
                         (lead, "GET", $"{PsychHarness.Base}/retention/pending")
                     })
            {
                var response = method == "GET" ? await client.Get(url) : await client.Post(url, new { });
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{url}: {text}");
                (await response.Code()).ShouldBe("access_log_unavailable");
                text.ShouldNotContain(applicants[0].Name);
                text.ShouldNotContain(CommentText);
            }
        }
        finally
        {
            await fx.Exec("""
                grant select, insert on psych.access_log to hrm_psych;
                update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand';
                """);
        }
        (await Ok(await p.Client.Post($"{B}/{id}/comment/read", new { })))["comment"]!.GetValue<string>().ShouldBe(CommentText);
    }

    [Fact]
    public async Task With_the_toggle_off_every_assessment_endpoint_answers_404_and_the_dashboard_has_no_counters()
    {
        var p = await _psych.NewPsychologist();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.assessments'");
        try
        {
            foreach (var url in new[] { $"{B}/queue", B, $"{B}/{Guid.NewGuid()}", $"{B}/{Guid.NewGuid()}/history" })
                (await p.Client.Get(url)).StatusCode.ShouldBe(HttpStatusCode.NotFound, url);
            (await p.Client.Post(B, new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Ok(await p.Client.Get($"{PsychHarness.Base}/dashboard")))["assessments"].ShouldBeNull();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.assessments'"); }
        (await p.Client.Get($"{B}/queue")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- Ретенція (інтеграційний 11) ----

    [Fact]
    public async Task Retention_purges_old_cards_and_abandoned_drafts_and_warns_the_lead_in_advance()
    {
        var (_, applicants) = await AtPsychCheck(5);
        var p = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        async Task<Guid> Final(Guid application)
        {
            var card = await CreateOk(p.Client, application);
            var id = card["id"]!.GetValue<Guid>();
            card = await Ok(await p.Client.Put($"{B}/{id}", new { conclusion = "recommended", version = V(card) }));
            await Ok(await p.Client.Post($"{B}/{id}/finalize", new { version = V(card) }));
            return id;
        }
        var old = await Final(applicants[0].Application);
        var warning = await Final(applicants[1].Application);
        var abandoned = (await CreateOk(p.Client, applicants[2].Application))["id"]!.GetValue<Guid>();
        var freshDraft = (await CreateOk(p.Client, applicants[3].Application))["id"]!.GetValue<Guid>();
        // Дві покинуті чернетки за один прогін: друга не лишається після першої.
        var abandonedToo = (await CreateOk(p.Client, applicants[4].Application))["id"]!.GetValue<Guid>();
        // Дати за Києвом, як рахує джоба (current_date БД — за UTC і біля опівночі дає інший день).
        await fx.Exec($"""
            update psych.assessment set held_on = '{KyivToday.AddYears(-3).AddDays(-1):yyyy-MM-dd}' where id = '{old}';
            update psych.assessment set held_on = '{KyivToday.AddYears(-3).AddDays(10):yyyy-MM-dd}' where id = '{warning}';
            update psych.assessment_procedure set created_at = now() - interval '120 days', updated_at = now() - interval '91 days' where id in ('{abandoned}', '{abandonedToo}');
            """);

        var pending = (await Ok(await lead.Get($"{PsychHarness.Base}/retention/pending"))).AsArray();
        var row = pending.Single(x => x!["id"]!.GetValue<Guid>() == warning)!;
        row["kind"]!.GetValue<string>().ShouldBe("assessment");
        row["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
        row.ToJsonString().ShouldNotContain(applicants[1].Name);

        var result = await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
        result.Assessments.ShouldBeGreaterThanOrEqualTo(1);
        result.AssessmentDrafts.ShouldBeGreaterThanOrEqualTo(1);
        foreach (var (id, exists) in new[] { (old, 0), (abandoned, 0), (abandonedToo, 0), (warning, 1), (freshDraft, 1) })
            (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{id}'")).ShouldBe(exists, id.ToString());
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'purge' and entity_type = 'assessment' and '{old}' = any(entity_ids) and '{abandoned}' = any(entity_ids)"))
            .ShouldBe(1);
        // Видалену картку заявки можна створити наново: у черзі заявка знову без картки.
        await MakeOldest([applicants[0]]);
        (await QueueRow(p.Client, applicants[0].Application))["assessments"]!.AsArray().Count.ShouldBe(0);
    }
}
