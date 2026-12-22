using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 2, PR 2: висновок психолога в карті найму, перевірка переходу на офер і найм, прийняття відповідальності керівником, масова дія
/// й ізоляція (TDD candidate-assessments, «Перевірка», інтеграційні 3–11; критерії 3–14; ADR-0024). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychConclusionTests(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/assessments";
    private const string Api = "/api/v1/recruiting";
    private const string CommentText = "ТЕСТ-КОМЕНТАР-ПСИХОЛОГА-626";
    private const string NotesText = "ТЕСТ-РЕКОМЕНДАЦІЇ-АДАПТАЦІЇ-727";
    private const string NotesToggle = "psych.assessments.adaptation-notes";

    private readonly List<Guid> _applications = [];
    private readonly Dictionary<string, bool?> _toggles = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await fx.Exec("grant select, insert on psych.access_log to hrm_psych");
        // Тогли — у стан до тесту, зокрема відсутній рядок (видаляється).
        foreach (var key in _toggles.Keys) await RestoreToggle(key);
        if (_applications.Count > 0)
            await fx.Exec($"update recruit.application set status = 'Withdrawn' where id in ({string.Join(",", _applications.Select(a => $"'{a}'"))}) and status = 'Active'");
    }

    private async Task Toggle(string key, bool enabled)
    {
        if (!_toggles.ContainsKey(key))
            _toggles[key] = await fx.Sql<int>($"select count(*)::int from settings.feature_toggle where key = '{key}'") == 0
                ? null
                : await fx.Sql<bool>($"select enabled from settings.feature_toggle where key = '{key}'");
        if (_toggles[key] is null)
            await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', 'Тест', 'Тест', {(enabled ? "true" : "false")}, now()) on conflict (key) do update set enabled = excluded.enabled");
        else await fx.Exec($"update settings.feature_toggle set enabled = {(enabled ? "true" : "false")} where key = '{key}'");
    }

    /// <summary>Тогл на час кроку тесту; у finally — значення до тесту (зокрема відсутній рядок), навіть якщо крок упав.</summary>
    private async Task WithToggle(string key, bool enabled, Func<Task> body)
    {
        await Toggle(key, enabled);
        try { await body(); }
        finally { await RestoreToggle(key); }
    }

    private Task RestoreToggle(string key) =>
        fx.Exec(_toggles[key] is { } on
            ? $"update settings.feature_toggle set enabled = {(on ? "true" : "false")} where key = '{key}'"
            : $"delete from settings.feature_toggle where key = '{key}'");

    private static string Yesterday => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime)
        .AddDays(-1).ToString("yyyy-MM-dd");

    private sealed record Applicant(Guid Application, Guid Candidate, Guid Vacancy);

    /// <summary>Вакансія й заявки вигаданих кандидатів, переведені рекрутером Сходу на етап psych_check.</summary>
    private async Task<(Slice1Scenario S, List<Applicant> Applicants)> AtPsychCheck(int count, Slice1Scenario? scenario = null)
    {
        var s = scenario ?? await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: count + 1);
        var list = new List<Applicant>();
        for (var i = 0; i < count; i++)
        {
            var candidate = await s.NewCandidate(s.RecruiterEast, $"Висновок{s.Tag}{i} Вигаданий");
            var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
            _applications.Add(application);
            await s.MoveOk(s.RecruiterEast, application, "psych_check", sendLetter: false);
            list.Add(new Applicant(application, candidate, vacancy));
        }
        return (s, list);
    }

    /// <summary>Заявка на тій самій вакансії, що ніколи не була на psych_check.</summary>
    private async Task<Applicant> Outsider(Slice1Scenario s, Guid vacancy)
    {
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Поза{s.Tag} Психологом");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        _applications.Add(application);
        return new Applicant(application, candidate, vacancy);
    }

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

    private static uint V(JsonNode card) => card["version"]!.GetValue<uint>();

    private static async Task<JsonNode> CreateCard(PsychUser p, Guid application, string activity = "diagnostics") =>
        await Ok(await p.Client.Post(B, new { applicationId = application, activityType = activity, heldOn = Yesterday, consent = new { source = "psychologist_written" } }));

    /// <summary>Передана картка заявки з висновком (для «умовно» й «не рекомендовано» — з коментарем) і, за потреби, рекомендаціями.</summary>
    private async Task<Guid> FinalCard(PsychUser p, Guid application, string conclusion, string activity = "diagnostics", string? notes = null)
    {
        var card = await CreateCard(p, application, activity);
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await p.Client.Put($"{B}/{id}/comment", new { comment = CommentText, adaptationNotes = notes, procedure = activity, version = V(card) }));
        card = await Ok(await p.Client.Put($"{B}/{id}", new { conclusion, procedure = activity, version = V(card) }));
        await Ok(await p.Client.Post($"{B}/{id}/finalize", new { procedure = activity, version = V(card) }));
        return id;
    }

    private static Task<HttpResponseMessage> Card(ApiClient client, Guid application) => client.Get($"{Api}/applications/{application}");

    private static async Task<JsonNode?> Conclusion(ApiClient client, Guid application) => (await Ok(await Card(client, application)))["psychConclusion"];

    private static Task<HttpResponseMessage> Move(ApiClient client, Guid application, string stage) =>
        client.Post($"{Api}/applications/{application}/move", new { stage, sendLetter = false });

    private static Task<HttpResponseMessage> Accept(ApiClient client, Guid application, Guid assessment, int revision) =>
        client.Post($"{Api}/applications/{application}/psych-conclusion/accept-responsibility", new { assessmentId = assessment, revision });

    private Task<int> LogRows(string action, Guid user, params Guid[] ids) =>
        fx.Sql<int>($"select count(*)::int from psych.access_log where action = '{action}' and staff_kind = 'recruiting' and entity_type = 'assessment' " +
                    $"and user_id = '{user}'" + string.Concat(ids.Select(id => $" and '{id}' = any(entity_ids)")));

    private Task<string> StageOf(Guid application) => fx.Sql<string>($"select stage_code from recruit.application where id = '{application}'");

    private static string WithoutTrace(string body) => Regex.Replace(body, "\"traceId\":\"[^\"]*\"", "");

    // ---- Етап «Перевірка психолога» в переходах рекрутера (J-7, крок 1) і тогл psych.assessments ----

    [Fact]
    public async Task Psych_check_stage_stays_listed_but_move_to_it_needs_psych_assessments_toggle()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(headcount: 2);
        var outsider = await Outsider(s, vacancy);

        await WithToggle("psych.assessments", true, async () =>
        {
            var stages = (await Ok(await s.RecruiterEast.Get($"{Api}/stages"))).AsArray().Select(x => x!["code"]!.GetValue<string>()).ToList();
            stages.ShouldContain("psych_check");
        });

        await WithToggle("psych.assessments", false, async () =>
        {
            var stages = (await Ok(await s.RecruiterEast.Get($"{Api}/stages"))).AsArray().Select(x => x!["code"]!.GetValue<string>()).ToList();
            // Список етапів — і для відображення дошок/карток: psych_check лишається; гейт — лише на переході.
            stages.ShouldContain("psych_check");
            var response = await s.Move(s.RecruiterEast, outsider.Application, "psych_check", sendLetter: false);
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await response.Content.ReadAsStringAsync()).ShouldContain("psych_check_disabled");
        });

        await WithToggle("psych.assessments", true, () => s.MoveOk(s.RecruiterEast, outsider.Application, "psych_check", sendLetter: false));
    }

    // ---- Карта найму (інтеграційний 5; критерії 3, 4, 8, 12) ----

    [Fact]
    public async Task Hiring_card_shows_the_strictest_conclusion_of_both_procedures_to_the_recruiter_logs_view_status_and_shows_nothing_to_hrbp()
    {
        var (s, applicants) = await AtPsychCheck(2);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var diagnostics = await FinalCard(p, a, "recommended");
        var interview = await FinalCard(p, a, "conditional", "interview", NotesText);
        var draftOnly = applicants[1].Application;
        await CreateCard(p, draftOnly);

        await WithToggle(NotesToggle, false, async () =>
        {
            var conclusion = (await Conclusion(s.RecruiterEast, a))!;
            conclusion["state"]!.GetValue<string>().ShouldBe("final");
            interview.ShouldBe(diagnostics);
            var conditional = conclusion["items"]!.AsArray().Single()!;
            conditional["assessmentId"]!.GetValue<Guid>().ShouldBe(interview);
            conditional["conclusion"]!.GetValue<string>().ShouldBe("conditional");
            conditional["activityType"]!.GetValue<string>().ShouldBe("interview");
            conditional["revision"]!.GetValue<int>().ShouldBe(2);
            conditional["responsibilityCurrent"]!.GetValue<bool>().ShouldBeFalse();
            conditional["adaptationNotes"].ShouldBeNull();
            conclusion.ToJsonString().ShouldNotContain(CommentText);
            (await LogRows("view_status", s.RecruiterEastUser.Id, diagnostics, interview)).ShouldBe(1);
            (await Ok(await p.Client.Get($"{B}/{interview}")))["adaptationNotesShared"]!.GetValue<bool>().ShouldBeFalse();
        });

        // Тогл рекомендацій: поле виходить у карту найму.
        await WithToggle(NotesToggle, true, async () =>
        {
            (await Conclusion(s.RecruiterEast, a))!["items"]!.AsArray().Single()!["adaptationNotes"]!
                .GetValue<string>().ShouldBe(NotesText);
            (await Ok(await p.Client.Get($"{B}/{interview}")))["adaptationNotesShared"]!.GetValue<bool>().ShouldBeTrue();
        });

        // Перехід на офер: «умовно» співбесіди блокує, хоч діагностика «рекомендовано» (критерій 8).
        await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
        (await LogRows("transition_check", s.RecruiterEastUser.Id, diagnostics, interview)).ShouldBe(1);
        (await StageOf(a)).ShouldBe("psych_check");

        // hrbp бачить карту, але не висновок і не пише журналу.
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.All, null);
        var hrbpCard = await Ok(await Card(fx.ClientFor(hrbp), a));
        hrbpCard["psychConclusion"].ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where user_id = '{hrbp.Id}'")).ShouldBe(0);

        // Лише чернетка — none; заявка без psych_check — none без журналу.
        (await Conclusion(s.RecruiterEast, draftOnly))!["state"]!.GetValue<string>().ShouldBe("none");
        var outsider = await Outsider(s, applicants[0].Vacancy);
        var before = await fx.Sql<int>($"select count(*)::int from psych.access_log where user_id = '{s.RecruiterEastUser.Id}'");
        var none = (await Conclusion(s.RecruiterEast, outsider.Application))!;
        none["state"]!.GetValue<string>().ShouldBe("none");
        none["items"]!.AsArray().Count.ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where user_id = '{s.RecruiterEastUser.Id}'")).ShouldBe(before);

        // Вимкнений psych.assessments не знімає висновок з карти й перевірку переходу (критерій 12).
        await WithToggle("psych.assessments", false, async () =>
        {
            (await Conclusion(s.RecruiterEast, a))!["state"]!.GetValue<string>().ShouldBe("final");
            await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
            (await p.Client.Get($"{B}/{interview}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    [Fact]
    public async Task Transferring_the_second_procedure_makes_the_manager_accept_the_new_revision()
    {
        var (s, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var card = await FinalCard(p, a, "conditional");
        await Ok(await Accept(s.Manager, a, card, 1));

        // Чернетка співбесіди назовні не видна й прийняття не скасовує.
        var draft = await CreateCard(p, a, "interview");
        await Ok(await p.Client.Put($"{B}/{card}", new { conclusion = "not_recommended", procedure = "interview", version = V(draft) }));
        var item = (await Conclusion(s.RecruiterEast, a))!["items"]!.AsArray().Single()!;
        item["conclusion"]!.GetValue<string>().ShouldBe("conditional");
        item["activityType"]!.GetValue<string>().ShouldBe("diagnostics");
        item["responsibilityCurrent"]!.GetValue<bool>().ShouldBeTrue();

        var current = await Ok(await p.Client.Get($"{B}/{card}"));
        current = await Ok(await p.Client.Put($"{B}/{card}", new { conclusion = "recommended", procedure = "interview", version = V(current) }));
        await Ok(await p.Client.Post($"{B}/{card}/finalize", new { procedure = "interview", version = V(current) }));
        await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
        await Fails(await Accept(s.Manager, a, card, 1), HttpStatusCode.Conflict, "psych_conclusion_changed");
        // «Не рекомендовано» другої процедури — висновок картки, але вимоги прийняти відповідальність за «умовно» не знімає (Q-327).
        await Ok(await p.Client.Post($"{B}/{card}/amend",
            new { conclusion = "not_recommended", reason = "Уточнення після повторної бесіди", procedure = "interview", version = V(await Ok(await p.Client.Get($"{B}/{card}"))) }));
        item = (await Conclusion(s.RecruiterEast, a))!["items"]!.AsArray().Single()!;
        item["conclusion"]!.GetValue<string>().ShouldBe("not_recommended");
        item["activityType"]!.GetValue<string>().ShouldBe("interview");
        item["responsibilityRequired"]!.GetValue<bool>().ShouldBeTrue();
        await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
        await Ok(await Accept(s.Manager, a, card, 3));
        (await Ok(await Move(s.RecruiterEast, a, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
    }

    // ---- Відповідальність за редакцією (інтеграційний 6; критерії 5, 6, 13) ----

    [Fact]
    public async Task Conditional_blocks_the_offer_until_responsibility_is_accepted_for_the_current_revision()
    {
        var (s, applicants) = await AtPsychCheck(3);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var card = await FinalCard(p, a, "conditional");
        var recommendedApp = applicants[1].Application;
        var recommended = await FinalCard(p, recommendedApp, "recommended");

        await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
        (await LogRows("transition_check", s.RecruiterEastUser.Id, card)).ShouldBe(1);
        (await Ok(await Move(s.RecruiterEast, recommendedApp, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
        (await LogRows("transition_check", s.RecruiterEastUser.Id, recommended)).ShouldBe(1);

        // Прийняття: керівник, що наймає (decision.write + psych-conclusion.read в області).
        await Fails(await Accept(s.Manager, recommendedApp, recommended, 1), HttpStatusCode.UnprocessableEntity, "psych_conclusion_not_conditional");
        // Відмова розкриває висновок: рядок view_status збережено, хоча запит завершився помилкою.
        (await LogRows("view_status", s.ManagerUser.Id, recommended)).ShouldBe(1);
        var accepted = await Ok(await Accept(s.Manager, a, card, 1));
        accepted["state"]!.GetValue<string>().ShouldBe("final");
        var item = accepted["items"]!.AsArray().Single()!;
        item["responsibilityCurrent"]!.GetValue<bool>().ShouldBeTrue();
        item["responsibilityRevision"]!.GetValue<int>().ShouldBe(1);
        item["responsibilityBy"]!.GetValue<Guid>().ShouldBe(s.ManagerUser.Id);
        item["responsibilityByName"]!.GetValue<string>().ShouldBe(s.ManagerUser.Name);
        (await LogRows("accept_responsibility", s.ManagerUser.Id, card)).ShouldBe(1);
        // Повтор з тією самою парою — 200, без змін і без нового рядка прийняття.
        var at = await fx.Sql<DateTime>($"select responsibility_at from psych.assessment where id = '{card}'");
        (await Ok(await Accept(s.Manager, a, card, 1)))["items"]!.AsArray().Single()!["responsibilityCurrent"]!.GetValue<bool>().ShouldBeTrue();
        (await LogRows("accept_responsibility", s.ManagerUser.Id, card)).ShouldBe(1);
        (await fx.Sql<DateTime>($"select responsibility_at from psych.assessment where id = '{card}'")).ShouldBe(at);
        // Явний виняток ADR-0024: відкритий id керівника; change_log Psychology — «recruiting», без значень.
        (await fx.Sql<Guid>($"select responsibility_by from psych.assessment where id = '{card}'")).ShouldBe(s.ManagerUser.Id);
        (await fx.Sql<string>($"select user_id from psych.change_log where entity_id = '{card}' order by occurred_at desc limit 1")).ShouldBe("recruiting");
        (await fx.Sql<string?>($"select updated_by::text from psych.assessment where id = '{card}'")).ShouldBeNull();

        (await Ok(await Move(s.RecruiterEast, a, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");

        // Нова редакція знімає прийняття: найм — 422, прийняття старої редакції — 409 з currentRevision.
        var current = await Ok(await p.Client.Get($"{B}/{card}"));
        current = await Ok(await p.Client.Post($"{B}/{card}/amend", new { conclusion = "conditional", adaptationNotes = NotesText, reason = "Уточнення після повторної бесіди", version = V(current) }));
        current["revision"]!.GetValue<int>().ShouldBe(2);
        current["responsibilityCurrent"]!.GetValue<bool>().ShouldBeFalse();
        await Fails(await Move(s.RecruiterEast, a, "hired"), HttpStatusCode.UnprocessableEntity, "psych_responsibility_required");
        var shownBefore = await LogRows("view_status", s.ManagerUser.Id, card);
        var stale = await Accept(s.Manager, a, card, 1);
        await Fails(stale, HttpStatusCode.Conflict, "psych_conclusion_changed");
        (await LogRows("view_status", s.ManagerUser.Id, card)).ShouldBe(shownBefore + 1);
        JsonNode.Parse(await stale.Content.ReadAsStringAsync())!["currentRevision"]!.GetValue<int>().ShouldBe(2);
        (await Ok(await Accept(s.Manager, a, card, 2)))["items"]!.AsArray().Single()!["responsibilityCurrent"]!.GetValue<bool>().ShouldBeTrue();

        // Чернетка, ручна картка, картка іншої заявки й відсутня — однаковий 404.
        var draft = (await CreateCard(p, applicants[2].Application))["id"]!.GetValue<Guid>();
        var manual = (await Ok(await p.Client.Post(B, new { manualCandidate = new { fullName = "Ручний Висновок Вигаданий" }, activityType = "diagnostics", heldOn = Yesterday, consent = new { source = "psychologist_oral" } })))["id"]!.GetValue<Guid>();
        foreach (var (application, assessment) in new[] { (applicants[2].Application, draft), (a, manual), (applicants[2].Application, card), (a, Guid.NewGuid()) })
            await Fails(await Accept(s.Manager, application, assessment, 1), HttpStatusCode.NotFound, "not_found");
        // Без дозволу на висновок (hr_admin) — 403 ендпоінта.
        (await Accept(s.Hr, a, card, 2)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Ізоляція (інтеграційний 10, критерій 13): Idempotency-Key на прийнятті нічого не зберігає, слідів карток поза psych немає.
        var key = $"accept-{Guid.NewGuid():N}";
        await s.Manager.EnsureAntiforgery();
        using (var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/applications/{a}/psych-conclusion/accept-responsibility")
               { Content = JsonContent.Create(new { assessmentId = card, revision = 2 }, options: ApiClient.Json) })
        {
            request.Headers.Add("Idempotency-Key", key);
            (await s.Manager.Http.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        (await fx.Sql<int>($"select count(*)::int from platform.idempotency_key where key = '{key}'")).ShouldBe(0);
        await NoTraceOutsidePsych([card, recommended, draft], [a, recommendedApp]);
    }

    /// <summary>У recruit.*, notify.*, audit.change_log, platform.outbox_message і platform.idempotency_key немає id карток і кодів висновку для заявок.</summary>
    private async Task NoTraceOutsidePsych(IReadOnlyList<Guid> cards, IReadOnlyList<Guid> applications)
    {
        var tables = (await fx.Sql<string>("""
            select string_agg(table_schema || '.' || table_name, ',') from information_schema.tables
            where table_type = 'BASE TABLE' and (table_schema in ('recruit', 'notify') or (table_schema, table_name) in
              (('audit', 'change_log'), ('platform', 'outbox_message'), ('platform', 'idempotency_key')))
            """)).Split(',');
        foreach (var table in tables)
        foreach (var id in cards)
            (await fx.Sql<int>($"select count(*)::int from {table} t where t::text ilike '%{id}%'")).ShouldBe(0, $"{table} містить id картки {id}");
        foreach (var application in applications)
        {
            var text = await fx.Sql<string>($"""
                select coalesce(string_agg(t::text, ' '), '') from (
                  select c::text as t from audit.change_log c where c::text ilike '%{application}%'
                  union all select o::text from platform.outbox_message o where o::text ilike '%{application}%') x
                """);
            foreach (var code in new[] { "conditional", "recommended", "psych_conclusion", "responsibility" }) text.ShouldNotContain(code);
        }
    }

    // ---- hr_admin без дозволу на висновок (інтеграційний 7; критерій 7) ----

    [Fact]
    public async Task Hr_admin_without_the_conclusion_permission_gets_an_identical_403_for_any_conclusion()
    {
        var (s, applicants) = await AtPsychCheck(3);
        var p = await _psych.NewPsychologist();
        var cards = new[] { await FinalCard(p, applicants[0].Application, "conditional"), await FinalCard(p, applicants[1].Application, "recommended") };
        await CreateCard(p, applicants[2].Application);

        var conditional = await Move(s.Hr, applicants[0].Application, "offer");
        var recommended = await Move(s.Hr, applicants[1].Application, "offer");
        await Fails(conditional, HttpStatusCode.Forbidden, "psych_conclusion_permission_required");
        await Fails(recommended, HttpStatusCode.Forbidden, "psych_conclusion_permission_required");
        WithoutTrace(await conditional.Content.ReadAsStringAsync()).ShouldBe(WithoutTrace(await recommended.Content.ReadAsStringAsync()));
        (await StageOf(applicants[0].Application)).ShouldBe("psych_check");
        // Висновок не оцінювався: transition_check для цих карток немає зовсім.
        foreach (var card in cards)
            (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'transition_check' and '{card}' = any(entity_ids)")).ShouldBe(0);
        // Лише чернетка — переходу ніщо не заважає; інші етапи — як раніше.
        (await Ok(await Move(s.Hr, applicants[2].Application, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
        (await Ok(await Move(s.Hr, applicants[1].Application, "manager_interview")))["stage"]!.GetValue<string>().ShouldBe("manager_interview");
    }

    // ---- Журнал fail-closed (інтеграційні 4, 7; критерій 11) ----

    [Fact]
    public async Task Without_the_access_log_the_card_is_unavailable_and_the_offer_answers_503()
    {
        var (s, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        await FinalCard(p, a, "conditional");

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            var response = await Card(s.RecruiterEast, a);
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
            var conclusion = JsonNode.Parse(text)!["psychConclusion"]!;
            conclusion["state"]!.GetValue<string>().ShouldBe("unavailable");
            conclusion["items"]!.AsArray().Count.ShouldBe(0);
            text.ShouldNotContain("conditional");
            JsonNode.Parse(text)!["application"]!["id"]!.GetValue<Guid>().ShouldBe(a);

            await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.ServiceUnavailable, "psych_status_unavailable");
            (await StageOf(a)).ShouldBe("psych_check");
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }
        (await Conclusion(s.RecruiterEast, a))!["state"]!.GetValue<string>().ShouldBe("final");
    }

    // ---- Масова дія й ідемпотентність (інтеграційний 8; критерій 9) ----

    [Fact]
    public async Task Bulk_move_to_offer_skips_every_application_with_a_final_card_with_one_code_for_any_conclusion_and_any_user()
    {
        var s = await Slice1Scenario.Create(fx);
        var p = await _psych.NewPsychologist();
        var bodies = new List<string>();
        foreach (var client in new[] { s.RecruiterEast, s.Hr })
        {
            var (_, applicants) = await AtPsychCheck(3, s);
            var conditional = await FinalCard(p, applicants[1].Application, "conditional");
            var recommended = await FinalCard(p, applicants[2].Application, "recommended");
            var key = $"bulk-{Guid.NewGuid():N}";
            var body = new
            {
                action = "move_stage", selection = new { ids = applicants.Select(x => x.Candidate).ToList() },
                @params = new { vacancyId = applicants[0].Vacancy, stage = "offer", sendLetter = false }
            };
            var first = await Bulk(client, body, key);
            var text = await first.Content.ReadAsStringAsync();
            first.StatusCode.ShouldBe(HttpStatusCode.OK, text);
            var result = JsonNode.Parse(text)!;
            JsonNode Item(Guid candidate) => result["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == candidate)!;
            Item(applicants[0].Candidate)["code"]!.GetValue<string>().ShouldBe("ok");
            Item(applicants[1].Candidate)["code"]!.GetValue<string>().ShouldBe("psych_single_move_required");
            Item(applicants[2].Candidate)["code"]!.GetValue<string>().ShouldBe("psych_single_move_required");
            Item(applicants[1].Candidate).ToJsonString().Replace(applicants[1].Candidate.ToString(), "")
                .ShouldBe(Item(applicants[2].Candidate).ToJsonString().Replace(applicants[2].Candidate.ToString(), ""));
            (await StageOf(applicants[1].Application)).ShouldBe("psych_check");
            (await StageOf(applicants[0].Application)).ShouldBe("offer");
            bodies.Add(result["messages"]!.ToJsonString());

            // Повтор тим самим ключем (IIdempotencyStore) — та сама відповідь; збережена копія, розшифрована напряму, — без висновку й id карток.
            var replay = await Bulk(client, body, key);
            replay.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
            (await replay.Content.ReadAsStringAsync()).ShouldBe(text);
            var id = await fx.Sql<Guid>($"select id from platform.idempotency_key where key = '{key}'");
            var cipher = await fx.Sql<string>($"select response_protected from platform.idempotency_key where id = '{id}'");
            var stored = fx.Scoped(sp => sp.GetRequiredService<IFieldProtector>().Unprotect(cipher, IdempotencyStore.ResponseContext(id)));
            stored.ShouldContain("psych_single_move_required");
            foreach (var forbidden in new[] { "conditional", "recommended", "not_recommended", conditional.ToString(), recommended.ToString() })
            {
                stored.ShouldNotContain(forbidden);
                text.ShouldNotContain(forbidden);
            }
            // Масова дія висновку не оцінює: transition_check немає.
            (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'transition_check' and ('{conditional}' = any(entity_ids) or '{recommended}' = any(entity_ids))"))
                .ShouldBe(0);
        }
        bodies[0].ShouldBe(bodies[1]);
    }

    private static async Task<HttpResponseMessage> Bulk(ApiClient client, object body, string key)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/candidates/bulk") { Content = JsonContent.Create(body, options: ApiClient.Json) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    // ---- Модуль недоступний чи не розгорнутий (інтеграційний 9; критерій 10) ----

    [Fact]
    public async Task Unavailable_psychology_blocks_only_offers_after_psych_check_and_without_HrmPsych_there_is_no_check()
    {
        var (s, applicants) = await AtPsychCheck(3);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        await FinalCard(p, a, "conditional");
        var outsider = await Outsider(s, applicants[0].Vacancy);

        var availability = fx.Factory.Services.GetRequiredService<PsychAvailability>();
        await fx.Exec("grant hrm_psych to hrm_app");
        try
        {
            availability.Invalidate();
            await Fails(await Move(s.RecruiterEast, a, "offer"), HttpStatusCode.ServiceUnavailable, "psych_status_unavailable");
            (await Conclusion(s.RecruiterEast, a))!["state"]!.GetValue<string>().ShouldBe("unavailable");
            (await Ok(await Move(s.RecruiterEast, outsider.Application, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
            (await Ok(await Move(s.RecruiterEast, applicants[1].Application, "manager_interview")))["stage"]!.GetValue<string>().ShouldBe("manager_interview");
        }
        finally
        {
            await fx.Exec("revoke hrm_psych from hrm_app");
            availability.Invalidate();
        }

        // Без ConnectionStrings:HrmPsych модуль не розгорнуто: порт null, висновку в карті немає, перехід без перевірки.
        await using var undeployed = fx.Factory.WithWebHostBuilder(b => b.UseSetting("ConnectionStrings:HrmPsych", ""));
        var recruiter = HrmFixture.ClientOn(undeployed, s.RecruiterEastUser);
        (await Ok(await recruiter.Get($"{Api}/applications/{a}")))["psychConclusion"].ShouldBeNull();
        (await Ok(await Move(recruiter, a, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
    }

    // ---- Область дозволу на висновок і ізольований дозвіл (інтеграційний 3) ----

    [Fact]
    public async Task The_conclusion_follows_the_scope_of_its_own_permission_and_the_permission_is_isolated()
    {
        var (s, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var card = await FinalCard(p, a, "conditional");

        // Рекрутер Заходу з дозволом на висновок, але карту бачить через hrbp (усе): висновку немає, журналу теж.
        var west = await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.West);
        await fx.Grant(west, "hrbp", ScopeKind.All, null);
        var westClient = fx.ClientFor(west);
        (await Ok(await Card(westClient, a)))["psychConclusion"].ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where user_id = '{west.Id}'")).ShouldBe(0);

        // Керівник Заходу з decision.write в області заявки (через hr_admin), але висновок — лише на Заході: 404.
        var manager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.West);
        await fx.Grant(manager, "hr_admin", ScopeKind.All, null);
        await Fails(await Accept(fx.ClientFor(manager), a, card, 1), HttpStatusCode.NotFound, "application_not_found");
        (await fx.Sql<int?>($"select responsibility_revision from psych.assessment where id = '{card}'")).ShouldBeNull();

        // Адміністратор доступу не додасть ізольований дозвіл іншій ролі.
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        const string itAdminRoleWrite = "role_id = md5('access.role:it_admin')::uuid and permission_code = 'access.role.write'";
        var hadRoleWrite = await fx.Sql<int>($"select count(*)::int from access.role_permission where {itAdminRoleWrite}") > 0;
        await fx.Exec("insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'access.role.write') on conflict do nothing");
        try
        {
            var add = await itAdmin.Post("/api/v1/access/roles/hrbp/permissions", new { permission = "recruiting.psych-conclusion.read" });
            await Fails(add, HttpStatusCode.UnprocessableEntity, "permission_isolated");
        }
        finally
        {
            // Склад ролі it_admin — точно як до тесту.
            if (!hadRoleWrite) await fx.Exec($"delete from access.role_permission where {itAdminRoleWrite}");
        }
        (await fx.Sql<int>("select count(*)::int from access.role_permission rp join access.role r on r.id = rp.role_id where r.code = 'hrbp' and rp.permission_code = 'recruiting.psych-conclusion.read'"))
            .ShouldBe(0);
        // Гранти міграції: recruiter і hiring_manager, і більше ніхто.
        (await fx.Sql<string>("select string_agg(r.code, ',' order by r.code) from access.role_permission rp join access.role r on r.id = rp.role_id where rp.permission_code = 'recruiting.psych-conclusion.read'"))
            .ShouldBe("hiring_manager,recruiter");
    }

    // ---- Конкурентність (інтеграційний 6) ----

    [Fact]
    public async Task Parallel_amend_and_acceptance_never_both_succeed()
    {
        var (s, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var card = await FinalCard(p, a, "conditional");
        var version = V(await Ok(await p.Client.Get($"{B}/{card}")));
        await p.Client.EnsureAntiforgery();
        await s.Manager.EnsureAntiforgery();

        var responses = await Task.WhenAll(
            p.Client.Post($"{B}/{card}/amend", new { conclusion = "conditional", adaptationNotes = NotesText, reason = "Паралельне уточнення висновку", version }),
            Accept(s.Manager, a, card, 1));
        var amend = responses[0];
        var accept = responses[1];
        var statuses = new[] { amend.StatusCode, accept.StatusCode };
        statuses.Count(c => c == HttpStatusCode.OK).ShouldBe(1, $"{amend.StatusCode} {await amend.Content.ReadAsStringAsync()} / {accept.StatusCode} {await accept.Content.ReadAsStringAsync()}");
        statuses.Count(c => c == HttpStatusCode.Conflict).ShouldBe(1);
        if (accept.StatusCode == HttpStatusCode.Conflict) (await accept.Code()).ShouldBe("psych_conclusion_changed");
        else (await amend.Code()).ShouldBe("concurrency");

        // Яка б сторона не перемогла, прийняття діє лише за поточною редакцією.
        var row = await Ok(await p.Client.Get($"{B}/{card}"));
        row["responsibilityCurrent"]!.GetValue<bool>().ShouldBe(accept.StatusCode == HttpStatusCode.OK);
    }

    // ---- Ретенція (інтеграційний 11; критерій 14) ----

    [Fact]
    public async Task After_retention_the_hiring_card_shows_none()
    {
        var (s, applicants) = await AtPsychCheck(1);
        var p = await _psych.NewPsychologist();
        var a = applicants[0].Application;
        var card = await FinalCard(p, a, "conditional");
        (await Conclusion(s.RecruiterEast, a))!["state"]!.GetValue<string>().ShouldBe("final");
        var kyivToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        await fx.Exec($"update psych.assessment set held_on = '{kyivToday.AddYears(-3).AddDays(-1):yyyy-MM-dd}' where id = '{card}'");
        await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
        (await fx.Sql<int>($"select count(*)::int from psych.assessment where id = '{card}'")).ShouldBe(0);
        (await Conclusion(s.RecruiterEast, a))!["state"]!.GetValue<string>().ShouldBe("none");
        (await Ok(await Move(s.RecruiterEast, a, "offer")))["stage"]!.GetValue<string>().ShouldBe("offer");
    }
}
