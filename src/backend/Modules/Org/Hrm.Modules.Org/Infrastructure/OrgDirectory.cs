using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

internal sealed class OrgDirectory(OrgDbContext db) : IOrgDirectory
{
    public async Task<StaffingUnitInfo?> GetStaffingUnit(Guid staffingUnitId, CancellationToken ct = default)
    {
        var row = await (
            from s in db.StaffingUnits.AsNoTracking()
            join d in db.Departments on s.DepartmentId equals d.Id
            join p in db.Positions on s.PositionId equals p.Id
            join e in db.Enterprises on d.EnterpriseId equals e.Id
            where s.Id == staffingUnitId
            select new { s.Id, s.DepartmentId, s.PositionId, DepartmentName = d.Name, PositionName = p.Name, s.Salary, s.Rate, d.HeadPersonId, EnterpriseName = e.Name })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;

        string? managerName = null;
        if (row.HeadPersonId is { } head)
        {
            var person = await db.People.AsNoTracking().FirstOrDefaultAsync(x => x.Id == head, ct);
            managerName = person?.FullName;
        }
        return new StaffingUnitInfo(row.Id, row.DepartmentId, row.DepartmentName, row.PositionName,
            row.Salary, row.Rate, row.HeadPersonId, managerName) { PositionId = row.PositionId, EnterpriseName = row.EnterpriseName };
    }

    public Task<bool> DepartmentExists(Guid departmentId, CancellationToken ct = default) =>
        db.Departments.AsNoTracking().AnyAsync(d => d.Id == departmentId, ct);

    public async Task<string?> GetPositionName(Guid positionId, CancellationToken ct = default) =>
        await db.Positions.AsNoTracking().Where(p => p.Id == positionId).Select(p => p.Name).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetSubtree(Guid departmentId, CancellationToken ct = default)
    {
        var path = await db.Departments.AsNoTracking().Where(d => d.Id == departmentId).Select(d => d.Path).FirstOrDefaultAsync(ct);
        if (path is null) return [];
        return await db.Departments.AsNoTracking().Where(d => d.Path.StartsWith(path)).Select(d => d.Id).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Guid>> GetAncestors(Guid departmentId, CancellationToken ct = default)
    {
        var path = await db.Departments.AsNoTracking().Where(d => d.Id == departmentId).Select(d => d.Path).FirstOrDefaultAsync(ct);
        if (path is null) return [];
        return path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();
    }

    public async Task<IReadOnlyList<Guid>> GetEnterpriseDepartments(Guid departmentId, CancellationToken ct = default)
    {
        var enterpriseId = await db.Departments.AsNoTracking().Where(d => d.Id == departmentId)
            .Select(d => (Guid?)d.EnterpriseId).FirstOrDefaultAsync(ct);
        if (enterpriseId is null) return [];
        return await db.Departments.AsNoTracking().Where(d => d.EnterpriseId == enterpriseId).Select(d => d.Id).ToListAsync(ct);
    }
}
