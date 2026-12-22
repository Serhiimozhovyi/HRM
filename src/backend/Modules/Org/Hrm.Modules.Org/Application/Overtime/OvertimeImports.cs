using System.Globalization;
using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Org.Application.Absences;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Org.Application.Overtime;

public sealed record OvertimeRowErrorDto(int Row, string ExtRef, string Code);

/// <summary><c>applied: false</c> — нічого не змінено. <c>existing</c> — скільки рядків цих місяців уже було, <c>lost</c> — скількох із них у файлі немає.</summary>
public sealed record OvertimeImportReportDto(
    Guid ImportId, bool DryRun, bool Applied, IReadOnlyList<string> Periods, int Rows, int People, int Existing, int Lost, int Rejected, IReadOnlyList<OvertimeRowErrorDto> Errors);

public sealed record OvertimeImportRunDto(
    Guid Id, DateTimeOffset StartedAt, bool DryRun, bool Applied, IReadOnlyList<string> Periods, int Rows, int People, int Rejected, IReadOnlyList<OvertimeRowErrorDto> Errors);

/// <summary>
/// Табель понаднормових (Q-325): файл <c>.xlsx</c>, аркуш <c>overtime</c>. Повністю замінює години своїх місяців у підрозділах області <c>org.import</c>; хоч
/// одна помилка рядка — нічого не змінено. Годин у звіті, журналі й логах немає.
/// </summary>
internal sealed class OvertimeImports(
    OrgDbContext db, IDataScope scope, ICurrentUser user, ISettings settings, TimeProvider time, IEnumerable<IOvertimeSource> sources, IConfiguration configuration,
    IHostEnvironment environment) : IOvertimeJobs
{
    public const string Sheet = "overtime";
    public static readonly string[] Columns = ["employee_ext_ref", "month", "hours"];
    private const string Lock = "org.overtime_month";
    private const int MaxErrors = 1000;
    private const int HistorySize = 20;

    public async Task<OvertimeImportReportDto> ImportFile(Stream file, string source, bool dryRun, bool confirmDeletes, CancellationToken ct)
    {
        XlsxGuard.Check(file);
        XLWorkbook workbook;
        try { workbook = new XLWorkbook(file); }
        catch (Exception) { throw new AppException("org_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).", 400); }
        using var _ = workbook;
        var current = Month(Kyiv.Today(time));
        var rows = new List<OvertimeRow>();
        var errors = new List<OvertimeError>();
        foreach (var r in XlsxSheets.Rows(workbook, Sheet, Columns))
        {
            var (row, error) = OvertimeRules.Parse(r.RowNumber, r["employee_ext_ref"], r["month"], r["hours"], current);
            if (row is null) errors.Add(new OvertimeError(r.RowNumber, r["employee_ext_ref"], error!));
            else rows.Add(row);
        }
        if (rows.Count == 0 && errors.Count == 0) throw new AppException("org_import_bad_file", $"Аркуш «{Sheet}» порожній.", 400);
        return await Apply(source, rows, errors, await scope.DepartmentIds(OrgPermissions.Import, ct), dryRun, confirmDeletes, user.UserId, ct);
    }

    private async Task<OvertimeImportReportDto> Apply(
        string source, IReadOnlyList<OvertimeRow> rows, List<OvertimeError> errors, DepartmentScope area, bool dryRun, bool confirmDeletes, Guid? by, CancellationToken ct)
    {
        var importId = Guid.CreateVersion7();
        var all = area.Unrestricted;
        var allowed = area.DepartmentIds.ToArray();
        var staff = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where e.Source == source && (all || allowed.Contains(s.DepartmentId))
            select new { e.Id, e.ExtRef, e.PersonId, e.StartDate, e.EndDate }).ToDictionaryAsync(e => e.ExtRef, StringComparer.Ordinal, ct);
        var lines = new Dictionary<(Guid EmploymentId, DateOnly Month), OvertimeMonth>();
        foreach (var r in rows)
        {
            // Працівник поза областю — той самий код, що й невідомий: звіт не підказує, які коди існують.
            var code = !staff.TryGetValue(r.ExtRef, out var e) ? OvertimeErrorCodes.PersonNotFound
                : e.StartDate >= r.Month.AddMonths(1) || e.EndDate < r.Month ? OvertimeErrorCodes.NotEmployed
                : !lines.TryAdd((e.Id, r.Month), new OvertimeMonth { Source = source, EmploymentId = e.Id, PersonId = e.PersonId, Month = r.Month, Hours = r.Hours, ImportId = importId })
                    ? OvertimeErrorCodes.Duplicate : null;
            if (code is not null) errors.Add(new OvertimeError(r.Row, r.ExtRef, code));
        }

        var months = lines.Keys.Select(k => k.Month).Distinct().Order().ToArray();
        var apply = !dryRun && errors.Count == 0;
        var maxRows = Math.Clamp(await settings.Get(OrgAbsenceSettings.DeleteMaxRows, OrgAbsenceSettings.DefaultDeleteMaxRows, ct), 0, 1_000_000);
        var maxPercent = Math.Clamp(await settings.Get(OrgAbsenceSettings.DeleteMaxPercent, OrgAbsenceSettings.DefaultDeleteMaxPercent, ct), 0, 100);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({Lock}))", ct);
            var stored = await (
                from o in db.OvertimeMonths
                join e in db.Employments on o.EmploymentId equals e.Id
                join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
                where o.Source == source && months.Contains(o.Month) && (all || allowed.Contains(s.DepartmentId))
                select o).ToListAsync(ct);
            var lost = stored.Where(o => !lines.ContainsKey((o.EmploymentId, o.Month))).ToList();
            if (apply && !confirmDeletes && OrgAbsenceSettings.ExceedsMassDelete(lost.Count, stored.Count, maxRows, maxPercent))
                throw new AppException("confirmation_required", $"Файл прибирає {lost.Count} з {stored.Count} наявних рядків: підтвердіть заміну (confirmDeletes=true).",
                    409, new Dictionary<string, object?> { ["lost"] = lost.Count, ["existing"] = stored.Count });

            if (apply)
            {
                db.OvertimeMonths.RemoveRange(lost);
                var known = stored.ToDictionary(o => (o.EmploymentId, o.Month));
                foreach (var (key, line) in lines)
                    if (known.TryGetValue(key, out var old)) (old.Hours, old.ImportId) = (line.Hours, importId);
                    else db.OvertimeMonths.Add(line);
            }
            var shown = errors.OrderBy(e => e.Row).Take(MaxErrors).Select(e => new OvertimeRowErrorDto(e.Row, e.ExtRef.Length > 100 ? e.ExtRef[..100] : e.ExtRef, e.Code)).ToList();
            var people = lines.Values.Select(l => l.PersonId).Distinct().Count();
            db.OvertimeImports.Add(new OvertimeImport(importId, source, time.GetUtcNow(), by, dryRun, apply, months, lines.Count, people, errors.Count,
                JsonSerializer.Serialize(shown, JsonSerializerOptions.Web)));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new OvertimeImportReportDto(importId, dryRun, apply, Text(months), lines.Count, people, stored.Count, lost.Count, errors.Count, shown);
        });
    }

    /// <summary>Останні завантаження; з обмеженою областю — лише власні.</summary>
    public async Task<IReadOnlyList<OvertimeImportRunDto>> List(CancellationToken ct)
    {
        var all = (await scope.DepartmentIds(OrgPermissions.Import, ct)).Unrestricted;
        var me = user.UserId;
        var rows = await db.OvertimeImports.AsNoTracking().Where(r => all || r.ByUserId == me).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(HistorySize).ToListAsync(ct);
        return rows.Select(r => new OvertimeImportRunDto(r.Id, r.StartedAt, r.DryRun, r.Applied, Text(r.Months), r.Rows, r.People, r.Rejected,
            JsonSerializer.Deserialize<List<OvertimeRowErrorDto>>(r.Errors, JsonSerializerOptions.Web) ?? [])).ToList();
    }

    public async Task<bool> Sync(CancellationToken ct = default)
    {
        var name = configuration["Org:Overtime:Adapter"]?.Trim();
        if (string.IsNullOrEmpty(name)) return false;
        OvertimeAdapters.Validate(configuration, environment.EnvironmentName);
        var adapter = sources.First(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        var current = Month(Kyiv.Today(time));
        var rows = await adapter.Fetch(current.AddMonths(-3), current.AddMonths(-1), ct);
        return rows.Count > 0 && (await Apply(adapter.Source, rows, [], new DepartmentScope(true, new HashSet<Guid>(), false), false, true, null, ct)).Applied;
    }

    public async Task<int> PurgeExpired(CancellationToken ct = default)
    {
        var months = Math.Clamp(await settings.Get(OrgAbsenceSettings.RetentionMonths, OrgAbsenceSettings.DefaultRetentionMonths, ct), 1, 240);
        var cutoff = Month(Kyiv.Today(time)).AddMonths(-months);
        var total = 0;
        while (true)
        {
            db.ChangeTracker.Clear();
            var batch = await db.OvertimeMonths.Where(o => o.Month < cutoff).OrderBy(o => o.Id).Take(1000).ToListAsync(ct);
            if (batch.Count == 0) return total;
            db.OvertimeMonths.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            total += batch.Count;
        }
    }

    /// <summary>Порожній шаблон з аркушем «довідка», без прикладів реальних даних.</summary>
    public static byte[] Template()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(Sheet);
        for (var i = 0; i < Columns.Length; i++) ws.Cell(1, i + 1).Value = Columns[i];
        ws.Column(2).Style.NumberFormat.Format = "@";
        var help = wb.AddWorksheet("довідка");
        string[][] lines =
        [
            ["поле", "опис"],
            ["employee_ext_ref", "Код працівника в 1С (як ext_ref на аркуші employees файлу оргструктури). ПІБ не додавайте"],
            ["month", "Місяць, РРРР-ММ. Кілька місяців можна подати одним файлом"],
            ["hours", "Години понад норму за місяць; 0 — працював у межах норми"],
            ["", "Подайте всіх працівників табеля, також із нулем: середнє й частки рахуються за тими, хто є у файлі"],
            ["", "Файл повністю замінює години своїх місяців. Якщо є хоч одна помилка, нічого не змінюється"]
        ];
        for (var r = 0; r < lines.Length; r++)
            for (var c = 0; c < lines[r].Length; c++) help.Cell(r + 1, c + 1).Value = lines[r][c];
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static DateOnly Month(DateOnly day) => new(day.Year, day.Month, 1);
    private static string[] Text(IEnumerable<DateOnly> months) => months.Select(m => m.ToString("yyyy-MM", CultureInfo.InvariantCulture)).ToArray();
}
