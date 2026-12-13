using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Realtime;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        var sent = await Sent(w.Manager, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        var oldSent = await Sent(w.Manager, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id);
        var old = IdOf(oldSent);
        // Результат запуску не дійшов подією: його застосовує hr-requests-sync. Рішення дводенної давнини дає подію наздоганяння.
        await fx.Exec($"update proc.process_run set status = 'completed', outcome = 'approved', decided_by_user_id = '{w.HrUser.Id}', decided_at = now(), completed_at = now() where id = '{runId}'");
        await fx.Exec($"update proc.process_run set status = 'completed', outcome = 'approved', decided_by_user_id = '{w.HrUser.Id}', decided_at = now() - interval '2 days', completed_at = now() - interval '2 days' where id = '{oldSent["process"]!["runId"]!.GetValue<Guid>()}'");
        (await Sync()).ShouldBeGreaterThanOrEqualTo(2);
        var card = await Card(w.Hr, id);
        StatusOf(card).ShouldBe("approved");
        card["hrEvent"]!["status"]!.GetValue<string>().ShouldBe("open");
        (await EventsOf(id)).ShouldBe(1);
        var ev = await w.Hr.GetJson($"{Events}/{EventIdOf(card)}");
        ev["event"]!["kind"]!.GetValue<string>().ShouldBe("salary_change");
        ev["event"]!["backfilled"]!.GetValue<bool>().ShouldBeFalse();
        ev["steps"]!.AsArray().Select(s => s!["code"]!.GetValue<string>()).ShouldBe(["prepare", "onec", "docnet"]);
        (await fx.Sql<bool>($"select backfilled as \"Value\" from hradmin.hr_event where request_id = '{old}'")).ShouldBeTrue();
        await Sync();
        (await EventsOf(id)).ShouldBe(1);
        (await EventsOf(old)).ShouldBe(1);
    }

    [Fact]
    public async Task Hr_event_already_opened_by_parallel_path_is_treated_as_applied()
    {
        await using var w = await NewWorld();
        var template = EventIdOf(await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
        var sent = await Sent(w.Manager, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id);
        var id = IdOf(sent);
        // Паралельний шлях (подія рушія, звірка) уже вставив подію з тим самим source_ref, а запит ще не зберіг: вставка рішення впирається
        // в унікальний ix_hr_event_source_ref. Копія чужої події з source_ref цього запиту імітує цей стан детерміновано.
        var parallel = Guid.NewGuid();
        await fx.Exec($"""
            create temp table hr_event_copy on commit drop as select * from hradmin.hr_event where id = '{template}';
            update hr_event_copy set id = '{parallel}', number = nextval('hradmin.hr_event_number_seq'), request_id = '{id}', source_ref = 'hradmin.hr_request:{id}';
            insert into hradmin.hr_event select * from hr_event_copy;
            """);
        try
        {
            // Рішення в HRM: не 500, другої події немає; запит лишається на погодженні (застосування довершить той, хто вставив подію, або звірка).
            var decided = await Decide(w.Hr, id, true);
            decided.StatusCode.ShouldBe(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());
            (await EventsOf(id)).ShouldBe(1);
            // Подія рушія й звірка з тим самим станом — «уже застосовано», без винятку й без другої події.
            await Deliver(new ProcessCompleted(sent["process"]!["runId"]!.GetValue<Guid>(), "HrAdmin", "hr-requests.transfer", id, "approved", w.HrUser.Id, DateTimeOffset.UtcNow));
            await Sync();
            (await EventsOf(id)).ShouldBe(1);
            StatusOf(await Card(w.Hr, id)).ShouldBe("in_approval");
        }
        finally { await fx.Exec($"delete from hradmin.hr_event where id = '{parallel}'"); }
        // Імітацію прибрано: звірка застосовує результат і відкриває рівно одну подію.
        await Sync();
        StatusOf(await Card(w.Hr, id)).ShouldBe("approved");
        (await EventsOf(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Failed_hr_event_preparation_approves_request_without_handover_and_sync_opens_it_later()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id);
        var id = IdOf(sent);
        // Налаштування кроків недоступні лише в цій фабриці: підготовка події падає, рішення — ні.
        var factory = With(services => Decorate<ISettings>(services, (_, inner) => new FailingSettings(inner, "hr-events.sla-days")));
        var decided = await ClientOn(factory, w.HrUser).Post($"{Api}/{id}/decision", new { approve = true });
        decided.StatusCode.ShouldBe(HttpStatusCode.OK, await decided.Content.ReadAsStringAsync());
        var card = await Card(w.Hr, id);
        StatusOf(card).ShouldBe("approved");
        card["hrEvent"].ShouldBeNull();
        card["actions"]!["canDone"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<string?>($"select handover as \"Value\" from hradmin.hr_request where id = '{id}'")).ShouldBeNull();
        (await EventsOf(id)).ShouldBe(0);

        // Наздоганяння відкриває подію пізніше (звичайну: погоджено щойно).
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
        (await EventsOf(id)).ShouldBe(1);
        (await fx.Sql<string>($"select handover from hradmin.hr_request where id = '{id}'")).ShouldBe("hr_event");
        (await fx.Sql<bool>($"select backfilled as \"Value\" from hradmin.hr_event where request_id = '{id}'")).ShouldBeFalse();
    }

    private sealed class FailingSettings(ISettings inner, string key) : ISettings
    {
        public Task<T> Get<T>(string k, T defaultConstant, CancellationToken ct = default) where T : IParsable<T> =>
            k == key ? throw new InvalidOperationException("Вигаданий збій Settings") : inner.Get(k, defaultConstant, ct);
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
    public async Task Hr_event_card_shows_source_request_number_and_status_only_to_who_can_read_the_request()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var eventId = EventIdOf(card);

        // Кадровик області запиту (hradmin.request.read) бачить номер HR-…, статус і посилання.
        var ev = await w.Hr.GetJson($"{Events}/{eventId}");
        ev["requestId"]!.GetValue<Guid>().ShouldBe(id);
        ev["request"]!["id"]!.GetValue<Guid>().ShouldBe(id);
        ev["request"]!["number"]!.GetValue<string>().ShouldBe(card["number"]!.GetValue<string>());
        ev["request"]!["number"]!.GetValue<string>().ShouldStartWith("HR-");
        ev["request"]!["status"]!.GetValue<string>().ShouldBe("approved");
        ev["request"]!["closed"]!.GetValue<bool>().ShouldBeFalse();

        // Кадровик і C&B цільового підрозділу бачать подію переведення, але не запит: ні номера, ні id, ні службового ключа з GUID.
        var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, w.Other.Id));
        foreach (var foreign in new[] { w.ForeignHr, cnb })
        {
            var hidden = await foreign.GetJson($"{Events}/{eventId}");
            hidden["event"]!["id"]!.GetValue<Guid>().ShouldBe(eventId);
            hidden["request"].ShouldBeNull();
            hidden["requestId"].ShouldBeNull();
            hidden["sourceRef"].ShouldBeNull();
            var json = hidden.ToJsonString();
            json.ShouldNotContain(id.ToString());
            json.ShouldNotContain(card["number"]!.GetValue<string>());
            json.ShouldNotContain("hr_request");
            (await foreign.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    private Task<int> ViewLog(Guid requestId) =>
        fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{requestId}' and action = 'view' and details is distinct from 'salary'");

    [Fact]
    public async Task Showing_restricted_source_request_in_hr_event_card_writes_access_log_only_when_shown()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var eventId = EventIdOf(card);
        var before = await ViewLog(id);

        // Переведення — обмежений вид: показ номера й статусу кадровику (не ініціатору) — один рядок журналу, як перегляд картки.
        (await w.Hr.GetJson($"{Events}/{eventId}"))["request"].ShouldNotBeNull();
        (await ViewLog(id)).ShouldBe(before + 1);

        // Кому запит не показано (кадровик цільового підрозділу) — журналу немає.
        (await w.ForeignHr.GetJson($"{Events}/{eventId}"))["request"].ShouldBeNull();
        (await ViewLog(id)).ShouldBe(before + 1);

        // Модуль запитів вимкнено: запиту-джерела в картці немає ні для кого, журналу теж.
        var was = await fx.Sql<bool?>($"select enabled as \"Value\" from settings.feature_toggle where key = 'hr-requests'");
        await SetToggle("hr-requests", false);
        try
        {
            var off = await w.Hr.GetJson($"{Events}/{eventId}");
            off["request"].ShouldBeNull();
            off["requestId"].ShouldBeNull();
            off["sourceRef"].ShouldBeNull();
            (await ViewLog(id)).ShouldBe(before + 1);
        }
        finally
        {
            if (was is { } on) await SetToggle("hr-requests", on);
            else await fx.Exec("delete from settings.feature_toggle where key = 'hr-requests'");
        }
    }

    [Fact]
    public async Task Hr_event_list_and_inbox_carry_no_source_request_for_who_cannot_read_it()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var eventId = EventIdOf(card);
        var number = card["number"]!.GetValue<string>();
        await fx.Drain();

        var list = await w.ForeignHr.GetJson($"{Events}?limit=100");
        list["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(eventId);
        var json = list.ToJsonString();
        json.ShouldNotContain(id.ToString());
        json.ShouldNotContain(number);
        json.ShouldNotContain("hr_request");
        // Пункти «Вхідних» і сповіщення подій — лише номер події й посилання на неї.
        var inbox = (await w.ForeignHr.GetJson("/api/v1/manager/inbox?limit=200")).ToJsonString() + (await w.ForeignHr.GetJson("/api/v1/notifications")).ToJsonString();
        inbox.ShouldNotContain(id.ToString());
        inbox.ShouldNotContain(number);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-events.%' and (title || body || coalesce(link, '')) like '%{id}%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Hr_event_done_closes_request_marks_it_closed_and_notifies_initiator_with_inbox_change()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        await fx.Drain();
        var unread = (await w.Manager.GetJson("/api/v1/notifications"))["unread"]!.GetValue<int>();

        var ev = await CompleteSalaryEvent(w.Hr, EventIdOf(card));
        ev["request"]!["status"]!.GetValue<string>().ShouldBe("done");
        ev["request"]!["closed"]!.GetValue<bool>().ShouldBeTrue();

        // Подію hr-requests.done доставляє хост із записувачем реального часу: ініціатор отримує повідомлення й inboxChanged.
        var realtime = new RecordingRealtime();
        await using (var recorded = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
                     {
                         services.RemoveAll<IRealtimePublisher>();
                         services.AddSingleton<IRealtimePublisher>(realtime);
                     })))
            for (var i = 0; i < 50; i++)
            {
                await using var scope = recorded.Services.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<Hrm.Platform.Messaging.OutboxDispatcher>().DispatchBatch(CancellationToken.None);
                if (count < Hrm.Platform.Messaging.OutboxDispatcher.BatchSize) break;
            }
        (await Notices(w.ManagerUser.Id, $"hr-requests.done:{id}")).ShouldBe(1);
        realtime.Messages.ShouldContain(m => m.UserId == w.ManagerUser.Id && m.Method == "inboxChanged");
        var after = await w.Manager.GetJson("/api/v1/notifications");
        after["unread"]!.GetValue<int>().ShouldBe(unread + 1);
        // Саме повідомлення hr-requests.done цього запиту: ключ і непрочитаний пункт ініціатора.
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where user_id = '{w.ManagerUser.Id}' and dedupe_key = 'hr-requests.done:{id}' and read_at is null")).ShouldBe(1);
        var doneId = await fx.Sql<Guid>($"select id as \"Value\" from notify.inbox_item where user_id = '{w.ManagerUser.Id}' and dedupe_key = 'hr-requests.done:{id}'");
        after["items"]!.AsArray().Count(i => i!["id"]!.GetValue<Guid>() == doneId && !i["read"]!.GetValue<bool>()).ShouldBe(1);
        StatusOf(await Card(w.Manager, id)).ShouldBe("done");
    }

    [Fact]
    public async Task Request_card_hr_event_has_current_step_name_without_due_date_or_order_details()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var hrEvent = (await Card(w.Manager, IdOf(card)))["hrEvent"]!;
        hrEvent["currentStep"]!.GetValue<string>().ShouldBe("prepare");
        hrEvent["currentStepName"]!.GetValue<string>().ShouldBe("Дані й документи");
        hrEvent.AsObject().Select(p => p.Key).ShouldBe(["id", "number", "status", "currentStep", "currentStepName"], ignoreOrder: true);
    }

    /// <summary>Записувач реального часу: лише запам'ятовує повідомлення (без pg_notify).</summary>
    private sealed class RecordingRealtime : IRealtimePublisher
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<RealtimeMessage> _messages = new();

        public IReadOnlyCollection<RealtimeMessage> Messages => _messages.ToArray();

        public Task Publish(Microsoft.EntityFrameworkCore.DbContext db, RealtimeMessage message, CancellationToken ct = default)
        {
            _messages.Enqueue(message);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Complete_by_hr_event_is_noop_for_done_request()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await Approved(w, "salary_change", SalaryForm(), e.Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        var eventId = EventIdOf(card);
        var ev = await w.Hr.GetJson($"{Events}/{eventId}");
        ev = await Act(w.Hr, eventId, "steps/prepare/complete", new { version = ev["version"]!.GetValue<uint>() });
        ev = await Act(w.Hr, eventId, "steps/onec/complete", new { version = ev["version"]!.GetValue<uint>(), reference = "17-ос", referenceDate = Today() });
        // Тогл вимкнули — кадровик закрив запит вручну. Наказ уже в 1С, тож подія лишається (її кроки доводять вручну) і, завершившись, запиту не змінює.
        await SetToggle("hr-events.requests", false);
        try
        {
            (await Card(w.Hr, id))["actions"]!["canDone"]!.GetValue<bool>().ShouldBeTrue();
            (await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано: наказ оформлено вручну" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally { await SetToggle("hr-events.requests", true); }
        ev = await w.Hr.GetJson($"{Events}/{eventId}");
        ev["event"]!["status"]!.GetValue<string>().ShouldBe("in_progress");
        (await Act(w.Hr, eventId, "steps/docnet/complete", new { version = ev["version"]!.GetValue<uint>(), reference = "DN-0043" }))["event"]!["status"]!.GetValue<string>()
            .ShouldBe("done");
        (await fx.Sql<Guid?>($"select done_by as \"Value\" from hradmin.hr_request where id = '{id}'")).ShouldBe(w.HrUser.Id);
        (await Outbox("hr-requests.done", id)).ShouldBe(1);
    }

    [Fact]
    public async Task Manual_done_with_toggles_off_cancels_live_hr_event_before_onec()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(card);
        await SetToggle("hr-events.requests", false);
        try
        {
            var done = await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано: оформлено вручну" });
            done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }
        finally { await SetToggle("hr-events.requests", true); }
        StatusOf(await Card(w.Hr, id)).ShouldBe("done");
        var ev = await w.Hr.GetJson($"{Events}/{EventIdOf(card)}");
        ev["event"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        ev["history"]!.AsArray().Last()!["data"]!["reason"]!.GetValue<string>().ShouldBe("request_done");
        ev.ToJsonString().ShouldNotContain("Вигадано");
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
            // Той самий процес — лише одна вхідна: запиту, не кроку події.
            var keys = await InboxKeys(w.Hr);
            keys.ShouldContain($"hr-requests.fulfil:{id}");
            keys.ShouldNotContain($"hr-events.step:{EventIdOf(card)}");
            var done = await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадано" });
            done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }
        finally { await SetToggle("hr-events.requests", true); }
        StatusOf(await Card(w.Hr, id)).ShouldBe("done");
    }

    [Fact]
    public async Task Request_handed_to_hr_event_cannot_be_claimed_and_card_offers_no_claim()
    {
        await using var w = await NewWorld();
        var handed = await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr);
        var id = IdOf(handed);
        var card = await Card(w.Hr, id);
        card["hrEvent"].ShouldNotBeNull();
        card["actions"]!["canClaim"]!.GetValue<bool>().ShouldBeFalse();
        card["actions"]!["canDone"]!.GetValue<bool>().ShouldBeFalse();
        var claim = await w.Hr.Post($"{Api}/{id}/claim");
        claim.StatusCode.ShouldBe(HttpStatusCode.Conflict, await claim.Content.ReadAsStringAsync());
        (await claim.Code()).ShouldBe("invalid_status");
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

    /// <summary>
    /// Фаза requests працює по всій БД: передає в події й погоджені переведення та зміни окладу інших тестів (спільна БД колекції). Це прибирає
    /// DisposeAsync: такі запити повертаються до стану без передачі, події, відкриті за час тесту, видаляються.
    /// </summary>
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
    public async Task Sync_while_another_run_holds_the_lock_is_409_and_writes_nothing()
    {
        await using var w = await NewWorld();
        // Пауза 60 с рахується за ручними запусками: чужий ручний запуск дав би 429 замість 409.
        await fx.Exec("delete from hradmin.check_run where job = 'hr-events-sync' and manual");
        await using var holder = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await holder.OpenAsync();
        await using (var take = new Npgsql.NpgsqlCommand("select pg_advisory_lock(hashtext('hradmin.hr-events-sync'))", holder)) await take.ExecuteScalarAsync();
        try
        {
            var runs = await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-sync'");
            var busy = await w.Hr.Post($"{Events}/sync");
            busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await busy.Code()).ShouldBe("hr_events_sync_running");
            (await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-sync'")).ShouldBe(runs);
        }
        finally
        {
            await using var release = new Npgsql.NpgsqlCommand("select pg_advisory_unlock(hashtext('hradmin.hr-events-sync'))", holder);
            await release.ExecuteScalarAsync();
        }
        (await w.Hr.Post($"{Events}/sync")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Scheduled_sync_writes_no_run_when_phase_is_off_or_finds_nothing()
    {
        var runs = await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-sync'");
        await SetToggle("hr-events.requests", false);
        try
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync()).ShouldBe(0);
        }
        finally { await SetToggle("hr-events.requests", true); }
        (await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-sync'")).ShouldBe(runs);
        // Увімкнено: запуск, що нічого не знайшов, рядка не пише (раз на 15 хв це засмічувало б check_run); рядок лише з found > 0.
        await using (var scope = fx.Factory.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
        await using (var scope = fx.Factory.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
        (await fx.Sql<int>($"select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and not manual and found = 0 and started_at >= '{_since}'::timestamptz"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Overdue_request_with_hr_event_is_left_to_the_event_while_toggles_are_on()
    {
        await using var w = await NewWorld();
        var id = IdOf(await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
        await fx.Exec($"update hradmin.hr_request set due_on = '{Today().AddDays(-3):yyyy-MM-dd}' where id = '{id}'");
        var overdue = $"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'overdue'";
        await Daily(KyivAt(Today(), 9, 0));
        (await fx.Sql<int>(overdue)).ShouldBe(0);
        // Вимкнули тогл — запит знову веде кадровик, і прострочення рахується як у запиту.
        await SetToggle("hr-events.requests", false);
        try { await Daily(KyivAt(Today(), 9, 0)); }
        finally { await SetToggle("hr-events.requests", true); }
        (await fx.Sql<int>(overdue)).ShouldBe(1);
    }

    [Fact]
    public async Task Training_approval_still_hands_over_to_development_with_hr_events_on()
    {
        await using var w = await NewWorld();
        var card = await Approved(w, "training", TrainingForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hrbp);
        var id = IdOf(card);
        await fx.Drain();
        (await fx.Sql<string>($"select handover from hradmin.hr_request where id = '{id}'")).ShouldBe("development");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handed_to_development'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handed_to_hr_event'")).ShouldBe(0);
        (await EventsOf(id)).ShouldBe(0);
        (await Card(w.Hr, id))["hrEvent"].ShouldBeNull();
    }

    [Fact]
    public async Task Hr_control_summary_counts_request_with_hr_event_once()
    {
        await using var w = await NewWorld();
        // Спільна БД: усе — приріст від стану до тесту.
        var baseline = await w.Hr.GetJson("/api/v1/hr-control/summary");
        var eventsBaseline = await w.Hr.GetJson($"{Events}/summary");
        async Task Expect(int unfinished, int overdue, int overdueRequests)
        {
            var now = await w.Hr.GetJson("/api/v1/hr-control/summary");
            (now["unfinishedProcesses"]!.GetValue<int>() - baseline["unfinishedProcesses"]!.GetValue<int>()).ShouldBe(unfinished);
            (now["overdueProcesses"]!.GetValue<int>() - baseline["overdueProcesses"]!.GetValue<int>()).ShouldBe(overdue);
            (now["overdueRequests"]!.GetValue<int>() - baseline["overdueRequests"]!.GetValue<int>()).ShouldBe(overdueRequests);
        }

        var withEvent = IdOf(await Approved(w, "transfer", TransferForm(w), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr));
        await Expect(1, 0, 0);

        Guid manual;
        await SetToggle("hr-events.requests", false);
        try { manual = IdOf(await Approved(w, "salary_change", SalaryForm(), (await NewEmployee(w)).Employment.Id, w.Manager, w.Hr)); }
        finally { await SetToggle("hr-events.requests", true); }
        await Expect(2, 0, 0);

        // Прострочені і запит з подією, і крок його події: рахується один раз (як крок події); запит без події — як запит.
        await fx.Exec($"update hradmin.hr_request set due_on = current_date - 2 where id in ('{withEvent}', '{manual}')");
        await fx.Exec($"update hradmin.hr_event_step set due_on = current_date - 2 where status = 'active' and event_id in (select id from hradmin.hr_event where request_id = '{withEvent}')");
        await Expect(2, 2, 1);
        var events = await w.Hr.GetJson($"{Events}/summary");
        (events["unfinished"]!.GetValue<int>() - eventsBaseline["unfinished"]!.GetValue<int>()).ShouldBe(1);
        (events["overdueSteps"]!.GetValue<int>() - eventsBaseline["overdueSteps"]!.GetValue<int>()).ShouldBe(1);

        // Тогл hr-events.requests вимкнено: процес з подією знову рахується як запит, а його подія — ні (як у вхідних); подвійного рахунку немає.
        await SetToggle("hr-events.requests", false);
        try { await Expect(2, 2, 2); }
        finally { await SetToggle("hr-events.requests", true); }
    }
}
