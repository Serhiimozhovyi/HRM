using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>eNPS, план заходів, КРІ й календар (БВ-5, ADR-0040), звернення «маю намір звільнитися» (БВ-8, ADR-0041). Усі дані вигадані.</summary>
[Collection("hrm")]
public class EngagementTests(HrmFixture fx)
{
    private const string Enps = "/api/v1/engagement/enps";
    private const string Plan = "/api/v1/engagement/plan";
    private const string Kpis = "/api/v1/engagement/kpis";
    private const string Agenda = "/api/v1/engagement/agenda";
    private const string Intents = "/api/v1/offboarding/intents";
    private const string MyIntent = "/api/v1/offboarding/my/intent";

    private sealed record Worker(Person Person, TestUser User, ApiClient Client);

    private sealed record World(OrgData Org, Department Root, Department Big, Department Small, Position Pos, StaffingUnit RootUnit, StaffingUnit BigUnit, StaffingUnit SmallUnit) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<World> NewWorld()
    {
        var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер");
        var (big, small, pos) = (await org.Dept("Агрономи", root), await org.Dept("Склад", root), await org.Position("Агроном"));
        return new World(org, root, big, small, pos, await org.Unit(root, pos, 20), await org.Unit(big, pos, 20), await org.Unit(small, pos, 20));
    }

    private int _n;

    private async Task<Worker> Hire(World w, StaffingUnit unit, string role = "employee", ScopeKind scope = ScopeKind.Own, Guid? root = null)
    {
        var person = await w.Org.Person($"Вигаданий{++_n}", "Тест");
        await w.Org.Employ(person, unit, CabinetExtensions.Ago(100));
        var user = await fx.CreateUser(role, scope, root);
        await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return new Worker(person, user, fx.ClientFor(user));
    }

    private async Task<ApiClient> Client(string role, ScopeKind scope, Guid? root) => fx.ClientFor(await fx.CreateUser(role, scope, root));

    private static async Task<JsonNode> Ok(ApiClient client, Task<HttpResponseMessage> call)
    {
        var r = await call;
        r.IsSuccessStatusCode.ShouldBeTrue($"{r.StatusCode} {await r.Content.ReadAsStringAsync()}");
        return await client.Read<JsonNode>(r);
    }

    private static async Task Fails(Task<HttpResponseMessage> call, HttpStatusCode status, string? code = null)
    {
        var r = await call;
        r.StatusCode.ShouldBe(status, await r.Content.ReadAsStringAsync());
        if (code is not null) (await r.Code()).ShouldBe(code);
    }

    private Task<T> Row<T>(string sql) => fx.Sql<T>($"select ({sql}) as \"Value\"");

    private async Task<Guid> Launch(ApiClient hr, Guid department)
    {
        var id = (await Ok(hr, hr.Post($"{Enps}/surveys", new { title = "Опитування", departmentId = department, endsOn = CabinetExtensions.Today().AddDays(10) })))["id"]!.GetValue<Guid>();
        await Ok(hr, hr.Post($"{Enps}/surveys/{id}/launch"));
        return id;
    }

