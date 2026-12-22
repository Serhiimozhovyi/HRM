using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Кадрові події, PR 1 (TDD hr-events-orders, ADR-0025): ручне відкриття з Idempotency-Key, дублі, кроки й терміни, області, попередження, прострочення
/// з повідомленням і вхідною дією, вимкнений тогл, тексти без ПІБ і сум. Тест ставить тогл і налаштування сам і повертає їх; усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrEventTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/hr-events";
    private readonly List<Guid> _events = [];
    private bool? _toggle;
    private readonly Dictionary<string, string?> _settings = [];

    public async ValueTask InitializeAsync()
    {
        _toggle = await fx.Sql<bool?>("select enabled as \"Value\" from settings.feature_toggle where key = 'hr-events'");
        await SetToggle(true);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (key, value) in _settings)
            await fx.Exec(value is null ? $"delete from settings.setting where key = '{key}'" : $"update settings.setting set value = '{value}' where key = '{key}'");
        if (_toggle is { } was) await SetToggle(was);
        else await fx.Exec("delete from settings.feature_toggle where key = 'hr-events'");
        if (_events.Count > 0)
        {
            var ids = string.Join(',', _events.Select(i => $"'{i}'"));
            await fx.Exec($"delete from hradmin.hr_event_log where event_id in ({ids}); delete from hradmin.hr_event_step where event_id in ({ids}); delete from hradmin.hr_event where id in ({ids});");
            foreach (var id in _events)
                await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'hr-events.%:{id}%'; delete from notify.email_outbox where dedupe_key like 'hr-events.%:{id}%'");
        }
    }

    private async Task SetToggle(bool on)
    {
        if (await fx.Sql<int>("select count(*)::int from settings.feature_toggle where key = 'hr-events'") == 0)
            await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), 'hr-events', '—', 'Кадрові події', 'Тест', {on.ToString().ToLowerInvariant()}, now())");
        else await fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = 'hr-events'");
    }

    /// <summary>Ставить налаштування на час тесту; рядка могло не бути — тоді після тесту його не буде знову.</summary>
    private async Task SetSetting(string key, string value)
    {
        if (!_settings.ContainsKey(key))
            _settings[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        if (_settings[key] is null && await fx.Sql<int>($"select count(*)::int from settings.setting where key = '{key}'") == 0)
            await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now())");
        else await fx.Exec($"update settings.setting set value = '{value}' where key = '{key}'");
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private sealed class Scn : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required Department Target { get; init; }
        public required Department Foreign { get; init; }
        public required Position Pos { get; init; }
        public required StaffingUnit FullUnit { get; init; }
        public required Person P1 { get; init; }
        public required Employment E1 { get; init; }
        public required Person P2 { get; init; }
        public required Employment E2 { get; init; }
        public required TestUser HrUser { get; init; }
        public required ApiClient Hr { get; init; }
        public required TestUser PeerUser { get; init; }
        public required ApiClient TargetHr { get; init; }
        public required ApiClient ForeignHr { get; init; }
        public required ApiClient Hrbp { get; init; }
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<Scn> Build()
    {
        var org = await OrgData.Create(fx);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var dept = await org.Dept($"Відділ подій {tag}");
        var target = await org.Dept($"Цільовий відділ {tag}");
        var foreign = await org.Dept($"Чужий відділ {tag}");
        var pos = await org.Position($"Агроном подій {tag}");
        var unit = await org.Unit(dept, pos, 5m);
        var full = await org.Unit(target, pos, 1m);
        var p1 = await org.Person($"Подієнко{tag}", "Вигаданий");
        var e1 = await org.Employ(p1, unit, Today().AddDays(-400));
        var p2 = await org.Person($"Наказенко{tag}", "Вигаданий");
        var e2 = await org.Employ(p2, unit, Today().AddDays(-300));
        var occupant = await org.Person($"Зайнятенко{tag}", "Вигаданий");
        await org.Employ(occupant, full, Today().AddDays(-200));
        var hr = await fx.CreateUser("hr_admin", ScopeKind.Subtree, dept.Id);
        var peer = await fx.CreateUser("hr_admin", ScopeKind.Subtree, dept.Id);
        return new Scn
        {
            Org = org, Dept = dept, Target = target, Foreign = foreign, Pos = pos, FullUnit = full, P1 = p1, E1 = e1, P2 = p2, E2 = e2,
            HrUser = hr, Hr = fx.ClientFor(hr), PeerUser = peer,
            TargetHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, target.Id)),
            ForeignHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, foreign.Id)),
            Hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, dept.Id))
        };
    }

    private static async Task<HttpResponseMessage> PostCreate(ApiClient client, object body, string? key)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Api) { Content = JsonContent.Create(body, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private async Task<JsonNode> Create(ApiClient client, object body)
    {
        var response = await PostCreate(client, body, Guid.NewGuid().ToString("N"));
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var card = await client.Read<JsonNode>(response);
        _events.Add(Id(card));
        return card;
    }

    private static Guid Id(JsonNode card) => card["event"]!["id"]!.GetValue<Guid>();
    private static uint Version(JsonNode card) => card["version"]!.GetValue<uint>();
    private static string Status(JsonNode card) => card["event"]!["status"]!.GetValue<string>();
    private static string? Current(JsonNode card) => card["event"]!["currentStep"]?.GetValue<string>();
    private static JsonNode Step(JsonNode card, string code) => card["steps"]!.AsArray().Single(s => s!["code"]!.GetValue<string>() == code)!;

    private static object Transfer(Scn s, Person p, Employment e, DateOnly date, Guid? unit = null) =>
        new { kind = "transfer", personId = p.Id, employmentId = e.Id, effectiveDate = Iso(date), targetDepartmentId = s.Target.Id, staffingUnitId = unit, note = "Вигадана примітка" };

    private static async Task<JsonNode> Act(ApiClient client, string url, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.Post(url, body);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(expected, text);
        return JsonNode.Parse(text)!;
    }

    private async Task<int> Daily()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().RunDaily();
    }

    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where processed_at is null and status = 'pending'");
        await fx.Drain();
    }

    /// <summary>Пошук для форми (Q-230): лише своя область, без себе й без зайвих полів; без дозволу — 403, вимкнений тогл — 404.</summary>
    [Fact]
    public async Task Form_lookup_finds_people_and_departments_only_in_the_handler_area_and_never_the_caller()
    {
        await using var s = await Build();
        var name = s.P1.LastName;
        var found = (await s.Hr.GetJson($"{Api}/people?search={Uri.EscapeDataString(name)}")).AsArray().ShouldHaveSingleItem()!;
        (found["personId"]!.GetValue<Guid>(), found["employmentId"]!.GetValue<Guid>(), found["departmentName"]!.GetValue<string>()).ShouldBe((s.P1.Id, s.E1.Id, s.Dept.Name));
        found.AsObject().Select(p => p.Key).Order().ShouldBe(["departmentName", "employmentId", "fullName", "personId", "positionName"]);
        (await s.Hr.GetJson($"{Api}/people?search={Uri.EscapeDataString(name[..2])}")).AsArray().ShouldBeEmpty();
        (await s.ForeignHr.GetJson($"{Api}/people?search={Uri.EscapeDataString(name)}")).AsArray().ShouldBeEmpty();
        (await s.Hr.GetJson($"{Api}/departments")).AsArray().Select(d => d!["id"]!.GetValue<Guid>()).ShouldBe([s.Dept.Id]);
        (await s.Hrbp.Get($"{Api}/people?search={Uri.EscapeDataString(name)}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Hrbp.Get($"{Api}/departments")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var self = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{s.P1.Id}' where id = '{self.Id}'");
        (await fx.ClientFor(self).GetJson($"{Api}/people?search={Uri.EscapeDataString(name)}")).AsArray().ShouldBeEmpty();

        await SetToggle(false);
        (await s.Hr.Get($"{Api}/people?search={Uri.EscapeDataString(name)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Subject_of_the_event_neither_sees_nor_creates_it()
    {
        var s = await Build();
        await using var _ = s;
        var card = await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(20)));
        var self = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{s.P1.Id}' where id = '{self.Id}'");
        var client = fx.ClientFor(self);
        (await client.Get($"{Api}/{Id(card)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.GetJson($"{Api}?limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(Id(card));
        var own = await PostCreate(client, Transfer(s, s.P1, s.E1, Today().AddDays(90)), Guid.NewGuid().ToString("N"));
        own.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await own.Code()).ShouldBe("hr_event_self");
        // Події про інших видно, як і раніше.
        var other = await Create(s.Hr, Transfer(s, s.P2, s.E2, Today().AddDays(20)));
        (await client.Get($"{Api}/{Id(other)}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var notice = await scope.ServiceProvider.GetRequiredService<IHrEventNoticeDirectory>().Get(Id(card));
        notice!.Handlers.ShouldNotContain(self.Id);
    }

    // 1
    [Fact]
    public async Task Manual_hr_event_requires_idempotency_key_and_replays_same_response()
    {
        await using var s = await Build();
        var body = new { kind = "salary_change", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(20)) };
        var noKey = await PostCreate(s.Hr, body, null);
        noKey.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await noKey.Code()).ShouldBe("idempotency_key_required");

        var key = Guid.NewGuid().ToString("N");
        var first = await PostCreate(s.Hr, body, key);
        first.StatusCode.ShouldBe(HttpStatusCode.Created, await first.Content.ReadAsStringAsync());
        var card = await s.Hr.Read<JsonNode>(first);
        _events.Add(Id(card));
        card["event"]!["number"]!.GetValue<string>().ShouldStartWith("HE-");
        card["event"]!["kindName"]!.GetValue<string>().ShouldBe("Зміна окладу");
        Current(card).ShouldBe("prepare");
        card["steps"]!.AsArray().Select(x => x!["code"]!.GetValue<string>()).ShouldBe(["prepare", "onec", "docnet"]);

        var replay = await PostCreate(s.Hr, body, key);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        Id(await s.Hr.Read<JsonNode>(replay)).ShouldBe(Id(card));
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event where person_id = '{s.P1.Id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.opened' and payload->>'EventId' = '{Id(card)}'")).ShouldBe(1);
    }

    // 1
    [Fact]
    public async Task Duplicate_open_event_returns_409_unless_force()
    {
        await using var s = await Build();
        await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(10)) });
        var dup = await PostCreate(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(35)) }, Guid.NewGuid().ToString("N"));
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await dup.Code()).ShouldBe("hr_event_duplicate");
        // Поза вікном ±30 днів чи інший вид — не дубль.
        await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(45)) });
        await Create(s.Hr, new { kind = "salary_change", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(10)) });
        await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(12)), force = true });
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event where person_id = '{s.P1.Id}' and kind = 'dismissal'")).ShouldBe(3);
    }

    // 2
    [Fact]
    public async Task Steps_run_in_order_onec_requires_reference_docnet_can_be_skipped_with_reason()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(30)));
        var id = Id(card);
        (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "15-ос", referenceDate = Iso(Today()) })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        card = await Act(s.Hr, $"{Api}/{id}/claim", new { version = Version(card) });
        card["event"]!["mine"]!.GetValue<bool>().ShouldBeTrue();
        var stale = Version(card);
        card = await Act(s.Hr, $"{Api}/{id}/steps/prepare/complete", new { version = Version(card), note = "Документи перевірено (вигадано)" });
        Current(card).ShouldBe("onec");
        Status(card).ShouldBe("open");
        (await (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = stale, reference = "15-ос", referenceDate = Iso(Today()) })).Code()).ShouldBe("version_conflict");

        (await (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = Version(card) })).Code()).ShouldBe("reference_required");
        (await (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "15-ос" })).Code()).ShouldBe("reference_required");
        (await (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "Іваненко Петро", referenceDate = Iso(Today()) })).Code())
            .ShouldBe("validation");
        (await (await s.Hr.Post($"{Api}/{id}/steps/prepare/skip", new { version = Version(card), reason = "x" })).Code()).ShouldBe("invalid_step");
        // Дата наказу поза межами правдоподібності (сьогодні + рік) — 422.
        (await (await s.Hr.Post($"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "15-ос", referenceDate = Iso(Today().AddYears(1).AddDays(1)) })).Code())
            .ShouldBe("validation");
        card = await Act(s.Hr, $"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "№ 12/в", referenceDate = Iso(Today()) });
        Status(card).ShouldBe("in_progress");
        Step(card, "onec")["reference"]!.GetValue<string>().ShouldBe("№ 12/в");
        Step(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("manual");

        (await (await s.Hr.Post($"{Api}/{id}/steps/docnet/skip", new { version = Version(card) })).Code()).ShouldBe("reason_required");
        card = await Act(s.Hr, $"{Api}/{id}/steps/docnet/skip", new { version = Version(card), reason = "Наказ не йде через DocNet (вигадано)" });
        Status(card).ShouldBe("awaiting_confirmation");
        Step(card, "docnet")["status"]!.GetValue<string>().ShouldBe("skipped");
        Step(card, "docnet")["skipReason"]!.GetValue<string>().ShouldBe("Наказ не йде через DocNet (вигадано)");
        card["actions"]!["reopenStep"]!.GetValue<string>().ShouldBe("docnet");

        card = await Act(s.Hr, $"{Api}/{id}/steps/docnet/reopen", new { version = Version(card) });
        Current(card).ShouldBe("docnet");
        Status(card).ShouldBe("in_progress");
        card = await Act(s.Hr, $"{Api}/{id}/steps/docnet/complete", new { version = Version(card), reference = "DN-2026-7" });
        card = await Act(s.Hr, $"{Api}/{id}/steps/confirm/complete", new { version = Version(card) });
        Status(card).ShouldBe("done");
        card["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>()).ShouldBe(
            ["created", "claimed", "step_done", "step_done", "step_skipped", "step_reopened", "step_done", "step_done", "done"]);
        (await (await s.Hr.Post($"{Api}/{id}/cancel", new { version = Version(card), reason = "x" })).Code()).ShouldBe("hr_event_closed");

        // Примітки — лише шифр у БД; історія — лише коди й дати.
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_step where event_id = '{id}' and (note like '%вигадано%' or skip_reason like '%вигадано%')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event where id = '{id}' and note like '%примітка%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_log where event_id = '{id}' and data::text like '%вигадано%'")).ShouldBe(0);
    }

    // 3
    [Fact]
    public async Task Salary_change_event_is_done_after_docnet_without_confirm()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, new { kind = "salary_change", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(15)) });
        var id = Id(card);
        card = await Act(s.Hr, $"{Api}/{id}/steps/prepare/complete", new { version = Version(card) });
        card = await Act(s.Hr, $"{Api}/{id}/steps/onec/complete", new { version = Version(card), reference = "К-0042.1", referenceDate = Iso(Today()) });
        card = await Act(s.Hr, $"{Api}/{id}/steps/docnet/complete", new { version = Version(card), reference = "DN-42" });
        Status(card).ShouldBe("done");
        Current(card).ShouldBeNull();
        card["doneAt"].ShouldNotBeNull();
        card["steps"]!.AsArray().Any(x => x!["code"]!.GetValue<string>() == "confirm").ShouldBeFalse();
        // Ручна подія без джерела: скасувати завершену не можна, відкрити крок — теж.
        (await (await s.Hr.Post($"{Api}/{id}/steps/docnet/reopen", new { version = Version(card) })).Code()).ShouldBe("hr_event_closed");
    }

    // 4
    [Fact]
    public async Task Due_date_is_capped_by_effective_date_minus_lead_days()
    {
        await SetSetting("hr-events.sla-days", """{"prepare":10,"onec":3,"docnet":3,"confirm":14}""");
        await SetSetting("hr-events.lead-days", """{"prepare":2,"onec":3,"docnet":1}""");
        await using var s = await Build();
        var today = Today();
        var near = today.AddDays(7);
        var card = await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(near) });
        var expected = Max(today, Min(Workdays(today, 10), Workdays(near, -2)));
        Step(card, "prepare")["dueOn"]!.GetValue<string>().ShouldBe(Iso(expected));
        card["event"]!["currentStepDueOn"]!.GetValue<string>().ShouldBe(Iso(expected));

        // Дата в минулому: термін — сьогодні (не народжується простроченою).
        var past = await Create(s.Hr, new { kind = "salary_change", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(today.AddDays(-20)) });
        Step(past, "prepare")["dueOn"]!.GetValue<string>().ShouldBe(Iso(today));
        past["event"]!["overdue"]!.GetValue<bool>().ShouldBeFalse();

        // Зіпсоване налаштування — значення з коду (prepare: N = 2, M = 5).
        await SetSetting("hr-events.sla-days", "{oops");
        await SetSetting("hr-events.lead-days", "[1,2]");
        var far = today.AddDays(90);
        var broken = await Create(s.Hr, Transfer(s, s.P2, s.E2, far));
        Step(broken, "prepare")["dueOn"]!.GetValue<string>().ShouldBe(Iso(Max(today, Min(Workdays(today, 2), Workdays(far, -5)))));
    }

    private static DateOnly Workdays(DateOnly from, int days) => Hrm.Modules.HrAdmin.Domain.WorkingDays.Add(from, days);
    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
    private static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;

    // 5
    [Fact]
    public async Task Foreign_department_event_is_404_and_transfer_is_visible_in_target_scope()
    {
        await using var s = await Build();
        var transfer = await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(20)));
        var salary = await Create(s.Hr, new { kind = "salary_change", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(20)) });
        var t = Id(transfer);
        var sc = Id(salary);

        // Цільова область бачить переведення, але не зміну окладу в чужому для неї підрозділі.
        (await s.TargetHr.Get($"{Api}/{t}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var targetIds = (await s.TargetHr.GetJson($"{Api}?limit=100&departmentId={s.Target.Id}"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();
        targetIds.ShouldContain(t);
        var missing = await s.TargetHr.Get($"{Api}/{sc}");
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await missing.Code()).ShouldBe("hr_event_not_found");

        // Чужа область: той самий 404, що й для неіснуючої події; дії теж 404.
        foreach (var id in new[] { t, sc, Guid.NewGuid() })
        {
            var r = await s.ForeignHr.Get($"{Api}/{id}");
            r.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await r.Code()).ShouldBe("hr_event_not_found");
            (await s.ForeignHr.Post($"{Api}/{id}/claim", new { version = Version(transfer) })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        (await s.ForeignHr.GetJson($"{Api}?status=all&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(t);
        // Створити для особи поза областю не можна (404, як неіснуюча особа).
        var foreignCreate = await PostCreate(s.ForeignHr, new { kind = "salary_change", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today()) },
            Guid.NewGuid().ToString("N"));
        foreignCreate.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreignCreate.Code()).ShouldBe("hr_event_person_not_found");

        // HRBP: журнал читає, дій немає.
        (await s.Hrbp.Get($"{Api}/{t}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Hrbp.Post($"{Api}/{t}/claim", new { version = Version(transfer) })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var summary = await s.Hrbp.GetJson($"{Api}/summary");
        summary["unfinished"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
    }

    // 6
    [Fact]
    public async Task Checks_flag_occupied_staffing_unit_and_missing_person()
    {
        await SetSetting("hr-requests.backdate-days", "30");
        await using var s = await Build();
        var occupied = await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(20), s.FullUnit.Id));
        occupied["event"]!["checks"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldBe(["staffing_unit_occupied"]);
        occupied["event"]!["targetPositionId"]!.GetValue<Guid>().ShouldBe(s.Pos.Id);
        occupied["staffingUnitId"]!.GetValue<Guid>().ShouldBe(s.FullUnit.Id);

        var noUnit = await Create(s.Hr, Transfer(s, s.P2, s.E2, Today().AddDays(-60)));
        noUnit["event"]!["checks"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldBe(["staffing_unit_missing", "effective_date_past"]);

        // Прийом: особа мусить бути в Org (ручна подія). Неіснуюча особа — 404 без розкриття.
        var ghost = await PostCreate(s.Hr, new { kind = "hire", personId = Guid.NewGuid(), effectiveDate = Iso(Today().AddDays(5)), targetDepartmentId = s.Dept.Id },
            Guid.NewGuid().ToString("N"));
        ghost.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ghost.Code()).ShouldBe("hr_event_person_not_found");
        var newcomer = await s.Org.Person($"Новаченко{Guid.NewGuid():N}"[..16], "Вигаданий");
        var hire = await Create(s.Hr, new { kind = "hire", personId = newcomer.Id, effectiveDate = Iso(Today().AddDays(5)), targetDepartmentId = s.Dept.Id });
        hire["event"]!["departmentId"]!.GetValue<Guid>().ShouldBe(s.Dept.Id);
        hire["event"]!["checks"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldBe(["staffing_unit_missing"]);
        var bad = await PostCreate(s.Hr, new { kind = "transfer", personId = s.P1.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today()), targetDepartmentId = s.Target.Id },
            Guid.NewGuid().ToString("N"));
        bad.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // 7
    [Fact]
    public async Task Overdue_step_raises_event_once_and_appears_in_inbox()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(30)) });
        var id = Id(card);
        var key = $"hr-events.step:{id}";
        (await s.Hr.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain(key);

        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'prepare'");
        (await Daily()).ShouldBeGreaterThanOrEqualTo(1);
        await Daily();
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.step-overdue' and payload->>'EventId' = '{id}'")).ShouldBe(1);
        (await fx.Sql<string>($"select payload->>'Step' as \"Value\" from platform.outbox_message where type = 'hr-events.step-overdue' and payload->>'EventId' = '{id}'"))
            .ShouldBe("prepare");
        (await fx.Sql<int>("select count(*)::int from hradmin.check_run where job = 'hr-events-daily'")).ShouldBeGreaterThan(0);

        var inbox = (await s.Hr.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == key)!;
        inbox["overdue"]!.GetValue<bool>().ShouldBeTrue();
        inbox["link"]!.GetValue<string>().ShouldBe($"/hr-events/{id}");
        (await s.Hr.GetJson($"{Api}?overdue=true&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await s.Hr.GetJson($"{Api}/summary"))["missingDocuments"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);

        await Deliver();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like 'hr-events.step-overdue:{id}:prepare:%'")).ShouldBeGreaterThanOrEqualTo(1);
        // Повернення кроку дає нову активацію — прострочення повідомить знову; закритий крок — більше ні.
        card = await s.Hr.GetJson($"{Api}/{id}");
        card = await Act(s.Hr, $"{Api}/{id}/steps/prepare/complete", new { version = Version(card) });
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'onec'");
        await Daily();
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.step-overdue' and payload->>'EventId' = '{id}'")).ShouldBe(2);
        // Виконавця немає: вхідна дія для іншого кадровика області; взята подія — лише виконавцю.
        var peer = fx.ClientFor(s.PeerUser);
        (await peer.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain(key);
        await Act(s.Hr, $"{Api}/{id}/claim", new { version = Version(card) });
        (await peer.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldNotContain(key);
    }

    // 7б
    [Fact]
    public async Task Missing_documents_filter_returns_only_overdue_prepare_in_scope_and_matches_summary()
    {
        await using var s = await Build();
        var late = Id(await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(30)) }));
        var onTime = Id(await Create(s.Hr, new { kind = "dismissal", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(30)) }));
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{late}' and code = 'prepare'");
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(5))}' where event_id = '{onTime}' and code = 'prepare'");
        Task<List<Guid>> Ids(ApiClient c, string q) => c.GetJson($"{Api}?{q}&limit=100").ContinueWith(t => t.Result["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList());

        var hit = await Ids(s.Hr, "missingDocuments=true");
        hit.ShouldContain(late);
        hit.ShouldNotContain(onTime);
        (await Ids(s.Hr, "missingDocuments=false")).ShouldContain(onTime);
        // Кількість у плитці збігається з довжиною відфільтрованого списку (той самий предикат і скоуп).
        (await s.Hr.GetJson($"{Api}/summary"))["missingDocuments"]!.GetValue<int>().ShouldBe(hit.Count);

        // Прострочений лише onec — у «overdue», але не в «бракує документів»; закритий prepare теж випадає.
        var card = await s.Hr.GetJson($"{Api}/{late}");
        await Act(s.Hr, $"{Api}/{late}/steps/prepare/complete", new { version = Version(card) });
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{late}' and code = 'onec'");
        (await Ids(s.Hr, "missingDocuments=true")).ShouldNotContain(late);
        (await Ids(s.Hr, "overdue=true")).ShouldContain(late);

        // Скоуп той самий, що в списку: чужий підрозділ не бачить події, навіть із простроченим prepare.
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{onTime}' and code = 'prepare'");
        (await Ids(s.Hr, "missingDocuments=true")).ShouldContain(onTime);
        (await Ids(s.ForeignHr, "missingDocuments=true")).ShouldNotContain(onTime);

        // Строк «сьогодні» ще не прострочено.
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today())}' where event_id = '{onTime}' and code = 'prepare'");
        (await Ids(s.Hr, "missingDocuments=true")).ShouldNotContain(onTime);
    }

    [Fact]
    public async Task Missing_documents_filter_uses_the_list_scope_and_count_equals_summary_per_scope()
    {
        await using var s = await Build();
        var own = Id(await Create(s.Hr, new { kind = "salary_change", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(20)) }));
        var transfer = Id(await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(20))));
        foreach (var id in new[] { own, transfer })
            await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'prepare'");
        async Task<List<Guid>> Ids(ApiClient c) =>
            (await c.GetJson($"{Api}?missingDocuments=true&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();

        var hr = await Ids(s.Hr);
        hr.ShouldContain(own);
        hr.ShouldContain(transfer);
        // Пагінація з фільтром: limit=1 + курсор дають обидві події без повторів.
        var page1 = await s.Hr.GetJson($"{Api}?missingDocuments=true&limit=1");
        var cursor = page1["nextCursor"]?.GetValue<string>();
        cursor.ShouldNotBeNull();
        var first = page1["items"]!.AsArray().Single()!["id"]!.GetValue<Guid>();
        var page2 = await s.Hr.GetJson($"{Api}?missingDocuments=true&limit=1&cursor={Uri.EscapeDataString(cursor)}");
        var second = page2["items"]!.AsArray().Single()!["id"]!.GetValue<Guid>();
        new[] { first, second }.ShouldBe(new[] { first, second }.Distinct());
        new[] { first, second }.ShouldBeSubsetOf(hr);
        hr.ShouldBe(hr.Distinct().ToList());
        new[] { own, transfer }.ShouldBeSubsetOf(new[] { first, second });
        // Цільова область бачить лише переведення, чужа — нічого; у кожній довжина списку дорівнює плитці.
        var target = await Ids(s.TargetHr);
        target.ShouldContain(transfer);
        target.ShouldNotContain(own);
        (await s.TargetHr.GetJson($"{Api}/summary"))["missingDocuments"]!.GetValue<int>().ShouldBe(target.Count);
        var foreign = await Ids(s.ForeignHr);
        foreign.ShouldNotContain(own);
        foreign.ShouldNotContain(transfer);
        (await s.ForeignHr.GetJson($"{Api}/summary"))["missingDocuments"]!.GetValue<int>().ShouldBe(foreign.Count);
    }

    // 7в
    [Fact]
    public async Task Mismatch_filter_returns_only_live_mismatches_in_scope_and_matches_summary()
    {
        await using var s = await Build();
        // Переведення (наявний вид події, лише як дані): має цільовий підрозділ, тож її бачить і кадровик цільової області.
        var bad = Id(await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(30))));
        var clean = Id(await Create(s.Hr, new { kind = "dismissal", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(30)) }));
        await fx.Exec($"update hradmin.hr_event set mismatch_code = 'date_differs' where id = '{bad}'");
        Task<List<Guid>> Ids(ApiClient c, string q) => c.GetJson($"{Api}?{q}&limit=100").ContinueWith(t => t.Result["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList());

        var hit = await Ids(s.Hr, "mismatch=true");
        hit.ShouldContain(bad);
        hit.ShouldNotContain(clean);
        (await Ids(s.Hr, "mismatch=false")).ShouldContain(clean);
        // Кількість у плитці збігається з довжиною списку для кількох ролей і областей.
        (await s.Hr.GetJson($"{Api}/summary"))["mismatches"]!.GetValue<int>().ShouldBe(hit.Count);
        // HRBP області підрозділу читає журнал (hr-event.read) — бачить подію з розбіжністю, але не чисту.
        var hrbp = await Ids(s.Hrbp, "mismatch=true");
        hrbp.ShouldContain(bad);
        hrbp.ShouldNotContain(clean);
        (await s.Hrbp.GetJson($"{Api}/summary"))["mismatches"]!.GetValue<int>().ShouldBe(hrbp.Count);
        // Кадровик цільового підрозділу бачить її як цільову: count == summary >= 1.
        var target = await Ids(s.TargetHr, "mismatch=true");
        target.ShouldContain(bad);
        target.ShouldNotContain(clean);
        target.Count.ShouldBeGreaterThanOrEqualTo(1);
        (await s.TargetHr.GetJson($"{Api}/summary"))["mismatches"]!.GetValue<int>().ShouldBe(target.Count);
        // Чужа область не бачить жодної: у списку порожньо, у плитці 0.
        (await Ids(s.ForeignHr, "mismatch=true")).ShouldBeEmpty();
        (await s.ForeignHr.GetJson($"{Api}/summary"))["mismatches"]!.GetValue<int>().ShouldBe(0);

        // Закрита подія з розбіжністю не рахується в плитці й випадає з фільтра, хоча лишається в status=all.
        var card = await s.Hr.GetJson($"{Api}/{bad}");
        await Act(s.Hr, $"{Api}/{bad}/cancel", new { version = Version(card), reason = "Вигадана причина" });
        (await Ids(s.Hr, "mismatch=true")).ShouldNotContain(bad);
        (await Ids(s.Hr, "mismatch=true&status=all")).ShouldNotContain(bad);
        (await s.Hr.GetJson($"{Api}/summary"))["mismatches"]!.GetValue<int>().ShouldBe((await Ids(s.Hr, "mismatch=true")).Count);
    }

    // 8
    [Fact]
    public async Task Feature_off_returns_404_and_jobs_do_nothing()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, new { kind = "salary_change", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(30)) });
        var id = Id(card);
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'prepare'");
        await SetToggle(false);
        (await s.Hr.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Hr.Get(Api)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Hr.Get($"{Api}/summary")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Hr.Post($"{Api}/{id}/claim", new { version = Version(card) })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PostCreate(s.Hr, new { kind = "dismissal", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today()) }, Guid.NewGuid().ToString("N")))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Daily()).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.step-overdue' and payload->>'EventId' = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_step where event_id = '{id}' and overdue_notified_on is not null")).ShouldBe(0);
        (await s.Hr.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldNotContain($"hr-events.step:{id}");
        await SetToggle(true);
        (await s.Hr.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // 9
    [Fact]
    public async Task Notification_texts_for_hr_events_contain_no_person_name_or_salary()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, new
        {
            kind = "transfer", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(30)), targetDepartmentId = s.Target.Id,
            note = "Новий оклад 48750 (вигадано)"
        });
        var id = Id(card);
        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'prepare'");
        await Daily();
        await Deliver();

        var number = card["event"]!["number"]!.GetValue<string>();
        // «Відкрито» — колезі й кадровику цільової області в застосунку (тому, хто відкрив, — ні); «прострочено» — лист і в застосунку.
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key = 'hr-events.opened:{id}' and user_id = '{s.PeerUser.Id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key = 'hr-events.opened:{id}' and user_id = '{s.HrUser.Id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key = 'hr-events.opened:{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like 'hr-events.step-overdue:{id}:%'")).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-events.%:{id}%' and title like '%{number}%'")).ShouldBeGreaterThanOrEqualTo(2);

        foreach (var marker in new[] { s.P1.LastName, s.P1.FirstName, "48750", "вигадано" })
        {
            (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-events.%:{id}%' and (title like '%{marker}%' or body like '%{marker}%')")).ShouldBe(0, marker);
            (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like 'hr-events.%:{id}%' and (subject like '%{marker}%' or body like '%{marker}%')")).ShouldBe(0, marker);
            (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type like 'hr-events.%' and payload->>'EventId' = '{id}' and payload::text like '%{marker}%'")).ShouldBe(0, marker);
        }
    }

    // Рев'ю PR 1: M1, m1, m4
    [Fact]
    public async Task Cancelled_event_has_no_due_date_overdue_or_actions_version_is_required_and_repeat_claim_changes_nothing()
    {
        await using var s = await Build();
        var card = await Create(s.Hr, new { kind = "dismissal", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(30)) });
        var id = Id(card);

        // version обов'язковий у кожній дії.
        foreach (var (url, body) in new (string, object)[]
                 {
                     ($"{Api}/{id}/claim", new { }), ($"{Api}/{id}/steps/prepare/complete", new { note = "x" }), ($"{Api}/{id}/steps/docnet/skip", new { reason = "x" }),
                     ($"{Api}/{id}/steps/prepare/reopen", new { }), ($"{Api}/{id}/cancel", new { reason = "x" })
                 })
        {
            var r = await s.Hr.Post(url, body);
            r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, url);
            (await r.Code()).ShouldBe("validation", url);
        }

        // Повторне взяття своєю ж подією: та сама версія, без нового запису в історії.
        card = await Act(s.Hr, $"{Api}/{id}/claim", new { version = Version(card) });
        var again = await Act(s.Hr, $"{Api}/{id}/claim", new { version = Version(card) });
        Version(again).ShouldBe(Version(card));
        again["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "claimed").ShouldBe(1);
        again["actions"]!["canClaim"]!.GetValue<bool>().ShouldBeFalse();

        await fx.Exec($"update hradmin.hr_event_step set due_on = '{Iso(Today().AddDays(-1))}' where event_id = '{id}' and code = 'prepare'");
        card = await s.Hr.GetJson($"{Api}/{id}");
        card["event"]!["overdue"]!.GetValue<bool>().ShouldBeTrue();
        card = await Act(s.Hr, $"{Api}/{id}/cancel", new { version = Version(card), reason = "Вигадана причина" });
        Status(card).ShouldBe("cancelled");
        Current(card).ShouldBeNull();
        card["event"]!["currentStepDueOn"].ShouldBeNull();
        card["event"]!["overdue"]!.GetValue<bool>().ShouldBeFalse();
        foreach (var step in card["steps"]!.AsArray())
        {
            step!["overdue"]!.GetValue<bool>().ShouldBeFalse();
            step["status"]!.GetValue<string>().ShouldNotBe("active");
        }
        foreach (var (name, value) in card["actions"]!.AsObject())
            (value is null || value.GetValueKind() == System.Text.Json.JsonValueKind.False).ShouldBeTrue(name);

        (await s.Hr.GetJson($"{Api}?overdue=true&status=all&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
        (await s.Hr.GetJson($"{Api}?status=cancelled&limit=100"))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!["overdue"]!.GetValue<bool>()
            .ShouldBeFalse();
        await Daily();
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.step-overdue' and payload->>'EventId' = '{id}'")).ShouldBe(0);
        (await s.Hr.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldNotContain($"hr-events.step:{id}");
    }

    // Рев'ю PR 1: m2, m3
    [Fact]
    public async Task Duplicate_check_and_validation_do_not_reveal_out_of_scope_data()
    {
        await using var s = await Build();
        // Подія переведення в Dept → Target: кадровик чужого відділу її не бачить.
        var existing = await Create(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(20)));
        (await s.ForeignHr.Get($"{Api}/{Id(existing)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Переведення тієї самої особи у відділ кадровика чужого відділу дозволене (цільова область), і 409 не розкриває невидиму подію.
        await Create(s.ForeignHr, new { kind = "transfer", personId = s.P1.Id, employmentId = s.E1.Id, effectiveDate = Iso(Today().AddDays(22)), targetDepartmentId = s.Foreign.Id });
        // А для видимої події дубль ловиться.
        var dup = await PostCreate(s.Hr, Transfer(s, s.P1, s.E1, Today().AddDays(25)), Guid.NewGuid().ToString("N"));
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await dup.Code()).ShouldBe("hr_event_duplicate");

        // Поза областю — той самий 404, навіть коли решта полів недійсна (неіснуюча посада, чужий цільовий підрозділ).
        var bad = await PostCreate(s.TargetHr, new
        {
            kind = "salary_change", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(5))
        }, Guid.NewGuid().ToString("N"));
        bad.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await bad.Code()).ShouldBe("hr_event_person_not_found");
        var badPosition = await PostCreate(s.ForeignHr, new
        {
            kind = "transfer", personId = s.P2.Id, employmentId = s.E2.Id, effectiveDate = Iso(Today().AddDays(5)), targetDepartmentId = s.Target.Id,
            targetPositionId = Guid.NewGuid()
        }, Guid.NewGuid().ToString("N"));
        badPosition.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await badPosition.Code()).ShouldBe("hr_event_person_not_found");
    }
}
