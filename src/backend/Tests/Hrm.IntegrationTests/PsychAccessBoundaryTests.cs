using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// P0 конфіденційності (аудит вимог, §3 «Консультації та історія», «Висновок кандидата», S3 §4): історія спільного клієнта двох психологів,
/// висновок психолога й рішення для двох керівників одного підрозділу, рекрутера, СБ і HRBP; у листах, outbox, журналах змін і доступу —
/// без теми й коментаря. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychAccessBoundaryTests(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base;
    private const string Api = "/api/v1/recruiting";
    private const string NamesToggle = "psych.names-on-demand";
    private const string CommentText = "ТЕСТ-КОМЕНТАР-МЕЖА-919";
    private readonly List<Guid> _applications = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{NamesToggle}'");
        if (_applications.Count > 0)
            await fx.Exec($"update recruit.application set status = 'Withdrawn' where id in ({string.Join(",", _applications.Select(a => $"'{a}'"))}) and status = 'Active'");
    }

    private Task NamesOnDemand(bool on) =>
        fx.Exec($"update settings.feature_toggle set enabled = {(on ? "true" : "false")} where key = '{NamesToggle}'");

    private static async Task<JsonNode> Ok(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task SetTopic(PsychUser p, Guid card, string topic, string? stage)
    {
        var version = (await Ok(await p.Client.Get($"{B}/consultations/{card}")))["consultation"]!["version"]!.GetValue<uint>();
        await Ok(await p.Client.Put($"{B}/consultations/{card}",
            new { topicCode = topic, category = stage is null ? "employee" : "veteran", veteranStage = stage, version }));
    }

    private static JsonNode Item(JsonNode history, Guid card) =>
        history["consultations"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == card)!;

    // ---- Історія клієнта: два психологи, спільний і сторонній клієнт ----

    [Fact]
    public async Task With_names_on_demand_history_hides_topic_and_stage_of_colleague_consultations_and_is_404_without_relation()
    {
        await NamesOnDemand(false);
        var first = await _psych.NewPsychologist();
        var second = await _psych.NewPsychologist();
        var stranger = await _psych.NewPsychologist();
        var firstCard = await _psych.ManualConsultation(first, $"Спільний{Guid.NewGuid():N} Вигаданий", null, finalize: false);
        var client = (await Ok(await first.Client.Get($"{B}/consultations/{firstCard}")))["consultation"]!["client"]!["id"]!.GetValue<Guid>();
        await SetTopic(first, firstCard, "stress", "adaptation");
        var secondCard = (await Ok(await second.Client.Post($"{B}/consultations", new { clientId = client })))["id"]!.GetValue<Guid>();
        await SetTopic(second, secondCard, "relations", null);
        var lead = await _psych.Lead();

        await NamesOnDemand(true);
        try
        {
            var history = await Ok(await second.Client.Get($"{B}/clients/{client}/history"));
            var own = Item(history, secondCard);
            own["topicCode"]!.GetValue<string>().ShouldBe("relations");
            var colleague = Item(history, firstCard);
            colleague["topicCode"].ShouldBeNull();
            colleague["veteranStage"].ShouldBeNull();
            colleague["visitType"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
            colleague["heldOn"].ShouldNotBeNull();
            history.ToJsonString().ShouldNotContain("stress");
            history["client"]!["fullName"].ShouldBeNull();
            history["client"]!["department"].ShouldBeNull();
            history["client"]!["position"].ShouldBeNull();

            // Автор першої картки — навпаки: бачить свою тему, не бачить теми колеги.
            var firstView = await Ok(await first.Client.Get($"{B}/clients/{client}/history"));
            Item(firstView, firstCard)["topicCode"]!.GetValue<string>().ShouldBe("stress");
            Item(firstView, secondCard)["topicCode"].ShouldBeNull();

            // Психолог без записів і консультацій клієнта — 404, без рядка журналу про перегляд клієнта.
            (await stranger.Client.Get($"{B}/clients/{client}/history")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await fx.Sql<int>($"select count(*)::int from psych.access_log where user_id = '{stranger.User.Id}' and '{client}' = any(entity_ids)")).ShouldBe(0);

            // Головний — повна історія (ADR-0014, Q-122).
            var leadView = await Ok(await lead.Get($"{B}/clients/{client}/history"));
            Item(leadView, firstCard)["topicCode"]!.GetValue<string>().ShouldBe("stress");
            Item(leadView, firstCard)["veteranStage"]!.GetValue<string>().ShouldBe("adaptation");
            Item(leadView, secondCard)["topicCode"]!.GetValue<string>().ShouldBe("relations");
        }
        finally { await NamesOnDemand(false); }

        // Без тогла — як у дизайні (TDD консультацій, «Рішення»: метадані картки бачать усі активні психологи служби, Q-43).
        var open = await Ok(await stranger.Client.Get($"{B}/clients/{client}/history"));
        Item(open, firstCard)["topicCode"]!.GetValue<string>().ShouldBe("stress");

        // Журнал доступу: лише факт перегляду, без теми чи причини.
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where '{client}' = any(entity_ids) and (reason ilike '%stress%' or reason ilike '%relations%')"))
            .ShouldBe(0);
    }

    // ---- Висновок кандидата й рішення: два керівники одного підрозділу ----

    private async Task<(Slice1Scenario S, Guid Application, Guid Card, ApiClient OtherManager)> ConditionalConclusion(Guid? vacancyByHr = null, Slice1Scenario? scenario = null)
    {
        var s = scenario ?? await Slice1Scenario.Create(fx);
        var vacancy = vacancyByHr ?? await s.OpenVacancy(headcount: 2);
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Межа{s.Tag} Вигаданий");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        _applications.Add(application);
        await s.MoveOk(s.RecruiterEast, application, "psych_check", sendLetter: false);

        var p = await _psych.NewPsychologist();
        var card = await Ok(await p.Client.Post($"{B}/assessments", new
        {
            applicationId = application, activityType = "diagnostics",
            heldOn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1).ToString("yyyy-MM-dd"), consent = new { source = "psychologist_written" }
        }));
        var id = card["id"]!.GetValue<Guid>();
        card = await Ok(await p.Client.Put($"{B}/assessments/{id}/comment", new { comment = CommentText, version = card["version"]!.GetValue<uint>() }));
        card = await Ok(await p.Client.Put($"{B}/assessments/{id}", new { conclusion = "conditional", version = card["version"]!.GetValue<uint>() }));
        await Ok(await p.Client.Post($"{B}/assessments/{id}/finalize", new { version = card["version"]!.GetValue<uint>() }));

        // Другий керівник з тією самою областю (підрозділ Sales), але вакансія — за заявкою першого.
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales));
        return (s, application, id, other);
    }

    [Fact]
    public async Task Only_the_vacancy_manager_and_recruiter_see_the_conclusion_and_only_the_vacancy_manager_decides()
    {
        var (s, application, card, other) = await ConditionalConclusion();

        // Керівник вакансії й рекрутер — висновок без коментаря психолога.
        foreach (var client in new[] { s.Manager, s.RecruiterEast })
        {
            var response = await client.Get($"{Api}/applications/{application}");
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
            JsonNode.Parse(text)!["psychConclusion"]!["state"]!.GetValue<string>().ShouldBe("final");
            text.ShouldNotContain(CommentText);
            text.ShouldNotContain("topicCode");
        }

        // Інший керівник того самого підрозділу: карта видна (область читання), висновку немає, рішення й прийняття відповідальності — 403.
        var foreign = await other.Get($"{Api}/applications/{application}");
        var foreignText = await foreign.Content.ReadAsStringAsync();
        foreign.StatusCode.ShouldBe(HttpStatusCode.OK, foreignText);
        JsonNode.Parse(foreignText)!["psychConclusion"].ShouldBeNull();
        // Перегляд не звужено (Q-283, рішення Сергія): дошка вакансії підрозділу в іншого керівника містить цю заявку.
        var vacancyId = JsonNode.Parse(foreignText)!["vacancy"]!["id"]!.GetValue<Guid>();
        var board = await other.Get($"{Api}/vacancies/{vacancyId}/board");
        var boardText = await board.Content.ReadAsStringAsync();
        board.StatusCode.ShouldBe(HttpStatusCode.OK, boardText);
        boardText.ShouldContain(application.ToString());
        foreignText.ShouldNotContain(CommentText);
        var decide = await other.Post($"{Api}/applications/{application}/decision", new { decision = "approve" });
        decide.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await decide.Content.ReadAsStringAsync());
        (await decide.Code()).ShouldBe("not_vacancy_manager");
        var accept = await other.Post($"{Api}/applications/{application}/psych-conclusion/accept-responsibility", new { assessmentId = card, revision = 1 });
        accept.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await accept.Content.ReadAsStringAsync());
        (await other.Post($"{Api}/applications/{application}/move", new { stage = "offer", sendLetter = false })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fx.Sql<int>($"select count(*)::int from recruit.manager_decision where application_id = '{application}'")).ShouldBe(0);

        // HRBP і СБ висновку не бачать.
        var hrbp = await Ok(await fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null)).Get($"{Api}/applications/{application}"));
        hrbp["psychConclusion"].ShouldBeNull();
        var security = await fx.ClientFor(await fx.CreateUser("security", ScopeKind.All, null)).Get($"{Api}/applications/{application}");
        var securityText = await security.Content.ReadAsStringAsync();
        security.StatusCode.ShouldBe(HttpStatusCode.Forbidden, securityText);
        securityText.ShouldNotContain(CommentText);

        // Керівник вакансії приймає відповідальність і вирішує.
        await Ok(await s.Manager.Post($"{Api}/applications/{application}/psych-conclusion/accept-responsibility", new { assessmentId = card, revision = 1 }));
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Коментар психолога не виходить у листи, вхідні, outbox, журнал змін і журнал доступу.
        var tables = (await fx.Sql<string>("""
            select string_agg(table_schema || '.' || table_name, ',') from information_schema.tables
            where table_type = 'BASE TABLE' and (table_schema in ('recruit', 'notify') or (table_schema, table_name) in
              (('audit', 'change_log'), ('platform', 'outbox_message'), ('psych', 'access_log')))
            """)).Split(',');
        foreach (var table in tables)
            (await fx.Sql<int>($"select count(*)::int from {table} t where t::text like '%{CommentText}%'")).ShouldBe(0, table);
    }

    [Fact]
    public async Task Unit_manager_by_person_sees_the_conclusion_and_decides_on_a_vacancy_requested_by_hr()
    {
        var s = await Slice1Scenario.Create(fx);
        // Заявку на підбір створює й подає hr_admin; керівник штатної одиниці — особа Org, прив'язана до облікового запису керівника.
        // Погоджує інший HR (автор не погоджує власну заявку).
        var author = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var created = await author.Read<JsonNode>(await author.Post($"{Api}/requisitions",
            new { staffingUnitId = s.Org.EastUnit, headcount = 2, fields = new { reason = "Розширення команди" } }));
        var requisition = created["id"]!.GetValue<Guid>();
        var unitManager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales);
        var person = Guid.NewGuid();
        await fx.Exec($"""
            insert into org.person (id, source, ext_ref, last_name, first_name, created_at) values ('{person}', 'test:boundary', '{person:N}', 'Вигаданий', 'Керівник{person.ToString("N")[..6]}', now());
            update access."user" set employee_id = '{person}' where id = '{unitManager.Id}';
            update recruit.requisition set manager_person_id = '{person}' where id = '{requisition}';
            """);
        (await author.Post($"{Api}/requisitions/{requisition}/submit")).EnsureSuccessStatusCode();
        (await s.Hr.Post($"{Api}/requisitions/{requisition}/approve")).EnsureSuccessStatusCode();
        var vacancy = (await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/vacancies"))).AsArray()
            .First(v => v!["requisitionId"]!.GetValue<Guid>() == requisition)!["id"]!.GetValue<Guid>();

        var (_, application, card, other) = await ConditionalConclusion(vacancy, s);
        var manager = fx.ClientFor(unitManager);

        (await Ok(await manager.Get($"{Api}/applications/{application}")))["psychConclusion"]!["state"]!.GetValue<string>().ShouldBe("final");
        (await Ok(await other.Get($"{Api}/applications/{application}")))["psychConclusion"].ShouldBeNull();
        (await other.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Автор заявки — не керівник цієї ролі; s.Manager (інший керівник підрозділу) теж не керівник вакансії.
        (await s.Manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await Ok(await manager.Post($"{Api}/applications/{application}/psych-conclusion/accept-responsibility", new { assessmentId = card, revision = 1 }));
        (await manager.Post($"{Api}/applications/{application}/decision", new { decision = "approve" })).StatusCode.ShouldBe(HttpStatusCode.Created);
    }
}
