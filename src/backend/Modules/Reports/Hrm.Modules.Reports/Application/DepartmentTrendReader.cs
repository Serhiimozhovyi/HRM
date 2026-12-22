using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Features;

namespace Hrm.Modules.Reports.Application;

/// <summary>
/// <see cref="IDepartmentTrendReader"/>: ті самі формули, що й метрики <c>staffing_deficit</c> і <c>turnover</c>, але за власними рядками підрозділу.
/// Власні рядки сусідніх і вкладених підрозділів не перетинаються, тож прихований підрозділ не обчислюється відніманням.
/// </summary>
internal sealed class DepartmentTrendReader(MetricSql sql, SnapshotBuilder builder, ReportsSettings settings, IFeatureToggles toggles) : IDepartmentTrendReader
{
    private const int Window = 12;

    public async Task<DepartmentTrends?> Read(IReadOnlyCollection<Guid> departmentIds, int recentMonths, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(ReportsFeatureKeys.Module, ct) || !await toggles.IsEnabled(ReportsFeatureKeys.HrMetrics, ct)) return null;
        var config = await settings.Read(ct);
        var today = builder.Today();
        var current = SnapshotBuilder.MonthOf(today);
        var states = await builder.States(ct);
        if (states.Keys.Where(m => m <= current).Select(m => (DateOnly?)m).Max() is not { } last)
            return new DepartmentTrends(null, 0, 0, config.StaffingMinPct, []);

        var window = Enumerable.Range(0, Window).Select(i => last.AddMonths(i - Window + 1)).ToList();
        var known = window.Where(states.ContainsKey).ToList();
        var approximate = known.Count(m => states[m].Approximate.Contains(ApproximateFlags.Structure));
        if (departmentIds.Count == 0) return new DepartmentTrends(last, known.Count, approximate, config.StaffingMinPct, []);

        RowSet Set(MetricBase b) => new(b, known, false, departmentIds, new MetricFilters(), "none");
        var staffing = (await sql.OwnStaffing(Set(MetricBase.Staffing), ct)).ToLookup(r => r.Department);
        var days = known.Sum(m => SnapshotCalculator.EffectiveEnd(m, today).DayNumber - m.DayNumber + 1);
        var turnover = (await sql.OwnTurnover(Set(MetricBase.Employment), last.AddMonths(1 - Math.Max(1, recentMonths)), ct)).ToDictionary(r => r.Department);

        var items = departmentIds.Distinct().Where(id => staffing.Contains(id) || turnover.ContainsKey(id)).Select(id =>
        {
            var byMonth = staffing[id].ToDictionary(r => r.Month, r => MetricFormulas.Percent(r.Filled, r.Rate));
            var (below, streak) = MetricFormulas.Deficit(window.Select(m => byMonth.GetValueOrDefault(m)).ToList(), config.StaffingMinPct);
            var t = turnover.GetValueOrDefault(id);
            return new DepartmentTrend(id, byMonth.Values.Count(v => v is not null), below, streak, t.Exits, t.Recent,
                days <= 0 ? 0 : Math.Round((decimal)t.Days / days, 1, MidpointRounding.AwayFromZero));
        }).ToList();
        return new DepartmentTrends(last, known.Count, approximate, config.StaffingMinPct, items);
    }
}
