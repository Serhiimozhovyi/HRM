using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>
/// Читання відсутностей для кабінету керівника (TDD «IAbsenceOverview»): метрики рахуються тут, у схемі Org
/// (<see cref="AbsenceMetrics"/>). Прав не перевіряє; у відповідях немає причин, коду виду 1С і персональних даних.
/// </summary>
internal sealed class AbsenceOverview(OrgDbContext db) : IAbsenceOverview
{
    public const int MaxTake = 500;
    public const int MaxRangeDays = 400;

    public async Task<PresenceStats> GetPresence(IReadOnlyCollection<Guid> departmentIds, DateOnly date, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var headcount = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && e.StartDate <= date && (e.EndDate == null || e.EndDate >= date)
            select e.PersonId).Distinct().CountAsync(ct);

        // Лише підтверджені відсутності; планові записи без підтвердженого в «на сьогодні» не враховуються.
        var absent = await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where !a.Planned && a.StartDate <= date && a.EndDate >= date && ids.Contains(s.DepartmentId)
                  && e.StartDate <= date && (e.EndDate == null || e.EndDate >= date)
            select new { a.PersonId, a.Kind }).ToListAsync(ct);
        var perPerson = absent.GroupBy(x => x.PersonId).Select(g => AbsenceMetrics.TopKind(g.Select(x => x.Kind))!).ToList();
        return new PresenceStats(headcount, Math.Max(0, headcount - perPerson.Count), perPerson.Count, AbsenceMetrics.ByKind(perPerson));
    }

    public async Task<AbsenceCoverage> GetCoverage(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var departments = await db.Departments.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.Source }).ToListAsync(ct);
        var sources = departments.Select(d => d.Source).Distinct().ToList();
        var latest = (await db.ImportRuns.AsNoTracking()
            .Where(r => r.FinishedAt != null && r.Dataset == ImportRun.Datasets.Absences && sources.Contains(r.Source) && !(r.Processed == 0 && r.Failed > 0))
            .GroupBy(r => r.Source).Select(g => new { Source = g.Key, At = g.Max(r => r.FinishedAt) }).ToListAsync(ct))
            .ToDictionary(x => x.Source, x => x.At);
        var covered = departments.Where(d => latest.ContainsKey(d.Source)).Select(d => d.Id).ToList();
        return new AbsenceCoverage(covered, departments.Count, latest.Count == 0 ? null : latest.Values.Min());
    }

    private sealed record CalendarRow(
        Guid PersonId, string LastName, string FirstName, string? MiddleName, Guid DepartmentId, string DepartmentName, string Path, string PositionName,
        Guid EmploymentId, DateOnly EmploymentStart, string Kind, bool Planned, DateOnly Start, DateOnly End);

    public async Task<AbsenceCalendar> ListAbsences(
        IReadOnlyCollection<Guid> departmentIds, DateOnly rangeFrom, DateOnly to, int take, CancellationToken ct = default, Guid? personId = null)
    {
        EnsureRange(rangeFrom, to);
        take = Math.Clamp(take, 1, MaxTake);
        var ids = departmentIds.ToList();
        var rows = await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            join pr in db.People on e.PersonId equals pr.Id
            where ids.Contains(s.DepartmentId) && a.StartDate <= to && a.EndDate >= rangeFrom && (personId == null || a.PersonId == personId)
                  && e.StartDate <= to && (e.EndDate == null || e.EndDate >= rangeFrom)
            select new CalendarRow(a.PersonId, pr.LastName, pr.FirstName, pr.MiddleName, d.Id, d.Name, d.Path, p.Name, e.Id, e.StartDate,
                a.Kind, a.Planned, a.StartDate, a.EndDate)).ToListAsync(ct);

        var people = rows.GroupBy(r => r.PersonId).Select(g =>
        {
            // Підрозділ і посада — за найпізнішими трудовими відносинами особи серед тих, що мають відсутності в діапазоні.
            var latest = g.OrderByDescending(r => r.EmploymentStart).ThenBy(r => r.EmploymentId).First();
            var name = string.Join(' ', new[] { latest.LastName, latest.FirstName, latest.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return (Latest: latest, Name: name, Employments: g.Select(r => r.EmploymentId).Distinct().ToList(),
                Intervals: g.Select(r => new AbsenceInterval(r.Kind, r.Start, r.End, r.Planned)).Distinct()
                    .OrderBy(i => i.Start).ThenBy(i => i.End).ThenBy(i => i.Kind, StringComparer.Ordinal).ThenBy(i => i.Planned).ToList());
        })
        .OrderBy(x => x.Latest.Path, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal).ThenBy(x => x.Latest.PersonId)
        .ToList();

        var page = people.Take(take).ToList();
        var employmentIds = page.SelectMany(x => x.Employments).ToList();
        var balances = employmentIds.Count == 0
            ? new Dictionary<Guid, decimal>()
            : await db.VacationBalances.AsNoTracking().Where(b => employmentIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.AnnualDaysLeft, ct);

        var result = page.Select(x => new TeamAbsenceRow(x.Latest.PersonId, x.Name, x.Latest.DepartmentId, x.Latest.DepartmentName, x.Latest.PositionName,
            x.Intervals,
            x.Employments.Where(balances.ContainsKey).Select(id => (decimal?)balances[id]).FirstOrDefault())).ToList();

        var asOf = await (
            from b in db.VacationBalances.AsNoTracking()
            join e in db.Employments on b.Id equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId)
            select (DateOnly?)b.AsOf).MinAsync(ct);
        return new AbsenceCalendar(result, asOf, people.Count, people.Count > take);
    }

    private sealed record GroupRow(
        Guid EmploymentId, Guid DepartmentId, string DepartmentName, string Path, Guid PositionId, string PositionName, DateOnly Start, DateOnly? End);

    public async Task<IReadOnlyList<OverlapPeriod>> GetOverlaps(
        IReadOnlyCollection<Guid> departmentIds, DateOnly rangeFrom, DateOnly to, AbsenceOverlapRule rule, CancellationToken ct = default)
    {
        EnsureRange(rangeFrom, to);
        var ids = departmentIds.ToList();
        var members = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            where ids.Contains(s.DepartmentId) && e.StartDate <= to && (e.EndDate == null || e.EndDate >= rangeFrom)
            select new GroupRow(e.Id, d.Id, d.Name, d.Path, p.Id, p.Name, e.StartDate, e.EndDate)).ToListAsync(ct);
        if (members.Count == 0) return [];

        // Відсутності трудових відносин цих підрозділів (планові й підтверджені): декрет виключає їх із групи, решта види — відсутність.
        // Ключ — трудові відносини: при сумісництві відсутність в одному підрозділі не робить відсутнім працівника в іншому.
        var absences = (await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && a.StartDate <= to && a.EndDate >= rangeFrom
            select new AbsenceSpan(a.EmploymentId, a.Kind, a.Planned, a.StartDate, a.EndDate)).ToListAsync(ct)).ToLookup(a => a.MemberId);

        var result = new List<(string Path, OverlapPeriod Period)>();
        foreach (var group in members.GroupBy(m => (m.DepartmentId, m.PositionId)))
        {
            var first = group.First();
            var spans = group.Select(m => new GroupMember(m.EmploymentId, m.Start, m.End)).ToList();
            var groupAbsences = group.Select(m => m.EmploymentId).Distinct().SelectMany(id => absences[id]).Distinct().ToList();
            foreach (var run in AbsenceMetrics.Overlaps(spans, groupAbsences, rangeFrom, to, rule))
                result.Add((first.Path, new OverlapPeriod(first.DepartmentId, first.DepartmentName, first.PositionName, run.From, run.To, run.PeakAbsent, run.GroupSize)));
        }
        return result.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Period.PositionName, StringComparer.Ordinal)
            .ThenBy(x => x.Period.From).Select(x => x.Period).ToList();
    }

    public async Task<IReadOnlyList<CurrentAbsence>> CurrentAbsences(
        IReadOnlyCollection<Guid> personIds, IReadOnlyCollection<Guid> departmentIds, DateOnly date, CancellationToken ct = default)
    {
        if (personIds.Count == 0 || departmentIds.Count == 0) return [];
        var people = personIds.ToList();
        var ids = departmentIds.ToList();
        // Лише відсутності трудових відносин у підрозділах області дозволу: відсутність у чужому підрозділі (сумісництво) не показуємо.
        var rows = await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where !a.Planned && a.StartDate <= date && a.EndDate >= date && people.Contains(a.PersonId) && ids.Contains(s.DepartmentId)
            select new { a.PersonId, a.Kind, a.EndDate }).ToListAsync(ct);
        return rows.GroupBy(r => r.PersonId).Select(g =>
        {
            var kind = AbsenceMetrics.TopKind(g.Select(r => r.Kind))!;
            return new CurrentAbsence(g.Key, kind, g.Where(r => r.Kind == kind).Max(r => r.EndDate));
        }).ToList();
    }

    public async Task<IReadOnlyList<AbsenceReturn>> ListReturns(
        IReadOnlyCollection<Guid> departmentIds, DateOnly rangeFrom, DateOnly to, int minDays, CancellationToken ct = default)
    {
        EnsureRange(rangeFrom, to);
        var ids = departmentIds.ToList();
        var lastDayFrom = rangeFrom.AddDays(-1);
        var lastDayTo = to.AddDays(-1);
        var rows = (await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            join pr in db.People on e.PersonId equals pr.Id
            where !a.Planned && ids.Contains(s.DepartmentId) && a.EndDate >= lastDayFrom && a.EndDate <= lastDayTo
            select new
            {
                a.PersonId, pr.LastName, pr.FirstName, pr.MiddleName, DepartmentName = d.Name, PositionName = p.Name, d.Path,
                a.StartDate, a.EndDate, EmploymentStart = e.StartDate, EmploymentEnd = e.EndDate
            }).ToListAsync(ct))
            .Where(r => r.EndDate.DayNumber - r.StartDate.DayNumber + 1 >= minDays)
            .Where(r => r.EmploymentStart <= r.EndDate.AddDays(1) && (r.EmploymentEnd is null || r.EmploymentEnd >= r.EndDate.AddDays(1)))
            .ToList();
        if (rows.Count == 0) return [];

        // Якщо в день виходу в особи починається чи триває інша підтверджена відсутність, вона не повертається на роботу.
        var persons = rows.Select(r => r.PersonId).Distinct().ToList();
        var others = (await db.Absences.AsNoTracking()
            .Where(a => !a.Planned && persons.Contains(a.PersonId) && a.EndDate >= rangeFrom && a.StartDate <= to)
            .Select(a => new { a.PersonId, a.StartDate, a.EndDate }).ToListAsync(ct)).ToLookup(a => a.PersonId);

        return rows
            .Where(r => !others[r.PersonId].Any(o => o.StartDate <= r.EndDate.AddDays(1) && o.EndDate >= r.EndDate.AddDays(1)))
            .GroupBy(r => (r.PersonId, ReturnOn: r.EndDate.AddDays(1)))
            .Select(g =>
            {
                var r = g.First();
                var name = string.Join(' ', new[] { r.LastName, r.FirstName, r.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)));
                return (r.Path, Item: new AbsenceReturn(g.Key.PersonId, name, r.DepartmentName, r.PositionName, g.Key.ReturnOn));
            })
            .OrderBy(x => x.Item.ReturnOn).ThenBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Item.FullName, StringComparer.Ordinal)
            .Select(x => x.Item).ToList();
    }

    public async Task<BalanceCount> CountBalanceAbove(IReadOnlyCollection<Guid> departmentIds, decimal days, DateOnly asOf, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var rows = await (
            from b in db.VacationBalances.AsNoTracking()
            join e in db.Employments on b.Id equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && e.StartDate <= asOf && (e.EndDate == null || e.EndDate >= asOf)
            select new { e.PersonId, b.AnnualDaysLeft, b.AsOf }).ToListAsync(ct);
        if (rows.Count == 0) return new BalanceCount(0, null);
        return new BalanceCount(rows.Where(r => r.AnnualDaysLeft >= days).Select(r => r.PersonId).Distinct().Count(), rows.Min(r => r.AsOf));
    }

    public async Task<IReadOnlyList<DepartmentStrain>> GetStrain(
        IReadOnlyCollection<Guid> departmentIds, DateOnly rangeFrom, DateOnly asOf, int frequentSickLeaves, decimal balanceDays, CancellationToken ct = default)
    {
        EnsureRange(rangeFrom, asOf);
        var ids = departmentIds.ToList();
        var staff = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && e.StartDate <= asOf && (e.EndDate == null || e.EndDate >= asOf)
            select new { e.Id, e.PersonId, s.DepartmentId }).ToListAsync(ct);
        if (staff.Count == 0) return [];

        var sick = (await (
            from a in db.Absences.AsNoTracking()
            join e in db.Employments on a.EmploymentId equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId) && !a.Planned && a.Kind == AbsenceKinds.SickLeave && a.StartDate <= asOf && a.EndDate >= rangeFrom
            select new { a.PersonId, s.DepartmentId, a.StartDate, a.EndDate }).ToListAsync(ct)).ToLookup(a => (a.DepartmentId, a.PersonId), a => (a.StartDate, a.EndDate));
        var balances = await (
            from b in db.VacationBalances.AsNoTracking()
            join e in db.Employments on b.Id equals e.Id
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where ids.Contains(s.DepartmentId)
            select new { b.Id, b.AnnualDaysLeft }).ToDictionaryAsync(b => b.Id, b => b.AnnualDaysLeft, ct);

        return staff.GroupBy(x => x.DepartmentId).Select(g =>
        {
            var people = g.GroupBy(x => x.PersonId).ToList();
            var known = people.Select(p => p.Where(x => balances.ContainsKey(x.Id)).Select(x => (decimal?)balances[x.Id]).Max()).Where(b => b is not null).ToList();
            return new DepartmentStrain(g.Key, people.Count, people.Count(p => AbsenceMetrics.Episodes(sick[(g.Key, p.Key)]) >= frequentSickLeaves),
                known.Count, known.Count(b => b >= balanceDays));
        }).ToList();
    }

    private static void EnsureRange(DateOnly rangeFrom, DateOnly to)
    {
        if (to < rangeFrom || to.DayNumber - rangeFrom.DayNumber + 1 > MaxRangeDays)
            throw new AppException("absence_bad_range", $"Діапазон дат: від 1 до {MaxRangeDays} днів, кінець не раніше за початок.", 400);
    }
}
