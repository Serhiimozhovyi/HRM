using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Access.Application;

/// <summary>Чи може виконавець видати (або зняти) роль із цією областю. Одне правило для призначення, зняття й підказок екрана.</summary>
internal sealed class RoleGranting(AccessDbContext db, ICurrentUser caller, IOrgDirectory org, PermissionCatalog catalog)
{
    private const string HrAdminRole = "hr_admin";

    /// <summary>Дозволи ролей у межах запиту: перевірка однієї сторінки людей не читає їх двічі.</summary>
    private ILookup<Guid, string>? _permissions;

    public async Task Ensure(Role role, ScopeKind scope, Guid? root, CancellationToken ct)
    {
        // Роль, закріплену за модулем (психолог, головний психолог), видає лише модуль-власник; адміністратор — ні.
        if (role.ManagedBy is not null)
            throw new AppException("role_managed_by_module",
                "Цю роль видає лише модуль-власник; адміністратор її призначити не може.");
        var grants = await Grants(role, ct);
        if (grants.Count == 0)
            throw new AppException("role_exceeds_permissions",
                "Не можна призначити роль із правами, яких немає у вас.", StatusCodes.Status403Forbidden);
        if (!await CanGrantScope(grants, scope, root, ct))
            throw new AppException("scope_exceeds_permissions",
                "Не можна призначити область ширшу за вашу.", StatusCodes.Status403Forbidden);
    }

    public async Task<bool> Can(Role role, ScopeKind scope, Guid? root, CancellationToken ct) =>
        role.ManagedBy is null && await Grants(role, ct) is { Count: > 0 } grants && await CanGrantScope(grants, scope, root, ct);

    /// <summary>Призначення виконавця, від яких він видає роль; порожньо — видати не може.</summary>
    public async Task<IReadOnlyList<RoleGrant>> Grants(Role role, CancellationToken ct)
    {
        if (role.ManagedBy is not null) return [];
        _permissions ??= (await db.RolePermissions.AsNoTracking().ToListAsync(ct)).ToLookup(p => p.RoleId, p => p.PermissionCode);
        // Виняток із перевірки «підмножини» — лише явно позначені дозволи (Permission.GrantedWithRole; єдиний —
        // recruiting.psych-conclusion.read у recruiter і hiring_manager, ADR-0024): їх додає до ролі лише міграція, тож склад ролі вже
        // рецензований, а адміністратор доступу, який сам не має права на висновок психолога, мусить і далі призначати рекрутерів і
        // керівників. Наслідок: адміністратор фактично вирішує, хто бачить висновок (Q-195). Решта ізольованих дозволів (psych.*)
        // перевіряються як звичайно.
        var grantedWithRole = catalog.All.Where(p => p.Isolated && p.GrantedWithRole).Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        var needed = _permissions[role.Id].Where(p => !grantedWithRole.Contains(p)).ToList();
        var own = caller.Grants.Where(g => g.Permissions.Contains(AccessPermissions.AssignmentWrite)).ToList();
        if (needed.All(caller.Permissions.Contains)) return own;

        // Q-360, рішення Сергія: hr_admin призначає будь-яку роль, крім психологічних (закріплені за модулем чи з ізольованим psych.*).
        // Область обмежує саме його призначення hr_admin, а не ширша область іншої ролі виконавця.
        var isolated = catalog.All.Where(p => p.Isolated).Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        return needed.Any(isolated.Contains) ? [] : own.Where(g => g.RoleCode == HrAdminRole).ToList();
    }

    /// <summary>All &gt; Enterprise &gt; Subtree &gt; Own: область має вміщатися в одну з власних областей виконавця.</summary>
    private async Task<bool> CanGrantScope(IReadOnlyList<RoleGrant> own, ScopeKind scope, Guid? root, CancellationToken ct)
    {
        if (own.Any(g => g.Scope == ScopeKind.All) || scope == ScopeKind.Own && own.Count > 0) return true;
        if (scope == ScopeKind.All || root is not { } rootId) return false;

        foreach (var g in own.Where(g => g.RootDepartmentId.HasValue))
        {
            var callerRoot = g.RootDepartmentId!.Value;
            if (g.Scope == ScopeKind.Enterprise && (await org.GetEnterpriseDepartments(callerRoot, ct)).Contains(rootId)) return true;
            if (g.Scope == ScopeKind.Subtree && scope == ScopeKind.Subtree
                && (await org.GetSubtree(callerRoot, ct)).Contains(rootId)) return true;
        }
        return false;
    }
}

/// <summary>
/// Кого бачить адміністратор доступу. З областю «усе» — усіх; інакше тих, хто працює в його підрозділах або має там роль.
/// Обліковий запис без працівника й без ролей бачить лише адміністратор з областю «усе».
/// </summary>
internal sealed class UserVisibility(AccessDbContext db, IDataScope dataScope, IEmploymentFacts facts, TimeProvider time)
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv).DateTime);

    public async Task<IReadOnlyList<AccessUser>> Visible(IReadOnlyList<AccessUser> users, CancellationToken ct)
    {
        var scope = await dataScope.DepartmentIds(AccessPermissions.AssignmentWrite, ct);
        if (scope.Unrestricted || users.Count == 0) return users;
        var ids = users.Select(u => u.Id).ToList();
        var allowed = scope.DepartmentIds.ToList();
        var byRole = (await db.RoleAssignments.AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.RootDepartmentId != null && allowed.Contains(a.RootDepartmentId.Value))
            .Select(a => a.UserId).ToListAsync(ct)).ToHashSet();
        var persons = users.Where(u => u.EmployeeId is not null).Select(u => u.EmployeeId!.Value).Distinct().ToList();
        var byWork = persons.Count == 0
            ? []
            : (await facts.GetHeldPositions(persons, Today(), false, ct)).Where(h => scope.Allows(h.DepartmentId)).Select(h => h.PersonId).ToHashSet();
        return users.Where(u => byRole.Contains(u.Id) || u.EmployeeId is { } e && byWork.Contains(e)).ToList();
    }
}
