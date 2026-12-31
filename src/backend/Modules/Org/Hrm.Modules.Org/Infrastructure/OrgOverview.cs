using System.Text;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>Читання для кабінету керівника: метрики рахуються тут, у схемі Org (<see cref="OrgMetrics"/>). Прав не перевіряє.</summary>
internal sealed class OrgOverview(OrgDbContext db) : IOrgOverview
{
    public async Task<IReadOnlyList<StaffingRow>> GetStaffing(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        return await Staffing(ids, await ActiveSpans(ids, asOf, ct), ct);
    }

    private async Task<IReadOnlyList<StaffingRow>> Staffing(List<Guid> ids, List<EmploymentSpan> active, CancellationToken ct)
    {
        var units = await (
            from u in db.StaffingUnits.AsNoTracking()
            join d in db.Departments on u.DepartmentId equals d.Id
            join p in db.Positions on u.PositionId equals p.Id
            where ids.Contains(u.DepartmentId)
            select new { UnitId = u.Id, DepartmentId = d.Id, DepartmentName = d.Name, d.Path, PositionId = p.Id, PositionName = p.Name, u.Rate })
            .ToListAsync(ct);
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

    public async Task<OrgOverviewSnapshot> GetSnapshot(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var active = await ActiveSpans(ids, asOf, ct);
        return new OrgOverviewSnapshot(await Staffing(ids, active, ct), active.Select(e => e.PersonId).Distinct().Count(), await Tenure(active, asOf, ct));
    }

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

    /// <summary>Рядок «одна особа — одні чинні відносини» з ключем сортування для keyset.</summary>
    private sealed record EmployeeKeyRow(
        Guid PersonId, string LastName, string FirstName, string MiddleName, Guid DepartmentId, string DepartmentName, string Path,
        string PositionName, DateOnly StartDate);

    public Task<EmployeePage> ListEmployees(
        IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, string? query, string? cursor, int take, CancellationToken ct = default) =>
        Employees(departmentIds, asOf, query, cursor, take, null, ct);

    public async Task<EmployeeRow?> GetEmployee(Guid personId, IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default) =>
        (await Employees(departmentIds, asOf, null, null, 1, personId, ct)).Items.SingleOrDefault();

    private async Task<EmployeePage> Employees(
        IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, string? query, string? cursor, int take, Guid? personId, CancellationToken ct)
    {
        var (anyone, person) = (personId is null, personId ?? Guid.Empty);
        take = Math.Clamp(take, 1, 200);
        var ids = departmentIds.ToArray();
        var pattern = string.IsNullOrWhiteSpace(query)
            ? null
            : $"%{query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        var hasCursor = cursor is not null;
        var (cPath, cLast, cFirst, cMiddle, cPerson) = hasCursor ? DecodeCursor(cursor!) : ("", "", "", "", Guid.Empty);

        // Один запит: одна особа — одні чинні відносини (найпізніший початок), далі keyset і ліміт у БД. Параметризовано.
        var rows = await db.Database.SqlQuery<EmployeeKeyRow>($"""
            select * from (
                select distinct on (e.person_id)
                       e.person_id as person_id, (pr.last_name collate "C") as last_name, (pr.first_name collate "C") as first_name,
                       (coalesce(pr.middle_name, '') collate "C") as middle_name, d.id as department_id, d.name as department_name,
                       (d.path collate "C") as path, p.name as position_name, e.start_date as start_date
                from org.employment e
                join org.staffing_unit s on s.id = e.staffing_unit_id
                join org.department d on d.id = s.department_id
                join org.position p on p.id = s.position_id
                join org.person pr on pr.id = e.person_id
                where e.start_date <= {asOf} and (e.end_date is null or e.end_date >= {asOf})
                  and s.department_id = any({ids})
                  and ({anyone} or e.person_id = {person}::uuid)
                  and ({pattern}::text is null
                       or (pr.last_name || ' ' || pr.first_name || ' ' || coalesce(pr.middle_name, '')) ilike {pattern}::text)
                order by e.person_id, e.start_date desc, d.path, e.id
            ) c
            where {hasCursor} = false
               or (c.path, c.last_name, c.first_name, c.middle_name, c.person_id)
                  > ({cPath}::text collate "C", {cLast}::text collate "C", {cFirst}::text collate "C", {cMiddle}::text collate "C", {cPerson}::uuid)
            order by c.path, c.last_name, c.first_name, c.middle_name, c.person_id
            limit {take + 1}
            """).ToListAsync(ct);

        var items = rows.Take(take).ToList();
        var personIds = items.Select(x => x.PersonId).ToList();
        var earliest = personIds.Count == 0
            ? new Dictionary<Guid, DateOnly>()
            : await EarliestStarts(personIds, asOf, ct);
        var result = items.Select(x => new EmployeeRow(x.PersonId, Join(x.LastName, x.FirstName, x.MiddleName), x.DepartmentId, x.DepartmentName,
            x.PositionName, x.StartDate, earliest.GetValueOrDefault(x.PersonId, x.StartDate))).ToList();
        return new EmployeePage(result, rows.Count > take ? EncodeCursor(items[^1]) : null);
    }

    public async Task<TenureStats> GetTenure(IReadOnlyCollection<Guid> departmentIds, DateOnly asOf, CancellationToken ct = default) =>
        await Tenure(await ActiveSpans(departmentIds.ToList(), asOf, ct), asOf, ct);

    private async Task<TenureStats> Tenure(List<EmploymentSpan> active, DateOnly asOf, CancellationToken ct)
    {
        if (active.Count == 0) return new TenureStats(null, null, 0);
        var earliest = await EarliestStarts(active.Select(e => e.PersonId).Distinct().ToList(), asOf, ct);
        var days = OrgMetrics.TenureDays(active, earliest, asOf)!.Value;
        return new TenureStats(OrgMetrics.Years(days.CompanyDays), OrgMetrics.Years(days.PositionDays), days.People);
    }

    /// <summary>Найраніший початок трудових відносин осіб (будь-який підрозділ), без розривів (Q-56).</summary>
    private async Task<Dictionary<Guid, DateOnly>> EarliestStarts(List<Guid> personIds, DateOnly asOf, CancellationToken ct) =>
        (await db.Employments.AsNoTracking().Where(e => personIds.Contains(e.PersonId) && e.StartDate <= asOf)
            .GroupBy(e => e.PersonId).Select(g => new { g.Key, Start = g.Min(e => e.StartDate) }).ToListAsync(ct))
        .ToDictionary(x => x.Key, x => x.Start);

    public async Task<TurnoverStats> GetTurnover(
        IReadOnlyCollection<Guid> departmentIds, DateOnly from, DateOnly to, int earlyLeaveDays, CancellationToken ct = default)
    {
        if (!OrgMetrics.IsValidEarlyLeaveDays(earlyLeaveDays))
            throw new ArgumentOutOfRangeException(nameof(earlyLeaveDays), earlyLeaveDays,
                $"Поріг ранньої плинності: від {OrgMetrics.MinEarlyLeaveDays} до {OrgMetrics.MaxEarlyLeaveDays} днів.");
        var ids = departmentIds.ToList();
        var (cohortFrom, cohortTo) = OrgMetrics.CohortWindow(to, earlyLeaveDays);
        // Лише відносини, що перетинають [найраніша межа, to]: і період плинності, і когорта лежать у ньому.
        var spans = await Spans(ids, from < cohortFrom ? from : cohortFrom, to, ct);

        var ended = spans.Where(e => e.End is { } end && end >= from && end <= to).ToList();
        var cohortCandidates = spans.Where(e => e.Start >= cohortFrom && e.Start <= cohortTo).ToList();

        // Відносини тих самих осіб в інших підрозділах: без них переведення виглядало б звільненням, а переведення в підрозділ — прийомом.
        var personIds = ended.Concat(cohortCandidates).Select(e => e.PersonId).Distinct().ToList();
        var all = personIds.Count == 0 ? [] : await db.Employments.AsNoTracking().Where(e => personIds.Contains(e.PersonId))
            .Join(db.StaffingUnits, e => e.StaffingUnitId, s => s.Id, (e, s) => new EmploymentSpan(e.PersonId, e.StaffingUnitId, s.DepartmentId, e.Fte, e.StartDate, e.EndDate))
            .ToListAsync(ct);
        var byPerson = all.ToLookup(e => e.PersonId);

        var left = ended.Where(e => OrgMetrics.IsLeaving(e, byPerson[e.PersonId])).Select(e => e.PersonId).Distinct().Count();
        var average = OrgMetrics.AverageHeadcount(spans, from, to);
        var (cohort, earlyLeft) = OrgMetrics.EarlyTurnover(cohortCandidates, byPerson, cohortFrom, cohortTo, earlyLeaveDays);
        return new TurnoverStats(left, Math.Round(average, 2), cohort, earlyLeft,
            OrgMetrics.Percent(left, average), OrgMetrics.Percent(earlyLeft, cohort));
    }

    public async Task<DataFreshness> GetDataFreshness(
        IReadOnlyCollection<Guid>? departmentIds, OrgDataset dataset = OrgDataset.Structure, CancellationToken ct = default)
    {
        var departments = db.Departments.AsNoTracking().AsQueryable();
        if (departmentIds is not null)
        {
            var ids = departmentIds.ToList();
            departments = departments.Where(d => ids.Contains(d.Id));
        }
        var sources = await departments.Select(d => d.Source).Distinct().ToListAsync(ct);
        if (sources.Count == 0) return new DataFreshness(null);
        // Набір даних «відсутності» живе в джерелі трудових відносин (як і підрозділи області), але має власні імпорти: давність окрема.
        var name = dataset == OrgDataset.Absences ? ImportRun.Datasets.Absences : ImportRun.Datasets.Structure;
        var latest = await db.ImportRuns.AsNoTracking().Where(r => r.FinishedAt != null && r.Dataset == name && sources.Contains(r.Source)
                && (dataset != OrgDataset.Absences || !(r.Processed == 0 && r.Failed > 0)))
            .GroupBy(r => r.Source).Select(g => new { Source = g.Key, At = g.Max(r => r.FinishedAt) }).ToListAsync(ct);
        // Джерело області без жодного імпорту: давність невідома, дату не показуємо.
        return new DataFreshness(latest.Count < sources.Count ? null : latest.Min(x => x.At)) { HasAnyImport = latest.Count > 0 };
    }

    public async Task<IReadOnlyList<EmploymentDeadline>> ListEmploymentDeadlines(
        IReadOnlyCollection<Guid> departmentIds, DateOnly rangeFrom, DateOnly to, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var rows = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            join pr in db.People on e.PersonId equals pr.Id
            where ids.Contains(s.DepartmentId) && e.StartDate <= rangeFrom && (e.EndDate == null || e.EndDate >= rangeFrom)
                  && ((e.ProbationEndDate >= rangeFrom && e.ProbationEndDate <= to) || (e.ContractEndDate >= rangeFrom && e.ContractEndDate <= to))
            select new { e.PersonId, pr.LastName, pr.FirstName, pr.MiddleName, DepartmentName = d.Name, PositionName = p.Name, e.ProbationEndDate, e.ContractEndDate })
            .ToListAsync(ct);

        var result = new List<EmploymentDeadline>();
        foreach (var r in rows)
        {
            var name = Join(r.LastName, r.FirstName, r.MiddleName);
            if (r.ProbationEndDate is { } probation && probation >= rangeFrom && probation <= to)
                result.Add(new EmploymentDeadline(r.PersonId, name, r.DepartmentName, r.PositionName, EmploymentDeadlineKind.ProbationEnd, probation));
            if (r.ContractEndDate is { } contract && contract >= rangeFrom && contract <= to)
                result.Add(new EmploymentDeadline(r.PersonId, name, r.DepartmentName, r.PositionName, EmploymentDeadlineKind.ContractEnd, contract));
        }
        return result.OrderBy(x => x.Date).ThenBy(x => x.FullName, StringComparer.Ordinal).ThenBy(x => x.Kind).ToList();
    }

