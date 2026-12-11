using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Hrm.Modules.Compensation.Application;

public static class CompErrors
{
    public const string StatsInvalid = "comp_salary_stats_invalid";
    public const string EnterpriseNotFound = "comp_enterprise_not_found";
    public const string DepartmentNotFound = "comp_department_not_found";
    public const string BadSource = "comp_import_bad_source";
}

/// <summary>
/// Імпорт діапазонів (адаптер <c>file</c>) і запити Compensation: статистика окладів (лише посада × підприємство, область «все» чи «підприємство»), поіменний
/// список «нижче діапазону» (область підрозділу), чинні діапазони, журнал імпортів, шаблон. Статистика й список пишуть <c>audit.access_log</c> до відповіді
/// (fail-closed: збій — 503 <c>access_log_unavailable</c> без даних).
/// </summary>
internal sealed partial class CompensationQueries(
    CompensationDbContext db, SalaryRangeImporter importer, CompAccess access, CompSettings settings, IDataScope dataScope, IOrgDirectory org,
    IEmployeeDirectory employees, IMetricFacts metricFacts, IAccessLog accessLog, IConfiguration configuration, TimeProvider time)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9:_-]{0,63}$")]
    private static partial Regex SourcePattern();

    // ---------------- Імпорт ----------------

    public async Task<SalaryRangeImportReportDto> Import(Stream file, string fileName, string? source, bool dryRun, bool confirmDeletes, CancellationToken ct)
    {
        // Повна заміна: з областю «все» — усе джерело; з областю «підприємство» — лише діапазони своїх підприємств (рядки без підприємства чи чужого — помилки).
        var scope = await access.Enterprises(CompensationPermissionCodes.Import, ct);
        if (!scope.Any) throw new ForbiddenException("Імпорт діапазонів — повна заміна: потрібна область «вся компанія» або «підприємство».");
        source = string.IsNullOrWhiteSpace(source) ? CompSourceSettings.Source(configuration) : source.Trim();
        if (!SourcePattern().IsMatch(source))
            throw new AppException(CompErrors.BadSource, "Джерело — код джерела оргструктури (латиниця, цифри, «:», «-», «_», до 64 символів).", StatusCodes.Status400BadRequest);
        return await importer.Apply(new FileSalaryRangeSource(file, fileName, source),
            new SalaryRangeApplyOptions(dryRun, confirmDeletes, access.Me, scope.All ? null : scope.Ids), ct);
    }

    public async Task<SalaryRangeImportRunPage> Imports(string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await access.Enterprises(CompensationPermissionCodes.Import, ct);
        if (!scope.Any) throw new ForbiddenException("Журнал імпортів діапазонів: потрібна область «вся компанія» або «підприємство».");
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Imports.AsNoTracking().AsQueryable();
        // Область «підприємство» бачить лише імпорти, що замінювали діапазони її підприємств (усі підприємства запуску — в області). Запуски з областю
        // «все» (усе джерело, enterprise_ids = null) і заглушка — лише для області «все»: їхні помилки стосуються всіх підприємств.
        if (!scope.All)
        {
            var mine = scope.Ids.ToArray();
            query = query.Where(r => r.EnterpriseIds != null && r.EnterpriseIds.All(e => mine.Contains(e)));
        }
        if (cursor is not null)
        {
            var (at, id) = Cursors.Read(cursor);
            query = query.Where(r => r.StartedAt < at || (r.StartedAt == at && r.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        var items = rows.Take(take).Select(r => new SalaryRangeImportRunDto(r.Id, r.Adapter, r.Source, r.StartedAt, r.FinishedAt, r.ByUserId, r.DryRun, r.Inserted,
            r.Replaced, r.Rejected, JsonSerializer.Deserialize<List<SalaryRangeRowErrorDto>>(r.Errors, JsonSerializerOptions.Web) ?? [])).ToList();
        return new SalaryRangeImportRunPage(items, rows.Count > take ? Cursors.Write(rows[take - 1].StartedAt, rows[take - 1].Id) : null);
    }

    // ---------------- Діапазони ----------------

    /// <summary>Чинні діапазони: загальні й підприємств, яких торкається область <c>comp.salary.read</c>.</summary>
    public async Task<SalaryRangePage> Ranges(Guid? positionId, string? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 100, 1, 500);
        var scope = await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct);
        var enterprises = await employees.ListEnterprises(ct);
        var visible = enterprises.Where(e => scope.Unrestricted || e.DepartmentIds.Any(scope.Allows)).Select(e => e.Id).ToList();
        var query = db.Ranges.AsNoTracking().Where(r => r.ReplacedAt == null && (r.EnterpriseId == null || visible.Contains(r.EnterpriseId.Value)));
        if (positionId is { } p) query = query.Where(r => r.PositionId == p);
        if (cursor is not null)
        {
            var (_, id) = Cursors.Read(cursor);
            query = query.Where(r => r.Id.CompareTo(id) > 0);
        }
        var rows = await query.OrderBy(r => r.Id).Take(take + 1).ToListAsync(ct);
        var positions = (await metricFacts.ListPositions(ct)).ToDictionary(x => x.Id, x => x.Name);
        var names = enterprises.ToDictionary(e => e.Id, e => e.Name);
        var items = rows.Take(take).Select(r => new SalaryRangeDto(r.Id, r.Source, r.PositionId, r.PositionId is { } pid ? positions.GetValueOrDefault(pid) : null, r.Grade,
            r.EnterpriseId, r.EnterpriseId is { } eid ? names.GetValueOrDefault(eid) : null, r.ValidFrom, r.Min, r.Mid, r.Max)).ToList();
        return new SalaryRangePage(items, rows.Count > take ? Cursors.Write(DateTimeOffset.UnixEpoch, rows[take - 1].Id) : null);
    }

    // ---------------- Статистика ----------------

    public async Task<SalaryStatsResult> Stats(string? asOf, string? cut, Guid? enterpriseId, Guid? positionId, CancellationToken ct)
    {
        var c = (cut ?? "").Trim();
        if (c == "position" ? enterpriseId is null || positionId is not null : c == "enterprise" ? positionId is null || enterpriseId is not null : true)
            throw new AppException(CompErrors.StatsInvalid,
                "Клітинка — посада × підприємство: cut=position з enterpriseId або cut=enterprise з positionId (інших фільтрів і «разом» немає).", StatusCodes.Status400BadRequest);
        var month = ParseMonth(asOf);
        var allowed = await access.Enterprises(CompensationPermissionCodes.SalaryStats, ct);
        var enterprises = await employees.ListEnterprises(ct);
        // Відсутнє підприємство — 404 для будь-якої області, як і чуже: відповідь не відрізняє «немає» від «не ваше».
        if (!allowed.Any || (enterpriseId is { } e && (!allowed.Allows(e) || enterprises.All(x => x.Id != e))))
            throw new NotFoundException(CompErrors.EnterpriseNotFound, "Підприємство не знайдено.");
        var config = await settings.Read(ct);

        var rows = await StatsSql(month, c, enterpriseId, positionId, ct);
        if (!allowed.All) rows = rows.Where(r => c == "position" || allowed.Ids.Contains(Guid.Parse(r.Cell))).ToList();
        var labels = c == "position"
            ? (await metricFacts.ListPositions(ct)).ToDictionary(x => x.Id.ToString(), x => x.Name)
            : enterprises.ToDictionary(x => x.Id.ToString(), x => x.Name);
        var cells = rows.Select(r =>
            {
                var v = SalaryStatsRules.Cell(r.N, r.Mean, r.Median, r.Min, r.Max, r.Below, config.MinGroup);
                return new SalaryStatsCellDto(r.Cell, labels.GetValueOrDefault(r.Cell) ?? r.Cell, v.Suppressed, v.N, v.Mean, v.Median, v.Min, v.Max, v.BelowRange);
            })
            .OrderBy(x => x.Label, StringComparer.CurrentCulture).ToList();

        // Журнал доступу до відповіді (fail-closed): підприємства, чиї оклади агреговано; фільтр і кількість клітинок — у details.
        var logged = c == "position" ? [enterpriseId!.Value] : cells.Select(x => Guid.Parse(x.Key)).ToList();
        await accessLog.RecordMany("comp_aggregate", logged.Count > 0 ? logged : [Guid.Empty], AccessActions.View,
            $"cut={c};month={month:yyyy-MM};enterpriseId={enterpriseId};positionId={positionId};cells={cells.Count}", ct);
        return new SalaryStatsResult(month.ToString("yyyy-MM", CultureInfo.InvariantCulture), c, enterpriseId, positionId, config.MinGroup, cells);
    }

    private sealed record StatsRow(
        string Cell, int N, [property: Sensitive] decimal? Mean, [property: Sensitive] decimal? Median, [property: Sensitive] decimal? Min,
        [property: Sensitive] decimal? Max, int Below)
    {
        // Автоматичний ToString запису надрукував би суми.
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append("Cell = ").Append(Cell).Append(", N = ").Append(N);
            return true;
        }
    }

    /// <summary>
    /// Агрегати клітинок у SQL (рядки окладів у пам'ять не читаються): спершу один оклад на особу в клітинці — відносини з найбільшою ставкою (далі за id
    /// відносин, детерміновано), щоб сумісник чи особа з кількома відносинами не важила більше за інших; «нижче діапазону» — особа, в якої нижче хоч одні
    /// відносини клітинки. Суми округлено до 100 грн (<c>round(x / 100) * 100</c>).
    /// </summary>
    private async Task<List<StatsRow>> StatsSql(DateOnly month, string cut, Guid? enterpriseId, Guid? positionId, CancellationToken ct)
    {
        var cell = cut == "position" ? "position_id" : "enterprise_id";
        var filter = cut == "position" ? "enterprise_id = @f" : "position_id = @f";
        var sql = $"""
            with people as (
                select distinct on ({cell}, person_id) {cell} as cell, person_id, salary_full_rate,
                       bool_or(below_range) over (partition by {cell}, person_id) as below
                from comp.salary_month
                where month = @m and salary_full_rate is not null and {filter}
                order by {cell}, person_id, fte desc, employment_id)
            select cell::text, count(*)::int,
                   round(avg(salary_full_rate) / 100) * 100,
                   round((percentile_cont(0.5) within group (order by salary_full_rate))::numeric / 100) * 100,
                   round(min(salary_full_rate) / 100) * 100,
                   round(max(salary_full_rate) / 100) * 100,
                   (count(*) filter (where below))::int
            from people
            group by cell
            """;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand(sql, connection);
            cmd.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Date) { Value = month });
            cmd.Parameters.Add(new NpgsqlParameter("f", NpgsqlDbType.Uuid) { Value = (cut == "position" ? enterpriseId : positionId)!.Value });
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var result = new List<StatsRow>();
            while (await reader.ReadAsync(ct))
                result.Add(new StatsRow(reader.GetString(0), reader.GetInt32(1), Dec(reader, 2), Dec(reader, 3), Dec(reader, 4), Dec(reader, 5), reader.GetInt32(6)));
            return result;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static decimal? Dec(System.Data.Common.DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDecimal(i);

    private DateOnly ParseMonth(string? value)
    {
        var current = Kyiv.MonthOf(Kyiv.Today(time));
        if (string.IsNullOrWhiteSpace(value)) return current;
        if (!DateOnly.TryParseExact(value.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) || month > current)
            throw new AppException(CompErrors.StatsInvalid, "asOf — місяць YYYY-MM, не в майбутньому.", StatusCodes.Status400BadRequest);
        return month;
    }

    // ---------------- Нижче діапазону ----------------

    /// <summary>
    /// Поіменний список останнього збереженого місяця знімка: оклад за повну ставку нижче мінімуму чинного діапазону. Область — <c>comp.salary.read</c> за
    /// поточним деревом Org; підрозділ поза областю — 404 (як відсутній). Кожен запит — рядок <c>audit.access_log</c> до відповіді (fail-closed).
    /// </summary>
    public async Task<BelowSalaryRangePage> BelowRange(Guid? departmentId, Guid? positionId, string? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var scope = await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct);
        IReadOnlyCollection<Guid>? departments = scope.Unrestricted ? null : scope.DepartmentIds;
        if (departmentId is { } d)
        {
            if (!scope.Allows(d) || !await org.DepartmentExists(d, ct)) throw new NotFoundException(CompErrors.DepartmentNotFound, "Підрозділ не знайдено.");
            departments = (await org.GetSubtree(d, ct)).Where(scope.Allows).ToList();
        }
        var month = await db.SalaryMonths.AsNoTracking().MaxAsync(s => (DateOnly?)s.Month, ct);
        var query = db.SalaryMonths.AsNoTracking().Where(s => s.Month == month && s.BelowRange && s.SalaryFullRate != null && s.RangeMin != null);
        if (departments is not null)
        {
            var ids = departments.ToList();
            query = query.Where(s => ids.Contains(s.DepartmentId));
        }
        if (positionId is { } p) query = query.Where(s => s.PositionId == p);
        if (cursor is not null)
        {
            var (_, after) = Cursors.Read(cursor);
            query = query.Where(s => s.EmploymentId.CompareTo(after) > 0);
        }
        var rows = month is null ? [] : await query.OrderBy(s => s.EmploymentId).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();

        // Журнал доступу до читання імен і відповіді: по рядку на кожні показані відносини; фільтр і кількість — у details.
        await accessLog.RecordMany("comp_below_range", page.Count > 0 ? page.Select(r => r.EmploymentId).ToList() : [Guid.Empty], AccessActions.List,
            $"month={month:yyyy-MM};departmentId={departmentId};positionId={positionId};count={page.Count}", ct);

        var cards = (await employees.GetCards(page.Select(r => r.PersonId).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId, c => c.FullName);
        var positionNames = page.Count == 0 ? [] : (await metricFacts.ListPositions(ct)).ToDictionary(x => x.Id, x => x.Name);
        var departmentNames = page.Count == 0 ? [] : (await metricFacts.ListDepartments(ct)).ToDictionary(x => x.Id, x => x.Name);
        var items = page.Select(r => new BelowSalaryRangeRowDto(r.EmploymentId, r.PersonId, cards.GetValueOrDefault(r.PersonId) ?? "—", r.PositionId,
            positionNames.GetValueOrDefault(r.PositionId) ?? "—", r.DepartmentId, departmentNames.GetValueOrDefault(r.DepartmentId) ?? "—", r.SalaryFullRate!.Value,
            r.RangeMin!.Value, r.RangeMin!.Value - r.SalaryFullRate!.Value)).ToList();
        return new BelowSalaryRangePage(month?.ToString("yyyy-MM", CultureInfo.InvariantCulture), items,
            rows.Count > take ? Cursors.Write(DateTimeOffset.UnixEpoch, page[^1].EmploymentId) : null);
    }
}

internal static class Cursors
{
    public static string Write(DateTimeOffset at, Guid id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{at.UtcTicks}:{id:N}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static (DateTimeOffset At, Guid Id) Read(string cursor)
    {
        try
        {
            var s = cursor.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s)).Split(':');
            return (new DateTimeOffset(long.Parse(parts[0], CultureInfo.InvariantCulture), TimeSpan.Zero), Guid.ParseExact(parts[1], "N"));
        }
        catch (Exception ex) when (ex is FormatException or IndexOutOfRangeException or ArgumentException)
        {
            throw new AppException("validation", "Некоректний курсор.", StatusCodes.Status400BadRequest);
        }
    }
}
