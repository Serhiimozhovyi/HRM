using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application;

public sealed record DepartmentDto(Guid Id, Guid? ParentId, string Name, string Path, string? HeadName);

public sealed record StaffingUnitDto(
    Guid Id, Guid DepartmentId, string DepartmentName, string PositionName, decimal Rate, decimal? Salary, int Occupied);

public sealed record ListDepartmentsQuery : IQuery<IReadOnlyList<DepartmentDto>>;

internal sealed class ListDepartmentsHandler(OrgDbContext db) : IQueryHandler<ListDepartmentsQuery, IReadOnlyList<DepartmentDto>>
{
    public async Task<IReadOnlyList<DepartmentDto>> Handle(ListDepartmentsQuery query, CancellationToken ct)
    {
        var rows = await (
            from d in db.Departments.AsNoTracking()
            join p in db.People on d.HeadPersonId equals p.Id into heads
            from head in heads.DefaultIfEmpty()
            orderby d.Path
            select new { d.Id, d.ParentId, d.Name, d.Path, Head = head })
            .ToListAsync(ct);
        return rows.Select(r => new DepartmentDto(r.Id, r.ParentId, r.Name, r.Path, r.Head?.FullName)).ToList();
    }
}

public sealed record ListStaffingUnitsQuery(Guid? DepartmentId) : IQuery<IReadOnlyList<StaffingUnitDto>>;

internal sealed class ListStaffingUnitsHandler(OrgDbContext db)
    : IQueryHandler<ListStaffingUnitsQuery, IReadOnlyList<StaffingUnitDto>>
{
    public async Task<IReadOnlyList<StaffingUnitDto>> Handle(ListStaffingUnitsQuery query, CancellationToken ct)
    {
        var units = db.StaffingUnits.AsNoTracking().AsQueryable();
        if (query.DepartmentId is { } id) units = units.Where(u => u.DepartmentId == id);
        return await (
            from u in units
            join d in db.Departments on u.DepartmentId equals d.Id
            join p in db.Positions on u.PositionId equals p.Id
            orderby d.Path, p.Name
            select new StaffingUnitDto(
                u.Id, d.Id, d.Name, p.Name, u.Rate, u.Salary,
                db.Employments.Count(e => e.StaffingUnitId == u.Id && e.EndDate == null)))
            .ToListAsync(ct);
    }
}
