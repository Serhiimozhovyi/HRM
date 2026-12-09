using Hrm.Platform.Messaging;

namespace Hrm.Modules.Org.Contracts;

public sealed record StaffingUnitInfo(
    Guid Id, Guid DepartmentId, string DepartmentName, string PositionName,
    decimal? Salary, decimal Rate, Guid? ManagerPersonId, string? ManagerName);

public interface IOrgDirectory
{
    Task<StaffingUnitInfo?> GetStaffingUnit(Guid staffingUnitId, CancellationToken ct = default);

    Task<bool> DepartmentExists(Guid departmentId, CancellationToken ct = default);

    /// <summary>Підрозділ і всі дочірні (за матеріалізованим шляхом).</summary>
    Task<IReadOnlyList<Guid>> GetSubtree(Guid departmentId, CancellationToken ct = default);

    /// <summary>Підрозділ і всі батьківські аж до кореня.</summary>
    Task<IReadOnlyList<Guid>> GetAncestors(Guid departmentId, CancellationToken ct = default);

    /// <summary>Усі підрозділи підприємства, до якого належить підрозділ.</summary>
    Task<IReadOnlyList<Guid>> GetEnterpriseDepartments(Guid departmentId, CancellationToken ct = default);
}

[IntegrationEvent("org.imported")]
public sealed record OrgImported(Guid ImportId, string Source, int Processed, int Failed) : IIntegrationEvent;
