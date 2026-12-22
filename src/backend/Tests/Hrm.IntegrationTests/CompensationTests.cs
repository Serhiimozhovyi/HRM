using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;
using Hrm.Platform.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// HR-метрики, PR 2 «Оклади й алерти» (TDD hr-metrics-payroll, «Перевірка → Інтеграційні»): імпорт діапазонів (файл, пробний запуск, захист від масової
/// заміни, журнал за областю), заглушка лише за конфігурацією, статистика окладів (дозволи, приховування, журнал доступу, одна особа — один оклад), список
/// «нижче діапазону» (область, журнал доступу fail-closed), перерахунок відповідності діапазону (лише змінені ключі, той самий результат), алерти
/// (відкриття, дедуплікація, «узято до відома», закриття, вимкнене правило, місяць без окладів), адресати (рівень підприємства; алерт окладів — лише з
/// comp.salary.read), вхідні й повідомлення без сум і ПІБ, тогли.
/// Тести ділять БД, тому працюють на «машині часу»: фіксований годинник <see cref="Now"/> (2017-06-15), власні місяці 2017 року знімків окладів і Reports
/// (закриття травня 2017 нікого не зачіпає) і власні підприємства. Після тесту прибираються місяці 2017 року, алерти, створені за час тесту (за id), їхні
/// повідомлення; налаштування й тогли повертаються в попередній стан (відсутній рядок — видаляється). Дані вигадані.
/// </summary>
[Collection("hrm")]
public class CompensationTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Comp = "/api/v1/compensation";
    private const string AlertsApi = "/api/v1/reports/hr-metrics/alerts";

    /// <summary>10:30 за Києвом 2017-06-15: поточний місяць знімків — червень 2017, травень у день 15 закривається (день закриття — 5).</summary>
    private static readonly DateTimeOffset Now = new(2017, 6, 15, 7, 30, 0, TimeSpan.Zero);

    private static readonly DateOnly Day = new(2017, 6, 15);
    private static readonly DateOnly June = new(2017, 6, 1);
    private static readonly DateOnly May = new(2017, 5, 1);

    /// <summary>Межі власних місяців тесту (знімки Reports будують ще й бекфіл).</summary>
    private static readonly DateOnly OwnFrom = new(2016, 12, 1), OwnTo = new(2017, 8, 1);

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
    private HashSet<Guid> _alertsWas = [];
    private WebApplicationFactory<Program> _at = null!;

    public async ValueTask InitializeAsync()
    {
        foreach (var key in Settings) _settingsWas[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        foreach (var key in Toggles) _togglesWas[key] = await fx.Sql<string?>($"select enabled::text as \"Value\" from settings.feature_toggle where key = '{key}'");
        _alertsWas = (await fx.Sql<string?>("select string_agg(id::text, ',') from reports.metric_alert") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();
        await Set("reports.backfill-months", "2");
        await Set("platform.analytics-month-close-day", "5");
        await Set("platform.analytics-min-group", "5");
        await Set("comp.delete-max-percent", "20");
        await Set("reports.critical-functions", "");
        await Set("reports.alert.disabled", "");
        await Set("reports.alert.staffing-min-pct", "85");
        await Set("reports.alert.staffing-min-rate", "5");
        foreach (var key in Toggles) await Toggle(key, true);
        _at = At(Now);
    }

    public async ValueTask DisposeAsync()
    {
        await _at.DisposeAsync();
        // Алерти, створені за час тесту (за id), і їхні повідомлення: інакше вони лишались би у вхідних кадровиків з областю «все» інших тестів.
        var created = await NewAlerts();
        foreach (var chunk in created.Chunk(200))
        {
            var keys = string.Join(",", chunk.Select(id => $"'reports.alert:{id}'"));
            var ids = string.Join(",", chunk.Select(id => $"'{id}'"));
            await fx.Exec($"delete from notify.inbox_item where dedupe_key in ({keys})");
            await fx.Exec($"delete from notify.email_outbox where dedupe_key in ({keys})");
            await fx.Exec($"delete from reports.metric_alert where id in ({ids})");
        }
        // Власні місяці 2017 року: знімок окладів (і закритий травень) та знімки Reports.
        var range = $"month between '{OwnFrom:yyyy-MM-dd}' and '{OwnTo:yyyy-MM-dd}'";
        await fx.Exec($"delete from comp.salary_month where {range}");
        await fx.Exec(string.Join("; ", new[] { "employment_month", "staffing_month", "vacancy_month", "military_month", "department_month", "position_month", "enterprise_month", "snapshot_run" }
            .Select(t => $"delete from reports.{t} where {range}")));
        foreach (var e in _enterprises) await fx.Exec($"delete from comp.salary_month where enterprise_id = '{e}'");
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

    private async Task<List<Guid>> NewAlerts() =>
        (await fx.Sql<string?>("select string_agg(id::text, ',') from reports.metric_alert") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).Where(id => !_alertsWas.Contains(id)).ToList();

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    private ApiClient Client(TestUser user) => HrmFixture.ClientOn(_at, user);

    private async Task<ApiClient> NewClient(string role, ScopeKind scope, Guid? root) => Client(await fx.CreateUser(role, scope, root));

    private static DateOnly Ago(int days) => Day.AddDays(-days);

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

    private static object Range(string positionExtRef, decimal min, decimal max, string validFrom = "2016-01-01") =>
        new { positionExtRef, validFrom, min, max };

    private static object EnterpriseRange(string positionExtRef, string enterpriseExtRef, decimal min, decimal max, string validFrom = "2016-01-01") =>
        new { positionExtRef, enterpriseExtRef, validFrom, min, max };

    private static Task<HttpResponseMessage> Import(ApiClient client, string source, byte[] file, string query = "") =>
        client.PostUpload($"{Comp}/salary-ranges/imports?source={Uri.EscapeDataString(source)}{query}", file, "ranges.json", "application/json");

    private Task Run<T>(Func<T, Task> job) where T : notnull => Run(_at, job);

    private static async Task Run<T>(WebApplicationFactory<Program> factory, Func<T, Task> job) where T : notnull
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await job(scope.ServiceProvider.GetRequiredService<T>());
    }

    private Task SalarySnapshot(WebApplicationFactory<Program>? at = null) => Run<ICompensationJobs>(at ?? _at, j => j.RunSalarySnapshot());

    /// <summary>Нічний знімок Reports (повтор, поки замок зайнятий), далі — алерти й доставка подій.</summary>
    private async Task SnapshotAndAlerts(WebApplicationFactory<Program>? at = null)
    {
        for (var i = 0; i < 120; i++)
        {
            await using var scope = (at ?? _at).Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot() >= 0) break;
            await Task.Delay(500);
        }
        await Alerts(at);
    }

    /// <summary>
    /// Оцінка алертів і доставка подій хостом із тим самим годинником: обробник <c>reports.snapshot-built</c> з реальним годинником оцінив би правила за
    /// реальним поточним місяцем (події знімків інших тестів) і закрив би алерти 2017 року. Події з реальним часом наступної спроби цей хост не бере.
    /// </summary>
    private async Task Alerts(WebApplicationFactory<Program>? at = null)
    {
        await Run<IReportsJobs>(at ?? _at, j => j.RunAlerts());
        await DispatchOn(at ?? _at);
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
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));

        // Пробний запуск: звіт, рядок журналу з dryRun, діапазонів немає.
        // Рядок зі «зсунутими» колонками: на місці коду посади — сума; у звіт і журнал вона не потрапляє (ключ порожній).
        var file = Json(Range(p1.ExtRef, 10000, 15000), Range(p2.ExtRef, 12000, 18000), Range("НЕМАЄ", 1, 2), Range(p1.ExtRef, 20000, 10000, "2021-01-01"),
            Range("25000", 1, 2));
        var dry = await cnb.Read<JsonNode>(await Import(cnb, org.Source, file, "&dryRun=true"));
        dry["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        dry["inserted"]!.GetValue<int>().ShouldBe(2);
        dry["rejected"]!.GetValue<int>().ShouldBe(3);
        var dryErrors = dry["errors"]!.AsArray();
        dryErrors.Select(e => e!["code"]!.GetValue<string>()).Order().ShouldBe(["position_not_found", "position_not_found", "range_order"]);
        dryErrors.Single(e => e!["row"]!.GetValue<int>() == 3)!["extRef"]!.GetValue<string>().ShouldBe("НЕМАЄ");
        dryErrors.Single(e => e!["row"]!.GetValue<int>() == 5)!["extRef"]!.GetValue<string>().ShouldBe("");
        dry.ToJsonString().ShouldNotContain("20000");
        dry.ToJsonString().ShouldNotContain("25000");
        (await Count($"comp.import_run where source = '{org.Source}' and errors::text like '%25000%'")).ShouldBe(0);
        (await Count($"comp.salary_range where source = '{org.Source}'")).ShouldBe(0);
        (await Count($"comp.import_run where source = '{org.Source}' and dry_run")).ShouldBe(1);

        // Застосування файлу з помилками рядків: нічого не змінено, але спроба лишається в журналі (Q-362).
        (await cnb.Read<JsonNode>(await Import(cnb, org.Source, file)))["applied"]!.GetValue<bool>().ShouldBeFalse();
        (await Count($"comp.salary_range where source = '{org.Source}'")).ShouldBe(0);

        var real = await cnb.Read<JsonNode>(await Import(cnb, org.Source, Json(Range(p1.ExtRef, 10000, 15000), Range(p2.ExtRef, 12000, 18000))));
        (real["applied"]!.GetValue<bool>(), real["inserted"]!.GetValue<int>()).ShouldBe((true, 2));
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
        imports["items"]!.AsArray().Where(i => i!["source"]!.GetValue<string>() == org.Source).Select(i => i!["applied"]!.GetValue<bool>()).ShouldBe([true, true, false, false]);

        var template = await cnb.Get($"{Comp}/salary-ranges/imports/template");
        template.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await template.Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(0);
        (template.Headers.CacheControl?.NoStore).ShouldBe(true);

        // Не той формат, область підрозділу — відмова.
        (await (await cnb.PostUpload($"{Comp}/salary-ranges/imports?source={org.Source}", "x"u8.ToArray(), "ranges.csv")).Code()).ShouldBe("comp_import_bad_file");
        var subtree = Client(await fx.CreateUser("cnb", ScopeKind.Subtree, d.Id));
        (await Import(subtree, org.Source, smaller)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var hm = Client(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, d.Id));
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

        // Migrator hosted-сервісів не запускає, тож перевіряє сам LoadStubRanges: заглушка без AllowStub чи поза Local, CI, Testing — виняток, діапазонів немає.
        foreach (var (allow, environment) in new[] { ("false", "Testing"), ("true", "Production") })
        {
            var refused = fx.BuildMigrator(new Dictionary<string, string?>
            {
                ["Compensation:Adapter"] = "stub", ["Compensation:AllowStub"] = allow, ["Compensation:Source"] = org.Source
            }, environment);
            await using (var scope = refused.CreateAsyncScope())
                (await Should.ThrowAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<ICompensationJobs>().LoadStubRanges()))
                    .Message.ShouldContain("stub");
            if (refused is IAsyncDisposable d) await d.DisposeAsync();
        }
        (await Count($"comp.salary_range where source = '{org.Source}'")).ShouldBe(0);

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
        var since = Ago(200);
        var people = new List<Hrm.Modules.Org.Domain.Person>();
        for (var i = 0; i < 7; i++)
        {
            people.Add(await org.Person($"Статистичний{i}", "Тест"));
            await org.Employ(people[^1], ub, since, salary: 10000m + i * 1000m + 37m);
        }
        // Сумісництво тієї самої особи на тій самій посаді (0,5 ставки, інший оклад): у клітинці одна особа — один оклад (відносини з більшою ставкою).
        var ub2 = await org.Unit(d, big, 10);
        await org.Employ(people[0], ub2, since, fte: 0.5m, salary: 50000m);
        for (var i = 0; i < 4; i++) await org.Employ(await org.Person($"Малий{i}", "Тест"), us, since, salary: 20000m + i * 1000m);
        await SalarySnapshot();
        (await Count($"comp.salary_month where month = '{June:yyyy-MM-dd}' and position_id = '{big.Id}'")).ShouldBe(8, "у знімку — усі відносини");

        var cnbUser = await fx.CreateUser("cnb", ScopeKind.All, null);
        var cnb = Client(cnbUser);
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

        // Відсутнє підприємство — 404 і для області «все» (як для чужого).
        (await (await cnb.Get($"{Comp}/salary/stats?cut=position&enterpriseId={Guid.NewGuid()}")).Code()).ShouldBe("comp_enterprise_not_found");
        (await (await cnb.Get($"{Comp}/salary/stats?cut=position")).Code()).ShouldBe("comp_salary_stats_invalid");
        (await (await cnb.Get($"{Comp}/salary/stats?cut=department&enterpriseId={org.EnterpriseId}")).Code()).ShouldBe("comp_salary_stats_invalid");
        (await (await cnb.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}&asOf=2999-01")).Code()).ShouldBe("comp_salary_stats_invalid");

        // hiring_manager з org.salary.read і hrbp — 403; C&B з областю іншого підприємства — 404 (як відсутнє).
        var hm = Client(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, d.Id));
        (await hm.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var hrbp = Client(await fx.CreateUser("hrbp", ScopeKind.All, null));
        (await hrbp.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await using var other = await NewOrg();
        var otherRoot = await other.Dept("Інше підприємство");
        var foreign = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, otherRoot.Id));
        (await (await foreign.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).Code()).ShouldBe("comp_enterprise_not_found");
        var own = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, d.Id));
        (await own.Get($"{Comp}/salary/stats?cut=position&enterpriseId={org.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Журнал доступу недоступний — 503 без даних.
        using var failing = _at.WithWebHostBuilder(bld => bld.ConfigureTestServices(services =>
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
        var since = Ago(300);
        var low1 = await org.Employ(await org.Person("Низький", "Перший"), u, since, salary: 9300m);
        var low2 = await org.Employ(await org.Person("Низький", "Другий"), u, since, salary: 11700m);
        await org.Employ(await org.Person("Високий", "Третій"), u, since, salary: 13100m);
        var cnbUser = await fx.CreateUser("cnb", ScopeKind.Subtree, root.Id);
        var admin = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        await SalarySnapshot();
        await admin.Read<JsonNode>(await Import(admin, org.Source, Json(Range(p.ExtRef, 12000, 18000))));
        return new BelowWorld(org, root, d, p, [low1, low2], cnbUser);
    }

    [Fact]
    public async Task Below_range_list_is_scoped_logged_before_the_answer_and_fails_closed()
    {
        var w = await Below();
        await using var _ = w.Org;
        var cnb = Client(w.Cnb);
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
        var hrbp = Client(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id));
        (await hrbp.Get($"{Comp}/salary/below-range?departmentId={w.Root.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var failing = _at.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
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
        // reports.alert.pay сам по собі окладів не відкриває: адресат і глядач алерту окладів має ще comp.salary.read з областю підрозділу.
        var payOnly = await fx.CreateUser(await fx.CreateRole(ReportsPermissionCodes.AlertPay), ScopeKind.Subtree, w.Root.Id);
        var payAndRead = await fx.CreateUser(await fx.CreateRole(ReportsPermissionCodes.AlertPay, CompensationPermissionCodes.SalaryRead), ScopeKind.Subtree, w.Root.Id);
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

        (await Count($"notify.inbox_item where user_id = '{payOnly.Id}' and dedupe_key = '{key}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where user_id = '{payAndRead.Id}' and dedupe_key = '{key}'")).ShouldBe(1);
        (await (await Client(payOnly).Get($"{AlertsApi}/{alertId}")).Code()).ShouldBe("hr_alert_not_found");
        (await Client(payOnly).GetJson($"{AlertsApi}?status=all")).ToJsonString().ShouldNotContain(alertId.ToString());
        (await Client(payOnly).GetJson("/api/v1/manager/inbox")).ToJsonString().ShouldNotContain(key);
        (await Client(payAndRead).GetJson($"{AlertsApi}/{alertId}"))["code"]!.GetValue<string>().ShouldBe("below-salary-range");

        // Повторна оцінка — без дублів і нових повідомлень.
        await Alerts();
        (await Count($"reports.metric_alert where code = 'below-salary-range' and department_id = '{w.Dept.Id}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.Cnb.Id}' and dedupe_key = '{key}'")).ShouldBe(1);

        // Видимість: cnb з піддеревом бачить; hrbp (reports.alert.read) алерту окладів не бачить.
        var cnb = Client(w.Cnb);
        var list = await cnb.GetJson($"{AlertsApi}?code=below-salary-range&departmentId={w.Dept.Id}");
        var dto = list["items"]!.AsArray().ShouldHaveSingleItem()!;
        dto["subject"]!["label"]!.GetValue<string>().ShouldBe("Компенсації Нижче");
        dto["value"]!.GetValue<decimal>().ShouldBe(2m);
        dto["link"]!.GetValue<string>().ShouldBe($"/reports/hr-metrics/alerts/{alertId}");
        dto["canAcknowledge"]!.GetValue<bool>().ShouldBeTrue();
        var hrbp = Client(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Root.Id));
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
        var admin = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        await admin.Read<JsonNode>(await Import(admin, w.Org.Source, Json(Range(w.Position.ExtRef, 5000, 9000)), "&confirmDeletes=true"));
        await Run<IReportsJobs>(j => j.RunAlerts());
        // Подію закриття доставляє хост із записувачем реального часу: адресати прибраних повідомлень отримують inboxChanged.
        var realtime = new RecordingRealtime();
        await using (var recorded = _at.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
                     {
                         services.RemoveAll<IRealtimePublisher>();
                         services.AddSingleton<IRealtimePublisher>(realtime);
                     })))
            await DispatchOn(recorded);
        (await fx.Sql<string>($"select status || ':' || closed_reason from reports.metric_alert where id = '{alertId}'")).ShouldBe("closed:condition_cleared");
        (await Count($"notify.inbox_item where dedupe_key = '{key}'")).ShouldBe(0);
        realtime.Messages.ShouldContain(m => m.UserId == w.Cnb.Id && m.Method == "inboxChanged");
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
        var since = Ago(300);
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

        var admin = Client(enterpriseAdmin);
        var hrbp = Client(subtreeHrbp);
        var card = await admin.GetJson($"{AlertsApi}/{alertId}");
        card["subject"]!["kind"]!.GetValue<string>().ShouldBe("enterprise");
        card["function"]!.GetValue<string>().ShouldBe(function);
        // Є назва функції — показуємо її, а не код (Q-174).
        await fx.Exec($"update org.position set function_name = 'Вигадана {function}' where id = '{p.Id}'");
        (await admin.GetJson($"{AlertsApi}/{alertId}"))["function"]!.GetValue<string>().ShouldBe($"Вигадана {function}");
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

    /// <summary>
    /// M1: «даних окладів немає» — не «умова зникла». (1) Новий місяць: Reports уже перебудував липень (нічний прохід чи подія імпорту Org), а знімка окладів
    /// липня ще немає — алерт окладів не закривається. (2) Перебудова місяця окладів пише відповідність діапазону в тій самій транзакції: рядків місяця без
    /// <c>below_range</c> ніхто не бачить, навіть до нічного перерахунку.
    /// </summary>
    [Fact]
    public async Task Below_range_alert_survives_a_month_without_salary_rows_and_a_rebuild_carries_ranges_in_its_own_transaction()
    {
        var w = await Below();
        await using var _ = w.Org;
        await SnapshotAndAlerts();
        var alertId = await fx.Sql<Guid>(
            $"select id from reports.metric_alert where code = 'below-salary-range' and department_id = '{w.Dept.Id}' and status = 'open'");

        // (1) 1 липня, 03:00 за Києвом: знімок Reports липня є, знімка окладів липня ще немає.
        var july = new DateOnly(2017, 7, 1);
        await using (var at = At(new DateTimeOffset(2017, 7, 1, 0, 0, 0, TimeSpan.Zero)))
        {
            await SnapshotAndAlerts(at);
            (await Count($"comp.salary_month where month = '{july:yyyy-MM-dd}'")).ShouldBe(0);
            (await fx.Sql<string>($"select status from reports.metric_alert where id = '{alertId}'")).ShouldBe("open", "місяць без окладів не закриває алертів");

            // Знімок окладів липня з'явився — алерт триває вже за липень.
            await SalarySnapshot(at);
            await Alerts(at);
            (await fx.Sql<string>($"select status || ':' || to_char(month, 'YYYY-MM') from reports.metric_alert where id = '{alertId}'")).ShouldBe("open:2017-07");
            (await Count($"reports.metric_alert where code = 'below-salary-range' and department_id = '{w.Dept.Id}'")).ShouldBe(1);
        }

        // (2) Перебудова червня самим записувачем (без нічного перерахунку): рядки вже з мінімумом діапазону й ознакою.
        await using (var scope = _at.Services.CreateAsyncScope())
        {
            var writerType = typeof(Hrm.Modules.Compensation.Domain.SalaryMonth).Assembly
                .GetType("Hrm.Modules.Compensation.Infrastructure.CompBulkWriter", throwOnError: true)!;
            var writer = scope.ServiceProvider.GetRequiredService(writerType);
            var rows = await fx.Sql<string>(
                $"select string_agg(employment_id || '|' || person_id || '|' || department_id || '|' || enterprise_id || '|' || position_id || '|' || fte || '|' || salary_full_rate, ';') " +
                $"from comp.salary_month where month = '{June:yyyy-MM-dd}' and enterprise_id = '{w.Org.EnterpriseId}'");
            var fresh = rows.Split(';').Select(r => r.Split('|')).Select(c => new Hrm.Modules.Compensation.Domain.SalaryMonth
            {
                Month = June, EmploymentId = Guid.Parse(c[0]), PersonId = Guid.Parse(c[1]), DepartmentId = Guid.Parse(c[2]), EnterpriseId = Guid.Parse(c[3]),
                PositionId = Guid.Parse(c[4]), Fte = decimal.Parse(c[5], System.Globalization.CultureInfo.InvariantCulture),
                SalaryFullRate = decimal.Parse(c[6], System.Globalization.CultureInfo.InvariantCulture), BuiltAt = Now
            }).ToList();
            fresh.Count.ShouldBe(3);
            fresh.ShouldAllBe(r => r.RangeMin == null && !r.BelowRange);
            await (Task)writerType.GetMethod("ReplaceMonth")!.Invoke(writer, [June, fresh, CancellationToken.None])!;
        }
        (await Count($"comp.salary_month where month = '{June:yyyy-MM-dd}' and enterprise_id = '{w.Org.EnterpriseId}' and below_range and range_min = 12000")).ShouldBe(2);
        (await Count($"comp.salary_month where month = '{June:yyyy-MM-dd}' and enterprise_id = '{w.Org.EnterpriseId}' and range_min is null")).ShouldBe(0);
    }

    /// <summary>Еталон — попередня формула (корельований підзапит на рядок): кількість рядків підприємства, де збережене значення від неї відрізняється.</summary>
    private Task<int> Mismatches(Guid enterpriseId, Guid? positionId = null)
    {
        var position = positionId is null ? "" : $"and s.position_id = '{positionId}'";
        return Count($"""
            comp.salary_month s
            cross join lateral (
                select (select r.min from comp.salary_range r
                        where r.replaced_at is null and r.position_id = s.position_id
                          and (r.enterprise_id = s.enterprise_id or r.enterprise_id is null)
                          and r.valid_from <= (s.month + interval '1 month' - interval '1 day')::date
                        order by (r.enterprise_id is null), r.valid_from desc
                        limit 1) as min) ref
            where s.enterprise_id = '{enterpriseId}' {position}
              and (s.range_min is distinct from ref.min or s.below_range <> coalesce(s.salary_full_rate < ref.min, false))
            """);
    }

    /// <summary>
    /// M2: імпорт перераховує відповідність лише для змінених ключів (посада, підприємство) — рядки інших посад не чіпає, — а нічний прохід перераховує набором
    /// усе. Результат той самий, що й у попередньої формули: діапазон підприємства раніше за загальний, найпізніша дата початку не пізніше кінця місяця.
    /// </summary>
    [Fact]
    public async Task Import_recomputes_only_touched_keys_and_matches_the_reference_formula()
    {
        await using var org = await NewOrg();
        var d = await org.Dept("Компенсації Перерахунок");
        var p = await org.Position("Агроном");
        var q = await org.Position("Водій");
        var r = await org.Position("Охоронець");
        var since = Ago(400);
        foreach (var (salary, i) in new[] { 9000m, 11000m, 14000m }.Select((x, i) => (x, i)))
            await org.Employ(await org.Person($"Агроном{i}", "Тест"), await org.Unit(d, p, 1), since, salary: salary);
        await org.Employ(await org.Person("Водій", "Тест"), await org.Unit(d, q, 1), since, salary: 7000m);
        await org.Employ(await org.Person("Охоронець", "Тест"), await org.Unit(d, r, 1), since, salary: 6000m);
        await SalarySnapshot();
        (await Count($"comp.salary_month where enterprise_id = '{org.EnterpriseId}' and month in ('{May:yyyy-MM-dd}', '{June:yyyy-MM-dd}')")).ShouldBe(10);

        // Чужий ключ (посада r) — навмисно зіпсоване значення: імпорт діапазонів p і q його не торкається.
        await fx.Exec($"update comp.salary_month set range_min = 1 where enterprise_id = '{org.EnterpriseId}' and position_id = '{r.Id}'");

        var admin = await NewClient("cnb", ScopeKind.All, null);
        await admin.Read<JsonNode>(await Import(admin, org.Source, Json(
            Range(p.ExtRef, 10000, 20000, "2016-01-01"),
            EnterpriseRange(p.ExtRef, "E", 12000, 20000, "2017-06-01"),
            Range(q.ExtRef, 8000, 9000, "2016-01-01"),
            Range(q.ExtRef, 6500, 9000, "2017-07-01"))));

        // Травень: діапазон підприємства ще не діє — загальний 10 000; червень — підприємства 12 000. q: діапазон з липня ще не діє.
        (await Count($"comp.salary_month where month = '{May:yyyy-MM-dd}' and position_id = '{p.Id}' and range_min = 10000 and below_range")).ShouldBe(1);
        (await Count($"comp.salary_month where month = '{June:yyyy-MM-dd}' and position_id = '{p.Id}' and range_min = 12000 and below_range")).ShouldBe(2);
        (await Count($"comp.salary_month where position_id = '{q.Id}' and range_min = 8000 and below_range")).ShouldBe(2);
        (await Mismatches(org.EnterpriseId, p.Id)).ShouldBe(0);
        (await Mismatches(org.EnterpriseId, q.Id)).ShouldBe(0);
        (await Count($"comp.salary_month where position_id = '{r.Id}' and range_min = 1")).ShouldBe(2, "рядки незмінених ключів імпорт не перераховує");

        // Нічний прохід — набором для всіх місяців, зокрема закритого травня: той самий результат, що й еталон.
        await SalarySnapshot();
        (await fx.Sql<bool>($"select bool_and(closed) from comp.salary_month where month = '{May:yyyy-MM-dd}' and enterprise_id = '{org.EnterpriseId}'")).ShouldBeTrue();
        (await Mismatches(org.EnterpriseId)).ShouldBe(0);
        (await Count($"comp.salary_month where position_id = '{r.Id}' and range_min is null and not below_range")).ShouldBe(2);
    }

    /// <summary>
    /// Q-173: діапазон грейду діє лише для посад цього грейду, які не мають свого; діапазон посади завжди важливіший, навіть якщо він загальний, а
    /// діапазон грейду — підприємства. Прибрали діапазони — ознака зникає.
    /// </summary>
    [Fact]
    public async Task A_grade_range_applies_only_to_positions_without_their_own_range()
    {
        await using var org = await NewOrg();
        var d = await org.Dept("Компенсації Грейд");
        var own = await org.Position("Агроном");
        var graded = await org.Position("Водій");
        var plain = await org.Position("Охоронець");
        await fx.Exec($"update org.position set grade = 'g4' where id in ('{own.Id}', '{graded.Id}')");
        foreach (var (p, salary) in new[] { (own, 9000m), (graded, 9000m), (plain, 9000m) })
            await org.Employ(await org.Person($"Грейд{p.Name}", "Тест"), await org.Unit(d, p, 1), Ago(400), salary: salary);
        await SalarySnapshot();

        object Grade(decimal min) => new { grade = "G4", enterpriseExtRef = "E", validFrom = "2016-01-01", min, max = 20000m };
        var admin = await NewClient("cnb", ScopeKind.All, null);
        await admin.Read<JsonNode>(await Import(admin, org.Source, Json(Range(own.ExtRef, 8000, 20000, "2016-01-01"), Grade(10000))));
        Task<string> State(Guid position) =>
            fx.Sql<string>($"select coalesce(range_min::int::text, '-') || ':' || below_range from comp.salary_month where month = '{June:yyyy-MM-dd}' and position_id = '{position}'");
        (await State(own.Id)).ShouldBe("8000:false");
        (await State(graded.Id)).ShouldBe("10000:true");
        (await State(plain.Id)).ShouldBe("-:false");

        // Нічний прохід дає те саме; новий мінімум грейду торкається лише посад без свого діапазону.
        await SalarySnapshot();
        (await State(graded.Id)).ShouldBe("10000:true");
        await admin.Read<JsonNode>(await Import(admin, org.Source, Json(Range(own.ExtRef, 8000, 20000, "2016-01-01"), Grade(8500))));
        (await State(own.Id)).ShouldBe("8000:false");
        (await State(graded.Id)).ShouldBe("8500:false");
    }

    /// <summary>Журнал імпортів: область «підприємство» бачить лише імпорти своїх підприємств; область «все» — усі.</summary>
    [Fact]
    public async Task Import_journal_is_limited_to_the_viewers_enterprises()
    {
        await using var mine = await NewOrg();
        var root = await mine.Dept("Компенсації Журнал");
        var p = await mine.Position("Агроном");
        await using var other = await NewOrg();
        var otherRoot = await other.Dept("Компенсації Журнал Інше");
        var q = await other.Position("Агроном");

        var local = await NewClient("cnb", ScopeKind.Enterprise, root.Id);
        var foreign = await NewClient("cnb", ScopeKind.Enterprise, otherRoot.Id);
        var all = await NewClient("cnb", ScopeKind.All, null);
        var own = await local.Read<JsonNode>(await Import(local, mine.Source, Json(EnterpriseRange(p.ExtRef, "E", 10000, 15000))));
        var global = await all.Read<JsonNode>(await Import(all, other.Source, Json(Range(q.ExtRef, 10000, 15000))));
        var foreignRun = await foreign.Read<JsonNode>(await Import(foreign, other.Source, Json(EnterpriseRange(q.ExtRef, "E", 11000, 15000)), "&dryRun=true"));
        (await fx.Sql<string>($"select array_to_string(enterprise_ids, ',') from comp.import_run where id = '{own["importId"]!.GetValue<Guid>()}'")).ShouldBe(mine.EnterpriseId.ToString());
        (await fx.Sql<string?>($"select array_to_string(enterprise_ids, ',') from comp.import_run where id = '{global["importId"]!.GetValue<Guid>()}'")).ShouldBeNull();

        async Task<List<Guid>> Journal(ApiClient client) =>
            (await client.GetJson($"{Comp}/salary-ranges/imports?limit=200"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();
        var ids = new[] { own, global, foreignRun }.Select(x => x["importId"]!.GetValue<Guid>()).ToArray();
        (await Journal(local)).Intersect(ids).ShouldBe([ids[0]]);
        (await Journal(foreign)).Intersect(ids).ShouldBe([ids[2]]);
        (await Journal(all)).Intersect(ids).Order().ShouldBe(ids.Order());
    }

    [Fact]
    public async Task Toggles_off_hide_compensation_and_alert_endpoints_with_404()
    {
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        var admin = Client(await fx.CreateUser("hr_admin", ScopeKind.All, null));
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

    private static async Task DispatchOn(WebApplicationFactory<Program> factory)
    {
        for (var i = 0; i < 50; i++)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<Hrm.Platform.Messaging.OutboxDispatcher>().DispatchBatch(CancellationToken.None);
            if (count < Hrm.Platform.Messaging.OutboxDispatcher.BatchSize) break;
        }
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
}
