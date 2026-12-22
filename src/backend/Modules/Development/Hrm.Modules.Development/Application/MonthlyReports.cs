using System.Globalization;
using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Місячний звіт обов'язкового навчання (БВ-19): xlsx про всю компанію, лише кількості без ПІБ. Формує джоба 1-го числа або адміністратор навчання вручну. Зміна даних
/// закритого місяця (<see cref="Changed"/>) дає виправлену версію наступним проходом джоби, не частіше разу на день (Q-295).
/// </summary>
internal sealed class MonthlyReports(DevelopmentDbContext db, LearningAccess access, TrainingStats stats, IMetricFacts org, IAccessLog accessLog, TimeProvider time)
{
    public const string ReportHour = "development.events.monthly-report-hour";
    public const int DefaultReportHour = 8;
    private const string LockKey = "development.monthly-report";
    private const string MonthFormat = "yyyy-MM";
    private const int MaxMonthsBack = 24;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Дані цих днів змінюються: закриті місяці отримають нову версію звіту. Викликати в транзакції зміни — спільний замок не дає звіту сформуватися між зміною й позначкою.
    /// </summary>
    public static async Task Changed(DevelopmentDbContext db, IEnumerable<DateOnly> days, TimeProvider time, CancellationToken ct)
    {
        var current = MonthOf(Kyiv.Today(time));
        var months = days.Select(MonthOf).Distinct().Where(m => string.CompareOrdinal(m, current) < 0).ToList();
        if (months.Count == 0) return;
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock_shared(hashtextextended({LockKey}, 0))", ct);
        db.MonthlyReportChanges.AddRange(months.Select(m => new MonthlyReportChange(m, time.GetUtcNow())));
    }

    /// <summary>Що сформувати зараз: попередній місяць, якщо джоба звіту ще не робила (сформований уручну її не замінює: про нього нікого не сповіщено), і місяці зі змінами, для яких сьогодні версії ще не було.</summary>
    public async Task<List<string>> Due(CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var previous = MonthOf(today.AddMonths(-1));
        var changed = await db.MonthlyReportChanges.AsNoTracking().Select(c => c.Month).Distinct().ToListAsync(ct);
        var months = changed.Append(previous).Distinct().Order(StringComparer.Ordinal).ToList();
        var last = await db.MonthlyReports.AsNoTracking().Where(r => months.Contains(r.Month)).GroupBy(r => r.Month).Select(g => new { g.Key, At = g.Max(r => r.GeneratedAt), ByJob = g.Any(r => r.ByJob) }).ToDictionaryAsync(x => x.Key, ct);
        // Зміни місяця, за який звіту ніколи не було (до ввімкнення функції): виправляти нічого.
        var orphans = changed.Where(m => m != previous && !last.ContainsKey(m)).ToList();
        if (orphans.Count > 0)
        {
            db.MonthlyReportChanges.RemoveRange(await db.MonthlyReportChanges.Where(c => orphans.Contains(c.Month)).ToListAsync(ct));
            await db.SaveChangesAsync(ct);
        }
        return months.Where(m => (m == previous && last.GetValueOrDefault(m)?.ByJob != true) || (changed.Contains(m) && last.TryGetValue(m, out var x) && Kyiv.DateOf(x.At) < today)).ToList();
    }

    public async Task<MonthlyReport> Generate(string month, bool byJob, CancellationToken ct)
    {
        var from = Parse(month) ?? throw new ArgumentException("Місяць — yyyy-MM.", nameof(month));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({LockKey}, 0))", ct);
        var version = (await db.MonthlyReports.Where(r => r.Month == month).MaxAsync(r => (int?)r.Version, ct) ?? 0) + 1;
        var changes = await db.MonthlyReportChanges.Where(c => c.Month == month).ToListAsync(ct);
        var corrected = version > 1 && changes.Count > 0;
        var now = time.GetUtcNow();

