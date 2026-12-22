using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;

namespace Hrm.IntegrationTests;

/// <summary>
/// Контроль ФОП (TDD payroll-control): завантаження файлу (помилки, пробний запуск, заміна частини, захист від масового зникнення рядків), відхилення з
/// чинниками й прихованими малими групами, області й ролі, журнал доступу fail-closed, звіт (версії, чернетка прихована від фінансів, публікація),
/// AI-аналіз через агента, алерт «ФОП вище бюджету», ретенція, тогли. Годинник — 2017-06-15, останній завершений місяць — травень 2017; підприємства свої.
/// Суми й люди вигадані.
/// </summary>
[Collection("hrm")]
public class PayrollControlTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/compensation/payroll";
    private const string AlertsApi = "/api/v1/reports/hr-metrics/alerts";
    private const string TaskType = "compensation.payroll-analysis";
    private const string Month = "2017-05";

    private static readonly DateTimeOffset Now = new(2017, 6, 15, 7, 30, 0, TimeSpan.Zero);

    private static readonly string[] Settings =
    [
        "platform.analytics-min-group", "comp.delete-max-percent", "reports.alert.disabled", "reports.alert.department-depth", "reports.alert.payroll-over-pct",
        "comp.salary-retention-months", "reports.backfill-months"
    ];

    private static readonly string[] Toggles = ["comp", "comp.salary", "comp.payroll", "comp.payroll-ai", "reports", "reports.hr-metrics", "reports.alerts", "ai.tasks"];
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, string?> _settingsWas = [];
    private readonly Dictionary<string, string?> _togglesWas = [];
    private readonly List<OrgData> _orgs = [];
    private HashSet<Guid> _alertsWas = [];
    private WebApplicationFactory<Program> _at = null!;

    public async ValueTask InitializeAsync()
    {
        foreach (var key in Settings) _settingsWas[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        foreach (var key in Toggles) _togglesWas[key] = await fx.Sql<string?>($"select enabled::text as \"Value\" from settings.feature_toggle where key = '{key}'");
        _alertsWas = await Alerts();
        await Set("platform.analytics-min-group", "5");
        await Set("comp.delete-max-percent", "20");
        await Set("reports.alert.disabled", "");
        await Set("reports.alert.department-depth", "1");
        await Set("reports.alert.payroll-over-pct", "0");
        await Set("reports.backfill-months", "2");
        foreach (var key in Toggles) await Toggle(key, true);
        _at = At(Now);
    }

    public async ValueTask DisposeAsync()
    {
        await _at.DisposeAsync();
        foreach (var id in (await Alerts()).Except(_alertsWas))
        {
            await fx.Exec($"delete from notify.inbox_item where dedupe_key = 'reports.alert:{id}'");
            await fx.Exec($"delete from notify.email_outbox where dedupe_key = 'reports.alert:{id}'");
            await fx.Exec($"delete from reports.metric_alert where id = '{id}'");
        }
        // Власні місяці 2017 року знімків Reports (оцінка алертів потребує знімка поточного місяця).
        await fx.Exec(string.Join("; ", new[] { "employment_month", "staffing_month", "vacancy_month", "military_month", "department_month", "position_month", "enterprise_month", "snapshot_run" }
            .Select(t => $"delete from reports.{t} where month between '2016-12-01' and '2017-08-01'")));
        foreach (var org in _orgs)
        {
            await fx.Exec($"delete from comp.payroll_line where enterprise_id = '{org.EnterpriseId}'");
            await fx.Exec($"delete from comp.payroll_report where enterprise_id = '{org.EnterpriseId}'");
            await fx.Exec($"delete from comp.payroll_import where source = '{org.Source}'");
            await fx.Exec($"delete from comp.salary_month where enterprise_id = '{org.EnterpriseId}'");
            await org.DisposeAsync();
        }
        foreach (var (key, value) in _settingsWas)
            if (value is null) await fx.Exec($"delete from settings.setting where key = '{key}'");
            else await Set(key, value);
        foreach (var (key, value) in _togglesWas)
            if (value is null) await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    // ---------------- Дані ----------------

    private sealed record World(OrgData Org, Department Root, Department Field, Department Farm, Department Lab, Position Driver, Position Agronomist);

    /// <summary>Підприємство: корінь і три підрозділи — «Поле» (10 осіб, понад бюджет), «Ферма» (8, економія), «Лабораторія» (2 — мала група).</summary>
    private async Task<World> NewWorld()
    {
        var org = await OrgData.Create(fx);
        _orgs.Add(org);
        var root = await org.Dept("ФОП Корінь");
        return new World(org, root, await org.Dept("ФОП Поле", root), await org.Dept("ФОП Ферма", root), await org.Dept("ФОП Лабораторія", root),
            await org.Position("Водій ФОП"), await org.Position("Агроном ФОП"));
    }

    private static object Budget(string department, string? position, string article, decimal amount, decimal? rate = null, string month = Month) =>
        new { month, departmentExtRef = department, positionExtRef = position, article, amount, rate };

    private static object Accrual(string department, string? position, string article, decimal amount, int people, string month = Month) =>
        new { month, departmentExtRef = department, positionExtRef = position, article, amount, people };

    private static byte[] File(object[] budget, object[] accruals) => JsonSerializer.SerializeToUtf8Bytes(new { budget, accruals });

    /// <summary>Бюджет 100 000 + 80 000 + 30 000; факт 123 000 + 70 000 + 31 000.</summary>
    private static byte[] Sample(World w) => File(
        [
            Budget(w.Field.ExtRef, w.Driver.ExtRef, "salary", 100_000, 10), Budget(w.Farm.ExtRef, w.Agronomist.ExtRef, "salary", 80_000, 8),
            Budget(w.Lab.ExtRef, w.Agronomist.ExtRef, "salary", 30_000, 2)
        ],
        [
            Accrual(w.Field.ExtRef, w.Driver.ExtRef, "salary", 105_000, 10), Accrual(w.Field.ExtRef, w.Driver.ExtRef, "bonus", 18_000, 10),
            Accrual(w.Farm.ExtRef, w.Agronomist.ExtRef, "salary", 70_000, 8), Accrual(w.Lab.ExtRef, w.Agronomist.ExtRef, "salary", 31_000, 2)
        ]);

    private static Task<HttpResponseMessage> Import(ApiClient client, World w, byte[] file, string query = "") =>
        client.PostUpload($"{Api}/imports?source={Uri.EscapeDataString(w.Org.Source)}{query}", file, "payroll.json", "application/json");

    private async Task<World> Loaded()
    {
        var w = await NewWorld();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        (await cnb.Read<JsonNode>(await Import(cnb, w, Sample(w))))["applied"]!.GetValue<bool>().ShouldBeTrue();
        return w;
    }

    // ---------------- Завантаження ----------------

    [Fact]
    public async Task Import_applies_nothing_on_row_errors_replaces_its_part_and_asks_before_losing_rows()
    {
        var w = await NewWorld();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        var lines = $"comp.payroll_line where enterprise_id = '{w.Org.EnterpriseId}'";

        // Помилки рядків: звіт з кодами без сум, жодного рядка не записано, запуск — у журналі.
        var bad = await cnb.Read<JsonNode>(await Import(cnb, w, File(
            [Budget(w.Field.ExtRef, null, "salary", 77_123, 1), Budget("НЕМАЄ", null, "salary", 77_124, 1), Budget(w.Field.ExtRef, null, "bonus", 77_125, 1)],
            [
                Accrual(w.Field.ExtRef, "НЕМАЄ", "salary", 77_126, 5), Accrual(w.Field.ExtRef, null, "salary", 77_127, 0), Accrual(w.Field.ExtRef, null, "щось", 77_128, 5),
                Accrual(w.Field.ExtRef, null, "salary", 77_129, 5, "2017-07"), Accrual(w.Farm.ExtRef, null, "sick", 77_130, 5), Accrual(w.Farm.ExtRef, null, "sick", 77_131, 5)
            ])));
        bad["applied"]!.GetValue<bool>().ShouldBeFalse();
        bad["errors"]!.AsArray().Select(e => $"{e!["sheet"]}:{e["row"]}:{e["code"]}").ShouldBe(
        [
            "accruals:1:position_not_found", "accruals:2:bad_people", "accruals:3:unknown_article", "accruals:4:future_month", "accruals:6:duplicate",
            "budget:2:department_not_found", "budget:3:bad_rate"
        ]);
        bad.ToJsonString().ShouldNotContain("7712");
        (await Count(lines)).ShouldBe(0);
        (await Count($"comp.payroll_import where source = '{w.Org.Source}' and not applied and rejected = 7")).ShouldBe(1);

        // Пробний запуск нічого не пише; справжній — пише.
        (await cnb.Read<JsonNode>(await Import(cnb, w, Sample(w), "&dryRun=true")))["applied"]!.GetValue<bool>().ShouldBeFalse();
        (await Count(lines)).ShouldBe(0);
        var ok = await cnb.Read<JsonNode>(await Import(cnb, w, Sample(w)));
        ok["applied"]!.GetValue<bool>().ShouldBeTrue();
        ok["budgetRows"]!.GetValue<int>().ShouldBe(3);
        ok["accrualRows"]!.GetValue<int>().ShouldBe(4);
        (await Count(lines)).ShouldBe(7);

        // Файл лише з нарахуваннями замінює нарахування місяця; бюджет лишається. Зникає 3 з 4 рядків — спершу 409.
        var smaller = File([], [Accrual(w.Field.ExtRef, w.Driver.ExtRef, "salary", 106_000, 10)]);
        var conflict = await Import(cnb, w, smaller);
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await conflict.Code()).ShouldBe("confirmation_required");
        (await Count(lines)).ShouldBe(7);
        (await cnb.Read<JsonNode>(await Import(cnb, w, smaller, "&confirmDeletes=true")))["lost"]!.GetValue<int>().ShouldBe(3);
        (await Count($"{lines} and kind = 'budget'")).ShouldBe(3);
        (await Count($"{lines} and kind = 'accrual' and amount = 106000")).ShouldBe(1);

        (await (await cnb.PostUpload($"{Api}/imports?source={w.Org.Source}", "не json"u8.ToArray(), "payroll.json")).Code()).ShouldBe("comp_import_bad_file");
        (await (await cnb.PostUpload($"{Api}/imports?source={w.Org.Source}", "a"u8.ToArray(), "payroll.csv")).Code()).ShouldBe("comp_import_bad_file");
        (await (await cnb.PostUpload($"{Api}/imports?source={Uri.EscapeDataString("Б Д")}", Sample(w), "payroll.json")).Code()).ShouldBe("comp_import_bad_source");
        (await (await cnb.Get($"{Api}/imports/template")).Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Template_filled_in_excel_is_accepted()
    {
        var w = await NewWorld();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await (await cnb.Get($"{Api}/imports/template")).Content.ReadAsByteArrayAsync()));
        var budget = book.Worksheet("budget");
        budget.Cell(2, 1).SetValue(new DateTime(2017, 5, 1));
        budget.Cell(2, 2).SetValue(w.Field.ExtRef);
        budget.Cell(2, 4).SetValue("salary");
        budget.Cell(2, 5).SetValue(100000.5);
        budget.Cell(2, 6).SetValue(10);
        var accruals = book.Worksheet("accruals");
        accruals.Cell(2, 1).SetValue("2017-05");
        accruals.Cell(2, 2).SetValue(w.Field.ExtRef);
        accruals.Cell(2, 4).SetValue("salary");
        accruals.Cell(2, 5).SetValue(-10);
        accruals.Cell(2, 6).SetValue(6);
        using var ms = new MemoryStream();
        book.SaveAs(ms);
        var report = await cnb.Read<JsonNode>(await cnb.PostUpload($"{Api}/imports?source={w.Org.Source}", ms.ToArray(), "payroll.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();
        report["applied"]!.GetValue<bool>().ShouldBeTrue();
        (await Count($"comp.payroll_line where enterprise_id = '{w.Org.EnterpriseId}' and month = '2017-05-01'")).ShouldBe(2);
    }

    // ---------------- Відхилення, області, журнал доступу ----------------

    [Fact]
    public async Task Control_explains_the_deviation_and_hides_small_groups_for_every_scope()
    {
        var w = await Loaded();
        var enterprise = w.Org.EnterpriseId;
        var local = await fx.CreateUser("finance", ScopeKind.Enterprise, w.Root.Id);
        var client = Client(local);

        var top = await client.GetJson($"{Api}/control?month={Month}&enterpriseId={enterprise}");
        top["total"]!["budget"]!.GetValue<decimal>().ShouldBe(210_000m);
        top["total"]!["fact"]!.GetValue<decimal>().ShouldBe(224_000m);
        top["total"]!["deviation"]!.GetValue<decimal>().ShouldBe(14_000m);
        top["total"]!["people"]!.GetValue<int>().ShouldBe(20);
        top["testData"]!.GetValue<bool>().ShouldBeFalse();

        // «Лабораторія» (2 особи) прихована, а з нею — найменша сусідня група: інакше її суму дало б віднімання.
        var rows = (await client.GetJson($"{Api}/control?month={Month}&departmentId={w.Root.Id}"))["rows"]!.AsArray();
        var field = rows.Single(r => r!["id"]?.GetValue<Guid>() == w.Field.Id)!;
        field["deviation"]!.GetValue<decimal>().ShouldBe(23_000m);
        field["drivers"]!.AsArray().Sum(d => d!["amount"]!.GetValue<decimal>()).ShouldBe(23_000m);
        field["drivers"]!.AsArray().Single(d => d!["code"]!.GetValue<string>() == "bonus")!["amount"]!.GetValue<decimal>().ShouldBe(18_000m);
        foreach (var hidden in new[] { w.Lab.Id, w.Farm.Id })
        {
            var row = rows.Single(r => r!["id"]?.GetValue<Guid>() == hidden)!;
            row["suppressed"]!.GetValue<bool>().ShouldBeTrue();
            row["fact"].ShouldBeNull();
            row["people"].ShouldBeNull();
        }

        // Єдиний кореневий підрозділ — зайвий рівень: таблиця підприємства одразу показує його рядки.
        top["rows"]!.ToJsonString().ShouldBe(rows.ToJsonString());

        // Той самий вузол для області «все» — ті самі числа й ті самі приховані рядки.
        var all = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        (await all.GetJson($"{Api}/control?month={Month}&departmentId={w.Root.Id}"))["rows"]!.ToJsonString().ShouldBe(rows.ToJsonString());
        var positions = (await all.GetJson($"{Api}/control?month={Month}&cut=position&enterpriseId={enterprise}"))["rows"]!.AsArray();
        positions.Select(r => r!["label"]!.GetValue<string>()).Order().ShouldBe(["Агроном ФОП", "Водій ФОП"]);

        // Перегляд сум — у журналі доступу, без самих сум.
        (await Count($"audit.access_log where user_id = '{local.Id}' and entity_type = 'comp_payroll' and entity_id = '{enterprise}'")).ShouldBe(2);

        // Журнал недоступний — 503 без сум.
        await using var failing = _at.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
            services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
        }));
        var down = await HrmFixture.ClientOn(failing, local).Get($"{Api}/control?month={Month}&enterpriseId={enterprise}");
        down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await down.Content.ReadAsStringAsync()).ShouldNotContain("224000");
    }

    [Fact]
    public async Task Access_is_limited_by_role_and_enterprise_scope()
    {
        var w = await Loaded();
        var other = await Loaded();
        var finance = Client(await fx.CreateUser("finance", ScopeKind.Enterprise, w.Root.Id));
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, w.Root.Id));

        var months = await finance.GetJson($"{Api}/months");
        months["wholeCompany"]!.GetValue<bool>().ShouldBeFalse();
        months["enterprises"]!.AsArray().ShouldHaveSingleItem()!["id"]!.GetValue<Guid>().ShouldBe(w.Org.EnterpriseId);
        months["months"]!.AsArray().ShouldHaveSingleItem()!["month"]!.GetValue<string>().ShouldBe(Month);
        // Без вузла — своє підприємство, а не вся компанія.
        (await finance.GetJson($"{Api}/control?month={Month}"))["total"]!["id"]!.GetValue<Guid>().ShouldBe(w.Org.EnterpriseId);

        // Чуже й неіснуюче — однаково.
        foreach (var query in new[] { $"enterpriseId={other.Org.EnterpriseId}", $"departmentId={other.Field.Id}", $"enterpriseId={Guid.NewGuid()}", $"departmentId={Guid.NewGuid()}", "segment=" })
        {
            var r = await finance.Get($"{Api}/control?month={Month}&{query}");
            r.StatusCode.ShouldBe(HttpStatusCode.NotFound, query);
            (await r.Code()).ShouldBe("comp_payroll_node_not_found");
        }
        foreach (var query in new[] { "month=2017", $"month={Month}&cut=person", $"month={Month}&cut=position", $"month={Month}&enterpriseId={w.Org.EnterpriseId}&departmentId={w.Field.Id}" })
            (await (await finance.Get($"{Api}/control?{query}")).Code()).ShouldBe("comp_payroll_invalid", query);

        // Чужий підрозділ у файлі — «не знайдено», чуже завантаження в журналі не видно.
        var foreign = await cnb.Read<JsonNode>(await Import(cnb, other, Sample(other)));
        foreign["applied"]!.GetValue<bool>().ShouldBeFalse();
        foreign["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).Distinct().ShouldBe(["department_not_found"]);
        (await cnb.Read<JsonNode>(await Import(cnb, w, Sample(w))))["applied"]!.GetValue<bool>().ShouldBeTrue();
        (await cnb.GetJson($"{Api}/imports"))["items"]!.AsArray().Count.ShouldBe(2, "своє завантаження і власна невдала спроба; завантаження області «все» — ні");

        // Фінанси лише читають.
        (await Import(finance, w, Sample(w))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await finance.Get($"{Api}/imports")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await finance.Post($"{Api}/reports", new { month = Month, enterpriseId = w.Org.EnterpriseId })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Ролі без права і область підрозділу — 403.
        foreach (var role in new[] { "hr_admin", "hrbp", "hiring_manager", "recruiter" })
            (await Client(await fx.CreateUser(role, ScopeKind.All, null)).Get($"{Api}/control?month={Month}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, role);
        (await Client(await fx.CreateUser("cnb", ScopeKind.Subtree, w.Root.Id)).Get($"{Api}/control?month={Month}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Client(await fx.CreateUser("finance", ScopeKind.Subtree, w.Root.Id)).Get($"{Api}/reports")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Salary_snapshot_splits_the_deviation_into_headcount_absence_and_raises()
    {
        var w = await NewWorld();
        var month = new DateOnly(2017, 5, 1);
        var people = new List<Employment>();
        // 12 людей на 14 планових ставок; шестеро довго відсутні весь травень.
        for (var i = 0; i < 12; i++)
            people.Add(await w.Org.Employ(await w.Org.Person($"ФОП{i}", "Тест"), await w.Org.Unit(w.Field, w.Driver, 1), new DateOnly(2016, 1, 1), salary: 10_000m));
        foreach (var e in people.Take(6)) await w.Org.Absence(e, "maternity", new DateOnly(2017, 1, 1), new DateOnly(2018, 1, 1));
        await Run<ICompensationJobs>(j => j.RunSalarySnapshot());
        (await Count($"comp.salary_month where enterprise_id = '{w.Org.EnterpriseId}' and month = '2017-05-01' and long_absent")).ShouldBe(6);
        // Квітень (попередній місяць) — той самий склад, у шести присутніх оклад був нижчий.
        await fx.Exec($"""
            insert into comp.salary_month (month, employment_id, person_id, department_id, enterprise_id, position_id, fte, salary_full_rate, long_absent, below_range, closed, built_at)
            select '2017-04-01', employment_id, person_id, department_id, enterprise_id, position_id, fte, case when long_absent then salary_full_rate else 9000 end, false, false, true, built_at
            from comp.salary_month where enterprise_id = '{w.Org.EnterpriseId}' and month = '{month:yyyy-MM-dd}'
            """);
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, w.Root.Id));
        await cnb.Read<JsonNode>(await Import(cnb, w, File([Budget(w.Field.ExtRef, w.Driver.ExtRef, "salary", 126_000, 14)], [Accrual(w.Field.ExtRef, w.Driver.ExtRef, "salary", 60_000, 6)])));

        var total = (await cnb.GetJson($"{Api}/control?month={Month}"))["total"]!;
        total["plannedRate"]!.GetValue<decimal>().ShouldBe(14m);
        total["factFte"]!.GetValue<decimal>().ShouldBe(12m);
        total["vacantRate"]!.GetValue<decimal>().ShouldBe(2m);
        total["longAbsent"]!.GetValue<int>().ShouldBe(6);
        total["raises"]!.GetValue<int>().ShouldBe(6);
        total["raisesAmount"]!.GetValue<decimal>().ShouldBe(6_000m);
        decimal Driver(string code) => total["drivers"]!.AsArray().Single(d => d!["code"]!.GetValue<string>() == code)!["amount"]!.GetValue<decimal>();
        Driver("headcount").ShouldBe(-18_000m);
        Driver("long_absence").ShouldBe(-54_000m);
        Driver("salary_level").ShouldBe(6_000m);
        total["deviation"]!.GetValue<decimal>().ShouldBe(-66_000m);
    }

    // ---------------- Звіт ----------------

    [Fact]
    public async Task Report_draft_is_reviewed_published_and_frozen()
    {
        var w = await Loaded();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, w.Root.Id));
        var finance = Client(await fx.CreateUser("finance", ScopeKind.Enterprise, w.Root.Id));
        var stranger = Client(await fx.CreateUser("cnb", ScopeKind.Enterprise, (await NewWorld()).Root.Id));
        var body = new { month = Month, enterpriseId = w.Org.EnterpriseId };

        (await (await cnb.Post($"{Api}/reports", new { month = "2017-04", enterpriseId = w.Org.EnterpriseId })).Code()).ShouldBe("comp_payroll_no_data");
        (await stranger.Post($"{Api}/reports", body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var draft = await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", body));
        var id = draft["id"]!.GetValue<Guid>();
        draft["status"]!.GetValue<string>().ShouldBe("draft");
        draft["canEdit"]!.GetValue<bool>().ShouldBeTrue();
        draft["figures"]!["total"]!["row"]!["deviation"]!.GetValue<decimal>().ShouldBe(14_000m);
        draft["figures"]!["hiddenDepartments"]!.GetValue<int>().ShouldBe(2);
        // Повторна побудова — та сама чернетка.
        (await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", body)))["id"]!.GetValue<Guid>().ShouldBe(id);

        // Чернетку бачить лише C&B свого підприємства.
        foreach (var blind in new[] { finance, stranger })
        {
            (await (await blind.Get($"{Api}/reports/{id}")).Code()).ShouldBe("comp_payroll_report_not_found");
            (await blind.GetJson($"{Api}/reports"))["items"]!.AsArray().ShouldBeEmpty();
        }

        var version = (await cnb.GetJson($"{Api}/reports/{id}"))["version"]!.GetValue<uint>();
        (await (await cnb.Post($"{Api}/reports/{id}/publish", new { version })).Code()).ShouldBe("comp_payroll_summary_required");
        var edited = await cnb.Read<JsonNode>(await cnb.Put($"{Api}/reports/{id}/summary", new { summary = "Премія поза планом.", version }));
        (await (await cnb.Put($"{Api}/reports/{id}/summary", new { summary = "Старе", version })).Code()).ShouldBe("comp_payroll_report_conflict");

        // Дані місяця змінилися — чернетка застаріла; перебудова зберігає висновок людини.
        await cnb.Read<JsonNode>(await Import(cnb, w, Sample(w)));
        (await cnb.GetJson($"{Api}/reports/{id}"))["stale"]!.GetValue<bool>().ShouldBeTrue();
        var rebuilt = await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", body));
        rebuilt["stale"]!.GetValue<bool>().ShouldBeFalse();
        rebuilt["summary"]!.GetValue<string>().ShouldBe("Премія поза планом.");
        rebuilt["version"]!.GetValue<uint>().ShouldNotBe(edited["version"]!.GetValue<uint>());

        var published = await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports/{id}/publish", new { version = rebuilt["version"]!.GetValue<uint>() }));
        published["status"]!.GetValue<string>().ShouldBe("published");
        var seen = await finance.GetJson($"{Api}/reports/{id}");
        seen["summary"]!.GetValue<string>().ShouldBe("Премія поза планом.");
        seen["canEdit"]!.GetValue<bool>().ShouldBeFalse();
        (await (await cnb.Put($"{Api}/reports/{id}/summary", new { summary = "Інше", version = published["version"]!.GetValue<uint>() })).Code()).ShouldBe("comp_payroll_report_published");
        (await stranger.Get($"{Api}/reports/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Після публікації нові дані — нова чернетка.
        (await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", body)))["id"]!.GetValue<Guid>().ShouldNotBe(id);
        (await Count($"audit.change_log where entity_id = '{id}' and changes::text like '%14000%'")).ShouldBe(0, "цифри звіту в журнал змін не потрапляють");
    }

    [Fact]
    public async Task Ai_analysis_goes_through_the_agent_with_rounded_sums_and_text_without_numbers()
    {
        var w = await Loaded();
        // Задача AI живе за справжнім годинником: строк 12 годин.
        var user = await fx.CreateUser("cnb", ScopeKind.Enterprise, w.Root.Id);
        var cnb = fx.ClientFor(user);
        var draft = await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", new { month = Month, enterpriseId = w.Org.EnterpriseId }));
        var id = draft["id"]!.GetValue<Guid>();
        var queued = await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports/{id}/analysis", new { version = draft["version"]!.GetValue<uint>() }));
        queued["analysisStatus"]!.GetValue<string>().ShouldBe("queued");
        var task = await fx.Sql<Guid>($"select ai_task_id as \"Value\" from comp.payroll_report where id = '{id}'");

        await using var mcp = await Claim(task);
        var input = JsonNode.Parse(await Call(mcp, "get_task_input"))!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        input.ShouldContain("ФОП Поле");
        input.ShouldNotContain("31000");
        input.ShouldNotContain("ФОП Лабораторія");
        input.ShouldNotContain(w.Org.EnterpriseId.ToString());

        object Result(string summary, string @ref = "d01", string driver = "bonus") => new
        {
            summary, findings = new[] { new { @ref, driver, severity = "high", explanation = "Премії нараховано понад план.", recommendation = "Уточнити підставу." } },
            questions = new[] { "Чи погоджено премію?" }
        };
        (await Call(mcp, "submit_result", Submit(Result("Перевищення 23 тисячі.")), fails: true)).ShouldContain("без цифр");
        (await Call(mcp, "submit_result", Submit(Result("Перевищення через премії.", "d77")), fails: true)).ShouldContain("такого рядка немає");
        await Call(mcp, "submit_result", Submit(Result("Перевищення через премії.")));
        await fx.Dispatch();

        var done = await cnb.GetJson($"{Api}/reports/{id}");
        done["analysisStatus"]!.GetValue<string>().ShouldBe("completed");
        done["summary"]!.GetValue<string>().ShouldBe("Перевищення через премії.");
        done["analysis"]!["findings"]!.AsArray().ShouldHaveSingleItem()!["driver"]!.GetValue<string>().ShouldBe("bonus");

        // Опублікований звіт фінанси бачать без AI-аналізу.
        await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports/{id}/publish", new { version = done["version"]!.GetValue<uint>() }));
        var finance = fx.ClientFor(await fx.CreateUser("finance", ScopeKind.Enterprise, w.Root.Id));
        var seen = await finance.GetJson($"{Api}/reports/{id}");
        seen["analysis"].ShouldBeNull();
        seen["analysisStatus"]!.GetValue<string>().ShouldBe("none");
    }

    [Fact]
    public async Task Nightly_job_builds_one_draft_per_enterprise_and_only_for_new_data()
    {
        var w = await Loaded();
        await Toggle("comp.payroll-ai", false);
        await Run<ICompensationJobs>(j => j.RunPayrollReports());
        var mine = $"comp.payroll_report where enterprise_id = '{w.Org.EnterpriseId}'";
        (await Count($"{mine} and status = 'draft' and analysis_status = 'none' and month = '2017-05-01'")).ShouldBe(1);
        var built = await fx.Sql<DateTime>($"select built_at as \"Value\" from {mine}");
        await Run<ICompensationJobs>(j => j.RunPayrollReports());
        (await Count(mine)).ShouldBe(1);
        (await fx.Sql<DateTime>($"select built_at as \"Value\" from {mine}")).ShouldBe(built);
    }

    // ---------------- Алерт ----------------

    [Fact]
    public async Task Over_budget_alert_reaches_only_pay_readers_without_sums()
    {
        var w = await Loaded();
        var cnb = await fx.CreateUser("cnb", ScopeKind.Enterprise, w.Root.Id);
        var subtree = await fx.CreateUser("cnb", ScopeKind.Subtree, w.Root.Id);
        var finance = await fx.CreateUser("finance", ScopeKind.Enterprise, w.Root.Id);
        var payOnly = await fx.CreateUser(await fx.CreateRole(ReportsPermissionCodes.AlertPay), ScopeKind.Enterprise, w.Root.Id);
        await Snapshot();
        await RunAlerts();
        var open = $"reports.metric_alert where code = 'payroll-over-budget' and department_id = '{w.Root.Id}'";
        (await Count($"{open} and status = 'open'")).ShouldBe(1);
        var id = await fx.Sql<Guid>($"select id as \"Value\" from {open}");
        // 14 000 з 210 000 — 6,7 %.
        (await fx.Sql<decimal>($"select value as \"Value\" from {open}")).ShouldBe(6.7m);

        var key = $"reports.alert:{id}";
        (await Count($"notify.inbox_item where user_id = '{cnb.Id}' and dedupe_key = '{key}'")).ShouldBe(1);
        var text = await fx.Sql<string>($"select title || ' ' || body as \"Value\" from notify.inbox_item where user_id = '{cnb.Id}' and dedupe_key = '{key}'");
        text.ShouldContain("ФОП Корінь");
        foreach (var leak in new[] { "14000", "14 000", "210", "224" }) text.ShouldNotContain(leak);
        foreach (var blind in new[] { subtree, finance, payOnly })
        {
            (await Count($"notify.inbox_item where user_id = '{blind.Id}' and dedupe_key = '{key}'")).ShouldBe(0);
            (await Client(blind).Get($"{AlertsApi}/{id}")).StatusCode.ShouldNotBe(HttpStatusCode.OK);
        }
        (await Client(cnb).GetJson($"{AlertsApi}/{id}"))["value"]!.GetValue<decimal>().ShouldBe(6.7m);

        // Без знімка місяця назви — поточні з оргструктури, а не «—».
        await fx.Exec($"delete from reports.department_month where department_id = '{w.Root.Id}'");
        await fx.Exec($"delete from reports.enterprise_month where enterprise_id = '{w.Org.EnterpriseId}'");
        var subject = (await Client(cnb).GetJson($"{AlertsApi}/{id}"))["subject"]!;
        subject["label"]!.GetValue<string>().ShouldStartWith("ФОП Корінь");
        subject["enterpriseLabel"]!.GetValue<string>().ShouldNotBe("—");

        // Поріг вищий за перевищення — алерт закривається.
        await RunAlerts();
        (await Count(open)).ShouldBe(1);
        await Set("reports.alert.payroll-over-pct", "10");
        await RunAlerts();
        (await Count($"{open} and status in ('open', 'acknowledged')")).ShouldBe(0);
    }

    // ---------------- Заглушка, ретенція, тогли ----------------

    [Fact]
    public async Task Retention_removes_old_lines_reports_and_then_their_imports()
    {
        var w = await Loaded();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        await cnb.Read<JsonNode>(await cnb.Post($"{Api}/reports", new { month = Month, enterpriseId = w.Org.EnterpriseId }));
        await fx.Exec($"update comp.payroll_import set started_at = '2010-01-01' where source = '{w.Org.Source}'");
        await fx.Exec($"update comp.payroll_line set month = '2010-01-01' where enterprise_id = '{w.Org.EnterpriseId}' and kind = 'budget'");
        await Run<ICompensationJobs>(j => j.RunRetention());
        (await Count($"comp.payroll_line where enterprise_id = '{w.Org.EnterpriseId}'")).ShouldBe(4);
        (await Count($"comp.payroll_import where source = '{w.Org.Source}'")).ShouldBe(1, "його рядки ще є");
        await fx.Exec($"update comp.payroll_line set month = '2010-01-01' where enterprise_id = '{w.Org.EnterpriseId}'");
        await fx.Exec($"update comp.payroll_report set month = '2010-01-01' where enterprise_id = '{w.Org.EnterpriseId}'");
        await Run<ICompensationJobs>(j => j.RunRetention());
        (await Count($"comp.payroll_line where enterprise_id = '{w.Org.EnterpriseId}'")).ShouldBe(0);
        (await Count($"comp.payroll_report where enterprise_id = '{w.Org.EnterpriseId}'")).ShouldBe(0);
        (await Count($"comp.payroll_import where source = '{w.Org.Source}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Toggle_off_hides_payroll_and_stops_its_job()
    {
        var w = await Loaded();
        var cnb = Client(await fx.CreateUser("cnb", ScopeKind.All, null));
        await Toggle("comp.payroll", false);
        foreach (var path in new[] { "months", $"control?month={Month}", "imports", "reports" })
            (await cnb.Get($"{Api}/{path}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        await Run<ICompensationJobs>(async j => (await j.RunPayrollReports()).ShouldBe(0));
        (await Count($"comp.payroll_report where enterprise_id = '{w.Org.EnterpriseId}'")).ShouldBe(0);
    }

    // ---------------- Допоміжне ----------------

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    private ApiClient Client(TestUser user) => HrmFixture.ClientOn(_at, user);

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int as \"Value\" from {sql}");

    private Task Set(string key, string value) =>
        fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");

    private Task Toggle(string key, bool on) => fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'");

    private async Task<HashSet<Guid>> Alerts() =>
        (await fx.Sql<string?>("select string_agg(id::text, ',') as \"Value\" from reports.metric_alert") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();

    private async Task Run<T>(Func<T, Task> job) where T : notnull
    {
        await using var scope = _at.Services.CreateAsyncScope();
        await job(scope.ServiceProvider.GetRequiredService<T>());
    }

    /// <summary>Нічний знімок Reports: повтор, поки його замок зайнятий.</summary>
    private async Task Snapshot()
    {
        for (var i = 0; i < 60; i++)
        {
            var written = -1;
            await Run<IReportsJobs>(async j => written = await j.RunSnapshot());
            if (written >= 0) return;
            await Task.Delay(500);
        }
    }

    private async Task RunAlerts()
    {
        await Run<IReportsJobs>(j => j.RunAlerts());
        for (var i = 0; i < 50; i++)
        {
            await using var scope = _at.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<Hrm.Platform.Messaging.OutboxDispatcher>().DispatchBatch(CancellationToken.None) <
                Hrm.Platform.Messaging.OutboxDispatcher.BatchSize) break;
        }
    }

    private async Task<McpClient> Claim(Guid taskId)
    {
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var created = await admin.Post("/api/v1/ai/agent-clients", new { name = $"fop-{Guid.NewGuid():N}"[..14], allowedTypes = new[] { TaskType }, expiresInDays = 30 });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var agent = fx.Factory.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await admin.Read<JsonNode>(created))["token"]!.GetValue<string>());
        var response = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId }, Web);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var token = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["taskToken"]!.GetValue<string>();
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" }
        }, fx.Factory.CreateClient(), ownsHttpClient: true));
    }

    private static async Task<string> Call(McpClient mcp, string tool, Dictionary<string, object?>? args = null, bool fails = false)
    {
        var result = await mcp.CallToolAsync(tool, args);
        var text = string.Join("", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
        (result.IsError == true).ShouldBe(fails, text);
        return text;
    }

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    private static Dictionary<string, object?> Submit(object result) =>
        new() { ["result"] = JsonSerializer.SerializeToElement(result, Web), ["model"] = "test-model", ["agentRunId"] = null };
}
