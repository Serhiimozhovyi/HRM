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

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await fx.Exec("""
            update settings.feature_toggle set enabled = true where key = 'psych.assessments';
            update settings.feature_toggle set enabled = false where key = 'psych.names-on-demand';
            grant select, insert on psych.access_log to hrm_psych;
            """);
    }

    private static string Yesterday => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime)
        .AddDays(-1).ToString("yyyy-MM-dd");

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
            await s.MoveOk(s.RecruiterEast, application, "psych_check", sendLetter: false);
            list.Add(new Applicant(application, candidate, vacancy, name));
        }
        return (s, list);
    }

    private static Task<HttpResponseMessage> Create(ApiClient client, Guid application, string activity = "diagnostics", string? consent = "psychologist_written") =>
        client.Post(B, new { applicationId = application, activityType = activity, heldOn = Yesterday, consent = consent is null ? null : new { source = consent } });

    private static async Task<JsonNode> CreateOk(ApiClient client, Guid application, string activity = "diagnostics")
    {
        var response = await Create(client, application, activity);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await client.Read<JsonNode>(response));
    }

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

        var queue = await Ok(await p.Client.Get($"{B}/queue"));
        var mine = queue.AsArray().Where(r => applicants.Any(a => a.Application == r!["applicationId"]!.GetValue<Guid>())).ToList();
        mine.Count.ShouldBe(3);
        var withCard = mine.Single(r => r!["applicationId"]!.GetValue<Guid>() == applicants[0].Application)!;
        withCard["assessments"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldBe(draftId);
        withCard["assessments"]!.AsArray().Single()!["status"]!.GetValue<string>().ShouldBe("draft");
        withCard["candidateFullName"]!.GetValue<string>().ShouldBe(applicants[0].Name);
        withCard["recruiterName"]!.GetValue<string>().ShouldBe(s.RecruiterEastUser.Name);
        withCard["daysOnStage"]!.GetValue<int>().ShouldBe(0);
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

        // Друга картка того самого виду (навіть від іншого психолога) — 409 з id наявної; співбесіда — окрема картка.
        var other = await _psych.NewPsychologist();
        var duplicate = await Create(other.Client, applicants[0].Application);
        await Fails(duplicate, HttpStatusCode.Conflict, "assessment_exists");
        JsonNode.Parse(await duplicate.Content.ReadAsStringAsync())!["assessmentId"]!.GetValue<Guid>().ShouldBe(draftId);
        var interview = await CreateOk(other.Client, applicants[0].Application, "interview");
        interview["activityType"]!.GetValue<string>().ShouldBe("interview");
        (await LogRows("create", draftId, p.User.Id)).ShouldBe(1);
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

        await s.MoveOk(s.RecruiterEast, applicants[1].Application, "rejected", sendLetter: false, rejectReason: "Вигадана причина відмови");
        await Fails(await Create(p.Client, applicants[1].Application), HttpStatusCode.UnprocessableEntity, "application_closed");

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
            var raw = await fx.Sql<string>($"select {column} from psych.assessment where id = '{id}'");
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
        await Fails(await colleague.Client.Delete($"{B}/{id}"), HttpStatusCode.NotFound, "not_found");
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
        await Fails(await p.Client.Delete($"{B}/{id}"), HttpStatusCode.Conflict, "assessment_final");

        await Fails(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "conditional", version = V(card) }), HttpStatusCode.UnprocessableEntity, "reason_required");
        card = await Ok(await p.Client.Post($"{B}/{id}/amend", new { conclusion = "conditional", adaptationNotes = NotesText, reason = "Уточнення після повторної бесіди", version = V(card) }));
        card["revision"]!.GetValue<int>().ShouldBe(2);
        card["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        card["amendedAt"].ShouldNotBeNull();
        card["hasAdaptationNotes"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<string>($"select reason from psych.access_log where action = 'amend' and '{id}' = any(entity_ids)")).ShouldBe("Уточнення після повторної бесіди");

        // Головний теж може змінити висновок колеги.
        card = await Ok(await lead.Post($"{B}/{id}/amend", new { conclusion = "recommended", reason = "Рішення головного психолога", version = V(card) }));
        card["revision"]!.GetValue<int>().ShouldBe(3);
        card["isMine"]!.GetValue<bool>().ShouldBeFalse();

        var counts = (await Ok(await p.Client.Get($"{PsychHarness.Base}/dashboard")))["assessments"]!;
        counts["finalizedThisMonth"]!.GetValue<int>().ShouldBe(1);
        counts["myDrafts"]!.GetValue<int>().ShouldBe(0);

        // Чернетку видаляє автор: рядок delete у журналі, картки немає.
        var (_, more) = await AtPsychCheck(1);
        var draft = (await CreateOk(p.Client, more[0].Application))["id"]!.GetValue<Guid>();
        (await p.Client.Delete($"{B}/{draft}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{draft}'")).ShouldBe(0);
        (await LogRows("delete", draft, p.User.Id)).ShouldBe(1);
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
        page["items"]!.AsArray().ShouldContain(i => i!["candidateFullName"]!.GetValue<string>() == name);

        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.names-on-demand'");
        try
        {
            var hidden = await p.Client.Get($"{B}?staffId={p.StaffId}");
            var text = await hidden.Content.ReadAsStringAsync();
            hidden.StatusCode.ShouldBe(HttpStatusCode.OK, text);
            text.ShouldNotContain(name);
            JsonNode.Parse(text)!["items"]!.AsArray().ShouldAllBe(i => i!["candidateFullName"] == null && i["code"]!.GetValue<long>() > 0);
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
        var card = await CreateOk(p.Client, applicants[0].Application);
        var id = card["id"]!.GetValue<Guid>();
        await Ok(await p.Client.Put($"{B}/{id}/comment", new { comment = CommentText, version = V(card) }));

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            foreach (var (method, url) in new[] { ("GET", $"{B}/queue"), ("GET", $"{B}/{id}"), ("POST", $"{B}/{id}/comment/read"), ("GET", $"{B}/{id}/history"), ("GET", B) })
            {
                var response = method == "GET" ? await p.Client.Get(url) : await p.Client.Post(url, new { });
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{url}: {text}");
                (await response.Code()).ShouldBe("access_log_unavailable");
                text.ShouldNotContain(applicants[0].Name);
                text.ShouldNotContain(CommentText);
            }
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }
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
        var (_, applicants) = await AtPsychCheck(4);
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
        await fx.Exec($"""
            update psych.assessment set held_on = current_date - interval '3 years 1 day' where id = '{old}';
            update psych.assessment set held_on = current_date - interval '3 years' + interval '10 days' where id = '{warning}';
            update psych.assessment set created_at = now() - interval '120 days', updated_at = now() - interval '91 days' where id = '{abandoned}';
            """);

        var pending = (await Ok(await lead.Get($"{PsychHarness.Base}/retention/pending"))).AsArray();
        var row = pending.Single(x => x!["id"]!.GetValue<Guid>() == warning)!;
        row["kind"]!.GetValue<string>().ShouldBe("assessment");
        row["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
        row.ToJsonString().ShouldNotContain(applicants[1].Name);

        var result = await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
        result.Assessments.ShouldBeGreaterThanOrEqualTo(1);
        result.AssessmentDrafts.ShouldBeGreaterThanOrEqualTo(1);
        foreach (var (id, exists) in new[] { (old, 0), (abandoned, 0), (warning, 1), (freshDraft, 1) })
            (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{id}'")).ShouldBe(exists, id.ToString());
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'purge' and entity_type = 'assessment' and '{old}' = any(entity_ids) and '{abandoned}' = any(entity_ids)"))
            .ShouldBe(1);
        // Видалену картку заявки можна створити наново: у черзі заявка знову без картки.
        var queue = await Ok(await p.Client.Get($"{B}/queue"));
        queue.AsArray().Single(r => r!["applicationId"]!.GetValue<Guid>() == applicants[0].Application)!["assessments"]!.AsArray().Count.ShouldBe(0);
    }
}