        var period = await stats.Load(from, from.AddMonths(1).AddDays(-1), new TrainingStatFilter(), null, ct);
        var names = new ReportNames(
            (await org.ListEnterprises(ct)).ToDictionary(e => e.Id), (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name),
            await db.Courses.AsNoTracking().Select(c => new { c.Id, c.Title }).ToDictionaryAsync(c => c.Id, c => c.Title, ct),
            (await org.ListPositions(ct)).FunctionNames());
        var content = MonthlyReportBuilder.Build(new ReportHeader(from, version, corrected, now), period, names);

        var report = new MonthlyReport(month, version, corrected, byJob, JsonSerializer.Serialize(MonthlyReportBuilder.Totals(period), Json), now);
        db.MonthlyReports.Add(report);
        db.MonthlyReportFiles.Add(new MonthlyReportFile(report.Id, content));
        db.MonthlyReportChanges.RemoveRange(changes);
        // Уручну — без повідомлення, крім виправленої версії: позначки змін спожито, тож джоба про неї вже не сповістить.
        if (byJob || corrected) db.Publish(new TrainingMonthlyReportReady(month, version, corrected), time);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return report;
    }

    public async Task<LearningMonthlyReportListDto> List(CancellationToken ct)
    {
        var all = (await access.EventsReport(ct)).Unrestricted;
        var rows = await db.MonthlyReports.AsNoTracking().OrderByDescending(r => r.Month).ThenByDescending(r => r.Version).Take(200).ToListAsync(ct);
        var canGenerate = access.Has(DevelopmentPermissionCodes.EventsManage) && (await access.EventsManage(ct)).Unrestricted;
        return new LearningMonthlyReportListDto(rows.Select(r => Dto(r, all)).ToList(), all, canGenerate);
    }

    public async Task<(byte[] Content, string Name)> File(string month, int version, CancellationToken ct)
    {
        if (!(await access.EventsReport(ct)).Unrestricted) throw new ForbiddenException("Звіт — про всю компанію: його завантажують користувачі з областю «вся компанія». Свої підрозділи дивіться на дашборді.");
        var row = await db.MonthlyReports.AsNoTracking().Where(r => r.Month == month && r.Version == version).Join(db.MonthlyReportFiles, r => r.Id, f => f.ReportId, (r, f) => new { r.Id, f.Content }).FirstOrDefaultAsync(ct)
                  ?? throw new NotFoundException("report_not_found", "Звіт не знайдено.");
        await accessLog.RecordMany("training_report", [row.Id], AccessActions.Export, $"month={month};version={version}", ct);
        return (row.Content, $"training-{month}-v{version}.xlsx");
    }

    public async Task<LearningMonthlyReportDto> Regenerate(string month, CancellationToken ct)
    {
        if (!(await access.EventsManage(ct)).Unrestricted) throw new ForbiddenException("Звіт — про всю компанію: формує його адміністратор навчання з областю «вся компанія».");
        var current = Parse(MonthOf(Kyiv.Today(time)))!.Value;
        if (Parse(month) is not { } from || from >= current || from < current.AddMonths(-MaxMonthsBack))
            throw new AppException("month_invalid", $"Звіт формуємо лише за закритий місяць, не старший за {MaxMonthsBack} місяців.");
        return Dto(await Generate(month, byJob: false, ct), access.Has(DevelopmentPermissionCodes.EventsReport) && (await access.EventsReport(ct)).Unrestricted);
    }

    private static string MonthOf(DateOnly day) => day.ToString(MonthFormat, CultureInfo.InvariantCulture);

    private static DateOnly? Parse(string month) =>
        DateOnly.TryParseExact(month + "-01", MonthFormat + "-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static LearningMonthlyReportDto Dto(MonthlyReport r, bool all) =>
        new(r.Month, r.Version, r.GeneratedAt, r.ByJob, r.Corrected, all ? JsonSerializer.Deserialize<LearningMonthlyTotalsDto>(r.TotalsJson, Json) : null);
}

internal sealed record ReportHeader(DateOnly Month, int Version, bool Corrected, DateTimeOffset GeneratedAt);

