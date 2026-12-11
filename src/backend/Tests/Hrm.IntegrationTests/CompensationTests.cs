using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// HR-метрики, PR 2 «Оклади й алерти» (TDD hr-metrics-payroll, «Перевірка → Інтеграційні»): імпорт діапазонів (файл, пробний запуск, захист від масової
/// заміни), заглушка лише за конфігурацією, статистика окладів (дозволи, приховування, журнал доступу), список «нижче діапазону» (область, журнал доступу
/// fail-closed), алерти (відкриття, дедуплікація, «узято до відома», закриття, вимкнене правило), адресати рівня підприємства (HRBP з піддеревом — ні),
/// вхідні й повідомлення без сум і ПІБ, тогли. Тести ділять БД: перевірки — на власних підприємствах і підрозділах; налаштування й тогли повертаються в
/// попередній стан (відсутній рядок — видаляється). Дані вигадані.
/// </summary>
[Collection("hrm")]
public class CompensationTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Comp = "/api/v1/compensation";
    private const string AlertsApi = "/api/v1/reports/hr-metrics/alerts";

    private static readonly string[] Settings =
    [
        "reports.backfill-months", "platform.analytics-month-close-day", "platform.analytics-min-group", "comp.delete-max-percent", "reports.critical-functions",
        "reports.alert.disabled", "reports.alert.staffing-min-pct", "reports.alert.staffing-min-rate"
    ];

    private static readonly string[] Toggles = ["comp", "comp.salary", "reports", "reports.hr-metrics", "reports.alerts"];
    private readonly Dictionary<string, string?> _settingsWas = [];
    private readonly Dictionary<string, string?> _togglesWas = [];
    private readonly List<string> _sources = [];
    private readonly List<Guid> _enterprises = [];

    public async ValueTask InitializeAsync()
    {
        foreach (var key in Settings) _settingsWas[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        foreach (var key in Toggles) _togglesWas[key] = await fx.Sql<string?>($"select enabled::text as \"Value\" from settings.feature_toggle where key = '{key}'");
        await Set("reports.backfill-months", "2");
        await Set("platform.analytics-month-close-day", "5");
        await Set("platform.analytics-min-group", "5");
        await Set("comp.delete-max-percent", "20");
        await Set("reports.critical-functions", "");
        await Set("reports.alert.disabled", "");
        await Set("reports.alert.staffing-min-pct", "85");
        await Set("reports.alert.staffing-min-rate", "5");
        foreach (var key in Toggles) await Toggle(key, true);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var e in _enterprises)
        {
            await fx.Exec($"delete from notify.inbox_item where dedupe_key in (select 'reports.alert:' || id from reports.metric_alert where enterprise_id = '{e}')");
            await fx.Exec($"delete from reports.metric_alert where enterprise_id = '{e}'");
            await fx.Exec($"delete from comp.salary_month where enterprise_id = '{e}'");
        }
        foreach (var source in _sources)
        {
            await fx.Exec($"delete from comp.salary_range where source = '{source}'");
            await fx.Exec($"delete from comp.import_run where source = '{source}'");
        }
        foreach (var (key, value) in _settingsWas)
            if (value is null) await fx.Exec($"delete from settings.setting where key = '{key}'");
            else await Set(key, value);
        foreach (var (key, value) in _togglesWas)
            if (value is null) await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    private Task Set(string key, string value) =>
        fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");

    private Task Toggle(string key, bool on) => fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'");

    private async Task<OrgData> NewOrg()
    {
        var org = await OrgData.Create(fx);
        _sources.Add(org.Source);
        _enterprises.Add(org.EnterpriseId);
        return org;
    }

    private static byte[] Json(params object[] rows) => JsonSerializer.SerializeToUtf8Bytes(rows);

    private static object Range(string positionExtRef, decimal min, decimal max, string validFrom = "2020-01-01") =>
        new { positionExtRef, validFrom, min, max };

    private static Task<HttpResponseMessage> Import(ApiClient client, string source, byte[] file, string query = "") =>
        client.PostUpload($"{Comp}/salary-ranges/imports?source={Uri.EscapeDataString(source)}{query}", file, "ranges.json", "application/json");

    private async Task Run<T>(Func<T, Task> job) where T : notnull
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await job(scope.ServiceProvider.GetRequiredService<T>());
    }

    private Task SalarySnapshot() => Run<ICompensationJobs>(j => j.RunSalarySnapshot());

    /// <summary>Нічний знімок Reports (повтор, поки замок зайнятий), далі — алерти й доставка подій.</summary>
    private async Task SnapshotAndAlerts()
    {
        for (var i = 0; i < 120; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot() >= 0) break;
            await Task.Delay(500);
        }
        await Alerts();
    }

    private async Task Alerts()
    {
        await Run<IReportsJobs>(j => j.RunAlerts());
        await fx.Dispatch();
    }

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int from {sql}");

    // ---------------- Імпорт ----------------

    [Fact]
    public async Task Import_reports_row_errors_dry_run_changes_nothing_and_mass_removal_needs_confirmation()
    {
        await using var org = await NewOrg();
        var d = await org.Dept("Компенсації Імпорт");
        var p1 = await org.Position("Оператор");
        var p2 = await org.Position("Технолог");
        var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.All, null));

        // Пробний запуск: звіт, рядок журналу з dryRun, діапазонів немає.
        var file = Json(Range(p1.ExtRef, 10000, 15000), Range(p2.ExtRef, 12000, 18000), Range("НЕМАЄ", 1, 2), Range(p1.ExtRef, 20000, 10000, "2021-01-01"));
        var dry = await cnb.Read<JsonNode>(await Import(cnb, org.Source, file, "&dryRun=true"));
        dry["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        dry["inserted"]!.GetValue<int>().ShouldBe(2);
        dry["rejected"]!.GetValue<int>().ShouldBe(2);
        dry["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).Order().ShouldBe(["position_not_found", "range_order"]);
        dry.ToJsonString().ShouldNotContain("20000");
        (await Count($"comp.salary_range where source = '{org.Source}'")).ShouldBe(0);
        (await Count($"comp.import_run where source = '{org.Source}' and dry_run")).ShouldBe(1);

        var real = await cnb.Read<JsonNode>(await Import(cnb, org.Source, file));
        real["inserted"]!.GetValue<int>().ShouldBe(2);
        (await Count($"comp.salary_range where source = '{org.Source}' and replaced_at is null")).ShouldBe(2);

        // Новий файл прибирає половину чинних ключів (> 20 %): 409 без змін, далі — з підтвердженням.
        var smaller = Json(Range(p1.ExtRef, 11000, 16000));
        var conflict = await Import(cnb, org.Source, smaller);
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await conflict.Code()).ShouldBe("confirmation_required");
        (await Count($"comp.salary_range where source = '{org.Source}' and replaced_at is null")).ShouldBe(2);
        var confirmed = await cnb.Read<JsonNode>(await Import(cnb, org.Source, smaller, "&confirmDeletes=true"));
        confirmed["inserted"]!.GetValue<int>().ShouldBe(1);
        confirmed["lost"]!.GetValue<int>().ShouldBe(1);
        (await Count($"comp.salary_range where source = '{org.Source}' and replaced_at is null")).ShouldBe(1);
        (await Count($"comp.salary_range where source = '{org.Source}' and replaced_at is not null")).ShouldBe(2, "замінені зберігаються до ретенції");

        var ranges = await cnb.GetJson($"{Comp}/salary-ranges?positionId={p1.Id}");
        ranges["items"]!.AsArray().Where(r => r!["source"]!.GetValue<string>() == org.Source).ShouldHaveSingleItem()!["min"]!.GetValue<decimal>().ShouldBe(11000m);
        var imports = await cnb.GetJson($"{Comp}/salary-ranges/imports?limit=200");
        imports["items"]!.AsArray().Count(i => i!["source"]!.GetValue<string>() == org.Source).ShouldBe(3);

        var template = await cnb.Get($"{Comp}/salary-ranges/imports/template");
        template.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await template.Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(0);
        (template.Headers.CacheControl?.NoStore).ShouldBe(true);

        // Не той формат, область підрозділу — відмова.
        (await (await cnb.PostUpload($"{Comp}/salary-ranges/imports?source={org.Source}", "x"u8.ToArray(), "ranges.csv")).Code()).ShouldBe("comp_import_bad_file");
        var subtree = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, d.Id));
        (await Import(subtree, org.Source, smaller)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var hm = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, d.Id));
        (await Import(hm, org.Source, smaller)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Stub_adapter_loads_ranges_only_when_configured_and_the_host_refuses_it_without_the_flag()
    {
        await using var org = await NewOrg();
        await org.Position("Оператор");
        await org.Position("Технолог");
        await using var noFlag = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Compensation:Adapter", "stub").UseSetting("Compensation:AllowStub", "false"));
        var failure = Should.Throw<Exception>(() => _ = noFlag.Server);
        Flatten(failure).Any(x => x.Message.Contains("AllowStub")).ShouldBeTrue();

        // Без заглушки в конфігурації LoadStubRanges нічого не робить.
        await Run<ICompensationJobs>(async j => (await j.LoadStubRanges()).ShouldBe(0));

        var sp = fx.BuildMigrator(new Dictionary<string, string?>
        {
            ["Compensation:Adapter"] = "stub", ["Compensation:AllowStub"] = "true", ["Compensation:Source"] = org.Source
        });
        await using (var scope = sp.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<ICompensationJobs>().LoadStubRanges()).ShouldBe(2);
        await using (var scope = sp.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<ICompensationJobs>().LoadStubRanges()).ShouldBe(0, "повторний запуск не міняє діапазонів");
        (await Count($"comp.salary_range where source = '{org.Source}' and replaced_at is null and position_id is not null")).ShouldBe(2);
        (await Count($"comp.import_run where source = '{org.Source}' and adapter = 'stub'")).ShouldBe(1);
        if (sp is IAsyncDisposable disposable) await disposable.DisposeAsync();
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException) yield return e;
    }

    // ---------------- Статистика й список ----------------

    [Fact]
    public async Task Salary_stats_are_for_cnb_only_rounded_and_hide_small_groups_with_an_access_log_row()
    {
        await using var org = await NewOrg();
        var d = await org.Dept("Компенсації Статистика");
        var big = await org.Position("Оператор");
        var small = await org.Position("Технолог");
        var ub = await org.Unit(d, big, 10);
        var us = await org.Unit(d, small, 10);
        var since = CabinetExtensions.Ago(200);
        for (var i = 0; i < 7; i++) await org.Employ(await org.Person($"Статистичний{i}", "Тест"), ub, since, salary: 10000m + i * 1000m + 37m);
        for (var i = 0; i < 4; i++) await org.Employ(await org.Person($"Малий{i}", "Тест"), us, since, salary: 20000m + i * 1000m);
        await SalarySnapshot();

        var cnbUser = await fx.CreateUser("cnb", ScopeKind.All, null);
        var cnb = fx.ClientFor(cnbUser);
        var before = await Count($"audit.access_log where entity_type = 'comp_aggregate' and entity_id = '{org.EnterpriseId}'");
        var stats = await cnb.GetJson($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}");
        var cells = stats["cells"]!.AsArray();
        cells.Count.ShouldBe(2, "рядка «разом» немає");
        var b = cells.Single(c => c!["key"]!.GetValue<string>() == big.Id.ToString())!;
        b["n"]!.GetValue<int>().ShouldBe(7);
        b["mean"]!.GetValue<decimal>().ShouldBe(13000m);
        b["median"]!.GetValue<decimal>().ShouldBe(13000m);
        b["min"]!.GetValue<decimal>().ShouldBe(10000m);
        b["max"]!.GetValue<decimal>().ShouldBe(16000m);
        foreach (var name in new[] { "mean", "median", "min", "max" }) (b[name]!.GetValue<decimal>() % 100m).ShouldBe(0m);
        var s = cells.Single(c => c!["key"]!.GetValue<string>() == small.Id.ToString())!;
        s["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        s["n"].ShouldBeNull();
        s["min"].ShouldBeNull();
        (await Count($"audit.access_log where entity_type = 'comp_aggregate' and entity_id = '{org.EnterpriseId}'")).ShouldBe(before + 1);

        var byEnterprise = await cnb.GetJson($"{Comp}/salary/stats?cut=enterprise&positionId={big.Id}");
        byEnterprise["cells"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == org.EnterpriseId.ToString())!["n"]!.GetValue<int>().ShouldBe(7);

        (await (await cnb.Get($"{Comp}/salary/stats?cut=position")).Code()).ShouldBe("comp_salary_stats_invalid");
        (await (await cnb.Get($"{Comp}/salary/stats?cut=department&enterpriseId={org.EnterpriseId}")).Code()).ShouldBe("comp_salary_stats_invalid");
        (await (await cnb.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}&asOf=2999-01")).Code()).ShouldBe("comp_salary_stats_invalid");

        // hiring_manager з org.salary.read і hrbp — 403; C&B з областю іншого підприємства — 404 (як відсутнє).
        var hm = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, d.Id));
        (await hm.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
        (await hrbp.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await using var other = await NewOrg();
        var otherRoot = await other.Dept("Інше підприємство");
        var foreign = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Enterprise, otherRoot.Id));
        (await (await foreign.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).Code()).ShouldBe("comp_enterprise_not_found");
        var own = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Enterprise, d.Id));
        (await own.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Журнал доступу недоступний — 503 без даних.
        using var failing = fx.Factory.WithWebHostBuilder(bld => bld.ConfigureTestServices(services =>
        {
            services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
            services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
        }));
        var down = await HrmFixture.ClientOn(failing, cnbUser).Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}");
        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var text = await down.Content.ReadAsStringAsync();
        text.ShouldContain("access_log_unavailable");
        text.ShouldNotContain("13000");
    }

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    private sealed record BelowWorld(OrgData Org, Department Root, Department Dept, Position Position, IReadOnlyList<Employment> Below, TestUser Cnb);

    /// <summary>Підрозділ із трьома працівниками, двоє з яких нижче мінімуму діапазону 12 000 (оклади 9 300 і 11 700).</summary>
    private async Task<BelowWorld> Below()
    {
        var org = await NewOrg();
        var root = await org.Dept("Компенсації Корінь");
        var d = await org.Dept("Компенсації Нижче", root);
        var p = await org.Position("Тракторист");
        var u = await org.Unit(d, p, 5);
        var since = CabinetExtensions.Ago(300);
        var low1 = await org.Employ(await org.Person("Низький", "Перший"), u, since, salary: 9300m);
        var low2 = await org.Employ(await org.Person("Низький", "Другий"), u, since, salary: 11700m);
        await org.Employ(await org.Person("Високий", "Третій"), u, since, salary: 13100m);
        var cnbUser = await fx.CreateUser("cnb", ScopeKind.Subtree, root.Id);
        var admin = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.All, null));
        await SalarySnapshot();
        await admin.Read<JsonNode>(await Import(admin, org.Source, Json(Range(p.ExtRef, 12000, 18000))));
        return new BelowWorld(org, root, d, p, [low1, low2], cnbUser);
    }

    [Fact]
    public async Task Below_range_list_is_scoped_logged_before_the_answer_and_fails_closed()
    {
        var w = await Below();
        await using var _ = w.Org;
        var cnb = fx.ClientFor(w.Cnb);
        var before = await Count($"audit.access_log where entity_type = 'comp_below_range' and entity_id = '{w.Below[0].Id}'");
        var page = await cnb.GetJson($"{Comp}/salary/below-range?departmentId={w.Root.Id}");
        var items = page["items"]!.AsArray();
        items.Select(i => i!["employmentId"]!.GetValue<Guid>()).Order().ShouldBe(w.Below.Select(e => e.Id).Order());
        var first = items.Single(i => i!["employmentId"]!.GetValue<Guid>() == w.Below[0].Id)!;
        first["fullName"]!.GetValue<string>().ShouldContain("Низький");
        first["salary"]!.GetValue<decimal>().ShouldBe(9300m);
        first["rangeMin"]!.GetValue<decimal>().ShouldBe(12000m);
        first["difference"]!.GetValue<decimal>().ShouldBe(2700m);
        (await Count($"audit.access_log where entity_type = 'comp_below_range' and entity_id = '{w.Below[0].Id}'")).ShouldBe(before + 1);

        // Підрозділ поза областю — 404 як відсутній; без comp.salary.read — 403.
        await using var other = await NewOrg();
        var foreignDept = await other.Dept("Чужий підрозділ");
        (await (await cnb.Get($"{Comp}/salary/below-range?departmentId={foreignDept.Id}")).Code()).ShouldBe("comp_department_not_found");
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id));
        (await hrbp.Get($"{Comp}/salary/below-range?departmentId={w.Root.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var failing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
            services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
        }));
        var down = await HrmFixture.ClientOn(failing, w.Cnb).Get($"{Comp}/salary/below-range?departmentId={w.Root.Id}");
        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        var text = await down.Content.ReadAsStringAsync();
        text.ShouldNotContain("Низький");
        text.ShouldNotContain("9300");
    }

    // ---------------- Алерти ----------------

    [Fact]
    public async Task Below_range_alert_opens_once_notifies_without_sums_or_names_is_acknowledged_and_closes_when_cleared()
    {
        var w = await Below();
        await using var _ = w.Org;
        await SnapshotAndAlerts();
        var alertId = await fx.Sql<Guid>(
            $"select id from reports.metric_alert where code = 'below-salary-range' and department_id = '{w.Dept.Id}' and status = 'open'");
        (await fx.Sql<decimal>($"select value from reports.metric_alert where id = '{alertId}'")).ShouldBe(2m);
        (await fx.Sql<Guid>($"select enterprise_id from reports.metric_alert where id = '{alertId}'")).ShouldBe(w.Org.EnterpriseId);

        // Одне повідомлення в застосунку (без листа), без сум і ПІБ.
        var key = $"reports.alert:{alertId}";
        (await Count($"notify.inbox_item where user_id = '{w.Cnb.Id}' and dedupe_key = '{key}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key = '{key}'")).ShouldBe(0);
        var body = await fx.Sql<string>($"select title || ' ' || body from notify.inbox_item where user_id = '{w.Cnb.Id}' and dedupe_key = '{key}'");
        body.ShouldContain("Компенсації Нижче");
        body.ShouldContain(": 2");
        foreach (var leak in new[] { "9300", "9 300", "11700", "12000", "12 000", "Низький" }) body.ShouldNotContain(leak);

        // Повторна оцінка — без дублів і нових повідомлень.
        await Alerts();
        (await Count($"reports.metric_alert where code = 'below-salary-range' and department_id = '{w.Dept.Id}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.Cnb.Id}' and dedupe_key = '{key}'")).ShouldBe(1);

        // Видимість: cnb з піддеревом бачить; hrbp (reports.alert.read) алерту окладів не бачить.
        var cnb = fx.ClientFor(w.Cnb);
        var list = await cnb.GetJson($"{AlertsApi}?code=below-salary-range&departmentId={w.Dept.Id}");
        var dto = list["items"]!.AsArray().ShouldHaveSingleItem()!;
        dto["subject"]!["label"]!.GetValue<string>().ShouldBe("Компенсації Нижче");
        dto["value"]!.GetValue<decimal>().ShouldBe(2m);
        dto["link"]!.GetValue<string>().ShouldBe($"/reports/hr-metrics/alerts/{alertId}");
        dto["canAcknowledge"]!.GetValue<bool>().ShouldBeTrue();
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id));
        (await (await hrbp.Get($"{AlertsApi}/{alertId}")).Code()).ShouldBe("hr_alert_not_found");
        (await hrbp.GetJson($"{AlertsApi}?status=all")).ToJsonString().ShouldNotContain(alertId.ToString());

        // Вхідні: дія reports.alert до «узято до відома», потім — ні.
        var inbox = await cnb.GetJson("/api/v1/manager/inbox");
        inbox.ToJsonString().ShouldContain($"reports.alert:{alertId}");
        var ack = await cnb.Post($"{AlertsApi}/{alertId}/acknowledge", new { version = dto["version"]!.GetValue<uint>() });
        (await cnb.Read<JsonNode>(ack))["status"]!.GetValue<string>().ShouldBe("acknowledged");
        (await cnb.Read<JsonNode>(await cnb.Post($"{AlertsApi}/{alertId}/acknowledge", new { })))["status"]!.GetValue<string>().ShouldBe("acknowledged");
        (await cnb.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldNotContain($"reports.alert:{alertId}");
        await Alerts();
        (await fx.Sql<string>($"select status from reports.metric_alert where id = '{alertId}'")).ShouldBe("acknowledged", "умова триває — без повторів");

        // Нові діапазони з нижчим мінімумом: умова зникла → закрито, непрочитане повідомлення прибрано.
        await fx.Exec($"update notify.inbox_item set read_at = null where dedupe_key = '{key}'");
        var admin = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.All, null));
        await admin.Read<JsonNode>(await Import(admin, w.Org.Source, Json(Range(w.Position.ExtRef, 5000, 9000)), "&confirmDeletes=true"));
        await Alerts();
        (await fx.Sql<string>($"select status || ':' || closed_reason from reports.metric_alert where id = '{alertId}'")).ShouldBe("closed:condition_cleared");
        (await Count($"notify.inbox_item where dedupe_key = '{key}'")).ShouldBe(0);
        (await (await cnb.Post($"{AlertsApi}/{alertId}/acknowledge", new { })).Code()).ShouldBe("hr_alert_closed");
    }

    [Fact]
    public async Task Enterprise_alert_reaches_only_all_or_enterprise_scope_and_a_disabled_rule_closes_it()
    {
        await using var org = await NewOrg();
        var root = await org.Dept("Алерти Корінь");
        var d = await org.Dept("Алерти Механізація", root);
        var p = await org.Position("Механізатор");
        var function = $"fx{Guid.NewGuid():N}"[..12];
        await fx.Exec($"update org.position set function = '{function}' where id = '{p.Id}'");
        var u = await org.Unit(d, p, 10);
        var since = CabinetExtensions.Ago(300);
        for (var i = 0; i < 8; i++) await org.Employ(await org.Person($"Механізатор{i}", "Тест"), u, since);
        await Set("reports.critical-functions", function);

        var enterpriseAdmin = await fx.CreateUser("hr_admin", ScopeKind.Enterprise, root.Id);
        var subtreeHrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, root.Id);
        await using var other = await NewOrg();
        var otherRoot = await other.Dept("Інше підприємство");
        var foreignAdmin = await fx.CreateUser("hr_admin", ScopeKind.Enterprise, otherRoot.Id);

        // Контракт Access: лише «все» чи «підприємство»; піддерево з кореня підприємства — ні.
        await Run<Hrm.Modules.Access.Contracts.IAccessDirectory>(async access =>
        {
            var users = (await access.FindUsersByPermissionForEnterprise(ReportsPermissionCodes.AlertRead, org.EnterpriseId)).Select(x => x.UserId).ToList();
            users.ShouldContain(enterpriseAdmin.Id);
            users.ShouldNotContain(subtreeHrbp.Id);
            users.ShouldNotContain(foreignAdmin.Id);
        });

        await SnapshotAndAlerts();
        var alertId = await fx.Sql<Guid>($"select id from reports.metric_alert where code = 'staffing-critical' and enterprise_id = '{org.EnterpriseId}' and status = 'open'");
        (await fx.Sql<decimal>($"select value from reports.metric_alert where id = '{alertId}'")).ShouldBe(80m);
        (await fx.Sql<string>($"select subject_key from reports.metric_alert where id = '{alertId}'")).ShouldBe($"enterprise:{org.EnterpriseId}:function:{function}");

        var key = $"reports.alert:{alertId}";
        (await Count($"notify.inbox_item where user_id = '{enterpriseAdmin.Id}' and dedupe_key = '{key}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{subtreeHrbp.Id}' and dedupe_key = '{key}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where user_id = '{foreignAdmin.Id}' and dedupe_key = '{key}'")).ShouldBe(0);
        var body = await fx.Sql<string>($"select body from notify.inbox_item where user_id = '{enterpriseAdmin.Id}' and dedupe_key = '{key}'");
        body.ShouldContain("80");
        body.ShouldContain("85");
        body.ShouldContain(function);
        body.ShouldNotContain("Механізатор0");

        var admin = fx.ClientFor(enterpriseAdmin);
        var hrbp = fx.ClientFor(subtreeHrbp);
        var card = await admin.GetJson($"{AlertsApi}/{alertId}");
        card["subject"]!["kind"]!.GetValue<string>().ShouldBe("enterprise");
        card["function"]!.GetValue<string>().ShouldBe(function);
        (await (await hrbp.Get($"{AlertsApi}/{alertId}")).Code()).ShouldBe("hr_alert_not_found");
        (await (await hrbp.Post($"{AlertsApi}/{alertId}/acknowledge", new { })).Code()).ShouldBe("hr_alert_not_found");
        (await hrbp.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldNotContain(key);
        (await admin.GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldContain(key);
        var conflict = await admin.Post($"{AlertsApi}/{alertId}/acknowledge", new { version = card["version"]!.GetValue<uint>() + 1000 });
        (await conflict.Code()).ShouldBe("hr_alert_version_conflict");

        // Правило вимкнено → закрито з rule_disabled.
        await Set("reports.alert.disabled", "staffing-critical");
        await Alerts();
        (await fx.Sql<string>($"select status || ':' || closed_reason from reports.metric_alert where id = '{alertId}'")).ShouldBe("closed:rule_disabled");
        (await Count($"notify.inbox_item where dedupe_key = '{key}' and read_at is null")).ShouldBe(0);
    }

    [Fact]
    public async Task Toggles_off_hide_compensation_and_alert_endpoints_with_404()
    {
        var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.All, null));
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        (await admin.Get(AlertsApi)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await cnb.Get($"{Comp}/salary-ranges")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Toggle("comp.salary", false);
        await Toggle("reports.alerts", false);
        try
        {
            (await cnb.Get($"{Comp}/salary-ranges")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await cnb.Get($"{Comp}/salary/stats?cut=position&enterpriseId={Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await admin.Get(AlertsApi)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await admin.Get($"{AlertsApi}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            await Run<IReportsJobs>(async j => (await j.RunAlerts()).ShouldBe(0));
            await Run<ICompensationJobs>(async j => (await j.RunSalarySnapshot()).ShouldBe(0));
        }
        finally
        {
            await Toggle("comp.salary", true);
            await Toggle("reports.alerts", true);
        }
    }
}
