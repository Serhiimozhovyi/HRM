using System.Text;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>Читання для кабінету керівника: метрики рахуються тут, у схемі Org (<see cref="OrgMetrics"/>). Прав не перевіряє.</summary>
internal sealed class OrgOverview(OrgDbContext db) : IOrgOverview
{
    public async Task<IReadOnlyList<StaffingRow>> GetStaffing(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var units = await (
            from u in db.StaffingUnits.AsNoTracking()
            join d in db.Departments on u.DepartmentId equals d.Id
            join p in db.Positions on u.PositionId equals p.Id
            where ids.Contains(u.DepartmentId)
            select new { UnitId = u.Id, DepartmentId = d.Id, DepartmentName = d.Name, d.Path, PositionId = p.Id, PositionName = p.Name, u.Rate })
            .ToListAsync(ct);
        var active = await ActiveSpans(ids, asOf, ct);
        var byUnit = active.ToLookup(e => e.StaffingUnitId);

        return units
            .GroupBy(u => (u.DepartmentId, u.PositionId))
            .Select(g =>
            {
                var first = g.First();
                var filled = g.Sum(u => OrgMetrics.FilledFte(u.Rate, byUnit[u.UnitId].Select(e => e.Fte)));
                var people = g.SelectMany(u => byUnit[u.UnitId]).Select(e => e.PersonId).Distinct().Count();
                return (first.Path, Row: new StaffingRow(first.DepartmentId, first.DepartmentName, first.PositionId, first.PositionName,
                    g.Sum(u => u.Rate), filled, people));
            })
            .OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Row.PositionName, StringComparer.Ordinal)
            .Select(x => x.Row).ToList();
    }

    public async Task<int> GetHeadcount(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default) =>
        (await ActiveSpans(departmentIds.ToList(), asOf, ct)).Select(e => e.PersonId).Distinct().Count();

    public async Task<IReadOnlyList<DepartmentNode>> GetDepartmentTree(IReadOnlyCollection<Guid>? departmentIds, CancellationToken ct = default)
    {
        var departments = db.Departments.AsNoTracking().AsQueryable();
        if (departmentIds is not null)
        {
            var ids = departmentIds.ToList();
            departments = departments.Where(d => ids.Contains(d.Id));
        }
        var rows = await (
            from d in departments
            join p in db.People on d.HeadPersonId equals p.Id into heads
            from head in heads.DefaultIfEmpty()
            orderby d.Path
            select new { d.Id, d.ParentId, d.Name, d.Path, head.LastName, head.FirstName, head.MiddleName })
            .ToListAsync(ct);
        return rows.Select(r => new DepartmentNode(r.Id, r.ParentId, r.Name, r.Path,
            r.LastName is null ? null : Join(r.LastName, r.FirstName, r.MiddleName))).ToList();
    }

    private sealed record Candidate(Guid PersonId, string FullName, Guid DepartmentId, string DepartmentName, string Path, string PositionName, DateOnly Start);

    public async Task<EmployeePage> ListEmployees(
        IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, string? query, string? cursor, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 200);
        var ids = departmentIds.ToList();
        var rows = db.Employments.AsNoTracking()
            .Where(e => e.StartDate <= asOf && (e.EndDate == null || e.EndDate >= asOf));
        var q = from e in rows
                join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
                join d in db.Departments on s.DepartmentId equals d.Id
                join p in db.Positions on s.PositionId equals p.Id
                join person in db.People on e.PersonId equals person.Id
                where ids.Contains(s.DepartmentId)
                select new { e.PersonId, person.LastName, person.FirstName, person.MiddleName, DepartmentId = d.Id, DepartmentName = d.Name, d.Path, PositionName = p.Name, e.StartDate };
        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            q = q.Where(x => EF.Functions.ILike(x.LastName + " " + x.FirstName + " " + (x.MiddleName ?? ""), pattern));
        }
        var candidates = (await q.ToListAsync(ct))
            .Select(x => new Candidate(x.PersonId, Join(x.LastName, x.FirstName, x.MiddleName), x.DepartmentId, x.DepartmentName, x.Path, x.PositionName, x.StartDate))
            // Одна особа — один рядок: чинні відносини з найпізнішим початком.
            .GroupBy(x => x.PersonId)
            .Select(g => g.OrderByDescending(x => x.Start).ThenBy(x => x.Path, StringComparer.Ordinal).First())
            .OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.FullName, StringComparer.Ordinal).ThenBy(x => x.PersonId)
            .ToList();

        if (TryDecode(cursor, out var after))
            candidates = candidates.Where(x => Compare(x, after) > 0).ToList();
        var page = candidates.Take(take + 1).ToList();
        var items = page.Take(take).ToList();

        var personIds = items.Select(x => x.PersonId).ToList();
        var earliest = personIds.Count == 0
            ? new Dictionary<Guid, DateOnly>()
            : (await db.Employments.AsNoTracking().Where(e => personIds.Contains(e.PersonId) && e.StartDate <= asOf)
                .GroupBy(e => e.PersonId).Select(g => new { g.Key, Start = g.Min(e => e.StartDate) }).ToListAsync(ct))
                .ToDictionary(x => x.Key, x => x.Start);
        var result = items.Select(x => new EmployeeRow(x.PersonId, x.FullName, x.DepartmentId, x.DepartmentName, x.PositionName, x.Start,
            earliest.GetValueOrDefault(x.PersonId, x.Start))).ToList();
        return new EmployeePage(result, page.Count > take ? Encode(items[^1]) : null);
    }

    public async Task<TenureStats> GetTenure(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default)
    {
        var active = await ActiveSpans(departmentIds.ToList(), asOf, ct);
        if (active.Count == 0) return new TenureStats(null, null, 0);
        var personIds = active.Select(e => e.PersonId).Distinct().ToList();
        // Стаж у компанії: від найранішого початку трудових відносин особи, без розривів (Q-56).
        var earliest = (await db.Employments.AsNoTracking().Where(e => personIds.Contains(e.PersonId) && e.StartDate <= asOf)
                .GroupBy(e => e.PersonId).Select(g => new { g.Key, Start = g.Min(e => e.StartDate) }).ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Start);
        var company = personIds.Average(p => (double)(asOf.DayNumber - earliest[p].DayNumber));
        // Стаж на посаді: за кожними поточними трудовими відносинами.
        var position = active.Average(e => (double)(asOf.DayNumber - e.Start.DayNumber));
        return new TenureStats(OrgMetrics.Years(company), OrgMetrics.Years(position), personIds.Count);
    }

    public async Task<TurnoverStats> GetTurnover(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, int earlyLeaveDays, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var spans = await Spans(ids, ct);
        var cohortFrom = to.AddMonths(-18);
        var cohortTo = to.AddMonths(-6);

        var ended = spans.Where(e => e.End is { } end && end >= from && end <= to).ToList();
        var cohort = spans.Where(e => e.Start >= cohortFrom && e.Start <= cohortTo).ToList();

        // Відносини тих самих осіб в інших підрозділах: без них переведення виглядало б звільненням.
        var personIds = ended.Concat(cohort).Select(e => e.PersonId).Distinct().ToList();
        var all = personIds.Count == 0 ? [] : await db.Employments.AsNoTracking().Where(e => personIds.Contains(e.PersonId))
            .Join(db.StaffingUnits, e => e.StaffingUnitId, s => s.Id, (e, s) => new EmploymentSpan(e.PersonId, e.StaffingUnitId, s.DepartmentId, e.Fte, e.StartDate, e.EndDate))
            .ToListAsync(ct);
        var byPerson = all.ToLookup(e => e.PersonId);

        var left = ended.Where(e => OrgMetrics.IsLeaving(e, byPerson[e.PersonId])).Select(e => e.PersonId).Distinct().Count();
        var average = OrgMetrics.AverageHeadcount(spans, from, to);
        var earlyLeft = cohort.Count(e => e.End is { } end && end.DayNumber - e.Start.DayNumber <= earlyLeaveDays
            && OrgMetrics.IsLeaving(e, byPerson[e.PersonId]));
        return new TurnoverStats(left, Math.Round(average, 2), cohort.Count, earlyLeft,
            OrgMetrics.Percent(left, average), OrgMetrics.Percent(earlyLeft, cohort.Count));
    }

    public async Task<DataFreshness> GetDataFreshness(CancellationToken ct = default)
    {
        var last = await db.ImportRuns.AsNoTracking().Where(r => r.FinishedAt != null)
            .OrderByDescending(r => r.FinishedAt).Select(r => new { r.FinishedAt, r.Source }).FirstOrDefaultAsync(ct);
        return new DataFreshness(last?.FinishedAt, last?.Source);
    }

    /// <summary>Усі трудові відносини в підрозділах (для періодів і когорт).</summary>
    private async Task<List<EmploymentSpan>> Spans(List<Guid> departmentIds, CancellationToken ct) =>
        await (from e in db.Employments.AsNoTracking()
         join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
         where departmentIds.Contains(s.DepartmentId)
         select new EmploymentSpan(e.PersonId, e.StaffingUnitId, s.DepartmentId, e.Fte, e.StartDate, e.EndDate)).ToListAsync(ct);

    private async Task<List<EmploymentSpan>> ActiveSpans(List<Guid> departmentIds, DateOnly asOf, CancellationToken ct) =>
        await (from e in db.Employments.AsNoTracking()
         join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
         where e.StartDate <= asOf && (e.EndDate == null || e.EndDate >= asOf) && departmentIds.Contains(s.DepartmentId)
         select new EmploymentSpan(e.PersonId, e.StaffingUnitId, s.DepartmentId, e.Fte, e.StartDate, e.EndDate)).ToListAsync(ct);

    private static string Join(string last, string first, string? middle) =>
        string.Join(' ', new[] { last, first, middle }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static int Compare(Candidate x, (string Path, string Name, Guid Person) key)
    {
        var c = string.CompareOrdinal(x.Path, key.Path);
        if (c != 0) return c;
        c = string.CompareOrdinal(x.FullName, key.Name);
        return c != 0 ? c : x.PersonId.CompareTo(key.Person);
    }

    private static string Encode(Candidate x) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{x.Path}\n{x.FullName}\n{x.PersonId}")).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static bool TryDecode(string? cursor, out (string Path, string Name, Guid Person) key)
    {
        key = default;
        if (string.IsNullOrWhiteSpace(cursor)) return false;
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('\n');
            if (parts.Length != 3 || !Guid.TryParse(parts[2], out var person)) return false;
            key = (parts[0], parts[1], person);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