internal sealed record ReportNames(IReadOnlyDictionary<Guid, MetricEnterprise> Enterprises, IReadOnlyDictionary<Guid, string> Departments, IReadOnlyDictionary<Guid, string> Courses,
    IReadOnlyDictionary<string, string> Functions)
{
    public const string Unknown = "не визначено";

    public string Enterprise(Guid id) => Enterprises.GetValueOrDefault(id)?.Name ?? Unknown;
    public string Cluster(Guid id) => Enterprises.GetValueOrDefault(id)?.Cluster ?? Unknown;
    public string Department(Guid id) => Departments.GetValueOrDefault(id, Unknown);
    public string Function(string? code) => code is null ? Unknown : Functions.GetValueOrDefault(code) ?? code;
    public string Course(Guid id) => Courses.GetValueOrDefault(id, Unknown);
}

/// <summary>Файл звіту: «Підсумки», «За статусами», «Заходи», «Учасники» (кількості за підрозділом і посадою), «Інструктажі». Без ПІБ, назв груп і тем інструктажів (вільний текст).</summary>
internal static class MonthlyReportBuilder
{
    private static readonly string[] StatHeaders =
        ["Заплановано, людей", "Заплановано, участей", "Проведено, людей", "Проведено, участей", "Проведено, людино-годин", "Інструктажі, людей", "Інструктажі, участей", "Інструктажі, людино-годин",
            "Інструктажі, без ПІБ"];

    public static LearningMonthlyTotalsDto Totals(TrainingPeriod p) =>
        new(p.Events.Count, p.Events.Count(e => e.Status == TrainingEventStatuses.Done), p.Events.Count(e => e.Status == TrainingEventStatuses.Cancelled), p.Events.Count(e => e.Rescheduled), p.Briefings.Count,
            TrainingStats.Sum(p.Participations, p.Briefings.Sum(b => b.Outside)));

