using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

internal sealed class EmployeeDirectory(OrgDbContext db, TimeProvider time) : IEmployeeDirectory
{
    public async Task<IReadOnlyList<EmployeeSearchHit>> Search(string query, int limit, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length < 3) return [];
        var pattern = $"%{query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        var people = await db.People.AsNoTracking()
            .Where(p => EF.Functions.ILike(p.LastName + " " + p.FirstName + " " + (p.MiddleName ?? ""), pattern))
            .OrderBy(p => p.LastName).ThenBy(p => p.FirstName)
            .Take(Math.Clamp(limit, 1, 50))
            .Select(p => new { p.Id, p.LastName, p.FirstName, p.MiddleName })
            .ToListAsync(ct);
        var hits = new List<EmployeeSearchHit>();
        foreach (var p in people)
        {
            var org = await Current(p.Id, ct);
            var name = string.Join(' ', new[] { p.LastName, p.FirstName, p.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            hits.Add(new EmployeeSearchHit(p.Id, name, org?.Enterprise, org?.Department, org?.Position));
        }
        return hits;
    }

    public async Task<IReadOnlyList<ScopedEmployeeHit>> SearchInDepartments(string query, IReadOnlyCollection<Guid>? departmentIds, DateOnly today, int limit,
        CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length < 3) return [];
        var departments = departmentIds?.Distinct().ToList();
        if (departments is { Count: 0 }) return [];
        var pattern = $"%{query.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
        // Основне чинне призначення — скалярними підзапитами (той самий порядок, що й GetPlacements): фільтр області й ліміт у тому самому SQL.
        var rows = db.People.AsNoTracking()
            .Where(p => EF.Functions.ILike(p.LastName + " " + p.FirstName + " " + (p.MiddleName ?? ""), pattern))
            .Select(p => new
            {
                p.Id, p.LastName, p.FirstName, p.MiddleName,
                DepartmentId = (from e in db.Employments
                                join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
                                where e.PersonId == p.Id && e.StartDate <= today && (e.EndDate == null || e.EndDate >= today)
                                orderby e.StartDate descending, e.Id
                                select (Guid?)s.DepartmentId).FirstOrDefault(),
                PositionId = (from e in db.Employments
                              join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
                              where e.PersonId == p.Id && e.StartDate <= today && (e.EndDate == null || e.EndDate >= today)
                              orderby e.StartDate descending, e.Id
                              select (Guid?)s.PositionId).FirstOrDefault()
            });
        if (departments is not null) rows = rows.Where(x => x.DepartmentId != null && departments.Contains(x.DepartmentId.Value));
        var page = await rows.OrderBy(x => x.LastName).ThenBy(x => x.FirstName).ThenBy(x => x.Id).Take(Math.Clamp(limit, 1, 50)).ToListAsync(ct);
        if (page.Count == 0) return [];
        var deptIds = page.Where(x => x.DepartmentId != null).Select(x => x.DepartmentId!.Value).Distinct().ToList();
        var posIds = page.Where(x => x.PositionId != null).Select(x => x.PositionId!.Value).Distinct().ToList();
        var deptNames = deptIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Departments.AsNoTracking().Where(d => deptIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, ct);
        var posNames = posIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Positions.AsNoTracking().Where(x => posIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return page.Select(x => new ScopedEmployeeHit(x.Id, string.Join(' ', new[] { x.LastName, x.FirstName, x.MiddleName }.Where(n => !string.IsNullOrWhiteSpace(n))),
            x.DepartmentId, x.DepartmentId is { } d ? deptNames.GetValueOrDefault(d) : null, x.PositionId is { } pos ? posNames.GetValueOrDefault(pos) : null)).ToList();
    }

    public async Task<EmployeeCard?> GetCard(Guid personId, CancellationToken ct = default)
    {
        var p = await db.People.AsNoTracking().Where(x => x.Id == personId)
            .Select(x => new { x.Id, x.LastName, x.FirstName, x.MiddleName }).FirstOrDefaultAsync(ct);
        if (p is null) return null;
        var org = await Current(p.Id, ct);
        var name = string.Join(' ', new[] { p.LastName, p.FirstName, p.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return new EmployeeCard(p.Id, name, org?.EnterpriseId, org?.Enterprise, org?.Department, org?.Position);
    }

    public async Task<IReadOnlyList<EnterpriseInfo>> ListEnterprises(CancellationToken ct = default)
    {
        var enterprises = await db.Enterprises.AsNoTracking().Select(e => new { e.Id, e.Name }).ToListAsync(ct);
        var departments = (await db.Departments.AsNoTracking().Select(d => new { d.Id, d.EnterpriseId }).ToListAsync(ct))
            .ToLookup(d => d.EnterpriseId, d => d.Id);
        return enterprises.Select(e => new EnterpriseInfo(e.Id, e.Name, departments[e.Id].ToList())).ToList();
    }

    public async Task<IReadOnlyList<EmploymentInfo>> GetEmployments(Guid personId, CancellationToken ct = default) =>
        (await Employments(e => e.PersonId == personId).ToListAsync(ct))
            .OrderByDescending(x => x.StartDate).ThenBy(x => x.EmploymentId).ToList();

    public async Task<EmploymentInfo?> GetEmployment(Guid employmentId, CancellationToken ct = default) =>
        await Employments(e => e.Id == employmentId).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<EmploymentInfo>> GetEmploymentsByIds(IReadOnlyCollection<Guid> employmentIds, CancellationToken ct = default)
    {
        var ids = employmentIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        return await Employments(e => ids.Contains(e.Id)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PersonRef>> FindPersonsByExtRef(string source, IReadOnlyCollection<string> extRefs, CancellationToken ct = default)
    {
        var refs = extRefs.Where(r => r.Length > 0).Distinct().ToList();
        if (refs.Count == 0) return [];
        return await db.People.AsNoTracking().Where(p => p.Source == source && refs.Contains(p.ExtRef))
            .Select(p => new PersonRef(p.ExtRef, p.Id)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<OrgExtRef>> FindByExtRef(string source, string kind, IReadOnlyCollection<string> extRefs, CancellationToken ct = default)
    {
        var refs = extRefs.Where(r => r.Length > 0).Distinct().ToList();
        if (refs.Count == 0) return [];
        return kind switch
        {
            OrgRefKinds.Position => await db.Positions.AsNoTracking().Where(p => p.Source == source && refs.Contains(p.ExtRef))
                .Select(p => new OrgExtRef(p.ExtRef, p.Id)).ToListAsync(ct),
            OrgRefKinds.Enterprise => await db.Enterprises.AsNoTracking().Where(e => e.Source == source && refs.Contains(e.ExtRef))
                .Select(e => new OrgExtRef(e.ExtRef, e.Id)).ToListAsync(ct),
            OrgRefKinds.Department => await db.Departments.AsNoTracking().Where(d => d.Source == source && refs.Contains(d.ExtRef))
                .Select(d => new OrgExtRef(d.ExtRef, d.Id)).ToListAsync(ct),
            _ => []
        };
    }

    public async Task<IReadOnlyList<OrgExtRef>> ListExtRefs(string source, string kind, CancellationToken ct = default) => kind switch
    {
        OrgRefKinds.Position => await db.Positions.AsNoTracking().Where(p => p.Source == source).OrderBy(p => p.ExtRef)
            .Select(p => new OrgExtRef(p.ExtRef, p.Id)).ToListAsync(ct),
        OrgRefKinds.Enterprise => await db.Enterprises.AsNoTracking().Where(e => e.Source == source).OrderBy(e => e.ExtRef)
            .Select(e => new OrgExtRef(e.ExtRef, e.Id)).ToListAsync(ct),
        OrgRefKinds.Department => await db.Departments.AsNoTracking().Where(d => d.Source == source).OrderBy(d => d.ExtRef)
            .Select(d => new OrgExtRef(d.ExtRef, d.Id)).ToListAsync(ct),
        _ => []
    };

    public async Task<IReadOnlyList<PersonEmailRef>> FindPersonsByEmail(IReadOnlyCollection<string> emails, CancellationToken ct = default)
    {
        var keys = emails.Select(e => e.Trim().ToLowerInvariant()).Where(e => e.Length > 0).Distinct().ToList();
        if (keys.Count == 0) return [];
        var rows = await db.People.AsNoTracking().Where(p => p.Email != null && keys.Contains(p.Email.ToLower()))
            .Select(p => new { p.Email, p.Id }).ToListAsync(ct);
        return rows.Select(r => new PersonEmailRef(r.Email!.Trim().ToLowerInvariant(), r.Id)).ToList();
    }

    public async Task<IReadOnlyList<PersonContact>> GetContacts(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default)
    {
        var ids = personIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var rows = await db.People.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Source, p.ExtRef, p.Email }).ToListAsync(ct);
        return rows.Select(r => new PersonContact(r.Id, r.Source, r.ExtRef, r.Email)).ToList();
    }

    public async Task<IReadOnlyList<PersonRefWithId>> ListPersonRefs(string source, Guid? afterPersonId, int take, CancellationToken ct = default)
    {
        var query = db.People.AsNoTracking().Where(p => p.Source == source);
        if (afterPersonId is { } after) query = query.Where(p => p.Id.CompareTo(after) > 0);
        return await query.OrderBy(p => p.Id).Take(take).Select(p => new PersonRefWithId(p.Id, p.ExtRef)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EmployeeCard>> GetCards(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default)
    {
        var ids = personIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var people = await db.People.AsNoTracking().Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.LastName, p.FirstName, p.MiddleName }).ToListAsync(ct);
        var placements = (await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join en in db.Enterprises on d.EnterpriseId equals en.Id
            join pos in db.Positions on s.PositionId equals pos.Id
            where ids.Contains(e.PersonId) && (e.EndDate == null || e.EndDate >= today)
            select new { e.PersonId, e.StartDate, EnterpriseId = en.Id, Enterprise = en.Name, Department = d.Name, Position = pos.Name }).ToListAsync(ct))
            .GroupBy(x => x.PersonId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.StartDate).First());
        return people.Select(p =>
        {
            var name = string.Join(' ', new[] { p.LastName, p.FirstName, p.MiddleName }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return placements.TryGetValue(p.Id, out var org)
                ? new EmployeeCard(p.Id, name, org.EnterpriseId, org.Enterprise, org.Department, org.Position)
                : new EmployeeCard(p.Id, name, null, null, null, null);
        }).ToList();
    }

    private IQueryable<EmploymentInfo> Employments(System.Linq.Expressions.Expression<Func<Hrm.Modules.Org.Domain.Employment, bool>> filter) =>
        from e in db.Employments.AsNoTracking().Where(filter)
        join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
        join d in db.Departments on s.DepartmentId equals d.Id
        join pos in db.Positions on s.PositionId equals pos.Id
        select new EmploymentInfo(e.Id, d.Id, d.Name, s.Id, pos.Id, pos.Name, e.StartDate, e.EndDate, e.PersonId);

    private sealed record Placement(Guid EnterpriseId, string Enterprise, string Department, string Position);

    /// <summary>Чинне (без дати завершення або майбутньої) призначення з найпізнішим початком.</summary>
    private async Task<Placement?> Current(Guid personId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        return await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            join en in db.Enterprises on d.EnterpriseId equals en.Id
            join pos in db.Positions on s.PositionId equals pos.Id
            where e.PersonId == personId && (e.EndDate == null || e.EndDate >= today)
            orderby e.StartDate descending
            select new Placement(en.Id, en.Name, d.Name, pos.Name))
            .FirstOrDefaultAsync(ct);
    }
}