    /// <summary>Відносини підрозділів, що перетинають [since, until] (початок ≤ until, кінець порожній або ≥ since): фільтр у SQL.</summary>
    private async Task<List<EmploymentSpan>> Spans(List<Guid> departmentIds, DateOnly since, DateOnly until, CancellationToken ct) =>
        await (from e in db.Employments.AsNoTracking()
         join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
         where departmentIds.Contains(s.DepartmentId) && e.StartDate <= until && (e.EndDate == null || e.EndDate >= since)
         select new EmploymentSpan(e.PersonId, e.StaffingUnitId, s.DepartmentId, e.Fte, e.StartDate, e.EndDate)).ToListAsync(ct);

    private Task<List<EmploymentSpan>> ActiveSpans(List<Guid> departmentIds, DateOnly asOf, CancellationToken ct) =>
        Spans(departmentIds, asOf, asOf, ct);

    private static string Join(string last, string first, string? middle) =>
        string.Join(' ', new[] { last, first, middle }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static string EncodeCursor(EmployeeKeyRow x) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{x.Path}\n{x.LastName}\n{x.FirstName}\n{x.MiddleName}\n{x.PersonId}"))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static (string Path, string Last, string First, string Middle, Guid Person) DecodeCursor(string cursor)
    {
        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(padded)).Split('\n');
            if (parts.Length == 5 && Guid.TryParse(parts[4], out var person)) return (parts[0], parts[1], parts[2], parts[3], person);
        }
        catch (FormatException) { }
        throw new AppException("invalid_cursor", "Некоректний курсор сторінки.", 400);
    }
}