    public static byte[] Build(ReportHeader h, TrainingPeriod p, ReportNames names)
    {
        using var wb = new XLWorkbook();
        Summary(wb.AddWorksheet("Підсумки"), h, p, names);
        ByStatus(wb.AddWorksheet("За статусами"), p, names);
        Events(wb.AddWorksheet("Заходи"), p, names);
        Participants(wb.AddWorksheet("Учасники"), p, names);
        Briefings(wb.AddWorksheet("Інструктажі"), p, names);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void Summary(IXLWorksheet ws, ReportHeader h, TrainingPeriod p, ReportNames names)
    {
        ws.Cell(1, 1).Value = $"Обов'язкове навчання за {h.Month:MM.yyyy}";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Value = $"Версія {h.Version}{(h.Corrected ? ", виправлено" : "")}. Сформовано {TimeZoneInfo.ConvertTime(h.GeneratedAt, Kyiv.Zone):dd.MM.yyyy HH:mm}";
        ws.Cell(3, 1).Value = "Людина у двох заходах — одна людина й дві участі, тому суми рядків за людьми можуть бути більшими за «Усього».";
        var row = Header(ws, 5, ["Розріз", "Значення", .. StatHeaders]);
        var all = p.Participations;
        Line("Усього", "", all, p.Briefings.Sum(b => b.Outside));
        foreach (var g in Group(p, names.Enterprise)) Line("Підприємство", g.Name, g.Rows, g.Outside);
        foreach (var g in Group(p, names.Cluster)) Line("Кластер", g.Name, g.Rows, g.Outside);
        foreach (var g in all.GroupBy(r => names.Function(r.Function)).OrderBy(g => g.Key, StringComparer.CurrentCulture)) Line("Функція", g.Key, g, 0);
        foreach (var g in all.GroupBy(r => r.Category ?? ReportNames.Unknown).OrderBy(g => g.Key, StringComparer.CurrentCulture)) Line("Категорія", g.Key, g, 0);
        Finish(ws, 5, [22, 40]);

        void Line(string cut, string name, IEnumerable<TrainingParticipation> rows, int outside)
        {
            var s = TrainingStats.Sum(rows, outside);
            Write(ws, row++, cut, name, s.PlannedPeople, s.PlannedParticipations, s.AttendedPeople, s.AttendedParticipations, s.Hours, s.BriefedPeople, s.BriefedParticipations, s.BriefingHours, s.OutsideCount);
        }
    }

    private static IEnumerable<(string Name, List<TrainingParticipation> Rows, int Outside)> Group(TrainingPeriod p, Func<Guid, string> name) =>
        p.Participations.Select(r => name(r.EnterpriseId)).Concat(p.Briefings.Select(b => name(b.EnterpriseId))).Distinct().Order(StringComparer.CurrentCulture)
            .Select(n => (n, p.Participations.Where(r => name(r.EnterpriseId) == n).ToList(), p.Briefings.Where(b => name(b.EnterpriseId) == n).Sum(b => b.Outside)));

    private static void ByStatus(IXLWorksheet ws, TrainingPeriod p, ReportNames names)
    {
        var row = Header(ws, 1, ["Статус", "Підприємство", "Кластер", "Функція", "Категорія", "Заплановано, людей", "Заплановано, участей", "Присутні, людей", "Присутні, участей", "Людино-годин", "Без ПІБ (немає в системі)"]);
        foreach (var g in p.Participations.GroupBy(r => (Status: r.Briefing ? "Інструктаж" : Status(r.Status), Enterprise: names.Enterprise(r.EnterpriseId), Cluster: names.Cluster(r.EnterpriseId),
                         Function: names.Function(r.Function), Category: r.Category ?? ReportNames.Unknown)).OrderBy(g => g.Key))
        {
            var s = TrainingStats.Sum(g, withCancelled: true);
            Write(ws, row++, g.Key.Status, g.Key.Enterprise, g.Key.Cluster, g.Key.Function, g.Key.Category, s.PlannedPeople, s.PlannedParticipations, s.AttendedPeople + s.BriefedPeople,
                s.AttendedParticipations + s.BriefedParticipations, s.Hours + s.BriefingHours, 0);
        }
        foreach (var g in p.Briefings.Where(b => b.Outside > 0).GroupBy(b => (Enterprise: names.Enterprise(b.EnterpriseId), Cluster: names.Cluster(b.EnterpriseId))).OrderBy(g => g.Key))
            Write(ws, row++, "Інструктаж, без ПІБ", g.Key.Enterprise, g.Key.Cluster, "", "", 0, 0, 0, 0, 0, g.Sum(b => b.Outside));
        Finish(ws, 1, [24, 36, 20, 24, 24]);
    }

    private static void Events(IXLWorksheet ws, TrainingPeriod p, ReportNames names)
    {
        var rows = p.Participations.Where(r => !r.Briefing).ToLookup(r => r.SourceId);
        var row = Header(ws, 1, ["Дата", "Вид навчання", "Статус", "Перенесено", "Підприємство", "Кластер", "Заплановано", "Присутні", "Тривалість, годин", "Людино-годин"]);
        foreach (var e in p.Events)
        {
            var s = TrainingStats.Sum(rows[e.Id], withCancelled: true);
            Write(ws, row++, e.On, names.Course(e.CourseId), Status(e.Status), e.Rescheduled ? "так" : "", e.EnterpriseId is { } id ? names.Enterprise(id) : "уся компанія",
                e.EnterpriseId is { } c ? names.Cluster(c) : "", s.PlannedParticipations, s.AttendedParticipations, e.Hours, s.Hours);
        }
        Finish(ws, 1, [12, 44, 24, 14, 36, 20]);
    }

    private static void Participants(IXLWorksheet ws, TrainingPeriod p, ReportNames names)
    {
        var rows = p.Participations.Where(r => !r.Briefing).ToLookup(r => r.SourceId);
        var row = Header(ws, 1, ["Дата", "Вид навчання", "Статус", "Підприємство", "Підрозділ", "Функція", "Категорія", "Заплановано", "Присутні", "Людино-годин"]);
        foreach (var e in p.Events)
            foreach (var g in rows[e.Id].GroupBy(r => (Enterprise: names.Enterprise(r.EnterpriseId), Department: names.Department(r.DepartmentId), Function: names.Function(r.Function),
                         Category: r.Category ?? ReportNames.Unknown)).OrderBy(g => g.Key))
            {
                var s = TrainingStats.Sum(g, withCancelled: true);
                Write(ws, row++, e.On, names.Course(e.CourseId), Status(e.Status), g.Key.Enterprise, g.Key.Department, g.Key.Function, g.Key.Category, s.PlannedParticipations, s.AttendedParticipations, s.Hours);
            }
        Finish(ws, 1, [12, 44, 24, 36, 36, 24, 24]);
    }

    private static void Briefings(IXLWorksheet ws, TrainingPeriod p, ReportNames names)
    {
        var row = Header(ws, 1, ["Дата", "Вид навчання", "Підприємство", "Кластер", "Підрозділ", "Учасників поіменно", "Без ПІБ (немає в системі)", "Тривалість, годин", "Людино-годин поіменних"]);
        foreach (var b in p.Briefings)
            Write(ws, row++, b.On, b.CourseId is { } c ? names.Course(c) : "довільна тема", names.Enterprise(b.EnterpriseId), names.Cluster(b.EnterpriseId), names.Department(b.DepartmentId), b.Named, b.Outside, b.Hours,
                b.Named * b.Hours);
        Finish(ws, 1, [12, 44, 36, 20, 36]);
    }

    private static string Status(string status) => status switch
    {
        TrainingEventStatuses.Planned => "Заплановано",
        TrainingEventStatuses.InProgress => "Триває, факту немає",
        TrainingEventStatuses.Done => "Проведено",
        TrainingEventStatuses.Cancelled => "Скасовано",
        _ => status
    };

    private static int Header(IXLWorksheet ws, int row, string[] headers)
    {
        for (var i = 0; i < headers.Length; i++) ws.Cell(row, i + 1).Value = headers[i];
        ws.Row(row).Style.Font.Bold = true;
        ws.Row(row).Style.Alignment.WrapText = true;
        return row + 1;
    }

    /// <summary>Рядки пишуться як текст (не формули), дати — як дати.</summary>
    private static void Write(IXLWorksheet ws, int row, params object[] values)
    {
        for (var i = 0; i < values.Length; i++)
            ws.Cell(row, i + 1).Value = values[i] switch
            {
                int n => n,
                decimal d => d,
                DateOnly day => day.ToDateTime(TimeOnly.MinValue),
                var other => (string)other
            };
    }

    /// <summary>Ширини задано явно: автодобір потребує шрифтів, яких у контейнері може не бути.</summary>
    private static void Finish(IXLWorksheet ws, int headerRow, int[] widths)
    {
        var last = ws.Row(headerRow).LastCellUsed()!.Address.ColumnNumber;
        for (var i = 1; i <= last; i++) ws.Column(i).Width = i <= widths.Length ? widths[i - 1] : 16;
        ws.SheetView.FreezeRows(headerRow);
    }
}

/// <summary>Підсумки місяця по всій компанії.</summary>
public sealed record LearningMonthlyTotalsDto(int Events, int Done, int Cancelled, int Rescheduled, int Briefings, LearningTrainingStatDto Stat);

/// <summary><c>Month</c> — yyyy-MM; <c>Corrected</c> — дані змінилися після попередньої версії; <c>Totals</c> null — область вужча за «все».</summary>
public sealed record LearningMonthlyReportDto(string Month, int Version, DateTimeOffset GeneratedAt, bool ByJob, bool Corrected, LearningMonthlyTotalsDto? Totals);

public sealed record LearningMonthlyReportListDto(IReadOnlyList<LearningMonthlyReportDto> Items, bool CanDownload, bool CanGenerate);