    [Fact]
    public async Task Answers_are_anonymous_and_small_departments_stay_hidden()
    {
        await using var w = await NewWorld();
        var hr = await Client("hr_admin", ScopeKind.All, null);
        var big = new List<Worker>();
        for (var i = 0; i < 6; i++) big.Add(await Hire(w, w.BigUnit));
        var small = new[] { await Hire(w, w.SmallUnit), await Hire(w, w.SmallUnit) };
        var top = new List<Worker>();
        for (var i = 0; i < 5; i++) top.Add(await Hire(w, w.RootUnit));
        var id = await Launch(hr, w.Root.Id);
        await fx.Drain();
        (await Row<int>($"select count(*)::int from notify.inbox_item where dedupe_key = 'engagement.enps-opened:{id}'")).ShouldBe(13);

        (await big[0].Client.GetJson($"{Enps}/my"))["survey"]!["answered"]!.GetValue<bool>().ShouldBeFalse();
        var secret = "Унікальний коментар 4821";
        await Fails(big[0].Client.Post($"{Enps}/my", new { surveyId = id, score = 11 }), HttpStatusCode.UnprocessableEntity, "validation");
        (await big[0].Client.Post($"{Enps}/my", new { surveyId = id, score = 10, comment = secret })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Fails(big[0].Client.Post($"{Enps}/my", new { surveyId = id, score = 1 }), HttpStatusCode.Conflict, "enps_answered");
        (await big[0].Client.GetJson($"{Enps}/my"))["survey"]!["answered"]!.GetValue<bool>().ShouldBeTrue();

        async Task<JsonNode> Survey() => (await hr.GetJson($"{Enps}/surveys")).AsArray().Single(s => s!["id"]!.GetValue<Guid>() == id)!;
        (await Survey())["answered"].ShouldBeNull("одна відповідь — менше порога");

        // Жодна колонка не зв'язує голос із людиною чи часом (залишковий ризик системних полів — ADR-0040); журнал змін мовчить.
        (await Row<string>("select string_agg(column_name, ',' order by column_name) from information_schema.columns where table_schema = 'engage' and table_name = 'enps_vote'")).ShouldBe("id,payload,survey_id");
        (await Row<string>("select string_agg(column_name, ',' order by column_name) from information_schema.columns where table_schema = 'engage' and table_name = 'enps_invite'"))
            .ShouldBe("answered,department_id,id,person_id,survey_id");
        (await Row<string>($"select string_agg(payload, '') from engage.enps_vote where survey_id = '{id}'")).ShouldNotContain("4821");
        (await Row<int>("select count(*)::int from audit.change_log where entity_type ilike '%EnpsInvite%' or entity_type ilike '%EnpsVote%' or entity_type ilike '%EnpsComment%'")).ShouldBe(0);
        fx.Log.Text().ShouldNotContain("4821");

        foreach (var x in big.Skip(1).Concat(top).Concat(small)) (await x.Client.Post($"{Enps}/my", new { surveyId = id, score = 9, comment = "Добре" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Survey())["answered"]!.GetValue<int>().ShouldBe(13);
        (await Row<int>($"select count(distinct length(payload))::int from engage.enps_vote where survey_id = '{id}'")).ShouldBe(1, "довжина не видає ні оцінки, ні коментаря");
        (await Row<int>($"select count(*)::int from audit.change_log where changes::text like '%{id}%' and entity_type ilike '%InboxItem%'")).ShouldBe(0);

        // Сусіднє опитування тих самих людей неможливе.
        var second = (await Ok(hr, hr.Post($"{Enps}/surveys", new { title = "Ще одне", departmentId = w.Big.Id, endsOn = CabinetExtensions.Today().AddDays(3) })))["id"]!.GetValue<Guid>();
        await Fails(hr.Post($"{Enps}/surveys/{second}/launch"), HttpStatusCode.Conflict, "enps_overlap");
        (await hr.Delete($"{Enps}/surveys/{second}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Останній день минув: джоба закриває збір, відповіді й запрошення зникають.
        await fx.Exec($"update engage.enps_survey set ends_on = '{CabinetExtensions.Ago(1):yyyy-MM-dd}' where id = '{id}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IEngagementJobs>().RunTick();
        (await Row<int>($"select (select count(*) from engage.enps_vote where survey_id = '{id}')::int + (select count(*) from engage.enps_invite where survey_id = '{id}')::int")).ShouldBe(0);
        (await big[0].Client.GetJson($"{Enps}/my"))["survey"].ShouldBeNull();
        await Fails(big[0].Client.Post($"{Enps}/my", new { surveyId = id, score = 9 }), HttpStatusCode.NotFound);

        var manager = await Client("hiring_manager", ScopeKind.Subtree, w.Root.Id);
        var overview = await manager.GetJson(Enps);
        overview["focusName"]!.GetValue<string>().ShouldBe("Кластер");
        overview["history"]!.AsArray().Single()!["figures"]!["score"]!.GetValue<int>().ShouldBe(100);
        overview["history"]!.AsArray().Single()!["figures"]!["responses"]!.GetValue<int>().ShouldBe(13);
        var rows = overview["rows"]!.AsArray().ToDictionary(r => r!["name"]!.GetValue<string>(), r => r!["figures"]!["responses"]);
        rows["Склад"].ShouldBeNull("двоє людей");
        rows["Агрономи"]!.GetValue<int>().ShouldBe(6, "13 − 6 = 7: склад разом із верхнім рівнем не менший за поріг");
        (await Row<int>($"select count(*)::int from engage.enps_result where survey_id = '{id}' and responses is null")).ShouldBe(1);
        overview.ToJsonString().ShouldNotContain("4821");

        // Керівник складу бачить лише те, що приховано й для всіх; чужий підрозділ — 404; коментарі — лише HR.
        var narrow = await Client("hiring_manager", ScopeKind.Subtree, w.Small.Id);
        (await narrow.GetJson(Enps))["history"]!.AsArray().Single()!["figures"]!["score"].ShouldBeNull();
        await Fails(narrow.Get($"{Enps}?departmentId={w.Big.Id}"), HttpStatusCode.NotFound);
        await Fails(manager.Get($"{Enps}/surveys/{id}/comments"), HttpStatusCode.Forbidden);
        (await hr.GetJson($"{Enps}/surveys/{id}/comments")).AsArray().Select(c => c!.GetValue<string>()).ShouldContain(secret);
    }

    [Fact]
    public async Task Few_comments_are_not_kept_and_scoped_hr_cannot_survey_the_company()
    {
        await using var w = await NewWorld();
        var hr = await Client("hr_admin", ScopeKind.Subtree, w.Root.Id);
        await Fails(hr.Post($"{Enps}/surveys", new { title = "Усі", endsOn = CabinetExtensions.Today() }), HttpStatusCode.UnprocessableEntity, "validation");
        var people = new List<Worker>();
        for (var i = 0; i < 5; i++) people.Add(await Hire(w, w.BigUnit));
        var draft = (await Ok(hr, hr.Post($"{Enps}/surveys", new { title = "Мало", departmentId = w.Big.Id, endsOn = CabinetExtensions.Today() })))["id"]!.GetValue<Guid>();
        await Fails(hr.Post($"{Enps}/surveys/{draft}/launch"), HttpStatusCode.UnprocessableEntity, "enps_too_few");
        people.Add(await Hire(w, w.BigUnit));
        var id = await Launch(hr, w.Root.Id);
        for (var i = 0; i < 6; i++) (await people[i].Client.Post($"{Enps}/my", new { surveyId = id, score = 5, comment = i == 0 ? "Єдиний" : null })).EnsureSuccessStatusCode();
        var closed = await Ok(hr, hr.Post($"{Enps}/surveys/{id}/close"));
        (closed["score"]!.GetValue<int>(), closed["hasComments"]!.GetValue<bool>()).ShouldBe((-100, false));
        (await Row<int>($"select count(*)::int from engage.enps_comment where survey_id = '{id}'")).ShouldBe(0);
        await Fails(hr.Post($"{Enps}/surveys/{id}/close"), HttpStatusCode.Conflict, "enps_not_active");
        // Опитування поза областю для іншого HR не існує.
        var other = await Client("hr_admin", ScopeKind.Subtree, w.Small.Id);
        await Fails(other.Get($"{Enps}/surveys/{id}/comments"), HttpStatusCode.NotFound);
        await Fails((await Client("employee", ScopeKind.Own, null)).Get(Enps), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Parallel_answers_of_one_person_count_once()
    {
        await using var w = await NewWorld();
        var hr = await Client("hr_admin", ScopeKind.All, null);
        var one = await Hire(w, w.BigUnit);
        for (var i = 0; i < 5; i++) await Hire(w, w.BigUnit);
        var id = await Launch(hr, w.Root.Id);
        await one.Client.EnsureAntiforgery();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => one.Client.Post($"{Enps}/my", new { surveyId = id, score = i })));
        results.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        (await Row<int>($"select count(*)::int from engage.enps_vote where survey_id = '{id}'")).ShouldBe(1);
        await Ok(hr, hr.Post($"{Enps}/surveys/{id}/close"));
    }

    [Fact]
    public async Task Plan_actions_live_within_the_department_scope()
    {
        await using var w = await NewWorld();
        var manager = await Client("hiring_manager", ScopeKind.Subtree, w.Big.Id);
        var (mine, foreign) = (await Hire(w, w.BigUnit), await Hire(w, w.SmallUnit));
        object Body(Guid dept, Guid? owner, int due, string status) => new { departmentId = dept, title = "Навчання", ownerPersonId = owner, dueOn = CabinetExtensions.Today().AddDays(due), status };
        await Fails(manager.Post(Plan, Body(w.Small.Id, null, 5, "planned")), HttpStatusCode.NotFound);
        await Fails(manager.Post(Plan, Body(w.Big.Id, foreign.Person.Id, 5, "planned")), HttpStatusCode.UnprocessableEntity, "validation");
        var a = await Ok(manager, manager.Post(Plan, Body(w.Big.Id, mine.Person.Id, -1, "in_progress")));
        a["light"]!.GetValue<string>().ShouldBe("red");
        a["ownerName"]!.GetValue<string>().ShouldContain("Вигаданий");
        await Ok(manager, manager.Post(Plan, Body(w.Big.Id, null, 30, "planned")));
        var id = a["id"]!.GetValue<Guid>();
        (await Ok(manager, manager.Put($"{Plan}/{id}", Body(w.Big.Id, mine.Person.Id, -1, "done"))))["light"]!.GetValue<string>().ShouldBe("green");
        var summary = (await manager.GetJson(Plan))["summary"]!;
        (summary["total"]!.GetValue<int>(), summary["done"]!.GetValue<int>(), summary["red"]!.GetValue<int>()).ShouldBe((2, 1, 0));

        var stranger = await Client("hiring_manager", ScopeKind.Subtree, w.Small.Id);
        (await stranger.GetJson(Plan))["items"]!.AsArray().Count.ShouldBe(0);
        await Fails(stranger.Put($"{Plan}/{id}", Body(w.Small.Id, null, 1, "done")), HttpStatusCode.NotFound);
        await Fails(stranger.Delete($"{Plan}/{id}"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Kpi_weights_scope_and_own_position()
    {
        await using var w = await NewWorld();
        var year = CabinetExtensions.Today().Year;
        var boss = await Hire(w, w.RootUnit, "hiring_manager", ScopeKind.Subtree, w.Root.Id);
        object Goal(Guid dept, string title, int weight) => new { year, departmentId = dept, positionId = w.Pos.Id, title, unit = "%", direction = "up", weight, target = 100 };
        await Fails(boss.Client.Post(Kpis, Goal(w.Root.Id, "Власна посада", 10)), HttpStatusCode.Forbidden, "kpi_own_position");
        var k = await Ok(boss.Client, boss.Client.Post(Kpis, Goal(w.Big.Id, "План", 60)));
        await Fails(boss.Client.Post(Kpis, Goal(w.Big.Id, "Якість", 50)), HttpStatusCode.UnprocessableEntity, "kpi_weight");
        await Fails(boss.Client.Post(Kpis, Goal(w.Big.Id, "План", 10)), HttpStatusCode.Conflict, "kpi_exists");
        var id = k["id"]!.GetValue<Guid>();
        (await Ok(boss.Client, boss.Client.Put($"{Kpis}/{id}/actual", new { actual = 85 })))["light"]!.GetValue<string>().ShouldBe("yellow");
        var position = (await boss.Client.GetJson($"{Kpis}?year={year}"))["positions"]!.AsArray().Single()!;
        (position["percent"]!.GetValue<decimal>(), position["editable"]!.GetValue<bool>()).ShouldBe((85m, true));

        var peer = await Hire(w, w.BigUnit, "hiring_manager", ScopeKind.Subtree, w.Big.Id);
        (await peer.Client.GetJson($"{Kpis}?year={year}"))["positions"]!.AsArray().Single()!["editable"]!.GetValue<bool>().ShouldBeFalse();
        await Fails(peer.Client.Put($"{Kpis}/{id}/actual", new { actual = 100 }), HttpStatusCode.Forbidden, "kpi_own_position");
        var stranger = await Client("hiring_manager", ScopeKind.Subtree, w.Small.Id);
        await Fails(stranger.Put($"{Kpis}/{id}/actual", new { actual = 1 }), HttpStatusCode.NotFound);
        await Fails(stranger.Get($"{Kpis}?year={year}&departmentId={w.Big.Id}"), HttpStatusCode.NotFound);
        (await Row<int>($"select count(*)::int from audit.change_log where entity_id = '{id}'")).ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task Agenda_is_private_and_reminds_without_the_title()
    {
        await using var w = await NewWorld();
        var (a, b) = (await Client("hiring_manager", ScopeKind.Subtree, w.Big.Id), await Client("hiring_manager", ScopeKind.Subtree, w.Big.Id));
        var starts = DateTimeOffset.UtcNow.AddMinutes(20);
        object Body(string? kind = "meeting", int minutes = 30) => new { kind, title = "Розмова 7731", startsAt = starts, endsAt = starts.AddMinutes(minutes), notes = "Нотатка 7731", remindMinutes = 5 };
        await Fails(a.Post(Agenda, Body(minutes: -5)), HttpStatusCode.UnprocessableEntity, "validation");
        var item = await Ok(a, a.Post(Agenda, Body()));
        var id = item["id"]!.GetValue<Guid>();
        item["notes"]!.GetValue<string>().ShouldBe("Нотатка 7731");
        var range = $"{Agenda}?from={Uri.EscapeDataString(starts.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(starts.AddDays(1).ToString("O"))}";
        (await a.GetJson(range)).AsArray().Count.ShouldBe(1);
        (await b.GetJson(range)).AsArray().Count.ShouldBe(0);
        await Fails(b.Put($"{Agenda}/{id}", Body()), HttpStatusCode.NotFound);
        await Fails(b.Get($"{Agenda}/{id}/calendar"), HttpStatusCode.NotFound);
        await Fails(b.Delete($"{Agenda}/{id}"), HttpStatusCode.NotFound);
        (await Row<string>($"select notes from engage.agenda_item where id = '{id}'")).ShouldNotContain("7731");
        (await Row<int>($"select count(*)::int from audit.change_log where entity_id = '{id}'")).ShouldBe(0);
        var file = await (await a.Get($"{Agenda}/{id}/calendar")).Content.ReadAsStringAsync();
        file.ShouldContain("CLASS:PRIVATE");
        file.ShouldNotContain("Нотатка");
        await fx.Exec($"update engage.agenda_item set remind_at = now() where id = '{id}'");

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IEngagementJobs>().RunTick();
            await scope.ServiceProvider.GetRequiredService<IEngagementJobs>().RunTick();
        }
        await fx.Drain();
        (await Row<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'engagement.agenda-reminder:{id}:%'")).ShouldBe(1);
        (await Row<string>($"select title || body from notify.inbox_item where dedupe_key like 'engagement.agenda-reminder:{id}:%'")).ShouldNotContain("7731");
        (await Row<int>($"select count(*)::int from audit.change_log where changes::text like '%{id}%'")).ShouldBe(0, "сповіщення теж не в журналі змін");
        (await Ok(a, a.Post($"{Agenda}/{id}/done", new { done = true })))["done"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Leave_intent_is_seen_only_by_the_hrbp_and_can_be_withdrawn()
    {
        await using var w = await NewWorld();
        var worker = await Hire(w, w.BigUnit);
        (await worker.Client.GetJson(MyIntent))["recipients"]!.AsArray().Count.ShouldBe(0);
        await Fails(worker.Client.Post(MyIntent, new { message = "x" }), HttpStatusCode.Conflict, "leave_intent_no_recipient");

        var hrbpUser = await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id);
        var hrbp = fx.ClientFor(hrbpUser);
        (await worker.Client.GetJson(MyIntent))["recipients"]!.AsArray().Single()!.GetValue<string>().ShouldBe(hrbpUser.Name);
        await Ok(worker.Client, worker.Client.Post(MyIntent, new { message = "Думаю піти 9917", plannedOn = CabinetExtensions.Today().AddDays(40) }));
        await Fails(worker.Client.Post(MyIntent, new { message = "ще" }), HttpStatusCode.Conflict, "leave_intent_exists");
        var id = await Row<Guid>($"select id from onboard.leave_intent where person_id = '{worker.Person.Id}'");
        await fx.Drain();

        // Сповіщення лише HRBP, без імені; у журналі змін і подій тексту немає.
        (await Row<string>($"select string_agg(user_id::text, ',') from notify.inbox_item where dedupe_key = 'offboarding.intent-submitted:{id}'")).ShouldBe(hrbpUser.Id.ToString());
        (await Row<string>($"select title || body from notify.inbox_item where dedupe_key = 'offboarding.intent-submitted:{id}'")).ShouldNotContain("Вигаданий");
        (await Row<string>($"select message from onboard.leave_intent where id = '{id}'")).ShouldNotContain("9917");
        (await Row<int>($"select count(*)::int from audit.change_log where entity_id = '{id}' or changes::text like '%{id}%'")).ShouldBe(0);
        fx.Log.Text().ShouldNotContain("9917");

        foreach (var (role, scope, root) in new[] { ("hiring_manager", ScopeKind.Subtree, (Guid?)w.Root.Id), ("hr_admin", ScopeKind.All, null) })
        {
            var c = await Client(role, scope, root);
            await Fails(c.Get(Intents), HttpStatusCode.Forbidden);
            await Fails(c.Get($"{Intents}/{id}"), HttpStatusCode.Forbidden);
            (await c.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldNotContain(id.ToString());
        }
        await Fails((await Client("hrbp", ScopeKind.Subtree, w.Small.Id)).Get($"{Intents}/{id}"), HttpStatusCode.NotFound);

        (await hrbp.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldContain($"offboarding.intent:{id}");
        var listed = (await hrbp.GetJson(Intents)).AsArray().Single()!;
        listed["fullName"]!.GetValue<string>().ShouldContain("Вигаданий");
        listed.ToJsonString().ShouldNotContain("9917");
        (await hrbp.GetJson($"{Intents}/{id}"))["message"]!.GetValue<string>().ShouldBe("Думаю піти 9917");
        (await Row<int>($"select count(*)::int from audit.access_log where entity_id = '{id}'")).ShouldBeGreaterThanOrEqualTo(2);
        await Ok(hrbp, hrbp.Post($"{Intents}/{id}/take"));
        (await worker.Client.GetJson(MyIntent))["current"]!["status"]!.GetValue<string>().ShouldBe("in_work");

        (await worker.Client.Post($"{MyIntent}/withdraw")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Row<string>($"select message || coalesce(planned_on::text, '') from onboard.leave_intent where id = '{id}'")).ShouldBe("");
        (await hrbp.GetJson(Intents)).AsArray().Count.ShouldBe(0);
        await Fails(hrbp.Get($"{Intents}/{id}"), HttpStatusCode.NotFound);

        // Нове звернення й підсумок розмови; старі рядки зникають за строком навіть із вимкненим тоглом.
        await Ok(worker.Client, worker.Client.Post(MyIntent, new { }));
        var next = (await hrbp.GetJson(Intents)).AsArray().Single()!["id"]!.GetValue<Guid>();
        await Fails(hrbp.Post($"{Intents}/{next}/close", new { outcome = "?" }), HttpStatusCode.UnprocessableEntity, "validation");
        (await Ok(hrbp, hrbp.Post($"{Intents}/{next}/close", new { outcome = "stayed", note = "Домовились" })))["note"]!.GetValue<string>().ShouldBe("Домовились");
        await fx.Exec($"update onboard.leave_intent set closed_at = now() - interval '181 days' where person_id = '{worker.Person.Id}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeLeaveIntents();
        (await Row<int>($"select count(*)::int from onboard.leave_intent where person_id = '{worker.Person.Id}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Hrbp_never_reads_their_own_intent()
    {
        await using var w = await NewWorld();
        var hrbp = await Hire(w, w.BigUnit, "hrbp", ScopeKind.Subtree, w.Root.Id);
        (await hrbp.Client.GetJson(MyIntent))["recipients"]!.AsArray().Count.ShouldBe(0, "іншого HRBP немає");
        var second = await Client("hrbp", ScopeKind.Subtree, w.Root.Id);
        await Ok(hrbp.Client, hrbp.Client.Post(MyIntent, new { message = "Своє" }));
        (await hrbp.Client.GetJson(Intents)).AsArray().Count.ShouldBe(0);
        (await second.GetJson(Intents)).AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Manager_with_the_hrbp_role_is_not_a_reader()
    {
        await using var w = await NewWorld();
        var boss = await Hire(w, w.RootUnit, "hrbp", ScopeKind.Subtree, w.Root.Id);
        var worker = await Hire(w, w.BigUnit);
        await fx.Exec($"update org.employment set manager_person_id = '{boss.Person.Id}' where person_id = '{worker.Person.Id}'");
        await Fails(worker.Client.Post(MyIntent, new { }), HttpStatusCode.Conflict, "leave_intent_no_recipient");
        var other = await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id);
        var mine = await Ok(worker.Client, worker.Client.Post(MyIntent, new { message = "Без керівника" }));
        mine["recipients"]!.AsArray().Single()!.GetValue<string>().ShouldBe(other.Name);
        var id = await Row<Guid>($"select id from onboard.leave_intent where person_id = '{worker.Person.Id}'");
        await fx.Drain();
        (await Row<string>($"select string_agg(user_id::text, ',') from notify.inbox_item where dedupe_key = 'offboarding.intent-submitted:{id}'")).ShouldBe(other.Id.ToString());
        (await boss.Client.GetJson(Intents)).AsArray().Count.ShouldBe(0);
        await Fails(boss.Client.Get($"{Intents}/{id}"), HttpStatusCode.NotFound);
        (await boss.Client.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldNotContain(id.ToString());
        (await fx.ClientFor(other).GetJson($"{Intents}/{id}"))["message"]!.GetValue<string>().ShouldBe("Без керівника");
    }

    [Fact]
    public async Task Parallel_kpi_weights_never_exceed_the_whole()
    {
        await using var w = await NewWorld();
        var boss = await Hire(w, w.RootUnit, "hiring_manager", ScopeKind.Subtree, w.Root.Id);
        await boss.Client.EnsureAntiforgery();
        var year = CabinetExtensions.Today().Year;
        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => boss.Client.Post(Kpis,
            new { year, departmentId = w.Big.Id, positionId = w.Pos.Id, title = $"Ціль {i}", unit = "%", direction = "up", weight = 60, target = 100 })));
        (await Row<int>($"select sum(weight)::int from engage.kpi_goal where department_id = '{w.Big.Id}'")).ShouldBe(60);
    }

    [Theory]
    [InlineData("engagement.enps", Enps)]
    [InlineData("engagement.kpi", Kpis + "?year=2026")]
    [InlineData("engagement.agenda", Agenda + "?from=2026-01-01T00:00:00Z&to=2026-01-02T00:00:00Z")]
    [InlineData("offboarding.leave-intent", Intents)]
    public async Task Disabled_feature_does_not_exist(string key, string url)
    {
        await using var w = await NewWorld();
        var hrbp = await Client("hrbp", ScopeKind.Subtree, w.Root.Id);
        (await hrbp.Get(url)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{key}'");
        try { await Fails(hrbp.Get(url), HttpStatusCode.NotFound); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{key}'"); }
    }
}
