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
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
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
