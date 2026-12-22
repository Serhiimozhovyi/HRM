using System.Globalization;
using System.Text.Json;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Reports.Application;

/// <summary>Фільтри запиту метрики (рядки запиту).</summary>
public sealed record HrMetricFilterQuery(
    Guid? DepartmentId = null, Guid? EnterpriseId = null, string? Segment = null, string? Function = null, Guid? PositionId = null, string? Category = null,
    string? EmploymentType = null);

/// <summary>
/// API HR-метрик (TDD «Ендпоінти»): одна метрика на запит, значення рахує SQL (<see cref="MetricSql"/>), приховування — над лічильниками різних осіб
/// (<see cref="GridSuppression"/>). Область — <see cref="IDataScope"/> дозволу метрики за поточним деревом Org; розріз групує за деревом місяця.
/// </summary>
internal sealed class MetricService(
    ReportsDbContext db, MetricSql sql, SnapshotBuilder builder, ReportsSettings settings, IDataScope dataScope, ICurrentUser user, IFeatureToggles toggles,
    IAccessLog accessLog, IMetricFacts metricFacts, IExitFacts exitFacts, TimeProvider time, ICorrelation correlation)
{
    private const string Undisclosed = "undisclosed";

    private sealed record Period(string Name, DateOnly Start, IReadOnlyList<DateOnly> Months, DateOnly Last, DateOnly AsOf, int Days);

    private sealed record Dept(Guid Id, Guid? ParentId, string Path, int Depth, string Name, Guid EnterpriseId);

    /// <summary>Розраховані значення: клітинки (ключ, назва, складові) і «разом».</summary>
    private sealed record Computed(IReadOnlyList<HrMetricCellDto> Cells, IReadOnlyDictionary<string, SuppressedValueDto> Total);

    private sealed class Ctx
    {
        public required DateOnly Today { get; init; }
        public required ReportsConfig Config { get; init; }
        public required IReadOnlyDictionary<DateOnly, MonthState> States { get; init; }
    }

    // ---------------- Каталог ----------------

    public async Task<HrMetricCatalogDto> Catalog(CancellationToken ct)
    {
        var config = await settings.Read(ct);
        var military = await toggles.IsEnabled(ReportsFeatureKeys.Military, ct);
        var overtime = await toggles.IsEnabled(OrgFeatureKeys.Overtime, ct);
        return new HrMetricCatalogDto(
            MetricCatalog.All.Select(m => new HrMetricDefinitionDto(m.Code, m.Title, m.Formula, m.Components, m.Cuts, m.Filters, MetricCatalog.Periods, m.Sensitive,
                user.Has(m.Permission) && (m.Code != "military" || military) && (m.Code != "overtime" || overtime))).ToList(),
            config.MinGroup, config.EarlyLeaveDays, config.SensitiveDepths, config.EarlyLeaveDaysLong, config.StaffingMinPct, config.MilitaryQuotaPct);
    }

    // ---------------- Значення ----------------

    /// <summary>
    /// Запити однієї відповіді метрики — в одній транзакції <c>REPEATABLE READ READ ONLY</c>: стан місяців, дерево, «разом», клітинки й доповнення бачать
    /// один знімок БД, навіть якщо паралельно перебудовується місяць (інакше «разом» і клітинки з різних версій дали б різницю, яка нічого не означає або
    /// відкриває приховане).
    /// </summary>
    private async Task<T> ReadOnly<T>(Func<Task<T>> body, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null) return await body();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        await db.Database.ExecuteSqlRawAsync("set transaction read only", ct);
        var result = await body();
        await tx.CommitAsync(ct);
        return result;
    }

    public Task<HrMetricValuesResult> Values(string? metric, string? period, string? anchor, string? cut, HrMetricFilterQuery filters, CancellationToken ct) =>
        ReadOnly(() => ValuesCore(metric, period, anchor, cut, filters, ct), ct);

    public Task<HrMetricSeriesResult> Series(string? metric, string? from, string? to, HrMetricFilterQuery filters, CancellationToken ct) =>
        ReadOnly(() => SeriesCore(metric, from, to, filters, ct), ct);

    public Task<HrMetricSummaryDto> Summary(string? period, string? anchor, Guid? departmentId, Guid? enterpriseId, CancellationToken ct) =>
        ReadOnly(() => SummaryCore(period, anchor, departmentId, enterpriseId, ct), ct);

    private async Task<HrMetricValuesResult> ValuesCore(string? metric, string? period, string? anchor, string? cut, HrMetricFilterQuery filters, CancellationToken ct)
    {
        var def = await Authorize(metric, ct);
        var ctx = await Context(ct);
        var p = ParsePeriod(period, anchor, ctx.Today);
        var cutValue = string.IsNullOrWhiteSpace(cut) ? "none" : cut.Trim();
        var f = Normalize(filters);
        var computed = await Compute(def, p, cutValue, f, ctx, ct);
        var (status, builtAt, approximate) = Status(p, ctx);
        return new HrMetricValuesResult(def.Code, p.Name, p.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture), cutValue, status, builtAt, approximate,
            computed.Cells, new HrMetricTotalDto(computed.Total)) { ComponentLabels = await ComponentLabels(def, computed, ct) };
    }

    /// <summary>Назви кодів причин, що є у відповіді; код без назви в довіднику лишається кодом.</summary>
    private async Task<IReadOnlyDictionary<string, string>> ComponentLabels(MetricDef def, Computed computed, CancellationToken ct)
    {
        if (def.Code != "exit_reasons") return new Dictionary<string, string>();
        var source = await exitFacts.ListReasonLabels(ct);
        return computed.Cells.SelectMany(c => c.Values.Keys).Concat(computed.Total.Keys).Distinct().Where(k => !def.Components.Contains(k))
            .ToDictionary(k => k, k => source.GetValueOrDefault(k) ?? k, StringComparer.Ordinal);
    }

    private async Task<HrMetricSeriesResult> SeriesCore(string? metric, string? from, string? to, HrMetricFilterQuery filters, CancellationToken ct)
    {
        var def = await Authorize(metric, ct);
        var ctx = await Context(ct);
        var current = SnapshotBuilder.MonthOf(ctx.Today);
        var end = to is null ? current : ParseMonth(to) ?? throw PeriodError();
        var start = from is null ? end.AddMonths(-11) : ParseMonth(from) ?? throw PeriodError();
        if (end > current || start > end || Months(start, end) > 60) throw PeriodError();
        var f = Normalize(filters);
        var points = new List<HrMetricSeriesPointDto>();
        for (var m = start; m <= end; m = m.AddMonths(1))
        {
            var p = MonthPeriod("month", m, [m], ctx.Today);
            var computed = await Compute(def, p, "none", f, ctx, ct);
            var (status, _, approximate) = Status(p, ctx);
            points.Add(new HrMetricSeriesPointDto(m.ToString("yyyy-MM", CultureInfo.InvariantCulture), status, approximate, computed.Total));
        }
        return new HrMetricSeriesResult(def.Code, points);
    }

    private async Task<HrMetricSummaryDto> SummaryCore(string? period, string? anchor, Guid? departmentId, Guid? enterpriseId, CancellationToken ct)
    {
        var ctx = await Context(ct);
        var p = ParsePeriod(period, anchor, ctx.Today);
        var f = new MetricFilters(DepartmentId: departmentId, EnterpriseId: enterpriseId);
        var workforce = new Dictionary<string, IReadOnlyDictionary<string, SuppressedValueDto>>(StringComparer.Ordinal);
        foreach (var code in new[] { "headcount", "fte", "headcount_avg", "staffing_rate", "staffing_deficit", "vacancies", "turnover" })
        {
            var def = MetricCatalog.Find(code)!;
            var total = (await Compute(def, p, "none", f, ctx, ct, kinds: false)).Total;
            workforce[code] = total;
        }

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SuppressedValueDto>>? exits = null;
        if (user.Has(ReportsPermissionCodes.MetricsExits))
        {
            var turnover = await SensitiveTotal(MetricCatalog.Find("turnover")!, p, f, ctx, ct, kinds: true);
            var early = await SensitiveTotal(MetricCatalog.Find("early_turnover")!, p, f, ctx, ct);
            var reasons = await SensitiveTotal(MetricCatalog.Find("exit_reasons")!, p, f, ctx, ct);
            var tenure = await SensitiveTotal(MetricCatalog.Find("tenure")!, p, f, ctx, ct);
            if (turnover is not null && early is not null && reasons is not null && tenure is not null)
                exits = new Dictionary<string, IReadOnlyDictionary<string, SuppressedValueDto>>(StringComparer.Ordinal)
                {
                    ["turnover"] = turnover.Where(x => MetricCatalog.TurnoverKinds.Contains(x.Key)).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal),
                    ["early_turnover"] = early,
                    ["exit_reasons"] = new Dictionary<string, SuppressedValueDto> { ["known_share"] = reasons.GetValueOrDefault("known_share") ?? SuppressedValueDto.None },
                    ["tenure"] = tenure
                };
        }
        var absence = user.Has(ReportsPermissionCodes.MetricsAbsence) ? await SensitiveTotal(MetricCatalog.Find("absence")!, p, f, ctx, ct) : null;

        var absentRates = user.Has(ReportsPermissionCodes.MetricsAbsence) ? await SensitiveTotal(MetricCatalog.Find("absent_rates")!, p, f, ctx, ct) : null;

        var overtime = user.Has(ReportsPermissionCodes.MetricsAbsence) && await toggles.IsEnabled(OrgFeatureKeys.Overtime, ct)
            ? await SensitiveTotal(MetricCatalog.Find("overtime")!, p, f, ctx, ct) : null;

        IReadOnlyDictionary<string, SuppressedValueDto>? military = null;
        if (user.Has(ReportsPermissionCodes.MetricsMilitary) && await toggles.IsEnabled(ReportsFeatureKeys.Military, ct) && departmentId is null)
        {
            var allowed = await MilitaryEnterprises(ct);
            if (allowed.Any && (enterpriseId is null || allowed.Allows(enterpriseId.Value)))
                military = (await Military(p, "none", f, ctx, allowed, ct)).Total;
        }

        var (status, builtAt, approximate) = Status(p, ctx);
        return new HrMetricSummaryDto(p.Name, p.Start.ToString("yyyy-MM", CultureInfo.InvariantCulture), status, builtAt, approximate, await Sources(p.Last, ct),
            workforce, exits, absence, military) { AbsentRates = absentRates, Overtime = overtime };
    }

    /// <summary>
    /// «Разом» чутливої метрики для огляду: фільтр підприємства замінюється клітинкою розрізу <c>enterprise</c> (те саме приховування, що в розрізі);
    /// недозволений фільтр підрозділу — секція null. Обидва фільтри: підрозділ цього підприємства (за деревом місяця) — фільтр підрозділу (піддерево
    /// й так у межах підприємства), іншого підприємства — секція null, а не мовчазне відкидання фільтра підприємства.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, SuppressedValueDto>?> SensitiveTotal(MetricDef def, Period p, MetricFilters f, Ctx ctx, CancellationToken ct, bool kinds = true)
    {
        try
        {
            if (f is { EnterpriseId: { } both, DepartmentId: { } department }
                && !await db.DepartmentMonths.AsNoTracking().AnyAsync(d => d.Month == p.Last && d.DepartmentId == department && d.EnterpriseId == both, ct))
                return null;
            if (f.EnterpriseId is { } enterprise && f.DepartmentId is null)
            {
                var byEnterprise = await Compute(def, p, "enterprise", new MetricFilters(), ctx, ct, kinds);
                var cell = byEnterprise.Cells.FirstOrDefault(c => c.Key == enterprise.ToString());
                return cell?.Values ?? def.Components.ToDictionary(c => c, _ => SuppressedValueDto.None, StringComparer.Ordinal);
            }
            return (await Compute(def, p, "none", new MetricFilters(DepartmentId: f.DepartmentId), ctx, ct, kinds)).Total;
        }
        catch (AppException ex) when (ex.Code == HrMetricErrors.FilterNotAllowed)
        {
            return null;
        }
    }

    private async Task<MetricDef> Authorize(string? metric, CancellationToken ct)
    {
        var def = MetricCatalog.Find(metric) ?? throw new AppException(HrMetricErrors.Unknown, "Невідома метрика.", StatusCodes.Status400BadRequest);
        if (!user.Has(def.Permission)) throw new AppException(HrMetricErrors.Forbidden, "Немає дозволу на цю метрику.", StatusCodes.Status403Forbidden);
        if ((def.Code == "military" && !await toggles.IsEnabled(ReportsFeatureKeys.Military, ct)) || (def.Code == "overtime" && !await toggles.IsEnabled(OrgFeatureKeys.Overtime, ct)))
            throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
        return def;
    }

    private async Task<Ctx> Context(CancellationToken ct) =>
        new() { Today = builder.Today(), Config = await settings.Read(ct), States = await builder.States(ct) };

    private static AppException PeriodError() =>
        new(HrMetricErrors.PeriodInvalid, "Період: month, quarter або year; anchor, from, to — YYYY-MM, не в майбутньому (ряд — до 60 місяців).", StatusCodes.Status400BadRequest);

    private static DateOnly? ParseMonth(string value) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static int Months(DateOnly from, DateOnly to) => (to.Year - from.Year) * 12 + to.Month - from.Month + 1;

    private static Period ParsePeriod(string? period, string? anchor, DateOnly today)
    {
        var name = string.IsNullOrWhiteSpace(period) ? "month" : period.Trim();
        if (!MetricCatalog.Periods.Contains(name)) throw PeriodError();
        var current = SnapshotBuilder.MonthOf(today);
        var month = anchor is null ? current : ParseMonth(anchor) ?? throw PeriodError();
        var (start, end) = SmallCellSuppression.Period(name, month);
        if (start > current) throw PeriodError();
        var months = new List<DateOnly>();
        for (var m = start; m < end && m <= current; m = m.AddMonths(1)) months.Add(m);
        return MonthPeriod(name, start, months, today);
    }

    private static Period MonthPeriod(string name, DateOnly start, IReadOnlyList<DateOnly> months, DateOnly today)
    {
        var last = months[^1];
        var asOf = SnapshotCalculator.EffectiveEnd(last, today);
        return new Period(name, start, months, last, asOf, asOf.DayNumber - start.DayNumber + 1);
    }

    private static (string Status, DateTimeOffset? BuiltAt, IReadOnlyList<string> Approximate) Status(Period p, Ctx ctx)
    {
        var states = p.Months.Select(m => ctx.States.GetValueOrDefault(m)).ToList();
        var last = ctx.States.GetValueOrDefault(p.Last);
        var status = last is null ? "missing" : last.Status == SnapshotStatuses.Closed ? "closed" : "open";
        var approximate = states.Where(s => s is not null).SelectMany(s => s!.Approximate).Distinct().Order(StringComparer.Ordinal).ToList();
        return (status, states.Where(s => s is not null).Max(s => s!.BuiltAt), approximate);
    }

    private static string? Code(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToLowerInvariant();
        return v.Length > 64 ? throw new AppException("validation", "Значення фільтра — до 64 символів.", StatusCodes.Status400BadRequest) : v;
    }

    private static MetricFilters Normalize(HrMetricFilterQuery q) =>
        new(q.DepartmentId, q.EnterpriseId, Code(q.Segment), Code(q.Function), q.PositionId, Code(q.Category), Code(q.EmploymentType));

    private static IEnumerable<string> FilterNames(MetricFilters f)
    {
        if (f.DepartmentId is not null) yield return "departmentId";
        if (f.EnterpriseId is not null) yield return "enterpriseId";
        if (f.Segment is not null) yield return "segment";
        if (f.Function is not null) yield return "function";
        if (f.PositionId is not null) yield return "positionId";
        if (f.Category is not null) yield return "category";
        if (f.EmploymentType is not null) yield return "employmentType";
    }

    private static AppException FilterError() =>
        new(HrMetricErrors.FilterNotAllowed,
            "Для чутливої метрики дозволено розріз none, enterprise чи department і лише фільтр підрозділу на дозволених глибинах.", StatusCodes.Status400BadRequest);

    // ---------------- Розрахунок ----------------

    private async Task<Computed> Compute(MetricDef def, Period p, string cut, MetricFilters f, Ctx ctx, CancellationToken ct, bool kinds = true, bool forHiding = false)
    {
        if (!MetricCatalog.AllCuts.Contains(cut)) throw new AppException(HrMetricErrors.CutInvalid, "Невідомий розріз.", StatusCodes.Status400BadRequest);
        var notAllowedFilter = FilterNames(f).Any(n => !def.Filters.Contains(n));
        if (def.Sensitive && def.Code != "military" && (!def.Cuts.Contains(cut) || notAllowedFilter)) throw FilterError();
        if (!def.Cuts.Contains(cut)) throw new AppException(HrMetricErrors.CutInvalid, "Розріз недоступний для цієї метрики.", StatusCodes.Status400BadRequest);
        if (notAllowedFilter) throw new AppException(HrMetricErrors.FilterNotAllowed, "Фільтр недоступний для цієї метрики.", StatusCodes.Status400BadRequest);

        if (def.Code == "military")
        {
            var allowed = await MilitaryEnterprises(ct);
            if (!allowed.Any || (f.EnterpriseId is { } e && !allowed.Allows(e)))
                throw new NotFoundException(HrMetricErrors.EnterpriseNotFound, "Підприємство не знайдено.");
            // Клітинка сегмента з фільтром підприємства — частина сегмента, що разом із сегментом відкриває інші підприємства відніманням.
            if (cut == "segment" && f.EnterpriseId is not null)
                throw new AppException(HrMetricErrors.FilterNotAllowed, "Для військових лічильників розріз segment не поєднується з фільтром підприємства.",
                    StatusCodes.Status400BadRequest);
            return await Military(p, cut, f, ctx, allowed, ct);
        }

        var scope = await dataScope.DepartmentIds(def.Permission, ct);
        var departments = await Departments(p.Last, ct);
        if (f.DepartmentId is { } fd && (!scope.Allows(fd) || (!departments.ContainsKey(fd) && !await DepartmentExists(fd, ct))))
            throw new NotFoundException(HrMetricErrors.DepartmentNotFound, "Підрозділ не знайдено.");

        if (!ctx.States.ContainsKey(p.Last))
            return new Computed([], def.Components.ToDictionary(c => c, _ => SuppressedValueDto.None, StringComparer.Ordinal));

        var depths = ctx.Config.SensitiveDepths;
        // Види плинності — чутливі: лише з reports.metrics.exits у тій самій області і в межах обмежень чутливих метрик (тоді й клітинки розрізу
        // за підрозділом — як у чутливих метрик); інакше лише загальна плинність.
        var withKinds = def.Code == "turnover" && kinds && user.Has(ReportsPermissionCodes.MetricsExits) && await SameScope(scope, ReportsPermissionCodes.MetricsExits, ct)
                        && MetricCatalog.SensitiveCuts.Contains(cut) && FilterNames(f).All(n => n == "departmentId")
                        && (f.DepartmentId is not { } kd || (departments.TryGetValue(kd, out var kdd) && depths.Contains(kdd.Depth)));
        List<Dept>? deptCells = null;
        if (cut == "department")
        {
            if (def.Sensitive) deptCells = SensitiveCells(f.DepartmentId, departments, scope, depths);
            else if (withKinds)
            {
                try { deptCells = SensitiveCells(f.DepartmentId, departments, scope, depths); }
                catch (AppException ex) when (ex.Code == HrMetricErrors.FilterNotAllowed) { withKinds = false; }
            }
            deptCells ??= ChildCells(f.DepartmentId, departments, scope);
            // Обмеження стосується розміру відповіді; розріз для звірки прихованого назовні не йде.
            if (!forHiding && deptCells.Count > ctx.Config.MaxCells) throw TooMany(ctx.Config.MaxCells);
        }
        if (def.Sensitive && f.DepartmentId is { } sd && departments.TryGetValue(sd, out var filterDept) && !depths.Contains(filterDept.Depth)) throw FilterError();

        var cells = deptCells?.Select(d => new DepartmentCell(d.Id)).ToList();
        RowSet Set(MetricBase b, IReadOnlyList<DateOnly> months, string c, bool complement = false) =>
            new(b, months, scope.Unrestricted, scope.DepartmentIds, f, c, c == "department" ? cells : null, complement);

        var values = new Dictionary<string, Dictionary<string, SuppressedValueDto>>(StringComparer.Ordinal);
        var total = new Dictionary<string, SuppressedValueDto>(StringComparer.Ordinal);
        void Put(string cell, string comp, SuppressedValueDto v)
        {
            if (cell == GridSuppression.Total) { total[comp] = v; return; }
            if (!values.TryGetValue(cell, out var d)) values[cell] = d = new Dictionary<string, SuppressedValueDto>(StringComparer.Ordinal);
            d[comp] = v;
        }
        static SuppressedValueDto V(decimal? v) => new(v, false);

        // Запит для клітинок розрізу і для «разом» (рядок з ключем GridSuppression.Total).
        async Task<List<T>> Both<T>(Func<string, Task<List<T>>> q)
        {
            var result = new List<T>();
            if (cut != "none") result.AddRange(await q(cut));
            result.AddRange(await q("none"));
            return result;
        }

        var min = ctx.Config.MinGroup;
        switch (def.Code)
        {
            case "headcount" or "fte":
                foreach (var (cell, people, fte) in await Both(c => sql.Headcount(Set(MetricBase.Employment, p.Months, c), p.Last, ct)))
                    Put(cell, "value", V(def.Code == "headcount" ? people : Math.Round(fte, 2)));
                break;
            case "headcount_avg":
                foreach (var (cell, days) in await Both(c => sql.PersonDays(Set(MetricBase.Employment, p.Months, c), ct)))
                    Put(cell, "value", V(Math.Round((decimal)days / p.Days, 1, MidpointRounding.AwayFromZero)));
                break;
            case "staffing_rate":
                if (cut == "employment_type" || f.EmploymentType is not null) break;
                foreach (var (cell, filled, rate, over) in await Both(c => sql.Staffing(Set(MetricBase.Staffing, p.Months, c), p.Last, ct)))
                {
                    Put(cell, "value", V(MetricFormulas.Percent(filled, rate)));
                    Put(cell, "planned", V(rate));
                    Put(cell, "filled", V(filled));
                    Put(cell, "vacant", V(rate - filled));
                    Put(cell, "vacant_share", V(MetricFormulas.Percent(rate - filled, rate)));
                    Put(cell, "over_plan", V(over));
                }
                break;
            case "staffing_deficit":
            {
                var window = Enumerable.Range(0, 12).Select(i => p.Last.AddMonths(i - 11)).ToList();
                foreach (var g in (await Both(c => sql.StaffingByMonth(Set(MetricBase.Staffing, window, c), ct))).GroupBy(x => x.Cell))
                {
                    // Клітинки, яких у штатному розписі останнього місяця вже немає (скасована посада), не показуємо.
                    if (g.Key != GridSuppression.Total && g.All(x => x.Month != p.Last)) continue;
                    var byMonth = g.ToDictionary(x => x.Month, x => MetricFormulas.Percent(x.Filled, x.Rate));
                    var (below, streak) = MetricFormulas.Deficit(window.Select(m => byMonth.GetValueOrDefault(m)).ToList(), ctx.Config.StaffingMinPct);
                    Put(g.Key, "months_below", V(below));
                    Put(g.Key, "streak", V(streak));
                }
                break;
            }
            case "vacancies":
                foreach (var (cell, open, openings, age, over60, over90) in await Both(c => sql.Vacancies(Set(MetricBase.Vacancy, p.Months, c), p.Last, ct)))
                {
                    Put(cell, "open", V(open));
                    Put(cell, "openings", V(openings));
                    Put(cell, "avg_age_days", V(age is { } a ? Math.Round(a, 1, MidpointRounding.AwayFromZero) : null));
                    Put(cell, "over_60", V(over60));
                    Put(cell, "over_90", V(over90));
                }
                break;
            case "turnover":
            {
                var avg = (await Both(c => sql.PersonDays(Set(MetricBase.Employment, p.Months, c), ct))).ToDictionary(x => x.Cell, x => (decimal)x.Days / p.Days);
                var counts = await Both(c => sql.SubjectCounts(Set(MetricBase.Employment, p.Months, c), "exit_kind", ct));
                decimal? Rate(string cell, long exits) => avg.TryGetValue(cell, out var a) && a > 0 ? MetricFormulas.Percent(exits, a) : null;
                foreach (var row in counts.Where(r => r.AllComps)) Put(row.Cell, "total", V(Rate(row.Cell, row.Extra)));
                foreach (var cell in avg.Keys.Where(c => !counts.Any(r => r.Cell == c))) Put(cell, "total", V(0));
                foreach (var cell in avg.Keys.Union(counts.Select(r => r.Cell)))
                {
                    Put(cell, "exits", V(counts.FirstOrDefault(r => r.Cell == cell && r.AllComps)?.Extra ?? 0));
                    Put(cell, "avg_headcount", V(Math.Round(avg.GetValueOrDefault(cell), 1, MidpointRounding.AwayFromZero)));
                }
                if (!withKinds) break;
                var complement = f.Any ? await sql.SubjectCounts(Set(MetricBase.Employment, p.Months, "none", complement: true), "exit_kind", ct) : null;
                var hidden = Hide(p, min, counts, complement, MetricCatalog.TurnoverKinds, additive: true);
                foreach (var cell in avg.Keys.Union(counts.Select(r => r.Cell)))
                    foreach (var kind in MetricCatalog.TurnoverKinds)
                    {
                        var exits = counts.FirstOrDefault(r => r.Cell == cell && r.Comp == kind && !r.ByMonth && !r.ByQuarter && !r.AllComps)?.Extra ?? 0;
                        Put(cell, kind, hidden.Contains((cell, kind)) ? SuppressedValueDto.Hidden : V(Rate(cell, exits)));
                    }
                break;
            }
            case "exit_reasons":
            {
                var counts = await Both(c => sql.SubjectCounts(Set(MetricBase.Employment, p.Months, c), "exit_reason", ct));
                var complement = f.Any ? await sql.SubjectCounts(Set(MetricBase.Employment, p.Months, "none", complement: true), "exit_reason", ct) : null;
                var reasons = counts.Where(r => r.Comp is not null && r.Comp != Undisclosed).Select(r => r.Comp!).Distinct().Order(StringComparer.Ordinal).ToList();
                // Невідома причина — складова сітки: сама не показується, але приховує частку відомих, інакше «звільнень × (1 − частка)» відкриває її.
                var hidden = Hide(p, min, counts, complement, [.. reasons, Undisclosed], additive: true);
                foreach (var cell in counts.Select(r => r.Cell).Append(GridSuppression.Total).Distinct())
                {
                    if (counts.FirstOrDefault(r => r.Cell == cell && r.AllComps) is not { } allRow) { Put(cell, "exits", V(0)); continue; }
                    var all = allRow.Extra;
                    var unknown = counts.FirstOrDefault(r => r.Cell == cell && r.Comp == Undisclosed && !r.ByMonth && !r.ByQuarter && !r.AllComps)?.Extra ?? 0;
                    // Частка відомих причин малої групи звільнених (1…поріг − 1 різних осіб) розкриває, чи вказали причину конкретні люди.
                    Put(cell, "exits", V(all));
                    Put(cell, "known_share", SmallCellSuppression.Suppressed(allRow.Subjects, min) || hidden.Contains((cell, Undisclosed))
                        ? SuppressedValueDto.Hidden : V(MetricFormulas.Percent(all - unknown, all)));
                    foreach (var reason in reasons)
                    {
                        var n = counts.FirstOrDefault(r => r.Cell == cell && r.Comp == reason && !r.ByMonth && !r.ByQuarter && !r.AllComps)?.Extra;
                        if (n is null) continue;
                        Put(cell, reason, hidden.Contains((cell, reason)) ? SuppressedValueDto.Hidden : V(n));
                    }
                }
                break;
            }
            case "absence":
            {
                var rows = await Both(c => sql.Absence(Set(MetricBase.Employment, p.Months, c), p.Last, ct));
                var absent = await Both(c => sql.SubjectCounts(Set(MetricBase.Employment, p.Months, c), "absent", ct));
                Dictionary<string, SubjectCounts>? complement = null;
                if (f.Any)
                {
                    var cset = Set(MetricBase.Employment, p.Months, "none", complement: true);
                    var cabsent = Counts(await sql.SubjectCounts(cset, "absent", ct), ["rate"]).GetValueOrDefault(GridSuppression.Total);
                    var clong = (await sql.Absence(cset, p.Last, ct)).FirstOrDefault().Long;
                    complement = new Dictionary<string, SubjectCounts>(StringComparer.Ordinal)
                    {
                        ["rate"] = cabsent?.GetValueOrDefault("rate") ?? SubjectCounts.Empty, ["long"] = SubjectCounts.Single(clong)
                    };
                }
                var grid = Counts(absent, ["rate"]);
                foreach (var (cell, _, _, longCount) in rows)
                {
                    if (!grid.TryGetValue(cell, out var g)) grid[cell] = g = new Dictionary<string, SubjectCounts>(StringComparer.Ordinal);
                    g["long"] = SubjectCounts.Single(longCount);
                }
                var hidden = HideGrid(p, min, grid, complement);
                foreach (var (cell, active, days, longCount) in rows)
                {
                    Put(cell, "rate", hidden.Contains((cell, "rate")) ? SuppressedValueDto.Hidden : V(MetricFormulas.Percent(days, active)));
                    Put(cell, "long", hidden.Contains((cell, "long")) ? SuppressedValueDto.Hidden : V(longCount));
                }
                break;
            }
            case "overtime":
            {
                // Поріг — за обома групами: тими, хто в табелі, і тими, хто має понаднормові; прихована одна — приховано й суму, і середнє.
                async Task<List<CountRow>> People(RowSet set) => [.. await sql.SubjectCounts(set, "overtime", ct), .. await sql.SubjectCounts(set, "overtime_known", ct)];
                var complement = f.Any
                    ? Counts(await People(Set(MetricBase.Employment, p.Months, "none", complement: true)), null).GetValueOrDefault(GridSuppression.Total) ?? new Dictionary<string, SubjectCounts>(StringComparer.Ordinal)
                    : null;
                var hidden = HideGrid(p, min, Counts(await Both(c => People(Set(MetricBase.Employment, p.Months, c))), null), complement);
                foreach (var (cell, hours, people) in await Both(c => sql.Overtime(Set(MetricBase.Employment, p.Months, c), ct)))
                {
                    var hide = hidden.Contains((cell, "with")) || hidden.Contains((cell, "known"));
                    Put(cell, "avg", hide ? SuppressedValueDto.Hidden : V(Math.Round(hours / people, 1, MidpointRounding.AwayFromZero)));
                    Put(cell, "sum", hide ? SuppressedValueDto.Hidden : V(hours));
                }
                break;
            }
            case "tenure":
            {
                var set = Set(MetricBase.Employment, p.Months, "none", complement: true);
                var complement = f.Any
                    ? Counts(await sql.SubjectCounts(set, "leaver", ct), null).GetValueOrDefault(GridSuppression.Total) ?? new Dictionary<string, SubjectCounts>(StringComparer.Ordinal)
                    : null;
                var hidden = HideGrid(p, min, Counts(await Both(c => sql.SubjectCounts(Set(MetricBase.Employment, p.Months, c), "leaver", ct)), null), complement);
                foreach (var (cell, years) in await Both(c => sql.LeaversTenure(Set(MetricBase.Employment, p.Months, c), ct)))
                    Put(cell, "leavers_years", hidden.Contains((cell, "leavers_years")) ? SuppressedValueDto.Hidden : V(Math.Round(years, 1, MidpointRounding.AwayFromZero)));
                break;
            }
            case "absent_rates":
            {
                // Поріг — за тими самими особами, що й absence.long: інакше одна метрика відкривала б приховане в іншій.
                var people = await Both(c => sql.Absence(Set(MetricBase.Employment, p.Months, c), p.Last, ct));
                var grid = people.ToDictionary(x => x.Cell, x => new Dictionary<string, SubjectCounts>(StringComparer.Ordinal) { ["long"] = SubjectCounts.Single(x.Long) }, StringComparer.Ordinal);
                var complement = f.Any
                    ? new Dictionary<string, SubjectCounts>(StringComparer.Ordinal)
                    {
                        ["long"] = SubjectCounts.Single((await sql.Absence(Set(MetricBase.Employment, p.Months, "none", complement: true), p.Last, ct)).FirstOrDefault().Long)
                    }
                    : null;
                var hidden = HideGrid(p, min, grid, complement);
                foreach (var (cell, held) in await Both(c => sql.HeldRates(Set(MetricBase.Staffing, p.Months, c), p.Last, ct)))
                    Put(cell, "held", hidden.Contains((cell, "long")) ? SuppressedValueDto.Hidden : V(held));
                break;
            }
            case "early_turnover":
            {
                foreach (var (comp, days) in new[] { ("rate", ctx.Config.EarlyLeaveDays), ("rate_long", ctx.Config.EarlyLeaveDaysLong) })
                    await EarlyWindow(comp, days);
                break;
            }
        }

        async Task EarlyWindow(string comp, int e)
        {
            var cohortTo = p.AsOf.AddDays(-e);
            var cohortFrom = cohortTo.AddMonths(-12);
            var months = new List<DateOnly>();
            for (var m = SnapshotBuilder.MonthOf(cohortFrom); m <= SnapshotBuilder.MonthOf(cohortTo); m = m.AddMonths(1)) months.Add(m);
            var leftFrom = SnapshotBuilder.MonthOf(cohortFrom);
            var rows = await Both(c => sql.EarlyTurnover(Set(MetricBase.Employment, months, c), cohortFrom, cohortTo, leftFrom, p.Last, e, ct));
            Dictionary<string, SubjectCounts>? complement = null;
            if (f.Any)
            {
                var c = (await sql.EarlyTurnover(Set(MetricBase.Employment, months, "none", complement: true), cohortFrom, cohortTo, leftFrom, p.Last, e, ct)).FirstOrDefault();
                complement = new Dictionary<string, SubjectCounts>(StringComparer.Ordinal) { [comp] = SubjectCounts.Single(c.Cohort) };
            }
            var grid = rows.ToDictionary(r => r.Cell, r => (IReadOnlyDictionary<string, SubjectCounts>)new Dictionary<string, SubjectCounts> { [comp] = SubjectCounts.Single(r.Cohort) },
                StringComparer.Ordinal);
            var hidden = GridSuppression.Hide("month", p.Start, min, grid.Where(x => x.Key != GridSuppression.Total).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal),
                grid.GetValueOrDefault(GridSuppression.Total) ?? new Dictionary<string, SubjectCounts>(), complement, additive: false);
            foreach (var (cell, cohort, early) in rows)
                Put(cell, comp, hidden.Contains((cell, comp)) ? SuppressedValueDto.Hidden : V(MetricFormulas.Percent(early, cohort)));
        }

        if ((def.Sensitive || withKinds) && f.DepartmentId is { } filtered) await HideAsInParentCut(filtered);

        // Фільтр підрозділу — та сама клітинка, що й у розрізі на рівень вище: приховане там ховається й тут (разом із дочірніми клітинками), інакше
        // запити за сусідніми підрозділами відкривають його відніманням. Рівень вище так само звіряється зі своїм.
        async Task HideAsInParentCut(Guid id)
        {
            if (!departments.TryGetValue(id, out var dept)) return;
            var parent = departments.Values.Where(d => d.Id != id && scope.Allows(d.Id) && depths.Contains(d.Depth) && dept.Path.StartsWith(d.Path, StringComparison.Ordinal))
                .MaxBy(d => d.Depth);
            var above = await Compute(def, p, "department", new MetricFilters(DepartmentId: parent?.Id), ctx, ct, kinds, forHiding: true);
            if (above.Cells.FirstOrDefault(c => c.Key == id.ToString()) is not { } same) return;
            foreach (var comp in same.Values.Where(v => v.Value.Suppressed).Select(v => v.Key))
                foreach (var row in values.Values.Append(total))
                    if (row.ContainsKey(comp)) row[comp] = SuppressedValueDto.Hidden;
        }

        // Розріз за підрозділом: клітинки без рядків — нулі (нечутливі) чи «немає даних»; інші розрізи — клітинки з рядками знімка.
        IEnumerable<(string Key, string Label)> keys;
        if (deptCells is not null) keys = deptCells.Select(d => (d.Id.ToString(), d.Name));
        else if (cut == "none") keys = [];
        else
        {
            var found = values.Keys.ToList();
            if (found.Count > ctx.Config.MaxCells) throw TooMany(ctx.Config.MaxCells);
            var labels = await Labels(cut, p.Last, found, ct);
            keys = found.Select(k => (k, labels.GetValueOrDefault(k) ?? k)).OrderBy(k => k.Item2, StringComparer.CurrentCulture);
        }
        var empty = Empty(def);
        var cellDtos = keys.Select(k => new HrMetricCellDto(k.Key, k.Label, Fill(values.GetValueOrDefault(k.Key), empty))).ToList();
        return new Computed(cellDtos, Fill(total, empty));
    }

    /// <summary>Приховування неадитивної сітки: поріг, підперіоди, доповнення й додаткове приховування між клітинками.</summary>
    private static IReadOnlySet<(string Cell, string Comp)> HideGrid(
        Period p, int min, Dictionary<string, Dictionary<string, SubjectCounts>> grid, IReadOnlyDictionary<string, SubjectCounts>? complement) =>
        GridSuppression.Hide(p.Name, p.Start, min,
            grid.Where(x => x.Key != GridSuppression.Total).ToDictionary(x => x.Key, x => (IReadOnlyDictionary<string, SubjectCounts>)x.Value, StringComparer.Ordinal),
            grid.GetValueOrDefault(GridSuppression.Total) ?? new Dictionary<string, SubjectCounts>(), complement, additive: false, p.Last);

    private static AppException TooMany(int max) =>
        new(HrMetricErrors.TooManyCells, $"Забагато клітинок розрізу (понад {max}): звузьте фільтр.", StatusCodes.Status400BadRequest);

    /// <summary>Значення порожньої клітинки: лічильники — 0, відсотки й середні — «немає даних».</summary>
    private static IReadOnlyDictionary<string, SuppressedValueDto> Empty(MetricDef def) => def.Code switch
    {
        "headcount" or "fte" or "headcount_avg" => new Dictionary<string, SuppressedValueDto> { ["value"] = new(0, false) },
        "vacancies" => new Dictionary<string, SuppressedValueDto>
        {
            ["open"] = new(0, false), ["openings"] = new(0, false), ["avg_age_days"] = SuppressedValueDto.None, ["over_60"] = new(0, false), ["over_90"] = new(0, false)
        },
        _ => new Dictionary<string, SuppressedValueDto>()
    };

    private static IReadOnlyDictionary<string, SuppressedValueDto> Fill(IReadOnlyDictionary<string, SuppressedValueDto>? values, IReadOnlyDictionary<string, SuppressedValueDto> empty)
    {
        var result = new Dictionary<string, SuppressedValueDto>(StringComparer.Ordinal);
        foreach (var (k, v) in empty) result[k] = v;
        if (values is not null) foreach (var (k, v) in values) result[k] = v;
        return result;
    }

    private static Dictionary<string, Dictionary<string, SubjectCounts>> Counts(IEnumerable<CountRow> rows, IReadOnlyCollection<string>? comps)
    {
        var result = new Dictionary<string, Dictionary<string, SubjectCounts>>(StringComparer.Ordinal);
        foreach (var g in rows.Where(r => !r.AllComps && r.Comp is not null && (comps is null || comps.Contains(r.Comp))).GroupBy(r => (r.Cell, r.Comp!)))
        {
            var period = g.FirstOrDefault(r => !r.ByMonth && !r.ByQuarter)?.Subjects ?? 0;
            var months = g.Where(r => r.ByMonth && r.Month is not null).ToDictionary(r => r.Month!.Value, r => r.Subjects);
            var quarters = g.Where(r => r.ByQuarter && r.Quarter is not null).ToDictionary(r => r.Quarter!.Value, r => r.Subjects);
            if (!result.TryGetValue(g.Key.Cell, out var d)) result[g.Key.Cell] = d = new Dictionary<string, SubjectCounts>(StringComparer.Ordinal);
            d[g.Key.Item2] = new SubjectCounts(period, months, quarters);
        }
        return result;
    }

    private static IReadOnlySet<(string Cell, string Comp)> Hide(Period p, int min, List<CountRow> counts, List<CountRow>? complement, IReadOnlyCollection<string> comps, bool additive)
    {
        var grid = Counts(counts, comps);
        var cells = grid.Where(x => x.Key != GridSuppression.Total)
            .ToDictionary(x => x.Key, x => (IReadOnlyDictionary<string, SubjectCounts>)x.Value, StringComparer.Ordinal);
        var total = grid.GetValueOrDefault(GridSuppression.Total) ?? new Dictionary<string, SubjectCounts>();
        var comp = complement is null ? null : Counts(complement, comps).GetValueOrDefault(GridSuppression.Total);
        return GridSuppression.Hide(p.Name, p.Start, min, cells, total, comp, additive, p.Last);
    }

    private async Task<bool> SameScope(DepartmentScope scope, string permission, CancellationToken ct)
    {
        var other = await dataScope.DepartmentIds(permission, ct);
        return other.Unrestricted == scope.Unrestricted && (scope.Unrestricted || other.DepartmentIds.SetEquals(scope.DepartmentIds));
    }

    // ---------------- Дерево місяця ----------------

    private async Task<Dictionary<Guid, Dept>> Departments(DateOnly month, CancellationToken ct) =>
        await db.DepartmentMonths.AsNoTracking().Where(d => d.Month == month)
            .Select(d => new Dept(d.DepartmentId, d.ParentId, d.Path, d.Depth, d.Name, d.EnterpriseId))
            .ToDictionaryAsync(d => d.Id, ct);

    private async Task<bool> DepartmentExists(Guid id, CancellationToken ct) =>
        await db.DepartmentMonths.AsNoTracking().AnyAsync(d => d.DepartmentId == id, ct) || (await metricFacts.ListDepartments(ct)).Any(d => d.Id == id);

    /// <summary>Нечутливі метрики: прямі дочірні вузли фільтра або корені області (за деревом місяця).</summary>
    private static List<Dept> ChildCells(Guid? filter, Dictionary<Guid, Dept> departments, DepartmentScope scope)
    {
        IEnumerable<Dept> cells = filter is { } f
            ? departments.Values.Where(d => d.ParentId == f)
            : scope.Unrestricted
                ? departments.Values.Where(d => d.ParentId is null)
                : departments.Values.Where(d => scope.DepartmentIds.Contains(d.Id) && (d.ParentId is not { } parent || !scope.DepartmentIds.Contains(parent)));
        return cells.Where(d => scope.Allows(d.Id)).OrderBy(d => d.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Чутливі метрики: нащадки фільтра (чи області) на найближчій дозволеній глибині; немає такої глибини — 400.</summary>
    private static List<Dept> SensitiveCells(Guid? filter, Dictionary<Guid, Dept> departments, DepartmentScope scope, IReadOnlyList<int> depths)
    {
        var inScope = departments.Values.Where(d => scope.Allows(d.Id)).ToList();
        int floor;
        string? prefix = null;
        if (filter is { } f)
        {
            if (!departments.TryGetValue(f, out var fd) || !depths.Contains(fd.Depth)) throw FilterError();
            floor = fd.Depth + 1;
            prefix = fd.Path;
        }
        else floor = scope.Unrestricted || inScope.Count == 0 ? 0 : inScope.Min(d => d.Depth);
        var target = depths.Where(d => d >= floor).Order().Cast<int?>().FirstOrDefault() ?? throw FilterError();
        return inScope.Where(d => d.Depth == target && (prefix is null || d.Path.StartsWith(prefix, StringComparison.Ordinal)))
            .OrderBy(d => d.Name, StringComparer.CurrentCulture).ToList();
    }

    private async Task<Dictionary<string, string>> Labels(string cut, DateOnly month, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        switch (cut)
        {
            case "enterprise":
                return await db.EnterpriseMonths.AsNoTracking().Where(e => e.Month == month)
                    .ToDictionaryAsync(e => e.EnterpriseId.ToString(), e => e.Name, StringComparer.Ordinal, ct);
            case "position":
            {
                var ids = keys.Select(k => Guid.TryParse(k, out var g) ? g : Guid.Empty).ToList();
                return await db.PositionMonths.AsNoTracking().Where(x => x.Month == month && ids.Contains(x.PositionId))
                    .ToDictionaryAsync(x => x.PositionId.ToString(), x => x.Name, StringComparer.Ordinal, ct);
            }
            case "employment_type":
                return keys.ToDictionary(k => k, k => MetricCatalog.EmploymentTypeLabels.GetValueOrDefault(k) ?? k, StringComparer.Ordinal);
            case "category":
            {
                // Ключ — категорія в нижньому регістрі; назва — як в імпорті.
                var labels = CategoryLabels(await db.PositionMonths.AsNoTracking().Where(x => x.Month == month && x.Category != null).Select(x => x.Category!).ToListAsync(ct));
                return keys.ToDictionary(k => k, k => k == "unknown" ? "Не вказано" : labels.GetValueOrDefault(k) ?? k, StringComparer.Ordinal);
            }
            case "function":
            {
                var names = (await metricFacts.ListPositions(ct)).FunctionNames();
                return keys.ToDictionary(k => k, k => k == "unknown" ? "Не вказано" : names.GetValueOrDefault(k) ?? k, StringComparer.Ordinal);
            }
            default:
                return keys.ToDictionary(k => k, k => k == "unknown" ? "Не вказано" : k, StringComparer.Ordinal);
        }
    }

    // ---------------- Військовий облік ----------------

    /// <summary>Підприємства, які користувач бачить на рівні підприємства: призначення з областю «все» (усі) або «підприємство». Піддерево — ні.</summary>
    private sealed record EnterpriseAccess(bool All, IReadOnlySet<Guid> Ids)
    {
        public bool Any => All || Ids.Count > 0;
        public bool Allows(Guid id) => All || Ids.Contains(id);
    }

    private async Task<EnterpriseAccess> MilitaryEnterprises(CancellationToken ct)
    {
        var grants = user.Grants.Where(g => g.Permissions.Contains(ReportsPermissionCodes.MetricsMilitary)).ToList();
        if (grants.Any(g => g.Scope == ScopeKind.All)) return new EnterpriseAccess(true, new HashSet<Guid>());
        var roots = grants.Where(g => g.Scope == ScopeKind.Enterprise && g.RootDepartmentId is not null).Select(g => g.RootDepartmentId!.Value).ToHashSet();
        if (roots.Count == 0) return new EnterpriseAccess(false, new HashSet<Guid>());
        var departments = await metricFacts.ListDepartments(ct);
        return new EnterpriseAccess(false, departments.Where(d => roots.Contains(d.Id)).Select(d => d.EnterpriseId).ToHashSet());
    }

    private async Task<Computed> Military(Period p, string cut, MetricFilters f, Ctx ctx, EnterpriseAccess allowed, CancellationToken ct)
    {
        var state = ctx.States.GetValueOrDefault(p.Last);
        var enterprises = await db.EnterpriseMonths.AsNoTracking().Where(e => e.Month == p.Last).ToListAsync(ct);
        var visible = enterprises.Where(e => allowed.Allows(e.EnterpriseId)).ToList();
        // Журнал доступу до відповіді (fail-closed: збій — 503 access_log_unavailable).
        var logged = visible.Select(e => e.EnterpriseId).ToList();
        await accessLog.RecordMany("reports_military", logged.Count > 0 ? logged : [Guid.Empty], AccessActions.View,
            $"metric=military;cut={cut};month={p.Last:yyyy-MM};enterprises={logged.Count}", ct);

        var none = MetricCatalog.MilitaryComponents.Concat(MetricCatalog.MilitaryQuotaComponents).ToDictionary(c => c, _ => SuppressedValueDto.None, StringComparer.Ordinal);
        if (state is null || !state.Military) return new Computed([], none);

        var rows = await db.MilitaryMonths.AsNoTracking().Where(m => m.Month == p.Last).ToDictionaryAsync(m => m.EnterpriseId, ct);
        var quotas = await db.MilitaryQuotas.AsNoTracking().ToDictionaryAsync(q => q.EnterpriseId, q => q.Percent, ct);
        IReadOnlySet<string> hiddenLiable = new HashSet<string>();
        string Segment(EnterpriseMonth e) => e.Segment ?? "unknown";
        var values = new Dictionary<string, Dictionary<string, SuppressedValueDto>>(StringComparer.Ordinal);
        var total = new Dictionary<string, SuppressedValueDto>(StringComparer.Ordinal);
        foreach (var comp in MetricCatalog.MilitaryComponents)
        {
            // Місяць побудовано до появи відстрочок: даних немає, а не нуль.
            var unknown = comp == "deferred" && rows.Count > 0 && rows.Values.All(r => r.Deferred is null);
            int Count(Guid id) => rows.TryGetValue(id, out var r) ? comp switch
            {
                "liable" => r.Liable, "reserved" => r.Reserved, "reserved_ending_60" => r.ReservedEnding60, "mobilized" => r.Mobilized, "deferred" => r.Deferred ?? 0, _ => r.DemobilizedActive
            } : 0;
            var counts = visible.ToDictionary(e => e.EnterpriseId, e => (Segment(e), Count(e.EnterpriseId)));
            var hidden = GridSuppression.HideMilitary(ctx.Config.MinGroup, counts);
            if (comp == "liable") hiddenLiable = hidden;
            void Put(string cell, int value, bool isHidden)
            {
                if (!values.TryGetValue(cell, out var d)) values[cell] = d = new Dictionary<string, SuppressedValueDto>(StringComparer.Ordinal);
                d[comp] = unknown ? SuppressedValueDto.None : isHidden ? SuppressedValueDto.Hidden : new SuppressedValueDto(value, false);
            }
            // Повна ієрархія (без фільтрів): значення вузлів, над якими рахувалось приховування.
            var segmentSums = visible.GroupBy(Segment).ToDictionary(g => g.Key, g => g.Sum(e => Count(e.EnterpriseId)), StringComparer.Ordinal);
            var fullTotal = visible.Sum(e => Count(e.EnterpriseId));
            // Показане значення — того вузла повної ієрархії, якому дорівнює: інакше (фільтр відрізав частину вузла) воно разом із видимими вузлами
            // відкриває приховане відніманням. Тож ховається, якщо прихований вузол, якщо мале (1…поріг − 1) або якщо відрізняється від значення вузла.
            bool HideNode(string node, int value, int full) => hidden.Contains(node) || (value > 0 && value < ctx.Config.MinGroup) || value != full;
            var inFilter = visible.Where(e => (f.EnterpriseId is null || e.EnterpriseId == f.EnterpriseId) && (f.Segment is null || Segment(e) == f.Segment)).ToList();
            if (cut == "enterprise")
                foreach (var e in inFilter) Put(e.EnterpriseId.ToString(), Count(e.EnterpriseId), HideNode(e.EnterpriseId.ToString(), Count(e.EnterpriseId), Count(e.EnterpriseId)));
            if (cut == "segment")
                foreach (var g in inFilter.GroupBy(Segment))
                {
                    var value = g.Sum(e => Count(e.EnterpriseId));
                    Put(g.Key, value, HideNode("segment:" + g.Key, value, segmentSums.GetValueOrDefault(g.Key)));
                }
            var sum = inFilter.Sum(e => Count(e.EnterpriseId));
            var totalHidden = f.EnterpriseId is { } fe ? HideNode(fe.ToString(), sum, Count(fe))
                : f.Segment is { } fs ? HideNode("segment:" + fs, sum, segmentSums.GetValueOrDefault(fs))
                : HideNode(GridSuppression.Total, sum, fullTotal);
            total[comp] = unknown ? SuppressedValueDto.None : totalHidden ? SuppressedValueDto.Hidden : new SuppressedValueDto(sum, false);
        }
        void Quota(Dictionary<string, SuppressedValueDto> d, IEnumerable<EnterpriseMonth> covered) =>
            AddQuota(d, covered.Select(e => (Percent: quotas.TryGetValue(e.EnterpriseId, out var own) ? own : ctx.Config.MilitaryQuotaPct,
                Liable: rows.GetValueOrDefault(e.EnterpriseId)?.Liable ?? 0, Hidden: hiddenLiable.Contains(e.EnterpriseId.ToString()) || hiddenLiable.Contains("segment:" + Segment(e)))).ToList());
        var filtered = visible.Where(e => (f.EnterpriseId is null || e.EnterpriseId == f.EnterpriseId) && (f.Segment is null || Segment(e) == f.Segment)).ToList();
        Quota(total, filtered);
        foreach (var (key, d) in values) Quota(d, filtered.Where(e => (cut == "enterprise" ? e.EnterpriseId.ToString() : Segment(e)) == key));
        var names = enterprises.ToDictionary(e => e.EnterpriseId.ToString(), e => e.Name, StringComparer.Ordinal);
        var cells = values.Select(v => new HrMetricCellDto(v.Key,
                cut == "enterprise" ? names.GetValueOrDefault(v.Key) ?? v.Key : v.Key == "unknown" ? "Не вказано" : v.Key, v.Value))
            .OrderBy(c => c.Label, StringComparer.CurrentCulture).ToList();
        if (cells.Count > ctx.Config.MaxCells) throw TooMany(ctx.Config.MaxCells);
        return new Computed(cells, total);
    }

    /// <summary>
    /// Квота бронювання з уже показаних лічильників: прихований лічильник ховає обидві складові (інакше він обчислюється). Квоти підприємств клітинки різні —
    /// вільні місця рахуються за квотою кожного; тоді сума зважена, і за нею та «разом» прихований лічильник підприємства обчислювався б, тож за наявності
    /// прихованого підприємства вона теж ховається.
    /// </summary>
    private static void AddQuota(Dictionary<string, SuppressedValueDto> d, IReadOnlyList<(int Percent, int Liable, bool Hidden)> enterprises)
    {
        var (liable, reserved) = (d["liable"], d["reserved"]);
        var hidden = liable.Suppressed || reserved.Suppressed;
        var mixed = enterprises.Select(e => e.Percent).Distinct().Count() > 1;
        d["quota_used"] = hidden ? SuppressedValueDto.Hidden : new SuppressedValueDto(MetricFormulas.Percent(reserved.Value ?? 0, liable.Value ?? 0), false);
        d["quota_left"] = hidden || (mixed && enterprises.Any(e => e.Hidden)) ? SuppressedValueDto.Hidden
            : new SuppressedValueDto(Math.Floor(enterprises.Sum(e => (decimal)e.Liable * e.Percent) / 100m) - (reserved.Value ?? 0), false);
        d["quota_pct"] = mixed || enterprises.Count == 0 ? SuppressedValueDto.None : new SuppressedValueDto(enterprises[0].Percent, false);
    }

    // ---------------- Джерела, виміри, журнал побудов ----------------

    private async Task<HrMetricSourcesDto?> Sources(DateOnly month, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking()
            .Where(r => r.Month == month && (r.Status == SnapshotStatuses.Open || r.Status == SnapshotStatuses.Closed))
            .OrderByDescending(r => r.FinishedAt).Select(r => new { r.Sources, r.LateMapped }).FirstOrDefaultAsync(ct);
        if (run is null) return null;
        using var json = JsonDocument.Parse(run.Sources);
        DateTimeOffset? Read(string name) =>
            json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var d) ? d : null;
        return new HrMetricSourcesDto(Read("orgImportedAt"), Read("absencesImportedAt"), run.LateMapped);
    }

    public Task<IReadOnlyList<HrMetricDimensionValueDto>> Dimensions(string? kind, string? q, CancellationToken ct) => ReadOnly(() => DimensionsCore(kind, q, ct), ct);

    private async Task<IReadOnlyList<HrMetricDimensionValueDto>> DimensionsCore(string? kind, string? q, CancellationToken ct)
    {
        var month = await db.EnterpriseMonths.AsNoTracking().Select(e => (DateOnly?)e.Month).MaxAsync(ct);
        var search = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        bool Match(string label) => search is null || label.Contains(search, StringComparison.CurrentCultureIgnoreCase);
        const int limit = 50;
        if (kind == "employment_type")
            return MetricCatalog.EmploymentTypeLabels.Where(x => x.Key != "unknown" && Match(x.Value))
                .Select(x => new HrMetricDimensionValueDto(kind, x.Key, x.Value, null, null)).ToList();
        if (month is not { } m)
            return kind is "department" or "enterprise" or "position" or "segment" or "function" or "category" ? []
                : throw new AppException("validation", "kind: department, enterprise, position, segment, function, category або employment_type.", StatusCodes.Status400BadRequest);
        switch (kind)
        {
            case "department":
            {
                var scope = await MetricsScope(ct);
                var rows = (await Departments(m, ct)).Values.Where(d => scope.Allows(d.Id) && Match(d.Name)).OrderBy(d => d.Path, StringComparer.Ordinal).Take(limit);
                return rows.Select(d => new HrMetricDimensionValueDto(kind, d.Id.ToString(), d.Name, d.ParentId?.ToString(), d.Depth)).ToList();
            }
            case "enterprise":
                return (await db.EnterpriseMonths.AsNoTracking().Where(e => e.Month == m).ToListAsync(ct)).Where(e => Match(e.Name)).OrderBy(e => e.Name).Take(limit)
                    .Select(e => new HrMetricDimensionValueDto(kind, e.EnterpriseId.ToString(), e.Name, e.Segment, null)).ToList();
            case "position":
                return (await db.PositionMonths.AsNoTracking().Where(e => e.Month == m).ToListAsync(ct)).Where(e => Match(e.Name)).OrderBy(e => e.Name).Take(limit)
                    .Select(e => new HrMetricDimensionValueDto(kind, e.PositionId.ToString(), e.Name, null, null)).ToList();
            case "segment":
                return Codes(kind, await db.EnterpriseMonths.AsNoTracking().Where(e => e.Month == m && e.Segment != null).Select(e => e.Segment!).Distinct().ToListAsync(ct), Match);
            case "function":
            {
                // Значення фільтра — код, назва — з файлу оргструктури (Q-174); шукаємо за обома.
                var names = (await metricFacts.ListPositions(ct)).FunctionNames();
                return (await db.PositionMonths.AsNoTracking().Where(e => e.Month == m && e.Function != null).Select(e => e.Function!).Distinct().ToListAsync(ct))
                    .Select(c => (Code: c, Name: names.GetValueOrDefault(c) ?? c)).Where(x => Match(x.Name) || Match(x.Code)).OrderBy(x => x.Name, StringComparer.CurrentCulture).Take(limit)
                    .Select(x => new HrMetricDimensionValueDto(kind, x.Code, x.Name, null, null)).ToList();
            }
            case "category":
                // Ключ (значення фільтра й клітинки розрізу) — у нижньому регістрі, назва — як в імпорті.
                return CategoryLabels(await db.PositionMonths.AsNoTracking().Where(e => e.Month == m && e.Category != null).Select(e => e.Category!).Distinct().ToListAsync(ct))
                    .Where(x => Match(x.Value)).OrderBy(x => x.Value, StringComparer.CurrentCulture).Take(limit)
                    .Select(x => new HrMetricDimensionValueDto(kind, x.Key, x.Value, null, null)).ToList();
            default:
                throw new AppException("validation", "kind: department, enterprise, position, segment, function, category або employment_type.", StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Категорія в нижньому регістрі → назва як в імпорті (перша за порядком, якщо регістр різний).</summary>
    private static Dictionary<string, string> CategoryLabels(IEnumerable<string> categories) =>
        categories.Where(c => c.Length > 0).GroupBy(c => c.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.Order(StringComparer.Ordinal).First(), StringComparer.Ordinal);

    private static List<HrMetricDimensionValueDto> Codes(string kind, IEnumerable<string> codes, Func<string, bool> match) =>
        codes.Where(match).Order(StringComparer.Ordinal).Take(50).Select(c => new HrMetricDimensionValueDto(kind, c, c, null, null)).ToList();

    /// <summary>Об'єднання областей дозволів метрик користувача (для списку підрозділів).</summary>
    private async Task<DepartmentScope> MetricsScope(CancellationToken ct)
    {
        var ids = new HashSet<Guid>();
        foreach (var permission in new[] { ReportsPermissionCodes.MetricsRead, ReportsPermissionCodes.MetricsExits, ReportsPermissionCodes.MetricsAbsence })
        {
            if (!user.Has(permission)) continue;
            var s = await dataScope.DepartmentIds(permission, ct);
            if (s.Unrestricted) return s;
            ids.UnionWith(s.DepartmentIds);
        }
        return new DepartmentScope(false, ids, false);
    }

    public async Task<HrSnapshotRunPage> Snapshots(string? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Runs.AsNoTracking().AsQueryable();
        if (cursor is not null)
        {
            var (at, id) = ReadCursor(cursor);
            query = query.Where(r => r.StartedAt < at || (r.StartedAt == at && r.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        var items = rows.Take(take).Select(r => new HrSnapshotRunDto(r.Id, r.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), r.Status, r.Trigger, r.Approximate,
            r.LateMapped, r.MilitaryCounted, r.StartedAt, r.FinishedAt, r.ByUserId, r.Reason, r.ErrorCode)).ToList();
        var next = rows.Count > take ? WriteCursor(rows[take - 1].StartedAt, rows[take - 1].Id) : null;
        return new HrSnapshotRunPage(items, next);
    }

    private static string WriteCursor(DateTimeOffset at, Guid id) =>
        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{at.UtcTicks}:{id:N}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static (DateTimeOffset At, Guid Id) ReadCursor(string cursor)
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

    /// <summary>
    /// Ручна перебудова місяця: рядок <c>snapshot_run</c> (<c>building</c>, виконавець і причина — у журнал змін) і внутрішня подія в одній транзакції;
    /// побудову виконує обробник події. Закритий місяць — лише з причиною; майбутній чи старший за ретенцію — 400; триває побудова — 409.
    /// </summary>
    public async Task<HrSnapshotRebuildAccepted> Rebuild(string month, HrSnapshotRebuildRequest? body, CancellationToken ct)
    {
        var config = await settings.Read(ct);
        var today = builder.Today();
        var current = SnapshotBuilder.MonthOf(today);
        var m = ParseMonth(month);
        if (m is null || m > current || m < current.AddMonths(-(config.RetentionMonths - 1)))
            throw new AppException(HrMetricErrors.SnapshotMonthInvalid, "Місяць — YYYY-MM, не в майбутньому й у межах ретенції знімків.", StatusCodes.Status400BadRequest);
        var reason = string.IsNullOrWhiteSpace(body?.Reason) ? null : body.Reason.Trim();
        if (reason is { Length: > 1000 }) throw new AppException("validation", "Причина — до 1000 символів.", StatusCodes.Status400BadRequest);
        // Закритий — за датою або вже збережений закритим (день закриття могли пізніше перенести): потрібна причина.
        var storedClosed = (await builder.States(ct)).GetValueOrDefault(m.Value)?.Status == SnapshotStatuses.Closed;
        if ((!SnapshotBuilder.OpenByDate(m.Value, today, config.CloseDay) || storedClosed) && reason is null)
            throw new AppException(HrMetricErrors.SnapshotReasonRequired, "Для перебудови закритого місяця вкажіть причину.", StatusCodes.Status400BadRequest);
        await builder.FailStaleBuilding(ct);
        if (await db.Runs.AnyAsync(r => r.Status == SnapshotStatuses.Building, ct) || await builder.IsRunning(ct)) throw Running();

        var run = new SnapshotRun(m.Value, SnapshotTriggers.Manual, time.GetUtcNow(), user.UserId, reason);
        db.Runs.Add(run);
        db.Publish(new HrSnapshotRebuildRequested(run.Id), time, correlation.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } pg
                                           && pg.ConstraintName == ReportsDbContext.BuildingRunIndex)
        {
            // Паралельний запит встиг поставити свою перебудову між перевіркою й записом: єдиний рядок building гарантує індекс.
            throw Running();
        }
        return new HrSnapshotRebuildAccepted(run.Id, m.Value.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }

    private static AppException Running() =>
        new(HrMetricErrors.SnapshotRunning, "Триває інша побудова знімків. Спробуйте пізніше.", StatusCodes.Status409Conflict) { RetryAfterSeconds = 60 };
}
