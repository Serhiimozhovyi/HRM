using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Processes.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>
/// Кадрові події, PR 2 (TDD hr-events-orders, тести 10–16): подія з погодженого запиту HR на переведення чи зміну окладу для трьох шляхів погодження
/// (ручне рішення, AI BPMS, звірка джобою), закриття запиту подією, 409 use_hr_event і hr_event_registered, наздоганяння без повідомлень про прострочення,
/// плитки /hr-control/summary без подвійного рахунку. Тогли hr-events і hr-events.requests тест ставить сам і повертає (зокрема відсутній рядок); подій,
/// відкритих за час тесту, після нього немає. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrEventRequestTests(HrmFixture fixture) : HrRequestHarness(fixture), IAsyncLifetime
{
    private const string Events = "/api/v1/hr-events";
    private static readonly string[] Toggles = ["hr-events", "hr-events.requests"];
    private readonly Dictionary<string, bool?> _toggles = [];
    private string _since = "";

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _since = await fx.Sql<string>("select now()::text");
        foreach (var key in Toggles)
        {
            _toggles[key] = await fx.Sql<bool?>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
            await SetToggle(key, true);
        }
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            // Події, відкриті за час тесту (і наздоганянням чужих погоджених запитів): запити повертаються до стану без передачі, події видаляються.
            const string mine = "select id from hradmin.hr_event where origin = 'request' and created_at >= '{0}'::timestamptz";
            var events = string.Format(mine, _since);
            await fx.Exec($"update hradmin.hr_request set handover = null, handover_at = null where id in (select request_id from hradmin.hr_event where id in ({events})) and status = 'approved'");
            await fx.Exec($"delete from hradmin.hr_request_event where kind = 'handed_to_hr_event' and at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from hradmin.hr_event_log where event_id in ({events}); delete from hradmin.hr_event_step where event_id in ({events}); delete from hradmin.hr_event where id in ({events});");
            await fx.Exec($"delete from hradmin.check_run where job = 'hr-events-sync' and started_at >= '{_since}'::timestamptz");
        }
        finally
        {
            foreach (var (key, was) in _toggles)
                if (was is { } on) await SetToggle(key, on);
                else await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            await DisposeAsync();
        }
    }

    private async Task SetToggle(string key, bool on)
    {
        var value = on.ToString().ToLowerInvariant();
        if (await fx.Sql<int>($"select count(*)::int from settings.feature_toggle where key = '{key}'") == 0)
            await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', 'Тест', 'Тест', {value}, now())");
        else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    private object TransferForm(World w) =>
        new { targetDepartmentId = w.Other.Id, targetPositionId = w.Pos.Id, effectiveDate = Today().AddDays(10), newSalary = 42000.5m, justification = "Вигадане обґрунтування" };

    private Task<int> EventsOf(Guid requestId) => fx.Sql<int>($"select count(*)::int from hradmin.hr_event where request_id = '{requestId}'");

    private static Guid EventIdOf(JsonNode requestCard) => requestCard["hrEvent"]!["id"]!.GetValue<Guid>();

    private Task<int> Outbox(string type, Guid id) => fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = '{type}' and payload::text like '%{id}%'");

    private async Task<JsonNode> Act(ApiClient client, Guid eventId, string path, object body)
    {
        var response = await client.Post($"{Events}/{eventId}/{path}", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    /// <summary>Кроки події зміни окладу до кінця: дані → наказ у 1С → DocNet.</summary>
    private async Task<JsonNode> CompleteSalaryEvent(ApiClient hr, Guid eventId)
    {
        var card = await hr.GetJson($"{Events}/{eventId}");
        card = await Act(hr, eventId, "steps/prepare/complete", new { version = card["version"]!.GetValue<uint>() });
        card = await Act(hr, eventId, "steps/onec/complete", new { version = card["version"]!.GetValue<uint>(), reference = "15-ос", referenceDate = Today() });
        return await Act(hr, eventId, "steps/docnet/complete", new { version = card["version"]!.GetValue<uint>(), reference = "DN-0042" });
    }

    [Fact]
    public async Task Manually_approved_transfer_opens_one_hr_event_in_same_transaction()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await Approved(w, "transfer", TransferForm(w), e.Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        StatusOf(card).ShouldBe("approved");
        card["hrEvent"]!["status"]!.GetValue<string>().ShouldBe("open");
        card["hrEvent"]!["currentStep"]!.GetValue<string>().ShouldBe("prepare");
        card["hrEvent"]!["number"]!.GetValue<string>().ShouldStartWith("HE-");
        card["actions"]!["canDone"]!.GetValue<bool>().ShouldBeFalse();
        card["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>()).ShouldContain("handed_to_hr_event");
        (await EventsOf(id)).ShouldBe(1);
        (await fx.Sql<string>($"select handover from hradmin.hr_request where id = '{id}'")).ShouldBe("hr_event");

        var eventId = EventIdOf(card);
        var ev = await w.Hr.GetJson($"{Events}/{eventId}");
        ev["event"]!["kind"]!.GetValue<string>().ShouldBe("transfer");
        ev["event"]!["origin"]!.GetValue<string>().ShouldBe("request");
        ev["event"]!["targetDepartmentId"]!.GetValue<Guid>().ShouldBe(w.Other.Id);
        ev["event"]!["effectiveDate"]!.GetValue<string>().ShouldBe(Today().AddDays(10).ToString("yyyy-MM-dd"));
        ev["requestId"]!.GetValue<Guid>().ShouldBe(id);
        ev["sourceRef"]!.GetValue<string>().ShouldBe($"hradmin.hr_request:{id}");
        // Суми в подію не потрапляють: ні в картку, ні в історію, ні в події outbox.
        ev.ToJsonString().ShouldNotContain("42000");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_log where event_id = '{eventId}' and data::text like '%42000%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type like 'hr-events.%' and payload::text like '%42000%'")).ShouldBe(0);
        (await Outbox("hr-events.opened", eventId)).ShouldBe(1);
        // Керівник бачить стан події в картці запиту, але не журнал подій.
        (await Card(w.Manager, id))["hrEvent"]!["id"]!.GetValue<Guid>().ShouldBe(eventId);
        (await w.Manager.Get($"{Events}/{eventId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Повтор рішення й пізня подія рушія другої події не дають.
        (await Decide(w.Hr, id, true)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var runId = card["process"]!["runId"]!.GetValue<Guid>();
        await Deliver(new ProcessCompleted(runId, "HrAdmin", "hr-requests.transfer", id, "approved", w.HrUser.Id, DateTimeOffset.UtcNow));
        (await EventsOf(id)).ShouldBe(1);

        // Відхилений запит події не відкриває.
        var rejected = IdOf(await Sent(w.Manager, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id));
        (await Decide(w.Hr, rejected, false, "Вигадана відмова")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await EventsOf(rejected)).ShouldBe(0);
    }

    [Fact]
    public async Task Bpms_approval_event_opens_hr_event()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var factory = WithBpmsStub("hr-requests.transfer");
        var manager = ClientOn(factory, w.ManagerUser);
        var hr = ClientOn(factory, w.HrUser);
        var sent = await Sent(manager, "transfer", TransferForm(w), e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        sent["process"]!["engine"]!.GetValue<string>().ShouldBe("bpms");

        var done = await hr.Post($"/api/v1/processes/runs/{runId}/stub-complete", new { approve = true });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        await fx.Drain();
        var card = await Card(w.Manager, id);
        StatusOf(card).ShouldBe("approved");
        card["hrEvent"]!["status"]!.GetValue<string>().ShouldBe("open");
        (await EventsOf(id)).ShouldBe(1);
        // Повторна доставка processes.completed — та сама одна подія.
        await Deliver(new ProcessCompleted(runId, "HrAdmin", "hr-requests.transfer", id, "approved", null, DateTimeOffset.UtcNow));
        (await EventsOf(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Reconcile_job_approval_opens_hr_event()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var sent = await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        // Результат запуску не дійшов подією: його застосовує hr-requests-sync.
        await fx.Exec($"update proc.process_run set status = 'completed', outcome = 'approved', decided_by_user_id = '{w.HrUser.Id}', decided_at = now(), completed_at = now() where id = '{runId}'");
        (await Sync()).ShouldBeGreaterThanOrEqualTo(1);
        var card = await Card(w.Hr, id);
        StatusOf(card).ShouldBe("approved");
        card["hrEvent"]!["status"]!.GetValue<string>().ShouldBe("open");
        (await EventsOf(id)).ShouldBe(1);
        var ev = await w.Hr.GetJson($"{Events}/{EventIdOf(card)}");
        ev["event"]!["kind"]!.GetValue<string>().ShouldBe("salary_change");
        ev["steps"]!.AsArray().Select(s => s!["code"]!.GetValue<string>()).ShouldBe(["prepare", "onec", "docnet"]);
        await Sync();
        (await EventsOf(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Hr_event_done_completes_request_by_hr_event_and_raises_request_done()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await Approved(w, "salary_change", SalaryForm(), e.Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var ev = await CompleteSalaryEvent(w.Hr, EventIdOf(card));
        ev["event"]!["status"]!.GetValue<string>().ShouldBe("done");

        var request = await Card(w.Manager, id);
        StatusOf(request).ShouldBe("done");
        request["hrEvent"]!["status"]!.GetValue<string>().ShouldBe("done");
        (await fx.Sql<Guid?>($"select done_by as \"Value\" from hradmin.hr_request where id = '{id}'")).ShouldBeNull();
        (await Outbox("hr-requests.done", id)).ShouldBe(1);
        await fx.Drain();
        (await Notices(w.ManagerUser.Id, $"hr-requests.done:{id}")).ShouldBe(1);
    }

    [Fact]
    public async Task Complete_by_hr_event_is_noop_for_done_request()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await Approved(w, "salary_change", SalaryForm(), e.Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        // Тогл вимкнули — кадровик закрив запит вручну; подія лишилася й, завершившись, запиту вже не змінює.
        await SetToggle("hr-events.requests", false);
        try
        {
            (await Card(w.Hr, id))["actions"]!["canDone"]!.GetValue<bool>().ShouldBeTrue();
            (await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано: наказ оформлено вручну" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally { await SetToggle("hr-events.requests", true); }
        (await CompleteSalaryEvent(w.Hr, EventIdOf(card)))["event"]!["status"]!.GetValue<string>().ShouldBe("done");
        (await fx.Sql<Guid?>($"select done_by as \"Value\" from hradmin.hr_request where id = '{id}'")).ShouldBe(w.HrUser.Id);
        (await Outbox("hr-requests.done", id)).ShouldBe(1);
    }

    [Fact]
    public async Task Request_with_hr_event_cannot_be_completed_manually()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await Approved(w, "transfer", TransferForm(w), e.Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var refused = await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано" });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Code()).ShouldBe("use_hr_event");
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-requests.fulfil:{id}");
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.step:{EventIdOf(card)}");

        // Вимкнений hr-events.requests — ручне «Виконано» знову працює, запит знову у вхідних кадровика.
        await SetToggle("hr-events.requests", false);
        try
        {
            (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id}");
            var done = await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано" });
            done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }
        finally { await SetToggle("hr-events.requests", true); }
        StatusOf(await Card(w.Hr, id)).ShouldBe("done");
    }

    [Fact]
    public async Task Cancelled_request_cancels_hr_event_before_onec_and_is_refused_after()
    {
        await using var w = await NewWorld();
        var first = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var cancelled = await w.Hr.Post($"{Api}/{IdOf(first)}/cancel", new { reason = "Вигадана причина скасування" });
        cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        var ev = await w.Hr.GetJson($"{Events}/{EventIdOf(first)}");
        ev["event"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        ev["history"]!.AsArray().Last()!["data"]!["reason"]!.GetValue<string>().ShouldBe("request_cancelled");
        ev.ToJsonString().ShouldNotContain("Вигадана причина");

        var second = await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var eventId = EventIdOf(second);
        var card = await w.Hr.GetJson($"{Events}/{eventId}");
        card = await Act(w.Hr, eventId, "steps/prepare/complete", new { version = card["version"]!.GetValue<uint>() });
        await Act(w.Hr, eventId, "steps/onec/complete", new { version = card["version"]!.GetValue<uint>(), reference = "16-ос", referenceDate = Today() });
        var refused = await w.Hr.Post($"{Api}/{IdOf(second)}/cancel", new { reason = "Вигадано" });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Code()).ShouldBe("hr_event_registered");
        StatusOf(await Card(w.Hr, IdOf(second))).ShouldBe("approved");
        (await w.Hr.GetJson($"{Events}/{eventId}"))["event"]!["status"]!.GetValue<string>().ShouldBe("in_progress");
    }

    [Fact]
    public async Task Sync_backfills_approved_requests_when_toggle_enabled_later_without_overdue_notifications()
    {
        await using var w = await NewWorld();
        Guid old, fresh;
        await SetToggle("hr-events.requests", false);
        try
        {
            old = IdOf(await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
            fresh = IdOf(await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
            (await EventsOf(old)).ShouldBe(0);
            // Тогл вимкнено — фаза requests нічого не відкриває.
            await using (var scope = fx.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
            (await EventsOf(old)).ShouldBe(0);
        }
        finally { await SetToggle("hr-events.requests", true); }
        // Перший запит погоджено два дні тому (минуле, не майбутнє).
        await fx.Exec($"update hradmin.hr_request set decided_at = now() - interval '2 days' where id = '{old}'");

        // «Оновити зараз» (handle): виконує ту саму синхронізацію; повтор за 60 с — 429.
        var run = await w.Hr.Post($"{Events}/sync");
        run.StatusCode.ShouldBe(HttpStatusCode.OK, await run.Content.ReadAsStringAsync());
        (await w.Hr.Read<JsonNode>(run))["opened"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
        var again = await w.Hr.Post($"{Events}/sync");
        again.StatusCode.ShouldBe((HttpStatusCode)429);
        (await again.Code()).ShouldBe("hr_events_sync_too_soon");
        (await w.Manager.Post($"{Events}/sync")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await EventsOf(old)).ShouldBe(1);
        (await EventsOf(fresh)).ShouldBe(1);
        (await fx.Sql<bool>($"select backfilled as \"Value\" from hradmin.hr_event where request_id = '{old}'")).ShouldBeTrue();
        (await fx.Sql<bool>($"select backfilled as \"Value\" from hradmin.hr_event where request_id = '{fresh}'")).ShouldBeFalse();
        (await fx.Sql<string>($"select handover from hradmin.hr_request where id = '{old}'")).ShouldBe("hr_event");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
        (await EventsOf(old)).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and finished_at is not null")).ShouldBeGreaterThan(0);

        // Прострочений крок події наздоганяння видно, але повідомлення немає; у звичайної — є.
        var oldEvent = await fx.Sql<Guid>($"select id from hradmin.hr_event where request_id = '{old}'");
        var freshEvent = await fx.Sql<Guid>($"select id from hradmin.hr_event where request_id = '{fresh}'");
        await fx.Exec($"update hradmin.hr_event_step set due_on = current_date - 3 where event_id in ('{oldEvent}', '{freshEvent}') and status = 'active'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().RunDaily();
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_step where event_id = '{oldEvent}' and overdue_notified_on is not null")).ShouldBe(1);
        (await Outbox("hr-events.step-overdue", oldEvent)).ShouldBe(0);
        (await Outbox("hr-events.step-overdue", freshEvent)).ShouldBe(1);
        (await w.Hr.GetJson($"{Events}?overdue=true&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(oldEvent);
    }

    [Fact]
    public async Task Hr_control_summary_counts_request_with_hr_event_once()
    {
        await using var w = await NewWorld();
        var summary = await w.Hr.GetJson("/api/v1/hr-control/summary");
        summary["unfinishedProcesses"]!.GetValue<int>().ShouldBe(0);

        var withEvent = IdOf(await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
        summary = await w.Hr.GetJson("/api/v1/hr-control/summary");
        summary["unfinishedProcesses"]!.GetValue<int>().ShouldBe(1);

        Guid manual;
        await SetToggle("hr-events.requests", false);
        try { manual = IdOf(await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr)); }
        finally { await SetToggle("hr-events.requests", true); }
        summary = await w.Hr.GetJson("/api/v1/hr-control/summary");
        summary["unfinishedProcesses"]!.GetValue<int>().ShouldBe(2);

        // Прострочені і запит з подією, і крок його події: рахується один раз (як крок події); запит без події — як запит.
        await fx.Exec($"update hradmin.hr_request set due_on = current_date - 2 where id in ('{withEvent}', '{manual}')");
        await fx.Exec($"update hradmin.hr_event_step set due_on = current_date - 2 where status = 'active' and event_id in (select id from hradmin.hr_event where request_id = '{withEvent}')");
        summary = await w.Hr.GetJson("/api/v1/hr-control/summary");
        summary["overdueRequests"]!.GetValue<int>().ShouldBe(1);
        summary["overdueProcesses"]!.GetValue<int>().ShouldBe(2);
        summary["unfinishedProcesses"]!.GetValue<int>().ShouldBe(2);
        var events = await w.Hr.GetJson($"{Events}/summary");
        events["unfinished"]!.GetValue<int>().ShouldBe(1);
        events["overdueSteps"]!.GetValue<int>().ShouldBe(1);
    }
}
