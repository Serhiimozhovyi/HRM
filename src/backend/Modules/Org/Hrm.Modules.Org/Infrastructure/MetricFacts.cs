using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>
/// Факти Org для знімків HR-метрик (Reports): відносини з вимірами сторінками за особами, довідники й дні відсутностей. Прав не перевіряє; окладів, ПІБ і
/// видів відсутностей не віддає. Фільтри й агрегація — у SQL (параметризовано).
/// </summary>
internal sealed class MetricFacts(OrgDbContext db) : IMetricFacts, IAbsenceFacts
{
    public const int MaxPersonsPerPage = 5000;
    public const int MaxEmploymentsPerPage = 5000;

    public async Task<MetricSpanPage> ListSpans(DateOnly from, DateOnly to, Guid? afterPersonId, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, MaxPersonsPerPage);
        var lo = from.AddDays(-1);
        var hi = to.AddDays(1);
        var window = db.Employments.AsNoTracking().Where(e => e.StartDate <= hi && (e.EndDate == null || e.EndDate >= lo));
        var persons = window.Select(e => e.PersonId);
        if (afterPersonId is { } after) persons = persons.Where(p => p.CompareTo(after) > 0);
        var ids = await persons.Distinct().OrderBy(p => p).Take(take).ToListAsync(ct);
        if (ids.Count == 0) return new MetricSpanPage([], null);

        var items = await (
            from e in window
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where ids.Contains(e.PersonId)
            orderby e.PersonId, e.StartDate, e.Id
            select new MetricSpan(e.Id, e.PersonId, s.Id, s.DepartmentId, s.PositionId, d.EnterpriseId, e.Fte, e.StartDate, e.EndDate, e.EmploymentType, e.ExitBasis,
                db.Employments.Where(x => x.PersonId == e.PersonId).Min(x => (DateOnly?)x.StartDate)))
            .ToListAsync(ct);
        return new MetricSpanPage(items, ids.Count < take ? null : ids[^1]);
    }

    public async Task<IReadOnlyList<MetricStaffingUnit>> ListStaffingUnits(CancellationToken ct = default) =>
        await db.StaffingUnits.AsNoTracking().Select(s => new MetricStaffingUnit(s.Id, s.DepartmentId, s.PositionId, s.Rate)).ToListAsync(ct);

    public async Task<IReadOnlyList<MetricDepartment>> ListDepartments(CancellationToken ct = default) =>
        await db.Departments.AsNoTracking().Select(d => new MetricDepartment(d.Id, d.EnterpriseId, d.ParentId, d.Name, d.Path)).ToListAsync(ct);

    public async Task<IReadOnlyList<MetricPosition>> ListPositions(CancellationToken ct = default) =>
        await db.Positions.AsNoTracking().Select(p => new MetricPosition(p.Id, p.Name, p.Category, p.Function, p.FunctionName, p.Grade, p.Source)).ToListAsync(ct);

    public async Task<IReadOnlyList<MetricEnterprise>> ListEnterprises(CancellationToken ct = default) =>
        await db.Enterprises.AsNoTracking().Select(e => new MetricEnterprise(e.Id, e.Name, e.Segment, e.Cluster)).ToListAsync(ct);

    private sealed record AbsenceRow(Guid EmploymentId, DateOnly Month, int AbsentDays, bool LongAtMonthEnd);

    public async Task<MonthAbsencePage> ListAbsenceDays(
        DateOnly from, DateOnly to, DateOnly today, int longAbsenceDays, Guid? afterEmploymentId, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, MaxEmploymentsPerPage);
        var first = new DateOnly(from.Year, from.Month, 1);
        var last = new DateOnly(to.Year, to.Month, 1);
        var end = last.AddMonths(1).AddDays(-1);
        if (end > today) end = today;
        var after = afterEmploymentId ?? Guid.Empty;
        var longDays = Math.Max(1, longAbsenceDays);
        // Сторінка — до take трудових відносин з підтвердженими відсутностями у вікні; дні об'єднуються (range_agg), тож перекриття не подвоюють.
        var ids = await db.Database.SqlQuery<Guid>($"""
            select distinct a.employment_id as "Value" from org.absence a
            where not a.planned and a.start_date <= {end} and a.end_date >= {first} and a.employment_id > {after}
            order by 1 limit {take}
            """).ToListAsync(ct);
        if (ids.Count == 0) return new MonthAbsencePage([], null);
        var idArray = ids.ToArray();
        var rows = await db.Database.SqlQuery<AbsenceRow>($"""
            with b as (
                select m::date as month, least((m + interval '1 month' - interval '1 day')::date, {today}) as month_end
                from generate_series({first}::date, {last}::date, interval '1 month') m
                where m::date <= {today}
            ),
            a as (
                select x.employment_id, x.kind, x.start_date, x.end_date from org.absence x
                where x.employment_id = any({idArray}) and not x.planned and x.start_date <= {end} and x.end_date >= {first}
            )
            select a.employment_id as employment_id, b.month as month,
                   coalesce((select sum(upper(r) - lower(r)) from unnest(range_agg(daterange(greatest(a.start_date, b.month), least(a.end_date, b.month_end), '[]'))) r), 0)::int as absent_days,
                   bool_or(a.start_date <= b.month_end and a.end_date >= b.month_end
                           and (a.kind = {AbsenceKinds.MaternityLeave} or a.end_date - a.start_date + 1 >= {longDays})) as long_at_month_end
            from a join b on a.start_date <= b.month_end and a.end_date >= b.month
            group by a.employment_id, b.month
            """).ToListAsync(ct);
        var items = rows.Select(r => new MonthAbsence(r.EmploymentId, r.Month, r.AbsentDays, r.LongAtMonthEnd)).ToList();
        return new MonthAbsencePage(items, ids.Count < take ? null : ids[^1]);
    }
}
