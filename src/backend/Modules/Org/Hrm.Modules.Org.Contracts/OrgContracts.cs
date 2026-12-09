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

/// <summary>
/// «Майбутній працівник» (RFC, розділ 2): особа з джерелом <c>hrm</c>, створена з перевіреної анкети кандидата, поки
/// 1С не знає її. Команда ідемпотентна за <see cref="SourceRef"/> (id анкети) і за <see cref="TaxIdHash"/>. Відкритий
/// РНОКПП в Org не передається й не зберігається: лише blind index (HMAC), за яким синхронізація з 1С зв'яже особу.
/// Повертає id особи.
/// </summary>
public sealed record RegisterFutureEmployeeCommand(
    string SourceRef, string LastName, string FirstName, string? MiddleName, string? Email, string? TaxIdHash)
    : ICommand<Guid>;

public static class OrgSources
{
    /// <summary>Значення <c>source</c> для осіб, створених у HRM.</summary>
    public const string Hrm = "hrm";
}
