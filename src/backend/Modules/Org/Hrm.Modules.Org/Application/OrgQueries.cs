using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application;

public sealed record DepartmentDto(Guid Id, Guid? ParentId, string Name, string Path, string? HeadName);

public sealed record StaffingUnitDto(
    Guid Id, Guid DepartmentId, string DepartmentName, string PositionName, decimal Rate, decimal? Salary, int Occupied, Guid? PositionId = null);

public sealed record ListDepartmentsQuery : IQuery<IReadOnlyList<DepartmentDto>>;

internal sealed class ListDepartmentsHandler(OrgDbContext db, IDataScope scope)
    : IQueryHandler<ListDepartmentsQuery, IReadOnlyList<DepartmentDto>>
{
    public async Task<IReadOnlyList<DepartmentDto>> Handle(ListDepartmentsQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OrgPermissions.DepartmentRead, ct);
        var departments = db.Departments.AsNoTracking().AsQueryable();
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            departments = departments.Where(d => ids.Contains(d.Id));
        }
        var rows = await (
            from d in departments
            join p in db.People on d.HeadPersonId equals p.Id into heads
            from head in heads.DefaultIfEmpty()
            orderby d.Path
            select new { d.Id, d.ParentId, d.Name, d.Path, Head = head })
            .ToListAsync(ct);
        return rows.Select(r => new DepartmentDto(r.Id, r.ParentId, r.Name, r.Path, r.Head?.FullName)).ToList();
    }
}

public sealed record ListStaffingUnitsQuery(Guid? DepartmentId) : IQuery<IReadOnlyList<StaffingUnitDto>>;

internal sealed class ListStaffingUnitsHandler(OrgDbContext db, IDataScope scope)
    : IQueryHandler<ListStaffingUnitsQuery, IReadOnlyList<StaffingUnitDto>>
{
    public async Task<IReadOnlyList<StaffingUnitDto>> Handle(ListStaffingUnitsQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OrgPermissions.StaffingUnitRead, ct);
        var salaryScope = await scope.DepartmentIds(OrgPermissions.SalaryRead, ct);
        var units = db.StaffingUnits.AsNoTracking().AsQueryable();
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            units = units.Where(u => ids.Contains(u.DepartmentId));
        }
        if (query.DepartmentId is { } id) units = units.Where(u => u.DepartmentId == id);
        var rows = await (
            from u in units
            join d in db.Departments on u.DepartmentId equals d.Id
            join p in db.Positions on u.PositionId equals p.Id
            orderby d.Path, p.Name
            select new
            {
                u.Id, DepartmentId = d.Id, DepartmentName = d.Name, PositionName = p.Name, PositionId = (Guid?)p.Id, u.Rate, u.Salary,
                Occupied = db.Employments.Count(e => e.StaffingUnitId == u.Id && e.EndDate == null)
            })
            .ToListAsync(ct);
        return rows.Select(r => new StaffingUnitDto(r.Id, r.DepartmentId, r.DepartmentName, r.PositionName, r.Rate,
            salaryScope.Allows(r.DepartmentId) ? r.Salary : null, r.Occupied, r.PositionId)).ToList();
    }
}
