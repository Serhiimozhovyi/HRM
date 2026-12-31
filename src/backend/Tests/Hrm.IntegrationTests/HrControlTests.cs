using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mil = Hrm.IntegrationTests.MilitaryWorkbook.Row;

namespace Hrm.IntegrationTests;

/// <summary>
/// Зріз «кадрові строки, військовий облік і нічна перевірка даних» (TDD hr-deadlines-military, ADR-0017): імпорт файлом (xlsx/json, пробний запуск,
/// масове зняття), шифрування, права (hr_admin без військових даних), access_log, ланцюжок бронювання за фіксованим часом, сповіщення без ПІБ і статусу,
/// нічна перевірка з автозакриттям, ретенція й юридичний замок. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrControlTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Mp = "/api/v1/military";
    private const string Hp = "/api/v1/hr-control";
    private const string TccText = "Вигаданий ТЦК № 77";
    private const string RefText = "БР-77-вигадане";

    /// <summary>Стан тоглів hr-% до тесту: тести вимикають їх і повертають саме цей стан, а не «усе ввімкнено» (hr-events.requests фікстура тримає вимкненим).</summary>
    private string _toggles = "[]";

    public async ValueTask InitializeAsync() =>
        _toggles = await fx.Sql<string>("select coalesce(json_agg(json_build_object('key', key, 'enabled', enabled)), '[]')::text from settings.feature_toggle where key like 'hr-%'");

    public async ValueTask DisposeAsync()
    {
        await fx.Exec($"""
            update settings.feature_toggle t set enabled = s.enabled
            from json_to_recordset('{_toggles}'::json) as s(key text, enabled boolean) where t.key = s.key
            """);
        await fx.Exec("delete from notify.email_outbox where dedupe_key like 'hr-deadlines:%' or dedupe_key like 'hr-control%' or dedupe_key like 'hr-military.%'");
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static DateTimeOffset KyivAt(DateOnly day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    private static async Task<int> Jobs(WebApplicationFactory<Program> factory, Func<IHrControlJobs, Task<int>> run)
    {
        using var scope = factory.Services.CreateScope();
        return await run(scope.ServiceProvider.GetRequiredService<IHrControlJobs>());
    }

    /// <summary>Події з FixedTime мають next_attempt_at у «майбутньому» відносно реального часу: підтягуємо їх і доставляємо.</summary>
    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where processed_at is null and status = 'pending'");
        await fx.Drain();
    }

    private sealed class Scn : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required Department Other { get; init; }
        public required Person P1 { get; init; }
        public required Person P2 { get; init; }
        public required Person Boss { get; init; }
        public required Employment E1 { get; init; }
        public required TestUser ManagerUser { get; init; }
        public required ApiClient Manager { get; init; }
        public required TestUser OtherManagerUser { get; init; }
        public required ApiClient OtherManager { get; init; }
        public required TestUser ClerkUser { get; init; }
        public required ApiClient Clerk { get; init; }
        public required TestUser ClerkDeptUser { get; init; }
        public required ApiClient ClerkDept { get; init; }
        public required ApiClient ClerkForeign { get; init; }
        public required ApiClient Hr { get; init; }
        public required ApiClient HrAll { get; init; }
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<Scn> Build()
    {
        var org = await OrgData.Create(fx, fileSource: true);
        var dept = await org.Dept("Підрозділ Контролю");
        var other = await org.Dept("Чужий Контролю");
        var pos = await org.Position("Агроном Контролю");
        var unit = await org.Unit(dept, pos, 10m);
        var otherUnit = await org.Unit(other, pos, 10m);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var boss = await org.Person($"Керівник{tag}", "Тест");
        await org.Employ(boss, unit, Today().AddDays(-900));
        var p1 = await org.Person($"Працівник{tag}", "Один");
        var e1 = await org.Employ(p1, unit, Today().AddDays(-400));
        await fx.Exec($"update org.employment set manager_person_id = '{boss.Id}' where id = '{e1.Id}'");
        var p2 = await org.Person($"Сторонній{tag}", "Два");
        await org.Employ(p2, otherUnit, Today().AddDays(-400));

        var manager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{boss.Id}' where id = '{manager.Id}'");
        var otherManager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        var clerkDept = await fx.CreateUser("military_clerk", ScopeKind.Subtree, dept.Id);
        var clerk = await fx.CreateUser("military_clerk", ScopeKind.All, null);
        return new Scn
        {
            Org = org, Dept = dept, Other = other, P1 = p1, P2 = p2, Boss = boss, E1 = e1,
            ManagerUser = manager, Manager = fx.ClientFor(manager), OtherManagerUser = otherManager, OtherManager = fx.ClientFor(otherManager),
            ClerkUser = clerk, Clerk = fx.ClientFor(clerk),
            ClerkDeptUser = clerkDept, ClerkDept = fx.ClientFor(clerkDept),
            ClerkForeign = fx.ClientFor(await fx.CreateUser("military_clerk", ScopeKind.Subtree, other.Id)),
            Hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, dept.Id)),
            HrAll = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null))
        };
    }

    private static Task<HttpResponseMessage> Import(ApiClient client, string source, byte[] file, string name = "m.xlsx", bool dryRun = false, bool confirm = false) =>
        client.PostFile($"{Mp}/import?source={Uri.EscapeDataString(source)}&dryRun={dryRun.ToString().ToLowerInvariant()}&confirmDeletes={confirm.ToString().ToLowerInvariant()}", file, name);

    private static Mil Reserved(string ext, Person p, int daysLeft, string service = "none") =>
        new(ext, p.ExtRef, "liable", service, true, Iso(Today().AddDays(-100)), Iso(Today().AddDays(daysLeft)), Tcc: TccText, ReservationRef: RefText);

    private async Task<Guid> RecordId(Scn s, string ext) =>
        await fx.Sql<Guid>($"select id as \"Value\" from hradmin.military_record where source = '{s.Org.Source}' and ext_ref = '{ext}'");

    private async Task<JsonNode> Imported(Scn s, params Mil[] rows)
    {
        var response = await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build(rows));
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return await s.Clerk.Read<JsonNode>(response);
    }

    // ---- Імпорт ----

    [Fact]
    public async Task Import_xlsx_and_json_give_the_same_result_and_a_dry_run_changes_nothing()
    {
        await using var s = await Build();
        var rows = new[] { Reserved("MR1", s.P1, 90), new Mil("MR2", s.P2.ExtRef, "conscript", "none", Tcc: TccText) };

        var dry = await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build(rows), dryRun: true);
        dry.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Clerk.Read<JsonNode>(dry))["created"]!.GetValue<int>().ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_record where source = '{s.Org.Source}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_change c join hradmin.military_record r on r.id = c.record_id where r.source = '{s.Org.Source}'")).ShouldBe(0);

        // Пробний запуск: id імпорту відкочено, тож журнал доступу не посилається на нього — окремий тип зі спробою й нульовим UUID.
        var dryId = (await s.Clerk.Read<JsonNode>(await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build(rows), dryRun: true)))["importId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_id = '{dryId}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_import_attempt' and action = 'import' and user_id = '{s.ClerkUser.Id}' and details like '%dry_run%'")).ShouldBe(2);

        var first = await Imported(s, rows);
        first["created"]!.GetValue<int>().ShouldBe(2);
        first["errors"]!.AsArray().ShouldBeEmpty();
        var importId = first["importId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_import' and entity_id = '{importId}' and action = 'import' and user_id = '{s.ClerkUser.Id}'")).ShouldBe(1);

        // Журнал імпортів: лише область «все», перегляд — у журнал доступу.
        (await s.ClerkDept.Get($"{Mp}/imports")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Clerk.Get($"{Mp}/imports")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_import' and action = 'view' and user_id = '{s.ClerkUser.Id}'")).ShouldBeGreaterThan(0);

        var json = await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.BuildJson(rows), "m.json");
        json.StatusCode.ShouldBe(HttpStatusCode.OK, await json.Content.ReadAsStringAsync());
        var again = await s.Clerk.Read<JsonNode>(json);
        again["created"]!.GetValue<int>().ShouldBe(0);
        again["updated"]!.GetValue<int>().ShouldBe(0);
        again["unchanged"]!.GetValue<int>().ShouldBe(2);

        // Звіт без значень полів.
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_import where source = '{s.Org.Source}' and errors::text like '%{TccText}%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Import_rejects_unknown_persons_bad_values_and_empty_files_without_echoing_values()
    {
        await using var s = await Build();
        var report = await Imported(s,
            new Mil("MX1", "NO-SUCH-PERSON", "liable", "none", Tcc: TccText),
            new Mil("MX2", s.P1.ExtRef, "bogus", "none", Tcc: TccText),
            Reserved("MX3", s.P1, 30) with { ReservedUntil = null });
        report["rejected"]!.GetValue<int>().ShouldBe(3);
        var text = report.ToJsonString();
        text.ShouldNotContain(TccText);
        text.ShouldNotContain(s.P1.ExtRef + "\"" + ",\"registration");
        report["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).ShouldBe(["person_not_found", "bad_registration_status", "reserved_until_required"], ignoreOrder: true);

        var empty = await Import(s.Clerk, s.Org.Source, [], "m.json");
        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_mass_removal_needs_confirmation_and_changes_nothing_without_it()
    {
        await using var s = await Build();
        var people = new List<Person> { s.P1, s.P2 };
        for (var i = 0; i < 8; i++) people.Add(await s.Org.Person($"Масовий{i}", "Тест"));
        var all = people.Select((p, i) => new Mil($"MM{i}", p.ExtRef, "liable", "none")).ToArray();
        (await Imported(s, all))["created"]!.GetValue<int>().ShouldBe(10);

        var response = await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build(all.Take(4)));
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var report = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        report["confirmationRequired"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_record where source = '{s.Org.Source}' and removed_from_source_at is not null")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_id = '{report["importId"]!.GetValue<Guid>()}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_import_attempt' and user_id = '{s.ClerkUser.Id}' and details like '%confirmation_required%'")).ShouldBe(1);

        var confirmed = await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build(all.Take(4)), confirm: true);
        confirmed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.Clerk.Read<JsonNode>(confirmed))["removed"]!.GetValue<int>().ShouldBe(6);
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_record where source = '{s.Org.Source}' and removed_from_source_at is not null")).ShouldBe(6);
    }

    [Fact]
    public async Task Mobilization_opens_one_neutral_task_and_a_journal_entry_and_the_import_is_idempotent()
    {
        await using var s = await Build();
        await Imported(s, new Mil("MB1", s.P1.ExtRef, "liable", "none"));
        var id = await RecordId(s, "MB1");
        var mobilized = new Mil("MB1", s.P1.ExtRef, "liable", "mobilized", MobilizedOn: Iso(Today().AddDays(-1)), Tcc: TccText);
        var report = await Imported(s, mobilized);
        report["updated"]!.GetValue<int>().ShouldBe(1);
        report["tasksOpened"]!.GetValue<int>().ShouldBe(1);
        (await Imported(s, mobilized))["tasksOpened"]!.GetValue<int>().ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.control_task where military_record_id = '{id}' and kind = 'military.mobilized'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_change where record_id = '{id}'")).ShouldBe(2);

        var tasks = await s.ClerkDept.GetJson($"{Mp}/tasks");
        var task = tasks["items"]!.AsArray().Single(t => t!["personId"]!.GetValue<Guid>() == s.P1.Id)!;
        task["kind"]!.GetValue<string>().ShouldBe("military.mobilized");

        var inbox = await s.ClerkDept.GetJson("/api/v1/manager/inbox?limit=200");
        var item = inbox["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == $"hr-military.task:{task["id"]!.GetValue<Guid>()}")!;
        item.ToJsonString().ShouldNotContain(s.P1.LastName);
        item.ToJsonString().ShouldNotContain("мобіліз");

        // Задачу взяв один виконавець, а опрацював інший з тим самим дозволом в області: задача переходить до нього, в історії — taken_over.
        var taskId = task["id"]!.GetValue<Guid>();
        (await s.Clerk.Post($"{Mp}/tasks/{taskId}/claim")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/claim")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var resolved = await s.ClerkDept.Read<JsonNode>(await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/resolve", new { resolution = "returned" }));
        resolved["task"]!["assigneeUserId"]!.GetValue<Guid>().ShouldBe(s.ClerkDeptUser.Id);
        resolved["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>()).ShouldContain("taken_over");
        (await fx.Sql<int>($"select count(*)::int from hradmin.control_task_event where task_id = '{taskId}' and kind = 'taken_over' and actor_user_id = '{s.ClerkDeptUser.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Military_values_are_encrypted_and_never_reach_change_log_outbox_or_notifications()
    {
        await using var s = await Build();
        // Бронь за 50 днів (поріг 60 спрацює сьогодні) і мобілізація: обидві події військового обліку пишуться в outbox.
        await Imported(s, Reserved("ME1", s.P1, 50, service: "mobilized") with { MobilizedOn = Iso(Today().AddDays(-2)) });
        var id = await RecordId(s, "ME1");
        await Jobs(fx.Factory, j => j.RunDeadlines());
        var deadlineId = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.deadline where source_ref = 'hradmin.military_record:{id}' limit 1");
        var taskId = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where military_record_id = '{id}' and kind = 'military.mobilized'");
        var reservedUntil = Iso(Today().AddDays(50));
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{deadlineId}%'")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{deadlineId}%' and payload::text like '%{reservedUntil}%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{taskId}%'")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{taskId}%' and (payload::text like '%mobiliz%' or payload::text like '%demobiliz%')")).ShouldBe(0);
        (await fx.Sql<int>("select count(*)::int from platform.outbox_message where payload::text like '%military.mobilized%' or payload::text like '%military.demobilized%'")).ShouldBe(0);
        (await fx.Sql<string>($"select tcc as \"Value\" from hradmin.military_record where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select reservation_ref as \"Value\" from hradmin.military_record where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select \"values\" as \"Value\" from hradmin.military_change where record_id = '{id}' limit 1")).ShouldStartWith("v1:");

        await Deliver();
        foreach (var marker in new[] { TccText, RefText })
        {
            (await fx.Sql<int>($"select count(*)::int from audit.change_log where changes::text like '%{marker}%'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{marker}%'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where body like '%{marker}%' or title like '%{marker}%'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where body like '%{marker}%' or subject like '%{marker}%'")).ShouldBe(0);
        }
        // Зміна-журнал у change_log: лише назви полів, значення під [Sensitive] замасковані.
        (await fx.Sql<int>($"select count(*)::int from audit.change_log where entity_id = '{id}' and changes::text like '%v1:%'")).ShouldBe(0);

        // Клерк бачить розшифровані значення й залишає слід у access_log.
        var card = await s.Clerk.GetJson($"{Mp}/records/{id}");
        card["tcc"]!.GetValue<string>().ShouldBe(TccText);
        card["reservationRef"]!.GetValue<string>().ShouldBe(RefText);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_record' and entity_id = '{id}'")).ShouldBe(1);
    }

    // ---- Журнал доступу: fail-closed ----

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    [Fact]
    public async Task The_military_card_gives_503_and_no_data_when_the_access_log_write_fails_and_succeeds_with_a_log_row_otherwise()
    {
        await using var s = await Build();
        await Imported(s, Reserved("MF1", s.P1, 120));
        var id = await RecordId(s, "MF1");
        string Rows() => $"select count(*)::int from audit.access_log where entity_type = 'military_record' and entity_id = '{id}'";

        // 1. Підміна IAccessLog: запис падає, відповідь без даних.
        using (var failing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
               {
                   services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
                   services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
               })))
        {
            var client = HrmFixture.ClientOn(failing, s.ClerkUser);
            var response = await client.Get($"{Mp}/records/{id}");
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
            JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("access_log_unavailable");
            text.ShouldNotContain(TccText);
            text.ShouldNotContain(RefText);
            text.ShouldNotContain(s.P1.LastName);
            (response.Headers.CacheControl?.NoStore).ShouldBe(true);
        }

        // 2. Справжній збій БД: у hrm_app відібрано право запису в журнал.
        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            var response = await s.Clerk.Get($"{Mp}/records/{id}");
            var text = await response.Content.ReadAsStringAsync();
            response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
            JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("access_log_unavailable");
            text.ShouldNotContain(TccText);
            text.ShouldNotContain(RefText);
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }
        (await fx.Sql<int>(Rows())).ShouldBe(0);

        // 3. Журнал працює: дані є, рядок записано.
        var ok = await s.Clerk.GetJson($"{Mp}/records/{id}");
        ok["tcc"]!.GetValue<string>().ShouldBe(TccText);
        (await fx.Sql<int>(Rows())).ShouldBe(1);
    }

    // ---- Права й області ----

    [Fact]
    public async Task Hr_admin_and_managers_have_no_military_access_and_foreign_scope_gives_404()
    {
        await using var s = await Build();
        await Imported(s, Reserved("MP1", s.P1, 90), Reserved("MP2", s.P2, 90));
        var own = await RecordId(s, "MP1");
        var foreign = await RecordId(s, "MP2");

        foreach (var client in new[] { s.Hr, s.HrAll, s.Manager })
        {
            ((int)(await client.Get($"{Mp}/records")).StatusCode).ShouldBeOneOf(403, 404);
            ((int)(await client.Get($"{Mp}/records/{own}")).StatusCode).ShouldBeOneOf(403, 404);
            ((int)(await client.Get($"{Mp}/tasks")).StatusCode).ShouldBeOneOf(403, 404);
            ((int)(await client.Get($"{Mp}/changes")).StatusCode).ShouldBeOneOf(403, 404);
            ((await Import(client, s.Org.Source, MilitaryWorkbook.Build([Reserved("MP1", s.P1, 90)]))).StatusCode).ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        }
        (await s.ClerkDept.Get($"{Mp}/records/{own}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.ClerkDept.Get($"{Mp}/records/{foreign}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.ClerkForeign.Get($"{Mp}/records/{own}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var list = await s.ClerkDept.GetJson($"{Mp}/records?limit=200");
        list["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(own);
        list["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(foreign);

        // Імпорт потребує області «вся компанія».
        (await Import(s.ClerkDept, s.Org.Source, MilitaryWorkbook.Build([Reserved("MP1", s.P1, 90)]))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Анонім.
        (await fx.Anonymous().Get($"{Mp}/records")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Every_military_view_goes_to_the_access_log()
    {
        await using var s = await Build();
        await Imported(s, new Mil("MA1", s.P1.ExtRef, "liable", "mobilized", MobilizedOn: Iso(Today())));
        var id = await RecordId(s, "MA1");
        var me = s.ClerkDeptUser.Id;
        Task<int> Logged(string type, string? entity = null) =>
            fx.Sql<int>($"select count(*)::int from audit.access_log where user_id = '{me}' and entity_type = '{type}'" + (entity is null ? "" : $" and entity_id = '{entity}'"));
        (await s.ClerkDept.Get($"{Mp}/summary")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_summary", Guid.Empty.ToString())).ShouldBe(1);

        // Список: рядок на кожен показаний запис (entity_id — запис, не користувач), фільтр кодами й кількість у details, без пошукового тексту.
        (await s.ClerkDept.Get($"{Mp}/records?service=mobilized&q={Uri.EscapeDataString(s.P1.LastName)}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_record_list", id.ToString())).ShouldBe(1);
        (await Logged("military_record_list", me.ToString())).ShouldBe(0);
        var details = await fx.Sql<string>($"select details as \"Value\" from audit.access_log where user_id = '{me}' and entity_type = 'military_record_list' and entity_id = '{id}'");
        details.ShouldContain("service=mobilized");
        details.ShouldContain("count=1");
        details.ShouldContain("q=set");
        details.ShouldNotContain(s.P1.LastName);

        (await s.ClerkDept.Get($"{Mp}/records/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_record", id.ToString())).ShouldBe(1);
        (await s.ClerkDept.Get($"{Mp}/changes")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_change_list", id.ToString())).ShouldBe(1);

        // Картка задачі й кожна відповідь на дію з повною карткою.
        var taskId = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where military_record_id = '{id}' limit 1");
        (await s.ClerkDept.Get($"{Mp}/tasks/{taskId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_task", taskId.ToString())).ShouldBe(1);
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/claim")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/resolve", new { resolution = "returned" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/reopen")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Logged("military_task", taskId.ToString())).ShouldBe(4);
    }

    [Fact]
    public async Task Turned_off_toggles_hide_the_endpoints_and_the_inbox_and_the_jobs_do_nothing()
    {
        await using var s = await Build();
        await Imported(s, new Mil("MT1", s.P1.ExtRef, "liable", "mobilized", MobilizedOn: Iso(Today())));
        var id = await RecordId(s, "MT1");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-military'");
        try
        {
            (await s.ClerkDept.Get($"{Mp}/records/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Import(s.Clerk, s.Org.Source, MilitaryWorkbook.Build([]))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var inbox = await s.ClerkDept.GetJson("/api/v1/manager/inbox?limit=200");
            inbox["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldNotContain(k => k.StartsWith("hr-military.task:"));
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-military'"); }

        await fx.Exec("update settings.feature_toggle set enabled = false where key in ('hr-deadlines','hr-data-check','hr-military')");
        (await Jobs(fx.Factory, j => j.RunDeadlines())).ShouldBe(0);
        (await Jobs(fx.Factory, j => j.RunDataCheck())).ShouldBe(0);
    }

    // ---- Ланцюжок бронювання ----

    [Fact]
    public async Task The_reservation_chain_goes_60_30_14_7_0_once_per_step_with_a_nameless_manager_notice()
    {
        await using var s = await Build();
        var until = Today().AddDays(120);
        await Imported(s, Reserved("MC1", s.P1, 120));
        var recordId = await RecordId(s, "MC1");
        string Steps(Guid d) => $"select string_agg(threshold_days::text, ',' order by threshold_days desc) as \"Value\" from hradmin.deadline_step where deadline_id = '{d}'";

        Guid deadline = default;
        var expected = new List<int>();
        foreach (var left in new[] { 60, 30, 14, 7, 0 })
        {
            // Крок «expired» (0) спрацьовує, коли строк уже минув, а задача досі відкрита: наступної доби.
            using var factory = At(KyivAt(until.AddDays(left == 0 ? 1 : -left), 6, 30));
            await Jobs(factory, j => j.RunDeadlines());
            await Jobs(factory, j => j.RunDeadlines());   // другий запуск за добу нічого не додає
            deadline = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.deadline where source_ref = 'hradmin.military_record:{recordId}' and due_on = '{Iso(until)}' order by created_at desc limit 1");
            expected.Add(left);
            (await fx.Sql<string>(Steps(deadline))).ShouldBe(string.Join(',', expected));
        }
        await Deliver();

        // Сповіщення кроку: одне на (строк, поріг), без ПІБ, статусу й реквізитів.
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%' and to_email = '{s.ManagerUser.Email}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(distinct dedupe_key)::int from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%'")).ShouldBe(4);   // 60, 30, 14 і «expired»; для порогу 7 немає відповідального з ескалацією в області: адресат без користувачів відкидається
        var bodies = await fx.Sql<string>($"select string_agg(coalesce(subject,'') || ' ' || coalesce(body,''), ' ') as \"Value\" from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%'");
        foreach (var forbidden in new[] { s.P1.LastName, s.Boss.LastName, TccText, RefText, "liable", "reserved" })
            bodies.ShouldNotContain(forbidden);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-deadlines:{deadline}:%' and (body like '%{s.P1.LastName}%' or title like '%{s.P1.LastName}%')")).ShouldBe(0);

        // Картка для керівника: лише він (адресат кроку «manager»), без військових значень; перегляд пишеться в access_log.
        (await s.Manager.GetJson($"{Hp}/notices/{deadline}"))["hint"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'military_notice' and entity_id = '{deadline}'")).ShouldBe(1);
        (await s.OtherManager.Get($"{Hp}/notices/{deadline}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-military.manager-notice'");
        try { (await s.Manager.Get($"{Hp}/notices/{deadline}")).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-military.manager-notice'"); }
    }

    [Fact]
    public async Task A_deferral_is_kept_apart_from_the_reservation_and_reminds_only_the_military_desk()
    {
        await using var s = await Build();
        var until = Today().AddDays(100);
        var row = new Mil("MD1", s.P1.ExtRef, "liable", "none", Deferred: true, DeferredUntil: Iso(until));
        (await Imported(s, row))["errors"]!.AsArray().ShouldBeEmpty();
        var id = await RecordId(s, "MD1");
        async Task<JsonNode> Item() => (await s.Clerk.GetJson($"{Mp}/records/{id}"))["record"]!;
        var item = await Item();
        (item["reserved"]!.GetValue<bool>(), item["deferred"]!.GetValue<bool>(), item["deferredUntil"]!.GetValue<string>()).ShouldBe((false, true, Iso(until)));

        // Файл без цих колонок відстрочку не стирає.
        (await Imported(s, row with { Deferred = null, DeferredUntil = null }))["unchanged"]!.GetValue<int>().ShouldBe(1);
        (await Item())["deferred"]!.GetValue<bool>().ShouldBeTrue();
        (await s.ClerkDept.GetJson($"{Mp}/records?deferred=true"))["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldBe([id]);
        (await s.ClerkDept.GetJson($"{Mp}/summary"))["deferred"]!.GetValue<int>().ShouldBe(1);
        (await s.ClerkForeign.Get($"{Mp}/records/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // За 60 днів — задача столу; за 14 керівника, на відміну від бронювання, не повідомляємо.
        foreach (var left in new[] { 60, 14 })
        {
            using var factory = At(KyivAt(until.AddDays(-left), 6, 30));
            await Jobs(factory, j => j.RunDeadlines());
        }
        var deadline = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.deadline where source_ref = 'hradmin.military_deferral:{id}'");
        (await fx.Sql<string>($"select kind || ',' || permission || ',' || status as \"Value\" from hradmin.control_task where deadline_id = '{deadline}'")).ShouldBe("military.deferral,hradmin.military.handle,open");
        await Deliver();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%' and to_email = '{s.ManagerUser.Email}'")).ShouldBe(0);
        (await s.Manager.Get($"{Hp}/notices/{deadline}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Відстрочки більше немає — строк і задача закриваються самі.
        await Imported(s, row with { Deferred = false, DeferredUntil = null });
        using (var factory = At(KyivAt(until.AddDays(-13), 6, 30))) await Jobs(factory, j => j.RunDeadlines());
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.deadline where id = '{deadline}'")).ShouldBe("closed");
        (await fx.Sql<string>($"select resolution as \"Value\" from hradmin.control_task where deadline_id = '{deadline}'")).ShouldBe("source_removed");
    }

    [Fact]
    public async Task A_late_first_run_catches_up_with_one_step_and_a_manager_without_an_account_gets_no_audience()
    {
        await using var s = await Build();
        await fx.Exec($"delete from access.\"user\" where id = '{s.ManagerUser.Id}' and false");
        await fx.Exec($"update access.\"user\" set employee_id = null where id = '{s.ManagerUser.Id}'");   // у керівника немає облікового запису, пов'язаного з особою
        var until = Today().AddDays(120);
        await Imported(s, Reserved("ML1", s.P1, 120));
        var recordId = await RecordId(s, "ML1");

        using var factory = At(KyivAt(until.AddDays(-5), 6, 30));   // пізній перший запуск: пороги 60, 30, 14 і 7 вже пройдено
        await Jobs(factory, j => j.RunDeadlines());
        var deadline = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.deadline where source_ref = 'hradmin.military_record:{recordId}' order by created_at desc limit 1");
        // Наздоганяння: пройдені пороги (60, 30, 14) позначено skipped, спрацював один крок — найменший (7).
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline_step where deadline_id = '{deadline}' and status = 'sent'")).ShouldBe(1);
        (await fx.Sql<int>($"select threshold_days as \"Value\" from hradmin.deadline_step where deadline_id = '{deadline}' and status = 'sent'")).ShouldBe(7);
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline_step where deadline_id = '{deadline}' and status = 'skipped'")).ShouldBe(3);
        (await fx.Sql<bool>($"select manager_user_id is null as \"Value\" from hradmin.deadline where id = '{deadline}'")).ShouldBeTrue();
    }

    // ---- Нічна перевірка ----

    [Fact]
    public async Task A_rejected_import_row_opens_a_missing_hire_date_task_and_a_fixed_import_closes_it_automatically()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var source = $"file:chk-{tag}";
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        byte[] Workbook(string? hire) => OrgWorkbook.Build(
            [new("D1", $"Підрозділ перевірки {tag}")], [new("P1", "Агроном")], [new("U1", "D1", "P1", "1", "30000")],
            [new("E1", $"Безпосадова{tag}", "Тест", null, null, "U1", "1", hire, "30000")]);

        var first = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", Workbook(null), "o.xlsx"));
        first["errors"]!.AsArray().Count.ShouldBe(1);

        await Jobs(fx.Factory, j => j.RunDataCheck());
        var task = $"select status as \"Value\" from hradmin.control_task where subject_key like 'rejection:{source}:%'";
        (await fx.Sql<string>(task)).ShouldBe("open");

        // Повторний запуск не дублює задачу.
        await Jobs(fx.Factory, j => j.RunDataCheck());
        (await fx.Sql<int>($"select count(*)::int from hradmin.control_task where subject_key like 'rejection:{source}:%'")).ShouldBe(1);

        var fixedImport = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", Workbook("2024-01-15"), "o.xlsx"));
        fixedImport["errors"]!.AsArray().ShouldBeEmpty();
        await Jobs(fx.Factory, j => j.RunDataCheck());
        (await fx.Sql<string>(task)).ShouldBe("auto_closed");
    }

    [Fact]
    public async Task Data_check_run_button_needs_the_run_permission_and_is_rate_limited()
    {
        await using var s = await Build();
        (await s.Hr.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);   // область підрозділу не дає запуску
        (await s.Manager.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fx.Exec("delete from hradmin.check_run where manual");
        (await s.HrAll.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.HrAll.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe((HttpStatusCode)429);
    }

    [Fact]
    public async Task The_manual_and_the_nightly_data_check_never_run_at_the_same_time()
    {
        await using var s = await Build();
        await fx.Exec("delete from hradmin.check_run where manual");
        await using var holder = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await holder.OpenAsync();
        await using (var take = new Npgsql.NpgsqlCommand("select pg_advisory_lock(hashtext('hradmin.data-check'))", holder)) await take.ExecuteScalarAsync();
        try
        {
            var runs = await fx.Sql<int>("select count(*)::int from hradmin.check_run where job like 'data-check%'");
            (await s.HrAll.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await Jobs(fx.Factory, j => j.RunDataCheck())).ShouldBe(0);
            (await fx.Sql<int>("select count(*)::int from hradmin.check_run where job like 'data-check%'")).ShouldBe(runs);
        }
        finally
        {
            await using var release = new Npgsql.NpgsqlCommand("select pg_advisory_unlock(hashtext('hradmin.data-check'))", holder);
            await release.ExecuteScalarAsync();
        }
        (await s.HrAll.Post($"{Hp}/data-check/run")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Military_runs_get_their_own_rows_and_the_hr_summary_shows_only_hr_runs()
    {
        await using var s = await Build();
        // Інші тести запускають завдання з FixedTime у майбутньому: «останній запуск» у зведенні сортується за started_at, тож їхні рядки заступили б наш.
        await fx.Exec("delete from hradmin.check_run where started_at > now()");
        await Imported(s, Reserved("MS1", s.P1, 50));
        await Jobs(fx.Factory, j => j.RunDeadlines());
        await Jobs(fx.Factory, j => j.RunDataCheck());
        var summary = await s.HrAll.GetJson($"{Hp}/summary");
        summary["lastDeadlines"]!["job"]!.GetValue<string>().ShouldBe("deadlines");
        summary["lastDataCheck"]!["job"]!.GetValue<string>().ShouldBe("data-check");
        var latest = await fx.Sql<string>("select string_agg(job, ',' order by job) as \"Value\" from (select distinct job from hradmin.check_run where started_at > now() - interval '10 minutes') x");
        latest.ShouldContain("military-deadlines");
        latest.ShouldContain("data-check-military");

        // Військова фаза знайшла запис MS1, а рядок HR — лише невійськові строки: кількості військового обліку туди не потрапляють.
        var military = await s.Clerk.GetJson($"{Mp}/summary");
        military["lastDeadlines"]!["job"]!.GetValue<string>().ShouldBe("military-deadlines");
        military["lastDeadlines"]!["found"]!.GetValue<int>().ShouldBeGreaterThan(0);
        military["lastDataCheck"]!["job"]!.GetValue<string>().ShouldBe("data-check-military");
    }

    [Fact]
    public async Task A_data_task_without_a_department_notifies_users_with_the_all_scope()
    {
        var hrAll = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var hrDept = await fx.CreateUser("hr_admin", ScopeKind.Subtree, Guid.NewGuid());
        var taskId = Guid.CreateVersion7();
        await fx.Exec($"""
            insert into hradmin.control_task (id, area, kind, subject_key, permission, status, first_seen_on, last_seen_on, note, created_at, updated_at)
            values ('{taskId}', 'data', 'data.import-rejected', 'rejection:file:nodept:{taskId}', 'hradmin.data-check.handle', 'open', current_date, current_date, '', now(), now())
            """);
        using var scope = fx.Factory.Services.CreateScope();
        var notice = await scope.ServiceProvider.GetRequiredService<IHrControlNoticeDirectory>().GetTask(taskId);
        notice.ShouldNotBeNull();
        notice.Recipients.ShouldContain(hrAll.Id);
        notice.Recipients.ShouldNotContain(hrDept.Id);
        await fx.Exec($"delete from hradmin.control_task where id = '{taskId}'");
    }

    // ---- Строки трудових відносин ----

    [Fact]
    public async Task Employment_term_ends_open_one_task_per_deadline_and_the_second_daily_run_adds_nothing()
    {
        await using var s = await Build();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var source = $"file:trm-{tag}";
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var due = Today().AddDays(7);
        var bytes = OrgWorkbook.Build(
            [new("D1", $"Підрозділ строків {tag}")], [new("P1", "Агроном")], [new("U1", "D1", "P1", "2", "30000")],
            [new("E1", $"Строковий{tag}", "Тест", null, null, "U1", "1", Iso(Today().AddDays(-300)), "30000")],
            [new("T1", "E1", "combination", null, Iso(due))]);
        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", bytes, "o.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();

        using var factory = At(KyivAt(Today(), 6, 30));
        await Jobs(factory, j => j.RunDeadlines());
        await Jobs(factory, j => j.RunDeadlines());
        await Deliver();
        var deadline = await fx.Sql<Guid>($"select d.id as \"Value\" from hradmin.deadline d join org.person p on p.id = d.person_id where p.source = '{source}' and d.status = 'active'");
        (await fx.Sql<int>($"select count(*)::int from hradmin.control_task where deadline_id = '{deadline}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline_step where deadline_id = '{deadline}' and status = 'sent'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(distinct dedupe_key)::int from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from (select to_email from notify.email_outbox where dedupe_key like 'hr-deadlines:{deadline}:%' group by to_email having count(*) > 1) x")).ShouldBe(0);

        // «Опрацьовано» закриває строк, «Відкрити знову» його оживляє: джоба веде задачу далі.
        var taskId = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where deadline_id = '{deadline}'");
        (await hr.Post($"{Hp}/tasks/{taskId}/resolve", new { resolution = "extended" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.deadline where id = '{deadline}'")).ShouldBe("closed");
        var reopened = await hr.Read<JsonNode>(await hr.Post($"{Hp}/tasks/{taskId}/reopen"));
        reopened["task"]!["status"]!.GetValue<string>().ShouldBe("open");
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.deadline where id = '{deadline}'")).ShouldBe("active");
        await Jobs(factory, j => j.RunDeadlines());
        (await fx.Sql<int>($"select count(*)::int from hradmin.control_task where deadline_id = '{deadline}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline_step where deadline_id = '{deadline}' and status = 'sent'")).ShouldBe(1);

        byte[] WithTerm(DateOnly end) => OrgWorkbook.Build(
            [new("D1", $"Підрозділ строків {tag}")], [new("P1", "Агроном")], [new("U1", "D1", "P1", "2", "30000")],
            [new("E1", $"Строковий{tag}", "Тест", null, null, "U1", "1", Iso(Today().AddDays(-300)), "30000")],
            [new("T1", "E1", "combination", null, Iso(end))]);

        // Дата переїхала за вікно порогів (200 днів): старий строк замінено (date_changed), а не закрито як «джерело зникло».
        await hr.PostFile($"/api/v1/org/import?source={source}", WithTerm(due.AddDays(200)), "o.xlsx");
        await Jobs(factory, j => j.RunDeadlines());
        (await fx.Sql<string>($"select status || ':' || closed_reason as \"Value\" from hradmin.deadline where id = '{deadline}'")).ShouldBe("superseded:date_changed");
        (await fx.Sql<string>($"select status || ':' || resolution as \"Value\" from hradmin.control_task where id = '{taskId}'")).ShouldBe("auto_closed:date_changed");

        // Строк минув понад 7 днів тому, а трудові відносини закінчились: строк і задача закриваються (а не висять відкритими назавжди).
        await hr.PostFile($"/api/v1/org/import?source={source}", WithTerm(Today().AddDays(8)), "o.xlsx");
        await Jobs(factory, j => j.RunDeadlines());
        var late = await fx.Sql<Guid>($"select d.id as \"Value\" from hradmin.deadline d join org.person p on p.id = d.person_id where p.source = '{source}' and d.status = 'active'");
        var lateTask = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where deadline_id = '{late}'");
        await fx.Exec($"update org.employment set end_date = '{Iso(Today().AddDays(9))}' where person_id = (select person_id from hradmin.deadline where id = '{late}')");
        using var later = At(KyivAt(Today().AddDays(20), 6, 30));
        await Jobs(later, j => j.RunDeadlines());
        (await fx.Sql<string>($"select status || ':' || closed_reason as \"Value\" from hradmin.deadline where id = '{late}'")).ShouldBe("closed:employment_ended");
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.control_task where id = '{lateTask}'")).ShouldBe("auto_closed");
    }

    [Fact]
    public async Task Cnb_opens_only_the_allowance_notice_addressed_to_them()
    {
        await using var s = await Build();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var source = $"file:alw-{tag}";
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var bytes = OrgWorkbook.Build(
            [new("D1", $"Підрозділ доплат {tag}")], [new("P1", "Агроном")], [new("U1", "D1", "P1", "2", "30000")],
            [new("E1", $"Доплатний{tag}", "Тест", null, null, "U1", "1", Iso(Today().AddDays(-300)), "30000"),
             new("E2", $"Суміщений{tag}", "Тест", null, null, "U1", "1", Iso(Today().AddDays(-300)), "30000")],
            [new("T1", "E1", "temporary_allowance", null, Iso(Today().AddDays(7))), new("T2", "E2", "combination", null, Iso(Today().AddDays(7)))]);
        (await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", bytes, "o.xlsx")))["errors"]!.AsArray().ShouldBeEmpty();
        var dept = await fx.Sql<Guid>($"select id as \"Value\" from org.department where source = '{source}'");
        var cnbUser = await fx.CreateUser("cnb", ScopeKind.Subtree, dept);
        var cnb = fx.ClientFor(cnbUser);

        using var factory = At(KyivAt(Today(), 6, 30));
        await Jobs(factory, j => j.RunDeadlines());
        await Deliver();
        Task<Guid> Deadline(string name) => fx.Sql<Guid>($"select d.id as \"Value\" from hradmin.deadline d join org.person p on p.id = d.person_id where p.source = '{source}' and p.last_name = '{name}{tag}'");
        var allowance = await Deadline("Доплатний");
        var link = await fx.Sql<string>($"select link as \"Value\" from notify.inbox_item where user_id = '{cnbUser.Id}' and dedupe_key like 'hr-deadlines:{allowance}:%'");
        link.ShouldBe($"/hr-control/notices/{allowance}");
        (await cnb.GetJson($"{Hp}/notices/{allowance}"))["deadlineId"]!.GetValue<Guid>().ShouldBe(allowance);
        // Не адресоване C&B — як неіснуюче; пізніше призначений C&B серед адресатів не числиться.
        (await cnb.Get($"{Hp}/notices/{await Deadline("Суміщений")}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, dept)).Get($"{Hp}/notices/{allowance}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Ретенція ----

    [Fact]
    public async Task Retention_deletes_a_record_90_days_after_the_exit_with_its_journal_tasks_and_notices()
    {
        await using var s = await Build();
        // Два шляхи: запис зник із джерела 91 день тому (MD1) і працівник звільнився 91 день тому (MD2, запис у джерелі лишився).
        await Imported(s, new Mil("MD1", s.P1.ExtRef, "liable", "mobilized", MobilizedOn: Iso(Today())), new Mil("MD2", s.P2.ExtRef, "liable", "mobilized", MobilizedOn: Iso(Today())));
        var removed = await RecordId(s, "MD1");
        var exited = await RecordId(s, "MD2");
        var tasks = new List<Guid>();
        foreach (var id in new[] { removed, exited })
            tasks.Add(await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where military_record_id = '{id}' limit 1"));
        await Deliver();
        foreach (var taskId in tasks)
            (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key = 'hr-military.event:{taskId}'")).ShouldBeGreaterThan(0);

        await fx.Exec($"update hradmin.military_record set removed_from_source_at = now() - interval '91 days' where id = '{removed}'");
        await fx.Exec($"update org.employment set end_date = current_date - 91 where person_id = '{s.P2.Id}'");
        await Jobs(fx.Factory, j => j.RunRetention());
        foreach (var id in new[] { removed, exited })
        {
            (await fx.Sql<int>($"select count(*)::int from hradmin.military_record where id = '{id}'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from hradmin.military_change where record_id = '{id}'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from hradmin.control_task where military_record_id = '{id}'")).ShouldBe(0);
        }
        await Deliver();
        foreach (var taskId in tasks)
        {
            (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like '%{taskId}%'")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like '%{taskId}%'")).ShouldBe(0);
        }
    }

    [Fact]
    public async Task Deadline_retention_keeps_a_deadline_with_a_live_task_and_leaves_closed_tasks_to_task_retention()
    {
        await using var s = await Build();
        await Imported(s, Reserved("MK1", s.P1, 50));
        var recordId = await RecordId(s, "MK1");
        await Jobs(fx.Factory, j => j.RunDeadlines());
        var deadline = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.deadline where source_ref = 'hradmin.military_record:{recordId}' limit 1");
        var taskId = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.control_task where deadline_id = '{deadline}'");

        // Строк давно минув, але задача відкрита: ретенція строків його не чіпає.
        await fx.Exec($"update hradmin.deadline set status = 'expired', due_on = current_date - 1000 where id = '{deadline}'");
        await Jobs(fx.Factory, j => j.RunRetention());
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline where id = '{deadline}'")).ShouldBe(1);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.control_task where id = '{taskId}'")).ShouldBe("open");

        // Задачу опрацьовано: строк видаляється, а закрита задача лишається до ретенції задач (1095 днів).
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/resolve", new { resolution = "extended" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Jobs(fx.Factory, j => j.RunRetention());
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline where id = '{deadline}'")).ShouldBe(0);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.control_task where id = '{taskId}'")).ShouldBe("done");
        // Строку немає — відкрити задачу знову не можна.
        (await s.ClerkDept.Post($"{Mp}/tasks/{taskId}/reopen")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ---- Юридичний замок і адаптер ----

    [Fact]
    public async Task The_stub_needs_the_explicit_flag_and_the_toggle_is_locked_in_production_without_approval()
    {
        await using var noFlag = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("HrAdmin:Military:Adapter", "stub");
            b.UseSetting("HrAdmin:Military:Source", "file:org");
        });
        var missing = Should.Throw<Exception>(() => _ = noFlag.Server);
        string.Join(" | ", Flatten(missing).Select(e => e.Message)).ShouldContain("AllowStub");

        // Юридичний замок: у Production тогол не вмикається без HrAdmin:Military:Approval у файлі конфігурації (змінна середовища не рахується).
        var guardType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "MilitaryFeatureGuard").GetType();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["HrAdmin:Military:Approval"] = "лише змінна" }).Build();
        var guard = (IFeatureGuard)Activator.CreateInstance(guardType, configuration, new FakeEnvironment("Production"))!;
        var denied = await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => guard.EnsureCanEnable(HrControlFeatureKeys.Military));
        denied.Code.ShouldBe("military_not_approved");
        await guard.EnsureCanEnable(HrControlFeatureKeys.Deadlines);   // інші тогли замок не стосується
        var testing = (IFeatureGuard)Activator.CreateInstance(guardType, configuration, new FakeEnvironment("Testing"))!;
        await testing.EnsureCanEnable(HrControlFeatureKeys.Military);
    }

    [Fact]
    public async Task Without_the_legal_approval_outside_test_environments_the_military_module_behaves_as_disabled()
    {
        await using var s = await Build();
        await Imported(s, Reserved("MG1", s.P1, 50));
        var recordId = await RecordId(s, "MG1");

        // Тогол увімкнено (напр. до зміни конфігурації), але середовище — Production без HrAdmin:Military:Approval.
        var guardType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "MilitaryFeatureGuard").GetType();
        var approvalType = guardType.Assembly.GetType("Hrm.Modules.HrAdmin.Application.MilitaryApproval", throwOnError: true)!;
        var empty = new ConfigurationBuilder().Build();
        var denied = Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Production"))!;
        ((bool)approvalType.GetProperty("Approved")!.GetValue(denied)!).ShouldBeFalse();
        ((bool)approvalType.GetProperty("Approved")!.GetValue(Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Testing"))!)!).ShouldBeTrue();

        await using var locked = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll(approvalType);
            services.AddSingleton(approvalType, denied);
        }));
        var http = locked.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Sub", s.ClerkUser.Subject);
        http.DefaultRequestHeaders.Add("X-Test-Name", s.ClerkUser.Name);
        http.DefaultRequestHeaders.Add("X-Test-Email", s.ClerkUser.Email);
        var clerk = new ApiClient(http);
        (await clerk.Get($"{Mp}/records/{recordId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await clerk.Get($"{Mp}/summary")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var inbox = await clerk.GetJson("/api/v1/manager/inbox?limit=200");
        inbox["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldNotContain(k => k.StartsWith("hr-military.task:"));

        // Джоби: військові фази не працюють, строку бронювання не з'являється.
        await Jobs(locked, j => j.RunDeadlines());
        (await fx.Sql<int>($"select count(*)::int from hradmin.deadline where source_ref = 'hradmin.military_record:{recordId}'")).ShouldBe(0);

        // Той самий запит без замка (Testing) — працює.
        (await s.Clerk.Get($"{Mp}/records/{recordId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Hrm.Tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException) yield return e;
    }

    [Fact]
    public async Task The_military_sync_job_with_the_stub_adapter_fills_records_for_the_source_persons()
    {
        await using var s = await Build();
        await using var stub = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("HrAdmin:Military:Adapter", "stub");
            b.UseSetting("HrAdmin:Military:AllowStub", "true");
            b.UseSetting("HrAdmin:Military:Source", s.Org.Source);
        });
        var first = await Jobs(stub, j => j.RunMilitarySync());
        first.ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int from hradmin.military_record where source = '{s.Org.Source}'")).ShouldBeGreaterThan(0);
        (await Jobs(stub, j => j.RunMilitarySync())).ShouldBe(0);   // знімок не змінився
    }

    [Fact]
    public async Task The_sample_military_files_import_with_the_same_result()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var clerk = fx.ClientFor(await fx.CreateUser("military_clerk", ScopeKind.All, null));
        var source = $"file:msm-{tag}";
        await hr.PostFile($"/api/v1/org/import?source={source}", OrgWorkbook.Sample(), "org.xlsx");
        var xlsxPath = SampleFile.Path("military.xlsx");
        var jsonPath = SampleFile.Path("military.json");
        if (Environment.GetEnvironmentVariable("GENERATE_SAMPLES") == "1")
        {
            await File.WriteAllBytesAsync(xlsxPath, MilitaryWorkbook.Sample());
            await File.WriteAllBytesAsync(jsonPath, MilitaryWorkbook.SampleJson());
        }
        File.Exists(xlsxPath).ShouldBeTrue($"Немає {xlsxPath}. Згенеруйте: GENERATE_SAMPLES=1 dotnet test");
        File.Exists(jsonPath).ShouldBeTrue();

        var report = await clerk.Read<JsonNode>(await Import(clerk, source, await File.ReadAllBytesAsync(xlsxPath)));
        report["errors"]!.AsArray().ShouldBeEmpty();
        report["created"]!.GetValue<int>().ShouldBe(7);
        var again = await clerk.Read<JsonNode>(await Import(clerk, source, await File.ReadAllBytesAsync(jsonPath), "military.json"));
        again["unchanged"]!.GetValue<int>().ShouldBe(7);
    }

    [Fact]
    public async Task Personal_data_reminder_goes_after_hire_and_yearly_once_to_account_or_work_email()
    {
        await using var s = await Build();
        var today = Today();
        var tag = Guid.NewGuid().ToString("N")[..6];
        var pos = await s.Org.Position("Комірник Нагадувань");
        var unit = await s.Org.Unit(s.Dept, pos, 10m);
        async Task<Person> Hire(string name, DateOnly start, string? email = null, DateOnly? end = null)
        {
            var p = await s.Org.Person($"{name}{tag}", "Тест", email);
            await s.Org.Employ(p, unit, start, end);
            return p;
        }
        var mail = $"new-{tag}@test.local";
        var newcomer = await Hire("Новий", today, mail);
        var yearly = await Hire("Річниця", today.AddYears(-3).AddDays(-2));
        var stale = await Hire("Давній", today.AddDays(-60), $"old-{tag}@test.local");
        var gone = await Hire("Звільнений", today.AddYears(-1), $"gone-{tag}@test.local", today.AddDays(-1));
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{yearly.Id}' where id = '{user.Id}'");
        Task<int> Rows(Person p) => fx.Sql<int>($"select count(*)::int as \"Value\" from hradmin.personal_data_reminder where person_id = '{p.Id}'");

        await fx.Exec("update settings.feature_toggle set enabled = false where key like 'hr-%'");
        await Jobs(At(KyivAt(today, 6, 0)), j => j.RunDeadlines());
        (await Rows(newcomer)).ShouldBe(0);

        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-personal-data-reminder'");
        await Jobs(At(KyivAt(today, 6, 0)), j => j.RunDeadlines());
        await Jobs(At(KyivAt(today.AddDays(1), 6, 0)), j => j.RunDeadlines());
        await Deliver();

        (await Rows(newcomer)).ShouldBe(1);
        (await Rows(yearly)).ShouldBe(1);
        (await Rows(stale)).ShouldBe(0);
        (await Rows(gone)).ShouldBe(0);
        // Без облікового запису — один лист на робочу пошту; з обліковим записом — повідомлення в застосунку й лист.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email = '{mail}' and dedupe_key like 'hr-control.personal-data:%'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'hr-control.personal-data:%'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email = '{user.Email}' and dedupe_key like 'hr-control.personal-data:%'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where dedupe_key like 'hr-control.personal-data:%' and body like '%{tag}%'")).ShouldBe(0);

        // Ретенція прибирає позначки, старші за 400 днів, але не минулорічну.
        await fx.Exec($"update hradmin.personal_data_reminder set due_on = due_on - 401 where person_id = '{newcomer.Id}'");
        await Jobs(fx.Factory, j => j.RunRetention());
        (await Rows(newcomer)).ShouldBe(0);
        (await Rows(yearly)).ShouldBe(1);
    }
}
