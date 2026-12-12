using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Кадрові події, PR 4 (TDD hr-events-orders, тести 26–38): стрічка справ Onboarding (прийом і звільнення), приєднання до ручної події, закриття
/// <c>onec</c> з джерела без петлі, «наказ оформлено» й пункти кроків 4/5 з події, приглушення вхідних Onboarding, наздоганяння, ретенція. Фаза <c>feed</c>
/// проходить усі активні справи БД (зокрема чужих тестів), тож перевірки — лише на власних справах і подіях; події, відкриті за час тесту, посилання на них
/// у справах і повідомлення після тесту видаляються. Тогли тест ставить сам і повертає точно (зокрема відсутній рядок). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrEventFeedTests(HrmFixture fixture) : HrRequestHarness(fixture), IAsyncLifetime
{
    private const string Events = "/api/v1/hr-events";
    private const string ExitApi = "/api/v1/offboarding";
    private const string OnboardingApi = "/api/v1/onboarding";
    private readonly Dictionary<string, bool?> _toggles = [];
    private readonly List<Guid> _purgedCases = [];
    private string _since = "";

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _since = await fx.Sql<string>("select now()::text");
        await SetToggle("hr-events", true);
        await SetToggle("hr-events.onboarding", true);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            // Чистка за часом (події, відкриті чи приєднані після старту тесту) коректна лише тому, що колекція «hrm» виконується послідовно: паралельний тест
            // іншого класу міг би відкрити події в той самий проміжок, і ми б їх видалили. Зробите колекцію паралельною — чистіть за власними id.
            await DrainNow();
            var events = $"select id from hradmin.hr_event where created_at >= '{_since}'::timestamptz or source_attached_at >= '{_since}'::timestamptz";
            await fx.Exec($"update onboard.onboarding_case set hr_event_id = null where hr_event_id in ({events})");
            await fx.Exec($"update onboard.exit_case set hr_event_id = null where hr_event_id in ({events})");
            await fx.Exec($"update onboard.exit_case set order_ack_hr_event_id = null where order_ack_hr_event_id in ({events})");
            foreach (var id in _purgedCases) await fx.Exec($"update onboard.exit_case set purged_at = null where id = '{id}'");
            await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from hradmin.hr_event_exchange where at >= '{_since}'::timestamptz or event_ids && array({events})");
            await fx.Exec($"delete from hradmin.hr_event_log where event_id in ({events}); delete from hradmin.hr_event_step where event_id in ({events}); delete from hradmin.hr_event where id in ({events});");
            await fx.Exec($"delete from hradmin.check_run where job like 'hr-events-%' and started_at >= '{_since}'::timestamptz");
        }
        finally
        {
            foreach (var (key, was) in _toggles)
                if (was is { } on) await fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'");
                else await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            await DisposeAsync();
        }
    }

    private async Task SetToggle(string key, bool on)
    {
        if (!_toggles.ContainsKey(key)) _toggles[key] = await fx.Sql<bool?>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
        var value = on.ToString().ToLowerInvariant();
        if (await fx.Sql<int>($"select count(*)::int from settings.feature_toggle where key = '{key}'") == 0)
            await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', 'Тест', 'Тест', {value}, now())");
        else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    // ---- Помічники ----

    private sealed record Leaver(Employee Employee, TestUser User);

    private async Task<Leaver> NewLeaver(World w)
    {
        var e = await NewEmployee(w);
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{user.Id}'");
        return new Leaver(e, user);
    }

    private async Task<Guid> CreateExit(World w, Employee e, int lastDayOffset = 10, string? category = "voluntary")
    {
        var response = await w.Hr.Post($"{ExitApi}/cases", new { employmentId = e.Employment.Id, lastDay = Today().AddDays(lastDayOffset), managerUserId = w.ManagerUser.Id, reasonCategory = category });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return (await w.Hr.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    private async Task<Guid> CreateHire(World w, int startOffset = 20)
    {
        var response = await w.Hr.Post($"{OnboardingApi}/cases", new { staffingUnitId = w.Unit.Id, fullName = "Новачок Вигаданий", startDate = Today().AddDays(startOffset) });
        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return (await w.Hr.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    private async Task<int> Sync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
    }

    private async Task<int> RunDaily()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().RunDaily();
    }

    private async Task<int> RunNightly()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().RunNightly();
    }

    private Task<Guid?> EventOf(string sourceRef) => fx.Sql<Guid?>($"select id as \"Value\" from hradmin.hr_event where source_ref = '{sourceRef}'");

    private Task<int> Outbox(string type, Guid id) => fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = '{type}' and payload::text like '%{id}%'");

    private static Task<JsonNode> EventCard(ApiClient client, Guid id) => client.GetJson($"{Events}/{id}");

    private static JsonNode StepOf(JsonNode card, string code) => card["steps"]!.AsArray().Single(s => s!["code"]!.GetValue<string>() == code)!;

    private static async Task<JsonNode> Act(ApiClient client, Guid id, string path, object body)
    {
        var response = await client.Post($"{Events}/{id}/{path}", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    /// <summary>Кроки prepare і onec закриваються в події вручну (наказ з номером і датою).</summary>
    private static async Task<JsonNode> RegisterOrder(ApiClient hr, Guid id)
    {
        var card = await EventCard(hr, id);
        card = await Act(hr, id, "steps/prepare/complete", new { version = card["version"]!.GetValue<uint>() });
        return await Act(hr, id, "steps/onec/complete", new { version = card["version"]!.GetValue<uint>(), reference = "15-ос", referenceDate = Today() });
    }

    private static async Task<JsonNode?> InboxItem(ApiClient client, string key) =>
        (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().FirstOrDefault(i => i!["key"]!.GetValue<string>() == key);

    // ---- 26–29: стрічка ----

    [Fact]
    public async Task Onboarding_feed_opens_hire_and_dismissal_events_idempotently()
    {
        await using var w = await NewWorld();
        var hire = await CreateHire(w);
        var extended = await CreateHire(w, -40);
        await fx.Exec($"update onboard.onboarding_case set status = 'extended' where id = '{extended}'");
        var employee = await NewEmployee(w);
        var exit = await CreateExit(w, employee);

        await Sync();
        await Sync();

        foreach (var sourceRef in new[] { HrEventSourceRefs.OnboardingCase(hire), HrEventSourceRefs.OnboardingCase(extended), HrEventSourceRefs.ExitCase(exit) })
            (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event where source_ref = '{sourceRef}'")).ShouldBe(1, sourceRef);
        var hireEvent = (await EventOf(HrEventSourceRefs.OnboardingCase(hire)))!.Value;
        var exitEvent = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        (await Outbox("hr-events.opened", hireEvent)).ShouldBe(1);

        var hireCard = await EventCard(w.Hr, hireEvent);
        hireCard["event"]!["kind"]!.GetValue<string>().ShouldBe("hire");
        hireCard["event"]!["origin"]!.GetValue<string>().ShouldBe("onboarding");
        hireCard["event"]!["departmentId"]!.GetValue<Guid>().ShouldBe(w.Dept.Id);
        hireCard["event"]!["effectiveDate"]!.GetValue<string>().ShouldBe(Today().AddDays(20).ToString("yyyy-MM-dd"));
        hireCard["event"]!["personName"]!.GetValue<string>().ShouldBe("Новачок Вигаданий");
        hireCard["event"]!["checks"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldContain("person_not_registered");
        hireCard["sourceStatus"]!.GetValue<string>().ShouldBe("active");
        var exitCard = await EventCard(w.Hr, exitEvent);
        exitCard["event"]!["origin"]!.GetValue<string>().ShouldBe("offboarding");
        exitCard["employmentId"]!.GetValue<Guid>().ShouldBe(employee.Employment.Id);
        exitCard["event"]!["effectiveDate"]!.GetValue<string>().ShouldBe(Today().AddDays(10).ToString("yyyy-MM-dd"));
        // Справа з extended — активна, подія є (справа давніша за добу? ні — backfilled лише за часом створення справи).
        (await EventOf(HrEventSourceRefs.OnboardingCase(extended))).ShouldNotBeNull();

        // Onboarding запам'ятовує подію в справі й показує її в картці.
        await DrainNow();
        (await fx.Sql<Guid?>($"select hr_event_id as \"Value\" from onboard.onboarding_case where id = '{hire}'")).ShouldBe(hireEvent);
        var exitCase = await w.Hr.GetJson($"{ExitApi}/cases/{exit}");
        exitCase["hrEvent"]!["id"]!.GetValue<Guid>().ShouldBe(exitEvent);
        exitCase["hrEvent"]!["number"]!.GetValue<string>().ShouldStartWith("HE-");
        (await w.Hr.GetJson($"{OnboardingApi}/cases/{hire}"))["hrEvent"]!["id"]!.GetValue<Guid>().ShouldBe(hireEvent);
    }

    [Fact]
    public async Task Completed_hire_case_does_not_cancel_event()
    {
        await using var w = await NewWorld();
        var hire = await CreateHire(w);
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.OnboardingCase(hire)))!.Value;
        await fx.Exec($"update onboard.onboarding_case set status = 'completed' where id = '{hire}'");
        await Sync();
        var card = await EventCard(w.Hr, id);
        card["event"]!["status"]!.GetValue<string>().ShouldBe("open");
        card["sourceStatus"]!.GetValue<string>().ShouldBe("finished");
        card["actions"]!["canCancel"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Cancelled_exit_case_cancels_event_before_onec_and_flags_after()
    {
        await using var w = await NewWorld();
        var early = await CreateExit(w, await NewEmployee(w));
        var late = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var earlyEvent = (await EventOf(HrEventSourceRefs.ExitCase(early)))!.Value;
        var lateEvent = (await EventOf(HrEventSourceRefs.ExitCase(late)))!.Value;
        await RegisterOrder(w.Hr, lateEvent);
        await DrainNow();

        foreach (var c in new[] { early, late })
            (await w.Hr.Post($"{ExitApi}/cases/{c}/cancel", new { reason = "Вигадана причина скасування" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Sync();

        var cancelled = await EventCard(w.Hr, earlyEvent);
        cancelled["event"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        cancelled["history"]!.AsArray().Last(h => h!["kind"]!.GetValue<string>() == "cancelled")!["data"]!["reason"]!.GetValue<string>().ShouldBe("source_cancelled");
        (await Outbox("hr-events.closed", earlyEvent)).ShouldBe(1);
        await DrainNow();
        (await fx.Sql<Guid?>($"select hr_event_id as \"Value\" from onboard.exit_case where id = '{early}'")).ShouldBeNull();

        // Наказ уже в 1С: подія лишається, кадровик отримує «скасуйте наказ у 1С» і може скасувати подію сам.
        var flagged = await EventCard(w.Hr, lateEvent);
        flagged["event"]!["status"]!.GetValue<string>().ShouldBe("in_progress");
        flagged["sourceStatus"]!.GetValue<string>().ShouldBe("cancelled");
        flagged["actions"]!["canCancel"]!.GetValue<bool>().ShouldBeTrue();
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.source-cancelled:{lateEvent}");
        await Act(w.Hr, lateEvent, "cancel", new { version = flagged["version"]!.GetValue<uint>(), reason = "Наказ скасовано в 1С" });
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-events.source-cancelled:{lateEvent}");
    }

    [Fact]
    public async Task Missing_source_flags_event_without_cancel()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        _purgedCases.Add(exit);
        await fx.Exec($"update onboard.exit_case set purged_at = now() where id = '{exit}'");
        await Sync();
        await Sync();

        var card = await EventCard(w.Hr, id);
        card["event"]!["status"]!.GetValue<string>().ShouldBe("open");
        card["sourceStatus"]!.GetValue<string>().ShouldBe("missing");
        card["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "source_missing").ShouldBe(1);
        card["actions"]!["canCancel"]!.GetValue<bool>().ShouldBeTrue();
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.source-missing:{id}");
    }

    [Fact]
    public async Task Manual_event_and_feed_for_same_person_attach_instead_of_duplicate()
    {
        await using var w = await NewWorld();
        var employee = await NewEmployee(w);
        await w.Hr.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Events)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                kind = "dismissal", personId = employee.Person.Id, employmentId = employee.Employment.Id, effectiveDate = Today().AddDays(15)
            }, options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var created = await w.Hr.Http.SendAsync(request);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var manual = (await w.Hr.Read<JsonNode>(created))["event"]!["id"]!.GetValue<Guid>();

        var exit = await CreateExit(w, employee, lastDayOffset: 10);
        await Sync();
        await Sync();

        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event where person_id = '{employee.Person.Id}' and kind = 'dismissal'")).ShouldBe(1);
        (await EventOf(HrEventSourceRefs.ExitCase(exit))).ShouldBe(manual);
        var card = await EventCard(w.Hr, manual);
        card["event"]!["origin"]!.GetValue<string>().ShouldBe("manual");
        card["sourceRef"]!.GetValue<string>().ShouldBe(HrEventSourceRefs.ExitCase(exit));
        card["sourceAttachedAt"].ShouldNotBeNull();
        // Дату тепер дає справа (джерело): ручна подія оновилась до останнього дня справи.
        card["event"]!["effectiveDate"]!.GetValue<string>().ShouldBe(Today().AddDays(10).ToString("yyyy-MM-dd"));
        card["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "source_attached").ShouldBe(1);
        StepOf(card, "prepare")["status"]!.GetValue<string>().ShouldBe("active");
        card["actions"]!["canCancel"]!.GetValue<bool>().ShouldBeFalse();
        await DrainNow();
        (await fx.Sql<Guid?>($"select hr_event_id as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldBe(manual);
    }

    // ---- 30–33: «наказ оформлено» в обидва боки ----

    [Fact]
    public async Task Order_registered_sets_exit_case_order_ack_once()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        await RegisterOrder(w.Hr, id);
        (await Outbox("hr-events.order-registered", id)).ShouldBe(1);
        await DrainNow();
        await DrainNow();

        var exitCard = await w.Hr.GetJson($"{ExitApi}/cases/{exit}");
        exitCard["orderAckAt"].ShouldNotBeNull();
        var number = (await EventCard(w.Hr, id))["event"]!["number"]!.GetValue<string>();
        exitCard["orderAckFromHrEventNumber"]!.GetValue<string>().ShouldBe(number);
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case_event where case_id = '{exit}' and kind = 'order_acked'")).ShouldBe(1);

        // Стрічка бачить «наказ оформлено», але onec уже виконано в події: лише позначка, без зворотного сигналу й без змін кроку.
        await Sync();
        await Sync();
        var card = await EventCard(w.Hr, id);
        StepOf(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("manual");
        StepOf(card, "onec")["reference"]!.GetValue<string>().ShouldBe("15-ос");
        (await Outbox("hr-events.order-registered", id)).ShouldBe(1);
        (await fx.Sql<DateTime?>($"select source_order_ack_seen_at as \"Value\" from hradmin.hr_event where id = '{id}'")).ShouldNotBeNull();
        // Справа вже має «наказ оформлено» з цієї події: onec у події не відкочується.
        var reopen = await w.Hr.Post($"{Events}/{id}/steps/onec/reopen", new { version = card["version"]!.GetValue<uint>() });
        reopen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await reopen.Content.ReadAsStringAsync()).ShouldContain("order_already_propagated");
    }

    [Fact]
    public async Task Order_registered_for_closed_exit_case_is_noop()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        await fx.Exec($"update onboard.exit_case set status = 'closed', closed_at = now() where id = '{exit}'");
        await RegisterOrder(w.Hr, id);
        await DrainNow();

        (await fx.Sql<DateTime?>($"select order_ack_at as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.order-registered' and payload::text like '%{id}%' and processed_at is not null"))
            .ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.order-registered' and payload::text like '%{id}%' and last_error is not null"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Exit_case_order_ack_closes_onec_from_source_once_and_skips_prepare()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        (await w.Hr.Post($"{ExitApi}/cases/{exit}/order-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Sync();

        var card = await EventCard(w.Hr, id);
        StepOf(card, "prepare")["status"]!.GetValue<string>().ShouldBe("skipped");
        StepOf(card, "prepare")["doneOrigin"]!.GetValue<string>().ShouldBe("source");
        var onec = StepOf(card, "onec");
        onec["status"]!.GetValue<string>().ShouldBe("done");
        onec["doneOrigin"]!.GetValue<string>().ShouldBe("source");
        onec["reference"].ShouldBeNull();
        onec["referenceDate"]!.GetValue<string>().ShouldBe(Today().ToString("yyyy-MM-dd"));
        card["event"]!["currentStep"]!.GetValue<string>().ShouldBe("docnet");
        (await Outbox("hr-events.order-registered", id)).ShouldBe(0);
        var history = card["history"]!.AsArray().Count;

        await Sync();
        var again = await EventCard(w.Hr, id);
        again["history"]!.AsArray().Count.ShouldBe(history);
        again["version"]!.GetValue<uint>().ShouldBe(card["version"]!.GetValue<uint>());
        again["actions"]!["reopenStep"].ShouldBeNull();
    }

    [Fact]
    public async Task Source_closed_onec_reopen_returns_409()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        (await w.Hr.Post($"{ExitApi}/cases/{exit}/order-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        var card = await EventCard(w.Hr, id);
        StepOf(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("source");
        var response = await w.Hr.Post($"{Events}/{id}/steps/onec/reopen", new { version = card["version"]!.GetValue<uint>() });
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadAsStringAsync()).ShouldContain("step_closed_by_source");
    }

    [Fact]
    public async Task Order_ack_not_set_without_reason_category_and_hr_attention_raised()
    {
        await using var w = await NewWorld();
        var leaver = await NewLeaver(w);
        var exit = await CreateExit(w, leaver.Employee, lastDayOffset: 20, category: null);
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        await RegisterOrder(w.Hr, id);
        await DrainNow();

        (await fx.Sql<DateTime?>($"select order_ack_at as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case_event where case_id = '{exit}' and kind = 'order_registered_no_category'")).ShouldBe(1);
        var item = await InboxItem(w.Hr, $"offboarding.hr-attention:{exit}");
        item.ShouldNotBeNull();
        item["title"]!.GetValue<string>().ShouldBe("Вкажіть категорію звільнення");

        // Категорію вказано — «наказ оформлено» з події ставиться одразу.
        var reason = await w.Hr.Put($"{ExitApi}/cases/{exit}/reason", new { category = "voluntary" });
        reason.StatusCode.ShouldBe(HttpStatusCode.OK, await reason.Content.ReadAsStringAsync());
        var exitCard = await w.Hr.Read<JsonNode>(reason);
        exitCard["orderAckAt"].ShouldNotBeNull();
        exitCard["orderAckFromHrEventNumber"]!.GetValue<string>().ShouldStartWith("HE-");
        (await InboxItem(w.Hr, $"offboarding.hr-attention:{exit}")).ShouldBeNull();
    }

    // ---- 34–35: пункти справи адаптації, вхідні Onboarding ----

    [Fact]
    public async Task Hire_order_registered_closes_process_step_4_tasks_and_signed_closes_step_5()
    {
        await using var w = await NewWorld();
        var hire = await CreateHire(w);
        var stepTasks = await fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step in (4, 5)");
        stepTasks.ShouldBeGreaterThan(0, "шаблон за замовчуванням має пункти кроків 4 і 5");
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.OnboardingCase(hire)))!.Value;
        var card = await RegisterOrder(w.Hr, id);
        await DrainNow();
        (await fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step = 4 and status <> 'done'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step = 4 and done_by is null")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step = 5 and status = 'done'")).ShouldBe(0);

        await Act(w.Hr, id, "steps/docnet/complete", new { version = card["version"]!.GetValue<uint>(), reference = "DN-15" });
        await DrainNow();
        (await fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step = 5 and status <> 'done'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from onboard.case_event where case_id = '{hire}' and kind = 'hr_event_tasks_done'")).ShouldBe(2);

        // Пункти кроку 4 закрито подією — стрічка бачить «наказ оформлено» в справі, але onec уже виконано: лише позначка.
        await Sync();
        StepOf(await EventCard(w.Hr, id), "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("manual");
        (await Outbox("hr-events.order-registered", id)).ShouldBe(1);
    }

    [Fact]
    public async Task Exit_inbox_hides_order_and_org_date_items_while_hr_event_open()
    {
        await using var w = await NewWorld();
        var leaver = await NewLeaver(w);
        var exit = await CreateExit(w, leaver.Employee, lastDayOffset: 2);
        // Дата закінчення в Org розходиться з останнім днем (знімок offboarding.org-reconcile).
        await fx.Exec($"update onboard.exit_case set org_end_date = '{Today().AddDays(5):yyyy-MM-dd}' where id = '{exit}'");
        var key = $"offboarding.hr-attention:{exit}";
        (await InboxKeys(w.Hr)).ShouldContain(key);

        await Sync();
        await DrainNow();
        (await fx.Sql<Guid?>($"select hr_event_id as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldNotBeNull();
        (await InboxKeys(w.Hr)).ShouldNotContain(key);

        // Вимкнули hr-events.onboarding — вхідні Onboarding як до зрізу.
        await SetToggle("hr-events.onboarding", false);
        (await InboxKeys(w.Hr)).ShouldContain(key);
        await SetToggle("hr-events.onboarding", true);
    }

    // ---- 36–38: наздоганяння, вимкнена стрічка, ретенція ----

    [Fact]
    public async Task Backfilled_exit_case_with_order_ack_opens_with_onec_closed_and_no_overdue()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        (await w.Hr.Post($"{ExitApi}/cases/{exit}/order-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await fx.Exec($"update onboard.exit_case set created_at = now() - interval '3 days' where id = '{exit}'");
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;

        var card = await EventCard(w.Hr, id);
        card["event"]!["backfilled"]!.GetValue<bool>().ShouldBeTrue();
        StepOf(card, "prepare")["doneOrigin"]!.GetValue<string>().ShouldBe("source");
        StepOf(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("source");

        // Прострочений крок події наздоганяння видно, але повідомлення немає.
        await fx.Exec($"update hradmin.hr_event_step set due_on = current_date - 3 where event_id = '{id}' and code = 'docnet'");
        await RunDaily();
        (await fx.Sql<DateOnly?>($"select overdue_notified_on as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = 'docnet'")).ShouldNotBeNull();
        (await Outbox("hr-events.step-overdue", id)).ShouldBe(0);
        (await EventCard(w.Hr, id))["event"]!["overdue"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Feed_disabled_when_onboarding_toggles_off_records_check_run_only_on_state_change()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        var started = await fx.Sql<string>("select now()::text");
        // Попередній стан — «стрічка працює»: власний рядок check_run (прибирається з рештою рядків тесту).
        await fx.Exec("insert into hradmin.check_run (id, job, started_at, finished_at, found, opened, closed, failed, error_code, manual, created_at) values (gen_random_uuid(), 'hr-events-sync', now(), now(), 0, 0, 0, 0, null, false, now())");
        var unavailable = $"select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and error_code = 'feed_unavailable' and started_at >= '{started}'::timestamptz";
        await SetToggle("onboarding", false);
        try
        {
            await Sync();
            await Sync();
            await Sync();
        }
        finally
        {
            await SetToggle("onboarding", _toggles["onboarding"] ?? true);
        }
        (await EventOf(HrEventSourceRefs.ExitCase(exit))).ShouldBeNull();
        // Стала недоступною — один рядок; наступні планові запуски з тим самим станом рядків не множать.
        (await fx.Sql<int>(unavailable)).ShouldBe(1);

        // Стрічка знову працює — рядок про зміну стану (без помилки), навіть якщо подій не було б.
        var recovered = await fx.Sql<string>("select now()::text");
        await Sync();
        (await fx.Sql<int>($"select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and error_code is null and started_at >= '{recovered}'::timestamptz"))
            .ShouldBe(1);
        (await EventOf(HrEventSourceRefs.ExitCase(exit))).ShouldNotBeNull();

        // Вимкнено hr-events.onboarding — фаза не працює зовсім (ні подій, ні рядка про стрічку).
        var other = await CreateExit(w, await NewEmployee(w));
        await SetToggle("hr-events.onboarding", false);
        var before = await fx.Sql<string>("select now()::text");
        await Sync();
        (await EventOf(HrEventSourceRefs.ExitCase(other))).ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and error_code = 'feed_unavailable' and started_at >= '{before}'::timestamptz"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Retention_wipes_notes_and_raises_purged()
    {
        await using var w = await NewWorld();
        var employee = await NewEmployee(w);
        await w.Hr.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Events)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                kind = "dismissal", personId = employee.Person.Id, employmentId = employee.Employment.Id, effectiveDate = Today().AddDays(15),
                note = "Вигадана примітка кадровика"
            }, options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var created = await w.Hr.Read<JsonNode>(await w.Hr.Http.SendAsync(request));
        var id = created["event"]!["id"]!.GetValue<Guid>();
        await Act(w.Hr, id, "cancel", new { version = created["version"]!.GetValue<uint>(), reason = "Вигадана причина" });
        // Подія закрита понад 3 роки тому; рядки журналу обмінів: давній, давнє успішне опитування й свіже опитування.
        await fx.Exec($"update hradmin.hr_event set cancelled_at = now() - interval '1100 days' where id = '{id}'");
        Guid oldRow = Guid.NewGuid(), oldPoll = Guid.NewGuid(), freshPoll = Guid.NewGuid();
        foreach (var (row, op, days) in new[] { (oldRow, "export", 1100), (oldPoll, "poll", 100), (freshPoll, "poll", 10) })
            await fx.Exec($"insert into hradmin.hr_event_exchange (id, event_id, event_ids, system, adapter, operation, status, at, created_at) values ('{row}', '{id}', array['{id}']::uuid[], 'onec', 'stub', '{op}', 'ok', now() - interval '{days} days', now() - interval '{days} days')");

        // Жива подія з давнім рядком журналу обмінів: рядок не видаляється, поки подію ведуть.
        var liveEvent = await NewEventOf(w);
        var liveRow = Guid.NewGuid();
        await fx.Exec($"insert into hradmin.hr_event_exchange (id, event_id, event_ids, system, adapter, operation, status, at, created_at) values ('{liveRow}', '{liveEvent}', array['{liveEvent}']::uuid[], 'onec', 'stub', 'export', 'ok', now() - interval '1100 days', now() - interval '1100 days')");

        await RunNightly();

        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where id = '{liveRow}'")).ShouldBe(1);
        (await fx.Sql<DateTime?>($"select purged_at as \"Value\" from hradmin.hr_event where id = '{id}'")).ShouldNotBeNull();
        (await fx.Sql<string>($"select note || '|' || cancel_reason as \"Value\" from hradmin.hr_event where id = '{id}'")).ShouldBe("|");
        (await Outbox("hr-events.purged", id)).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_log where event_id = '{id}' and kind = 'purged'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where id in ('{oldRow}', '{oldPoll}')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where id = '{freshPoll}'")).ShouldBe(1);

        // Повтор — без змін.
        await RunNightly();
        (await Outbox("hr-events.purged", id)).ShouldBe(1);
    }

    /// <summary>Жива подія звільнення зі стрічки (власна справа).</summary>
    private async Task<Guid> NewEventOf(World w)
    {
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        return (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
    }

    private Task<int> CaseTasksNotDone(Guid hire, int step) =>
        fx.Sql<int>($"select count(*)::int from onboard.case_task where case_id = '{hire}' and process_step = {step} and status in ('open', 'pending_approval')");

    // ---- Зміни після ревʼю PR 4 ----

    [Fact]
    public async Task Manual_onec_before_attach_propagates_order_ack_to_case_once()
    {
        await using var w = await NewWorld();
        var employee = await NewEmployee(w);
        await w.Hr.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Events)
        {
            Content = System.Net.Http.Json.JsonContent.Create(new
            {
                kind = "dismissal", personId = employee.Person.Id, employmentId = employee.Employment.Id, effectiveDate = Today().AddDays(12)
            }, options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var created = await w.Hr.Http.SendAsync(request);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var manual = (await w.Hr.Read<JsonNode>(created))["event"]!["id"]!.GetValue<Guid>();
        // Наказ внесено ще в ручній події без джерела: hr-events.order-registered без посилання — справі нікуди його прийняти.
        await RegisterOrder(w.Hr, manual);
        await DrainNow();

        var exit = await CreateExit(w, employee, lastDayOffset: 12);
        await Sync();
        (await EventOf(HrEventSourceRefs.ExitCase(exit))).ShouldBe(manual);
        (await fx.Sql<DateTime?>($"select order_propagated_at as \"Value\" from hradmin.hr_event where id = '{manual}'")).ShouldNotBeNull();
        await DrainNow();
        var exitCard = await w.Hr.GetJson($"{ExitApi}/cases/{exit}");
        exitCard["orderAckAt"].ShouldNotBeNull();
        exitCard["orderAckFromHrEventNumber"]!.GetValue<string>().ShouldStartWith("HE-");

        // Повторні запуски — без нових сигналів.
        var sent = await Outbox("hr-events.order-registered", manual);
        await Sync();
        await Sync();
        (await Outbox("hr-events.order-registered", manual)).ShouldBe(sent);
    }

    [Fact]
    public async Task Order_registered_while_onboarding_toggle_off_is_propagated_after_toggle_on()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        await SetToggle("hr-events.onboarding", false);
        await RegisterOrder(w.Hr, id);
        await DrainNow();
        // Тогл вимкнено — обробник Onboarding нічого не ставить.
        (await fx.Sql<DateTime?>($"select order_ack_at as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldBeNull();

        await SetToggle("hr-events.onboarding", true);
        await Sync();
        await DrainNow();
        (await fx.Sql<DateTime?>($"select order_ack_at as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldNotBeNull();
        (await Outbox("hr-events.order-registered", id)).ShouldBe(2);
        await Sync();
        (await Outbox("hr-events.order-registered", id)).ShouldBe(2);
    }

    [Fact]
    public async Task Signed_while_onboarding_toggle_off_closes_step_5_tasks_after_toggle_on()
    {
        await using var w = await NewWorld();
        var hire = await CreateHire(w);
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.OnboardingCase(hire)))!.Value;
        await SetToggle("hr-events.onboarding", false);
        var card = await RegisterOrder(w.Hr, id);
        await Act(w.Hr, id, "steps/docnet/complete", new { version = card["version"]!.GetValue<uint>(), reference = "DN-15" });
        await DrainNow();
        (await CaseTasksNotDone(hire, 4)).ShouldBeGreaterThan(0);
        (await CaseTasksNotDone(hire, 5)).ShouldBeGreaterThan(0);

        await SetToggle("hr-events.onboarding", true);
        await Sync();
        await DrainNow();
        (await CaseTasksNotDone(hire, 4)).ShouldBe(0);
        (await CaseTasksNotDone(hire, 5)).ShouldBe(0);
        (await fx.Sql<DateTime?>($"select signed_propagated_at as \"Value\" from hradmin.hr_event where id = '{id}'")).ShouldNotBeNull();
        (await Outbox("hr-events.order-signed", id)).ShouldBe(2);
        await Sync();
        (await Outbox("hr-events.order-signed", id)).ShouldBe(2);
    }

    [Fact]
    public async Task Manual_onec_of_onboarding_event_cannot_be_reopened_before_feed_sees_ack()
    {
        await using var w = await NewWorld();
        var id = await NewEventOf(w);
        // Наказ пішов у справу (outbox), стрічка ще не бачила позначки — повернення onec однаково 409, і кнопки немає.
        var card = await RegisterOrder(w.Hr, id);
        (await fx.Sql<DateTime?>($"select source_order_ack_seen_at as \"Value\" from hradmin.hr_event where id = '{id}'")).ShouldBeNull();
        card["actions"]!["reopenStep"].ShouldBeNull();
        var reopen = await w.Hr.Post($"{Events}/{id}/steps/onec/reopen", new { version = card["version"]!.GetValue<uint>() });
        reopen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await reopen.Content.ReadAsStringAsync()).ShouldContain("order_already_propagated");
    }

    [Fact]
    public async Task Done_event_no_longer_suppresses_exit_inbox()
    {
        await using var w = await NewWorld();
        var leaver = await NewLeaver(w);
        var exit = await CreateExit(w, leaver.Employee, lastDayOffset: 2);
        await fx.Exec($"update onboard.exit_case set org_end_date = '{Today().AddDays(5):yyyy-MM-dd}' where id = '{exit}'");
        var key = $"offboarding.hr-attention:{exit}";
        await Sync();
        await DrainNow();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        (await InboxKeys(w.Hr)).ShouldNotContain(key);

        var card = await RegisterOrder(w.Hr, id);
        card = await Act(w.Hr, id, "steps/docnet/complete", new { version = card["version"]!.GetValue<uint>(), reference = "DN-16" });
        card = await Act(w.Hr, id, "steps/confirm/complete", new { version = card["version"]!.GetValue<uint>() });
        card["event"]!["status"]!.GetValue<string>().ShouldBe("done");
        await DrainNow();

        (await fx.Sql<Guid?>($"select hr_event_id as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldBe(id);
        (await fx.Sql<DateTime?>($"select hr_event_done_at as \"Value\" from onboard.exit_case where id = '{exit}'")).ShouldNotBeNull();
        var item = await InboxItem(w.Hr, key);
        item.ShouldNotBeNull();
        item["title"]!.GetValue<string>().ShouldBe("Дата звільнення в Org розходиться з останнім днем");
    }

    [Fact]
    public async Task Dismissal_reconcile_prefers_org_over_stale_case_snapshot()
    {
        await using var w = await NewWorld();
        await SetToggle("hr-events.reconcile", true);
        var employee = await NewEmployee(w);
        var exit = await CreateExit(w, employee, lastDayOffset: 10);
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        var card = await RegisterOrder(w.Hr, id);
        await Act(w.Hr, id, "steps/docnet/complete", new { version = card["version"]!.GetValue<uint>(), reference = "DN-17" });
        // Знімок у справі застарів, а в Org уже правильна дата.
        await fx.Exec($"update onboard.exit_case set org_end_date = '{Today().AddDays(8):yyyy-MM-dd}' where id = '{exit}'");
        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(10):yyyy-MM-dd}' where id = '{employee.Employment.Id}'");
        await RunNightly();
        card = await EventCard(w.Hr, id);
        card["event"]!["status"]!.GetValue<string>().ShouldBe("done");
        StepOf(card, "confirm")["doneOrigin"]!.GetValue<string>().ShouldBe("reconcile");
    }

    [Fact]
    public async Task Source_inbox_items_hidden_when_onboarding_toggle_off()
    {
        await using var w = await NewWorld();
        var exit = await CreateExit(w, await NewEmployee(w));
        await Sync();
        var id = (await EventOf(HrEventSourceRefs.ExitCase(exit)))!.Value;
        _purgedCases.Add(exit);
        await fx.Exec($"update onboard.exit_case set purged_at = now() where id = '{exit}'");
        await Sync();
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.source-missing:{id}");
        await SetToggle("hr-events.onboarding", false);
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-events.source-missing:{id}");
        await SetToggle("hr-events.onboarding", true);
    }
}
