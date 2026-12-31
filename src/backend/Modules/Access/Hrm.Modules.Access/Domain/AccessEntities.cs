using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Access.Domain;

public sealed class AccessUser : Entity
{
    public string KeycloakId { get; private set; } = "";
    [Sensitive] public string Name { get; private set; } = "";
    [Sensitive] public string? Email { get; private set; }
    public Guid? EmployeeId { get; private set; }
    public bool IsActive { get; private set; } = true;

    /// <summary>Коли роль «працівник» видано автоматично (Q-402). Видаємо один раз: зняту адміністратором роль наступний вхід не повертає.</summary>
    public DateTimeOffset? EmployeeRoleGrantedAt { get; private set; }

    private AccessUser() { }

    public AccessUser(string keycloakId, string name, string? email)
    {
        KeycloakId = keycloakId;
        Name = name;
        Email = email;
    }

    public void UpdateProfile(string name, string? email)
    {
        Name = name;
        Email = email;
    }

    /// <summary>Коли, яким модулем і за чим (справа звільнення) обліковий запис вимкнено; null — вимкнув адміністратор або запис активний.</summary>
    public DateTimeOffset? DeactivatedAt { get; private set; }
    public string? DeactivatedByModule { get; private set; }
    public string? DeactivationRef { get; private set; }

    public void Deactivate() => IsActive = false;

    public void Activate()
    {
        IsActive = true;
        DeactivatedAt = null;
        DeactivatedByModule = null;
        DeactivationRef = null;
    }

    /// <summary>Вимикає обліковий запис від імені модуля: лише модуль із тим самим <paramref name="reference"/> зможе його ввімкнути.</summary>
    public void DeactivateBy(string module, string reference, DateTimeOffset now)
    {
        IsActive = false;
        DeactivatedAt = now;
        DeactivatedByModule = module;
        DeactivationRef = reference;
    }

    public bool IsDeactivatedBy(string module, string reference) =>
        !IsActive && DeactivatedByModule == module && DeactivationRef == reference;

    public void MarkEmployeeRoleGranted(DateTimeOffset at) => EmployeeRoleGrantedAt = at;

    public void LinkEmployee(Guid employeeId) => EmployeeId = employeeId;
}

public sealed class Role : Entity
{
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public bool IsSystem { get; private set; }

    /// <summary>
    /// Модуль-власник ролі (напр. <c>Psychology</c>): роль не призначається й не редагується через адмінку Access,
    /// її видає лише модуль-власник через <c>IModuleRoleAssignments</c>.
    /// </summary>
    public string? ManagedBy { get; private set; }

    private Role() { }
}

public sealed class RolePermission
{
    public Guid RoleId { get; set; }
    public string PermissionCode { get; set; } = "";
}

public sealed class RoleAssignment : Entity
{
    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
    public ScopeKind Scope { get; private set; }
    public Guid? RootDepartmentId { get; private set; }

    private RoleAssignment() { }

    public RoleAssignment(Guid userId, Guid roleId, ScopeKind scope, Guid? rootDepartmentId)
    {
        UserId = userId;
        RoleId = roleId;
        Scope = scope;
        RootDepartmentId = rootDepartmentId;
    }
}
