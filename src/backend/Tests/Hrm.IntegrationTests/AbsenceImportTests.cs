using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Hrm.Modules.Org.Application.Absences;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Row = Hrm.IntegrationTests.AbsenceWorkbook.Row;

namespace Hrm.IntegrationTests;

/// <summary>
/// Імпорт відсутностей файлом (ручний адаптер порту IAbsenceSource) і джоба зі stub: заміна у вікні, мапа видів, помилки рядків, залишки,
/// ретенція 24 міс, однаковий результат файлу й заглушки. Дані вигадані й задані напряму в БД.
/// </summary>
[Collection("hrm")]
public class AbsenceImportTests(HrmFixture fx)
{
    private const string Import = "/api/v1/org/absences/import";

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");
    private static DateOnly Today => CabinetExtensions.Today();

    private sealed record Setup(OrgData Org, Employment A, Employment B, Employment C, ApiClient Hr);

    private async Task<Setup> Prepare()
    {
        var org = await OrgData.Create(fx, fileSource: true);
        var dept = await org.Dept("Підрозділ імпорту");
        var position = await org.Position("Агроном");
        var unit = await org.Unit(dept, position, 5m);
        var a = await org.Employ(await org.Person("Тестенко", "Анна"), unit, CabinetExtensions.Ago(900));
        var b = await org.Employ(await org.Person("Тестенко", "Борис"), unit, CabinetExtensions.Ago(900));
        var c = await org.Employ(await org.Person("Тестенко", "Віра"), unit, CabinetExtensions.Ago(900));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        return new Setup(org, a, b, c, hr);
    }

