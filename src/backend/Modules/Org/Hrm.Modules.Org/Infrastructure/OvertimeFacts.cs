using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

internal sealed class OvertimeFacts(OrgDbContext db, IFeatureToggles toggles) : IOvertimeFacts
{
    /// <summary>Старіший табель про нинішнє навантаження вже не каже.</summary>
    private const int FreshMonths = 3;

    public async Task<IReadOnlyList<EmploymentOvertime>> ListMonth(DateOnly month, CancellationToken ct = default) =>
        await toggles.IsEnabled(OrgFeatureKeys.Overtime, ct)
            ? await db.OvertimeMonths.AsNoTracking().Where(o => o.Month == month).Select(o => new EmploymentOvertime(o.EmploymentId, o.Hours)).ToListAsync(ct)
            : [];

    public async Task<OvertimeOverview?> GetOverview(IReadOnlyCollection<Guid> departmentIds, decimal hoursAbove, DateOnly today, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OrgFeatureKeys.Overtime, ct)) return null;
        var ids = departmentIds.ToArray();
        var fresh = new DateOnly(today.Year, today.Month, 1).AddMonths(-FreshMonths);
        var rows =
            from o in db.OvertimeMonths.AsNoTracking()
            join e in db.Employments on o.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && o.Month >= fresh && e.StartDate <= today && (e.EndDate == null || e.EndDate >= today)
            select new { o.Month, o.PersonId, s.DepartmentId, o.Hours };
        if (await rows.MaxAsync(r => (DateOnly?)r.Month, ct) is not { } month) return null;
        var people = await rows.Where(r => r.Month == month).GroupBy(r => new { r.DepartmentId, r.PersonId }).Select(g => new { g.Key.DepartmentId, Hours = g.Sum(r => r.Hours) }).ToListAsync(ct);
        return new OvertimeOverview(month, people.GroupBy(p => p.DepartmentId).Select(g => new DepartmentOvertime(g.Key, g.Count(), g.Count(p => p.Hours > hoursAbove))).ToList());
    }
}
