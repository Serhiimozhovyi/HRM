using Hrm.Platform.Messaging;

namespace Hrm.Modules.Org.Contracts;

public sealed record StaffingUnitInfo(
    Guid Id, Guid DepartmentId, string DepartmentName, string PositionName,
    decimal? Salary, decimal Rate, Guid? ManagerPersonId, string? ManagerName)
{
    /// <summary>Посада штатної одиниці (довідник Org); додано в зрізі 4 з <c>init</c>, щоб не ламати позиційних викликачів.</summary>
    public Guid? PositionId { get; init; }
}

public interface IOrgDirectory
{
    Task<StaffingUnitInfo?> GetStaffingUnit(Guid staffingUnitId, CancellationToken ct = default);

    Task<bool> DepartmentExists(Guid departmentId, CancellationToken ct = default);

    /// <summary>Назва посади за id (довідник Org); null, якщо посади немає.</summary>
    Task<string?> GetPositionName(Guid positionId, CancellationToken ct = default);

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
/// 1С не знає її. Команда ідемпотентна за <see cref="SourceRef"/> (id анкети). Відкритий РНОКПП в Org не передається й
/// не зберігається: лише blind index (HMAC), за яким синхронізація з 1С зв'яже особу. Якщо особа з тим самим
/// <see cref="TaxIdHash"/> уже є, але з іншим джерелом чи <see cref="SourceRef"/>, особа не створюється й не зв'язується
/// автоматично: результат — конфлікт, який розбирає кадровик.
/// </summary>
public sealed record RegisterFutureEmployeeCommand(
    string SourceRef, string LastName, string FirstName, string? MiddleName, string? Email, string? TaxIdHash)
    : ICommand<FutureEmployeeRegistration>;

/// <summary>
/// Результат <see cref="RegisterFutureEmployeeCommand"/>: <see cref="PersonId"/> — особа цієї анкети (створена або наявна
/// за SourceRef); <see cref="Conflict"/> — РНОКПП уже належить іншій особі, нічого не створено.
/// </summary>
public sealed record FutureEmployeeRegistration(Guid? PersonId, bool Conflict);

public static class OrgSources
{
    /// <summary>Значення <c>source</c> для осіб, створених у HRM.</summary>
    public const string Hrm = "hrm";
}

public sealed record EmployeeCard(
    Guid PersonId, string FullName, Guid? EnterpriseId, string? EnterpriseName, string? DepartmentName, string? PositionName);

public sealed record EmployeeSearchHit(
    Guid PersonId, string FullName, string? EnterpriseName, string? DepartmentName, string? PositionName);

/// <summary>Підприємство й усі його підрозділи (для порівняння з областю видимості).</summary>
public sealed record EnterpriseInfo(Guid Id, string Name, IReadOnlyList<Guid> DepartmentIds);

/// <summary>
/// Картка працівника з копії 1С (ПІБ, підприємство, підрозділ, посада) для модулів, яким потрібен довідковий знімок
/// (Psychology). Лише читання; Org не знає, хто й навіщо питає.
/// </summary>
public interface IEmployeeDirectory
{
    /// <summary>Пошук за ПІБ (підрядок, без урахування регістру); найновіше призначення. Порожній результат для коротшого за 3 символи запиту.</summary>
    Task<IReadOnlyList<EmployeeSearchHit>> Search(string query, int limit, CancellationToken ct = default);

    Task<EmployeeCard?> GetCard(Guid personId, CancellationToken ct = default);

    Task<IReadOnlyList<EnterpriseInfo>> ListEnterprises(CancellationToken ct = default);
}