    /// <summary>Аркуш absences без рядків відхиляється (захист від стирання всього); у тестах про залишки й права він містить один рядок.</summary>
    private static Row Filler(Setup s) => new("FILL", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(60)), Iso(Today.AddDays(61)), "так");

    private static byte[] File(string from, string to, IEnumerable<Row> rows, string? asOf = null, IEnumerable<(string, string)>? balances = null) =>
        AbsenceWorkbook.Build(from, to, rows, asOf, balances);

    private async Task<JsonNode> Upload(Setup s, byte[] file, string? source = null) =>
        await s.Hr.Read<JsonNode>(await s.Hr.PostFile($"{Import}?source={source ?? s.Org.Source}", file, "absences.xlsx"));

    private async Task<int> Count(string sql) => await fx.Sql<int>($"select count(*)::int from {sql}");

    [Fact]
    public async Task Import_reports_created_updated_unchanged_deleted_and_is_idempotent()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var rows = new[]
        {
            new Row("X1", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(10)), Iso(Today.AddDays(23)), "так"),
            new Row("X2", s.B.ExtRef, "Лікарняний", Iso(Today.AddDays(-2)), Iso(Today.AddDays(3))),
            new Row("X3", s.C.ExtRef, "Щорічна відпустка", Iso(Today.AddDays(40)), Iso(Today.AddDays(50)), "так")
        };

        var first = await Upload(s, File(from, to, rows));
        first["created"]!.GetValue<int>().ShouldBe(3);
        first["updated"]!.GetValue<int>().ShouldBe(0);
        first["unchanged"]!.GetValue<int>().ShouldBe(0);
        first["deleted"]!.GetValue<int>().ShouldBe(0);
        first["errors"]!.AsArray().ShouldBeEmpty();
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(3);
        (await fx.Sql<string>($"select kind from org.absence where source = '{s.Org.Source}' and ext_ref = 'X2'")).ShouldBe("sick_leave");
        (await fx.Sql<bool>($"select planned from org.absence where source = '{s.Org.Source}' and ext_ref = 'X1'")).ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int from org.import_run where source = '{s.Org.Source}' and dataset = 'absences' and finished_at is not null")).ShouldBe(1);

        // Те саме ще раз — нічого не змінюється.
        var again = await Upload(s, File(from, to, rows));
        again["created"]!.GetValue<int>().ShouldBe(0);
        again["updated"]!.GetValue<int>().ShouldBe(0);
        again["unchanged"]!.GetValue<int>().ShouldBe(3);
        again["deleted"]!.GetValue<int>().ShouldBe(0);
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(3);

        // Зміна дат — оновлення.
        var moved = await Upload(s, File(from, to, [rows[0] with { End = Iso(Today.AddDays(24)) }, rows[1], rows[2]]));
        moved["updated"]!.GetValue<int>().ShouldBe(1);
        moved["unchanged"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task A_cancelled_absence_in_the_window_disappears_but_one_outside_the_window_stays()
    {
        var s = await Prepare();
        var outside = await s.Org.Absence(s.A, AbsenceKinds.AnnualLeave, Today.AddDays(-200), Today.AddDays(-190));
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var all = new[]
        {
            new Row("K1", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(10)), Iso(Today.AddDays(20)), "так"),
            new Row("K2", s.B.ExtRef, "annual_leave", Iso(Today.AddDays(30)), Iso(Today.AddDays(40)), "так"),
            new Row("K3", s.C.ExtRef, "annual_leave", Iso(Today.AddDays(50)), Iso(Today.AddDays(60)), "так")
        };
        await Upload(s, File(from, to, all));

        // У 1С відпустку K2 скасовано: наступний пакет її не містить.
        var report = await Upload(s, File(from, to, [all[0], all[2]]));

        report["deleted"]!.GetValue<int>().ShouldBe(1);
        (await Count($"org.absence where source = '{s.Org.Source}' and ext_ref = 'K2'")).ShouldBe(0);
        (await Count($"org.absence where source = '{s.Org.Source}' and ext_ref in ('K1', 'K3')")).ShouldBe(2);
        (await Count($"org.absence where id = '{outside.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task An_unknown_kind_is_a_row_error_not_other_and_does_not_delete_the_existing_row_or_echo_the_code()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        await Upload(s, File(from, to, [new Row("U1", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(10)), Iso(Today.AddDays(20)), "так")]));

        var report = await Upload(s, File(from, to,
        [
            new Row("U1", s.A.ExtRef, "Секретний вид 1С", Iso(Today.AddDays(10)), Iso(Today.AddDays(20)), "так"),
            new Row("U2", s.B.ExtRef, "Лікарняний", Iso(Today.AddDays(1)), Iso(Today.AddDays(4)))
        ]));

        var errors = report["errors"]!.AsArray();
        errors.Count.ShouldBe(1);
        errors[0]!["sheet"]!.GetValue<string>().ShouldBe("absences");
        errors[0]!["row"]!.GetValue<int>().ShouldBe(2);
        errors[0]!["message"]!.GetValue<string>().ShouldContain("U1");
        errors[0]!["message"]!.GetValue<string>().ShouldNotContain("Секретний");
        report["created"]!.GetValue<int>().ShouldBe(1);
        // Рядок з помилкою лишає попередній стан, а не стирається як «скасований».
        (await fx.Sql<string>($"select kind from org.absence where source = '{s.Org.Source}' and ext_ref = 'U1'")).ShouldBe("annual_leave");
        (await Count($"org.absence where source = '{s.Org.Source}' and kind = 'other'")).ShouldBe(0);
    }

    [Fact]
    public async Task Military_service_and_study_leave_map_to_other_and_nothing_military_is_stored_or_shown()
    {
        var s = await Prepare();
        var report = await Upload(s, File(Iso(Today.AddDays(-30)), Iso(Today.AddDays(300)),
        [
            new Row("M1", s.A.ExtRef, "Військова служба", Iso(Today.AddDays(1)), Iso(Today.AddDays(100))),
            new Row("M2", s.B.ExtRef, "Навчальна відпустка", Iso(Today.AddDays(1)), Iso(Today.AddDays(10))),
            new Row("M3", s.C.ExtRef, "Відпустка по догляду за дитиною", Iso(Today.AddDays(1)), Iso(Today.AddDays(200)))
        ]));

        report["errors"]!.AsArray().ShouldBeEmpty();
        (await Count($"org.absence where source = '{s.Org.Source}' and kind = 'other'")).ShouldBe(2);
        (await fx.Sql<string>($"select kind from org.absence where source = '{s.Org.Source}' and ext_ref = 'M3'")).ShouldBe("maternity_leave");
        // Колонок із причиною чи кодом виду 1С у таблиці немає.
        (await fx.Sql<int>("select count(*)::int from information_schema.columns where table_schema = 'org' and table_name = 'absence' and (column_name like '%reason%' or column_name like '%code%' or column_name like '%diagnos%')"))
            .ShouldBe(0);
        // Ні відповідь, ні журнал імпорту не містять слова «військова».
        report.ToJsonString().ToLowerInvariant().ShouldNotContain("військов");
        (await fx.Sql<string>($"select changes::text from audit.change_log where entity_type = 'AbsenceImport' and entity_id = '{report["importId"]!.GetValue<Guid>()}'"))
            .ToLowerInvariant().ShouldNotContain("військов");
    }

    [Fact]
    public async Task Row_errors_cover_window_unknown_employment_dates_duplicates_and_bad_values_and_good_rows_still_apply()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(100));
        var report = await Upload(s, File(from, to,
        [
            new Row("OK1", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(5)), Iso(Today.AddDays(9)), "так"),
            new Row("W1", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(-40)), Iso(Today.AddDays(-35))),  // початок поза вікном
            new Row("W2", s.A.ExtRef, "annual_leave", Iso(Today.AddDays(101)), Iso(Today.AddDays(110))),  // початок поза вікном
            new Row("E1", "НЕМАЄ-ТАКОГО", "annual_leave", Iso(Today.AddDays(5)), Iso(Today.AddDays(9))),
            new Row("R1", s.B.ExtRef, "annual_leave", Iso(Today.AddDays(9)), Iso(Today.AddDays(5))),      // кінець раніше початку
            new Row("OK1", s.B.ExtRef, "annual_leave", Iso(Today.AddDays(5)), Iso(Today.AddDays(9))),     // дубль ext_ref
            new Row("D1", s.B.ExtRef, "annual_leave", "не дата", Iso(Today.AddDays(9))),
            new Row("P1", s.B.ExtRef, "annual_leave", Iso(Today.AddDays(5)), Iso(Today.AddDays(9)), "можливо"),
            new Row("", s.B.ExtRef, "annual_leave", Iso(Today.AddDays(5)), Iso(Today.AddDays(9)))
        ]));

        report["created"]!.GetValue<int>().ShouldBe(1);
        var messages = report["errors"]!.AsArray().Select(e => e!["message"]!.GetValue<string>()).ToList();
        messages.Count.ShouldBe(8);
        messages.Count(m => m.Contains("поза вікном")).ShouldBe(2);
        messages.ShouldContain(m => m.Contains("не знайдено") && m.Contains("E1"));
        messages.ShouldContain(m => m.Contains("end_date раніше"));
        messages.ShouldContain(m => m.Contains("повторюється"));
        messages.ShouldContain(m => m.Contains("start_date і end_date обов'язкові") && m.Contains("D1"));
        messages.ShouldContain(m => m.Contains("planned") && m.Contains("P1"));
        messages.ShouldContain(m => m.Contains("потрібен ext_ref"));
        messages.ShouldAllBe(m => !m.Contains("Тестенко"));
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Planned_and_confirmed_records_for_the_same_days_are_both_stored()
    {
        var s = await Prepare();
        var start = Iso(Today.AddDays(5));
        var end = Iso(Today.AddDays(9));
        await Upload(s, File(Iso(Today.AddDays(-30)), Iso(Today.AddDays(100)),
        [
            new Row("PL1", s.A.ExtRef, "annual_leave", start, end, "так"),
            new Row("CF1", s.A.ExtRef, "annual_leave", start, end, "ні")
        ]));

        (await Count($"org.absence where source = '{s.Org.Source}' and employment_id = '{s.A.Id}'")).ShouldBe(2);
        (await Count($"org.absence where source = '{s.Org.Source}' and planned")).ShouldBe(1);
    }

    [Fact]
    public async Task Balances_replace_the_whole_snapshot_and_a_file_without_the_sheet_leaves_them()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(100));
        var asOf = Iso(Today.AddDays(-1));
        var first = await Upload(s, File(from, to, [Filler(s)], asOf, [(s.A.ExtRef, "12,5"), (s.B.ExtRef, "30"), (s.C.ExtRef, "4")]));
        first["balancesLoaded"]!.GetValue<int>().ShouldBe(3);
        first["balancesAsOf"]!.GetValue<string>().ShouldBe(asOf);
        (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(3);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.A.Id}'")).ShouldBe(12.5m);

        // Файл без аркуша залишків: залишки не чіпаємо.
        await Upload(s, File(from, to, [Filler(s)]));
        (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(3);

        // Новий знімок з двох рядків (один з помилкою): залишок C зник, залишок B лишився оновленим, A не змінюється через помилку значення.
        var second = await Upload(s, File(from, to, [Filler(s)], Iso(Today), [(s.A.ExtRef, "багато"), (s.B.ExtRef, "7"), ("НЕМАЄ", "3")]));
        second["errors"]!.AsArray().Count.ShouldBe(2);
        (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(2);
        (await Count($"org.vacation_balance where employment_id = '{s.C.Id}'")).ShouldBe(0);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.B.Id}'")).ShouldBe(7m);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.A.Id}'")).ShouldBe(12.5m);
        (await fx.Sql<string>($"select as_of::text from org.vacation_balance where employment_id = '{s.B.Id}'")).ShouldBe(Iso(Today));
    }

    [Fact]
    public async Task Import_writes_a_dataset_scoped_import_run_and_an_audit_summary_but_no_row_level_audit()
    {
        var s = await Prepare();
        var report = await Upload(s, File(Iso(Today.AddDays(-30)), Iso(Today.AddDays(100)),
            [new Row("AU1", s.A.ExtRef, "Лікарняний", Iso(Today.AddDays(1)), Iso(Today.AddDays(3)))]));
        var importId = report["importId"]!.GetValue<Guid>();

        (await fx.Sql<string>($"select dataset from org.import_run where id = '{importId}'")).ShouldBe("absences");
        (await fx.Sql<int>($"select processed from org.import_run where id = '{importId}'")).ShouldBe(1);
        var changes = await fx.Sql<string>($"select changes::text from audit.change_log where entity_type = 'AbsenceImport' and entity_id = '{importId}'");
        changes.ShouldContain("\"Created\": 1");
        changes.ShouldNotContain("Тестенко");
        // Рядки відсутностей (лікарняні — дані про здоров'я) у журнал змін по одному не потрапляють.
        (await Count($"audit.change_log where entity_type = 'Absence' and module = 'org'")).ShouldBe(0);
        // Структурний набір не зачеплено: його давність окрема.
        (await Count($"org.import_run where source = '{s.Org.Source}' and dataset = 'structure'")).ShouldBe(0);
    }

    [Fact]
    public async Task Retention_drops_absences_older_than_24_months_on_import_and_in_the_job_and_refuses_such_rows()
    {
        var s = await Prepare();
        var old = await s.Org.Absence(s.A, AbsenceKinds.SickLeave, Today.AddMonths(-26), Today.AddMonths(-25));
        var borderline = await s.Org.Absence(s.A, AbsenceKinds.SickLeave, Today.AddMonths(-23), Today.AddMonths(-23).AddDays(5));

        // Імпорт чистить застарілі рядки джерела й не приймає нові з минулого за межею зберігання. Вікно так далеко в минуле дозволяє лише
        // піднятий ліміт org.absence-window-max-back-days (за замовчуванням 400 днів).
        await fx.Exec("update settings.setting set value = '1500' where key = 'org.absence-window-max-back-days'");
        JsonNode report;
        try
        {
            report = await Upload(s, File(Iso(Today.AddMonths(-27)), Iso(Today.AddMonths(-24)),
            [
                new Row("OLD1", s.B.ExtRef, "annual_leave", Iso(Today.AddMonths(-26)), Iso(Today.AddMonths(-25)))
            ]));
        }
        finally { await fx.Exec("update settings.setting set value = '400' where key = 'org.absence-window-max-back-days'"); }
        report["errors"]!.AsArray().Single()!["message"]!.GetValue<string>().ShouldContain("строк зберігання");
        (await Count($"org.absence where id = '{old.Id}'")).ShouldBe(0);
        (await Count($"org.absence where id = '{borderline.Id}'")).ShouldBe(1);
        report["deleted"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);

        // Джоба ретенції діє на всі джерела.
        var other = await OrgData.Create(fx);
        var dept = await other.Dept("Інший");
        var unit = await other.Unit(dept, await other.Position("П"), 1m);
        var employment = await other.Employ(await other.Person("Іванко", "Іван"), unit, CabinetExtensions.Ago(1500));
        var stale = await other.Absence(employment, AbsenceKinds.UnpaidLeave, Today.AddMonths(-30), Today.AddMonths(-29));
        var fresh = await other.Absence(employment, AbsenceKinds.UnpaidLeave, Today.AddMonths(-3), Today.AddMonths(-3).AddDays(2));
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var purged = await scope.ServiceProvider.GetRequiredService<IAbsenceJobs>().PurgeExpired();
        purged.ShouldBeGreaterThanOrEqualTo(1);
        (await Count($"org.absence where id = '{stale.Id}'")).ShouldBe(0);
        (await Count($"org.absence where id = '{fresh.Id}'")).ShouldBe(1);
        (await Count($"audit.change_log where entity_type = 'AbsenceRetention'")).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Bad_files_are_rejected_before_any_change_with_400()
    {
        var s = await Prepare();

        async Task<(HttpStatusCode, string)> Post(byte[] file)
        {
            var response = await s.Hr.PostFile($"{Import}?source={s.Org.Source}", file, "x.xlsx");
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var (status, body) = await Post([1, 2, 3, 4]);
        status.ShouldBe(HttpStatusCode.BadRequest);
        body.ShouldContain("org_import_bad_file");

        // Немає аркуша meta.
        using (var ms = new MemoryStream())
        {
            using var wb = new ClosedXML.Excel.XLWorkbook();
            wb.AddWorksheet("absences").Cell(1, 1).Value = "ext_ref";
            wb.SaveAs(ms);
            (status, body) = await Post(ms.ToArray());
            status.ShouldBe(HttpStatusCode.BadRequest);
            body.ShouldContain("org_import_missing_sheet");
        }

        // Немає обов'язкової колонки.
        using (var ms = new MemoryStream())
        {
            using var wb = new ClosedXML.Excel.XLWorkbook();
            var meta = wb.AddWorksheet("meta");
            meta.Cell(1, 1).Value = "period_from";
            meta.Cell(1, 2).Value = "period_to";
            meta.Cell(2, 1).Value = Iso(Today);
            meta.Cell(2, 2).Value = Iso(Today.AddDays(5));
            wb.AddWorksheet("absences").Cell(1, 1).Value = "ext_ref";
            wb.SaveAs(ms);
            (status, body) = await Post(ms.ToArray());
            status.ShouldBe(HttpStatusCode.BadRequest);
            body.ShouldContain("org_import_missing_column");
        }

        // Період задано навиворіт, надто довгий (понад 1100 днів), залишки без дати.
        (status, body) = await Post(File(Iso(Today.AddDays(5)), Iso(Today), []));
        status.ShouldBe(HttpStatusCode.BadRequest);
        body.ShouldContain("org_absence_bad_meta");
        (status, body) = await Post(File(Iso(Today.AddDays(-10)), Iso(Today.AddDays(1200)), []));
        status.ShouldBe(HttpStatusCode.BadRequest);
        (status, body) = await Post(File(Iso(Today.AddDays(-10)), Iso(Today.AddDays(10)), [], null, [(s.A.ExtRef, "5")]));
        status.ShouldBe(HttpStatusCode.BadRequest);
        body.ShouldContain("as_of");

        // Архів-бомба.
        using var bomb = new MemoryStream();
        using (var zip = new ZipArchive(bomb, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = zip.CreateEntry("e.xml", CompressionLevel.SmallestSize).Open();
            entry.Write(new byte[30 * 1024 * 1024]);
        }
        (status, body) = await Post(bomb.ToArray());
        status.ShouldBe(HttpStatusCode.BadRequest);
        body.ShouldContain("org_import_unsafe_file");

        // Нічого не записано, жодного імпорту в журналі.
        (await Count($"org.import_run where source = '{s.Org.Source}'")).ShouldBe(0);
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(0);

        // Джерело не у форматі file:…
        var response = await s.Hr.PostFile($"{Import}?source=seed:poltava", File(Iso(Today), Iso(Today.AddDays(5)), []), "x.xlsx");
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.Hr.PostFile(Import, [], "x.xlsx")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Import_needs_the_import_permission_and_is_404_when_its_toggle_is_off()
    {
        var s = await Prepare();
        var file = File(Iso(Today.AddDays(-5)), Iso(Today.AddDays(5)), [Filler(s) with { Start = Iso(Today.AddDays(1)), End = Iso(Today.AddDays(2)) }]);
        (await fx.Anonymous().Http.PostAsync(Import, new MultipartFormDataContent())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.All, null));
        (await manager.PostFile(Import, file, "x.xlsx")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'org.absence-import'");
        try { (await s.Hr.PostFile($"{Import}?source={s.Org.Source}", file, "x.xlsx")).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'org.absence-import'"); }
        (await s.Hr.PostFile($"{Import}?source={s.Org.Source}", file, "x.xlsx")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_sample_file_from_deploy_imports_with_its_code_map_on_the_sample_org()
    {
        var path = SampleFile.Path("absence-import.xlsx");
        System.IO.File.Exists(path).ShouldBeTrue($"Немає {path}. Згенеруйте: GENERATE_SAMPLES=1 dotnet test");
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var source = $"file:abs-{tag}";
        await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", await System.IO.File.ReadAllBytesAsync(SampleFile.Path()), "org-import.xlsx"));

        // Зразок має фіксовані дати: з часом вони виходять за ліміт «вікно не раніше 400 днів тому», тож тест його піднімає.
        await fx.Exec("update settings.setting set value = '3650' where key = 'org.absence-window-max-back-days'");
        JsonNode report;
        try { report = await hr.Read<JsonNode>(await hr.PostFile($"{Import}?source={source}", await System.IO.File.ReadAllBytesAsync(path), "absence-import.xlsx")); }
        finally { await fx.Exec("update settings.setting set value = '400' where key = 'org.absence-window-max-back-days'"); }

        report["errors"]!.AsArray().ShouldBeEmpty();
        report["created"]!.GetValue<int>().ShouldBe(7);
        report["balancesLoaded"]!.GetValue<int>().ShouldBe(7);
        (await Count($"org.absence where source = '{source}' and kind = 'other'")).ShouldBe(1);
        (await Count($"org.absence where source = '{source}' and kind = 'maternity_leave'")).ShouldBe(1);
    }

    [Fact]
    public async Task Org_structure_import_reads_probation_and_contract_end_columns_and_keeps_them_when_the_columns_are_absent()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var source = $"file:dl-{Guid.NewGuid():N}"[..24];
        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", OrgWorkbook.Sample("dl-"), "org.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();
        (await fx.Sql<string>($"select probation_end_date::text from org.employment where source = '{source}' and ext_ref = 'dl-E-006'")).ShouldBe("2022-07-04");
        (await fx.Sql<string>($"select contract_end_date::text from org.employment where source = '{source}' and ext_ref = 'dl-E-007'")).ShouldBe("2027-06-30");
        (await fx.Sql<string>($"select contract_end_date::text from org.employment where source = '{source}' and ext_ref = 'dl-E-006'")).ShouldBeNull();

        // Файл без колонок (старий формат) не змінює поля; порожня клітинка очищає.
        using var wb = new ClosedXML.Excel.XLWorkbook(new MemoryStream(OrgWorkbook.Sample("dl-")));
        var employees = wb.Worksheet("employees");
        var headers = employees.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        employees.Cell(2 + 6, headers["contract_end"]).Value = "";   // E-007: очистити
        using var cleared = new MemoryStream();
        wb.SaveAs(cleared);
        await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", cleared.ToArray(), "org.xlsx"));
        (await fx.Sql<string>($"select contract_end_date::text from org.employment where source = '{source}' and ext_ref = 'dl-E-007'")).ShouldBeNull();

        employees.Column(headers["probation_end"]).Delete();
        employees.Column(headers["contract_end"] - 1).Delete();
        using var legacy = new MemoryStream();
        wb.SaveAs(legacy);
        await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={source}", legacy.ToArray(), "org.xlsx"));
        (await fx.Sql<string>($"select probation_end_date::text from org.employment where source = '{source}' and ext_ref = 'dl-E-006'")).ShouldBe("2022-07-04");
    }

    // ---- Джоба зі stub ----

    private async Task<WebApplicationFactory<Program>> StubFactory(string source) =>
        await Task.FromResult(fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Org:Absences:Adapter", "stub");
            b.UseSetting("Org:Absences:AllowStub", "true");
            b.UseSetting("Org:Absences:Source", source);
        }));

    [Fact]
    public async Task The_stub_job_gives_the_same_result_as_importing_a_file_with_the_same_records()
    {
        // Дві однакові вигадані оргструктури: у першій відсутності пише джоба зі stub, у другу ті самі записи вантажимо файлом.
        async Task<(OrgData Org, List<Employment> People)> Build(bool fileSource)
        {
            var org = await OrgData.Create(fx, fileSource);
            var dept = await org.Dept("Група");
            var position = await org.Position("Агроном");
            var unit = await org.Unit(dept, position, 6m);
            var people = new List<Employment>();
            for (var i = 0; i < 6; i++) people.Add(await org.Employ(await org.Person($"Стаб{i}", "Тест"), unit, CabinetExtensions.Ago(800)));
            return (org, people);
        }
        var (stubOrg, stubPeople) = await Build(false);
        var (fileOrg, filePeople) = await Build(true);
        stubPeople.Select(p => p.ExtRef).ShouldBe(filePeople.Select(p => p.ExtRef));

        await using var factory = await StubFactory(stubOrg.Source);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IAbsenceJobs>().Sync();
            result.Ran.ShouldBeTrue();
            result.Failed.ShouldBe(0);
            result.Created.ShouldBeGreaterThan(0);
        }
        (await fx.Sql<int>($"select count(*)::int from org.import_run where source = '{stubOrg.Source}' and dataset = 'absences' and finished_at is not null")).ShouldBe(1);

        // Той самий пакет, згенерований тими ж даними, — файлом.
        var employments = stubPeople.Select(p => new StubEmployment(p.ExtRef, Guid.Empty, Guid.Empty, p.StartDate, p.EndDate)).ToList();
        var departmentRow = await fx.Sql<string>($"select s.department_id::text || '|' || s.position_id::text from org.employment e join org.staffing_unit s on s.id = e.staffing_unit_id where e.id = '{stubPeople[0].Id}'");
        var (departmentId, positionId) = (Guid.Parse(departmentRow.Split('|')[0]), Guid.Parse(departmentRow.Split('|')[1]));
        employments = employments.Select(e => e with { DepartmentId = departmentId, PositionId = positionId }).ToList();
        var batch = StubAbsenceData.Generate(employments, Today, Today.AddDays(-31), Today.AddDays(366));
        var file = AbsenceWorkbook.Build(Iso(batch.From), Iso(batch.To),
            batch.Absences.Select(a => new Row(a.ExtRef, a.EmploymentExtRef, a.KindCode, Iso(a.Start), Iso(a.End), a.Planned ? "так" : "ні")),
            Iso(batch.BalancesAsOf!.Value), batch.Balances!.Select(b => (b.EmploymentExtRef, b.AnnualDaysLeft.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var report = await hr.Read<JsonNode>(await hr.PostFile($"{Import}?source={fileOrg.Source}", file, "stub.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();

        async Task<List<string>> Rows(string source) => (await Rows2(source));
        async Task<List<string>> Rows2(string source)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OrgDbContext>();
            var absences = await (from a in db.Absences.AsNoTracking() join e in db.Employments on a.EmploymentId equals e.Id where a.Source == source
                                  select $"{e.ExtRef}|{a.ExtRef}|{a.Kind}|{a.Planned}|{a.StartDate:yyyy-MM-dd}|{a.EndDate:yyyy-MM-dd}").ToListAsync();
            var balances = await (from b in db.VacationBalances.AsNoTracking() join e in db.Employments on b.Id equals e.Id where b.Source == source
                                  select $"B|{e.ExtRef}|{b.AnnualDaysLeft}|{b.AsOf:yyyy-MM-dd}").ToListAsync();
            return absences.Concat(balances).Order().ToList();
        }
        var fromStub = await Rows(stubOrg.Source);
        var fromFile = await Rows(fileOrg.Source);
        fromStub.ShouldNotBeEmpty();
        fromStub.ShouldBe(fromFile);

        // Повторний запуск джоби нічого не змінює.
        await using var again = factory.Services.CreateAsyncScope();
        var second = await again.ServiceProvider.GetRequiredService<IAbsenceJobs>().Sync();
        second.Created.ShouldBe(0);
        second.Updated.ShouldBe(0);
        second.Deleted.ShouldBe(0);
    }

    // ---- Захист від масового видалення й помилкових файлів (TDD «Зміни після рев'ю») ----

    private async Task<HttpResponseMessage> UploadRaw(Setup s, byte[] file, string query = "") =>
        await s.Hr.PostFile($"{Import}?source={s.Org.Source}{query}", file, "absences.xlsx");

    private async Task SetSetting(string key, string value) =>
        await fx.Exec($"update settings.setting set value = '{value}' where key = '{key}'");

    private Row Leave(string extRef, Employment e, int start, int end) =>
        new(extRef, e.ExtRef, "annual_leave", Iso(Today.AddDays(start)), Iso(Today.AddDays(end)), "так");

    [Fact]
    public async Task An_absences_sheet_without_data_rows_is_refused_and_nothing_is_deleted()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        await Upload(s, File(from, to, [Leave("E1", s.A, 10, 20), Leave("E2", s.B, 30, 40), Leave("E3", s.C, 50, 60)]));

        var response = await UploadRaw(s, File(from, to, []));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("org_absence_empty");
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(3);
    }

    [Fact]
    public async Task A_window_may_not_start_earlier_than_the_configured_number_of_days_back()
    {
        var s = await Prepare();
        var row = Leave("W1", s.A, 10, 20);

        var tooOld = await UploadRaw(s, File(Iso(Today.AddDays(-401)), Iso(Today.AddDays(100)), [row]));
        tooOld.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooOld.Content.ReadAsStringAsync()).ShouldContain("org_absence_window_too_old");
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(0);

        (await UploadRaw(s, File(Iso(Today.AddDays(-400)), Iso(Today.AddDays(100)), [row]))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Mass_deletion_needs_confirmation_and_the_dry_run_previews_it_without_changing_anything()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var all = new[] { Leave("M1", s.A, 10, 20), Leave("M2", s.B, 30, 40), Leave("M3", s.C, 50, 60) };
        await Upload(s, File(from, to, all));
        var runsBefore = await Count($"org.import_run where source = '{s.Org.Source}' and dataset = 'absences'");

        await SetSetting("org.absence-delete-max-rows", "1");
        try
        {
            // Файл без двох із трьох відпусток: видалення 2 > 1 — відмова 409, нічого не змінено.
            var onlyFirst = File(from, to, [all[0]]);
            var refused = await UploadRaw(s, onlyFirst);
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await refused.Content.ReadAsStringAsync()).ShouldContain("absence_mass_delete");
            (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(3);

            // Пробний запуск: звіт є, підтвердження потрібне, у БД нічого (ні рядків, ні import_run).
            var dry = await s.Hr.Read<JsonNode>(await UploadRaw(s, onlyFirst, "&dryRun=true"));
            dry["dryRun"]!.GetValue<bool>().ShouldBeTrue();
            dry["confirmationRequired"]!.GetValue<bool>().ShouldBeTrue();
            dry["deleted"]!.GetValue<int>().ShouldBe(2);
            (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(3);
            (await Count($"org.import_run where source = '{s.Org.Source}' and dataset = 'absences'")).ShouldBe(runsBefore);
            (await Count($"audit.change_log where entity_type = 'AbsenceImport' and entity_id = '{dry["importId"]!.GetValue<Guid>()}'")).ShouldBe(0);

            // Підтверджене видалення виконується й дає той самий звіт, що й пробний запуск.
            var applied = await s.Hr.Read<JsonNode>(await UploadRaw(s, onlyFirst, "&confirmDeletes=true"));
            applied["dryRun"]!.GetValue<bool>().ShouldBeFalse();
            applied["deleted"]!.GetValue<int>().ShouldBe(dry["deleted"]!.GetValue<int>());
            (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(1);
        }
        finally { await SetSetting("org.absence-delete-max-rows", "200"); }
    }

    [Fact]
    public async Task A_dry_run_of_a_normal_file_reports_the_same_counts_and_writes_nothing()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var dry = await s.Hr.Read<JsonNode>(await UploadRaw(s, File(from, to, [Leave("D1", s.A, 10, 20), Leave("D2", s.B, 30, 40)]), "&dryRun=true"));
        dry["created"]!.GetValue<int>().ShouldBe(2);
        dry["confirmationRequired"]!.GetValue<bool>().ShouldBeFalse();
        (await Count($"org.absence where source = '{s.Org.Source}'")).ShouldBe(0);
        (await Count($"org.import_run where source = '{s.Org.Source}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_file_deletes_only_inside_the_departments_of_the_uploaders_import_scope()
    {
        var org = await OrgData.Create(fx, fileSource: true);
        var mine = await org.Dept("Мій підрозділ");
        var other = await org.Dept("Чужий підрозділ");
        var position = await org.Position("Агроном");
        var myEmployment = await org.Employ(await org.Person("Мій", "Працівник"), await org.Unit(mine, position, 1m), CabinetExtensions.Ago(900));
        var otherEmployment = await org.Employ(await org.Person("Чужий", "Працівник"), await org.Unit(other, position, 1m), CabinetExtensions.Ago(900));
        var mineOld = await org.Absence(myEmployment, AbsenceKinds.AnnualLeave, Today.AddDays(5), Today.AddDays(9));
        var otherOld = await org.Absence(otherEmployment, AbsenceKinds.AnnualLeave, Today.AddDays(5), Today.AddDays(9));
        var scoped = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, mine.Id));
        var all = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var file = File(from, to, [new Row("N1", myEmployment.ExtRef, "annual_leave", Iso(Today.AddDays(60)), Iso(Today.AddDays(61)), "так")]);

        // Файл не згадує обидві старі відпустки, але зачепить лише ту, що в підрозділі завантажувача.
        var report = await all.Read<JsonNode>(await scoped.PostFile($"{Import}?source={org.Source}", file, "absences.xlsx"));
        report["deleted"]!.GetValue<int>().ShouldBe(1);
        (await Count($"org.absence where id = '{mineOld.Id}'")).ShouldBe(0);
        (await Count($"org.absence where id = '{otherOld.Id}'")).ShouldBe(1);

        // Користувач із областю «все» прибирає й чужу.
        var wide = await all.Read<JsonNode>(await all.PostFile($"{Import}?source={org.Source}", file, "absences.xlsx"));
        wide["deleted"]!.GetValue<int>().ShouldBe(1);
        (await Count($"org.absence where id = '{otherOld.Id}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_scoped_uploader_cannot_create_update_or_replace_balances_outside_their_import_scope()
    {
        var org = await OrgData.Create(fx, fileSource: true);
        var mine = await org.Dept("Мій підрозділ");
        var other = await org.Dept("Чужий підрозділ");
        var position = await org.Position("Агроном");
        var myEmployment = await org.Employ(await org.Person("Мій", "Працівник"), await org.Unit(mine, position, 1m), CabinetExtensions.Ago(900));
        var otherEmployment = await org.Employ(await org.Person("Чужий", "Працівник"), await org.Unit(other, position, 1m), CabinetExtensions.Ago(900));
        var otherAbsence = await org.Absence(otherEmployment, AbsenceKinds.AnnualLeave, Today.AddDays(5), Today.AddDays(9));
        await org.Balance(otherEmployment, 7m, Today.AddDays(-5));
        var scoped = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, mine.Id));
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(300));
        var rows = new[]
        {
            new Row("IN1", myEmployment.ExtRef, "annual_leave", Iso(Today.AddDays(60)), Iso(Today.AddDays(61)), "так"),
            new Row("OUT1", otherEmployment.ExtRef, "annual_leave", Iso(Today.AddDays(70)), Iso(Today.AddDays(71)), "так"),
            new Row(otherAbsence.ExtRef, otherEmployment.ExtRef, "annual_leave", Iso(Today.AddDays(20)), Iso(Today.AddDays(25)), "так")
        };
        var file = File(from, to, rows, Iso(Today), [(myEmployment.ExtRef, "11"), (otherEmployment.ExtRef, "99")]);

        var report = await scoped.Read<JsonNode>(await scoped.PostFile($"{Import}?source={org.Source}", file, "absences.xlsx"));

        report["created"]!.GetValue<int>().ShouldBe(1);
        report["updated"]!.GetValue<int>().ShouldBe(0);
        report["balancesLoaded"]!.GetValue<int>().ShouldBe(1);
        var errors = report["errors"]!.AsArray();
        errors.Count.ShouldBe(3);
        errors.ShouldAllBe(e => e!["message"]!.GetValue<string>().Contains("поза вашою областю"));
        errors.ShouldAllBe(e => !e!["message"]!.GetValue<string>().Contains("annual_leave"));
        (await Count($"org.absence where ext_ref = 'IN1'")).ShouldBe(1);
        (await Count($"org.absence where ext_ref = 'OUT1'")).ShouldBe(0);
        (await Count($"org.absence where id = '{otherAbsence.Id}' and start_date = '{Iso(Today.AddDays(5))}'")).ShouldBe(1);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{otherEmployment.Id}'")).ShouldBe(7m);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{myEmployment.Id}'")).ShouldBe(11m);
    }

    [Fact]
    public async Task A_balance_value_error_keeps_the_existing_balance_negatives_down_to_minus_60_are_allowed_and_a_missing_row_is_removed()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(100));
        await Upload(s, File(from, to, [Filler(s)], Iso(Today.AddDays(-2)), [(s.A.ExtRef, "12"), (s.B.ExtRef, "5"), (s.C.ExtRef, "3")]));

        // A: поза межами (-61) — залишок лишається; B: -10 — прийнято (відпустка авансом); C немає у файлі — видалено.
        var report = await Upload(s, File(from, to, [Filler(s)], Iso(Today), [(s.A.ExtRef, "-61"), (s.B.ExtRef, "-10")]));
        var errors = report["errors"]!.AsArray();
        errors.Count.ShouldBe(1);
        errors[0]!["message"]!.GetValue<string>().ShouldContain("-60");
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.A.Id}'")).ShouldBe(12m);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.B.Id}'")).ShouldBe(-10m);
        (await Count($"org.vacation_balance where employment_id = '{s.C.Id}'")).ShouldBe(0);

        // Верхня межа так само не стирає: 10000 > 9999,99.
        await Upload(s, File(from, to, [Filler(s)], Iso(Today), [(s.A.ExtRef, "10000"), (s.B.ExtRef, "-60")]));
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.A.Id}'")).ShouldBe(12m);
        (await fx.Sql<decimal>($"select annual_days_left from org.vacation_balance where employment_id = '{s.B.Id}'")).ShouldBe(-60m);
    }

    [Fact]
    public async Task Replacing_balances_is_guarded_by_the_same_mass_delete_confirmation_and_dry_run()
    {
        var s = await Prepare();
        var from = Iso(Today.AddDays(-30));
        var to = Iso(Today.AddDays(100));
        await Upload(s, File(from, to, [Filler(s)], Iso(Today.AddDays(-2)), [(s.A.ExtRef, "12"), (s.B.ExtRef, "5"), (s.C.ExtRef, "3")]));
        var shrunk = File(from, to, [Filler(s)], Iso(Today), [(s.A.ExtRef, "12")]);

        await SetSetting("org.absence-delete-max-rows", "1");
        try
        {
            var refused = await UploadRaw(s, shrunk);
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await refused.Content.ReadAsStringAsync()).ShouldContain("absence_mass_delete");
            (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(3);

            var dry = await s.Hr.Read<JsonNode>(await UploadRaw(s, shrunk, "&dryRun=true"));
            dry["balancesDeleted"]!.GetValue<int>().ShouldBe(2);
            dry["confirmationRequired"]!.GetValue<bool>().ShouldBeTrue();
            (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(3);

            (await UploadRaw(s, shrunk, "&confirmDeletes=true")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Count($"org.vacation_balance where source = '{s.Org.Source}'")).ShouldBe(1);
        }
        finally { await SetSetting("org.absence-delete-max-rows", "200"); }
    }

    [Fact]
    public async Task The_job_skips_without_an_adapter_and_the_default_test_host_has_no_stub_registered()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IAbsenceJobs>().Sync();
        result.Ran.ShouldBeFalse();
        result.Skipped.ShouldBe("adapter-not-configured");
    }

    [Fact]
    public async Task The_host_starts_with_the_stub_in_the_testing_environment_but_not_in_production()
    {
        await using (var ok = await StubFactory("seed:poltava"))
            ok.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<AbsenceAdapterStartupCheck>().ShouldHaveSingleItem();

        // Середовище Production: застосунок не стартує (перевірка конфігурації адаптера відсутностей).
        await using var production = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Org:Absences:Adapter", "stub");
            b.UseSetting("Org:Absences:AllowStub", "true");   // прапорець без дозволеного середовища не допомагає
            b.UseSetting("Org:Absences:Source", "seed:poltava");
        });
        var ex = Should.Throw<Exception>(() => _ = production.Server);
        var text = string.Join(" | ", Flatten(ex).Select(e => e.Message));
        text.ShouldContain("Org:Absences:Adapter=stub");
    }

    [Fact]
    public async Task The_stub_is_refused_even_in_testing_without_the_explicit_AllowStub_flag()
    {
        await using var noFlag = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Org:Absences:Adapter", "stub");
            b.UseSetting("Org:Absences:Source", "seed:poltava");
        });
        var ex = Should.Throw<Exception>(() => _ = noFlag.Server);
        string.Join(" | ", Flatten(ex).Select(e => e.Message)).ShouldContain("AllowStub");
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException) yield return e;
    }
}
