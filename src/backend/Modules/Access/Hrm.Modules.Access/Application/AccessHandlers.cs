using FluentValidation;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Access.Application;

public sealed record MeDto(
    Guid Id, string Name, string? Email, Guid? EmployeeId, IReadOnlyList<GrantDto> Roles, IReadOnlyList<string> Permissions);

public sealed record GrantDto(string Role, string Scope, Guid? RootDepartmentId);

public sealed record RoleDto(string Code, string Name, IReadOnlyList<string> Permissions);

public sealed record GetMeQuery : IQuery<MeDto>;

internal sealed class GetMeHandler(ICurrentUser user, AccessDbContext db) : IQueryHandler<GetMeQuery, MeDto>
{
    public async Task<MeDto> Handle(GetMeQuery query, CancellationToken ct)
    {
        var email = await db.Users.AsNoTracking().Where(u => u.Id == user.UserId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        return new MeDto(
            user.UserId!.Value, user.Name, email, user.EmployeeId,
            user.Grants.Select(g => new GrantDto(g.RoleCode, g.Scope.ToString().ToLowerInvariant(), g.RootDepartmentId)).ToList(),
            user.Permissions.Order().ToList());
    }
}

public sealed record ListRolesQuery : IQuery<IReadOnlyList<RoleDto>>;

internal sealed class ListRolesHandler(AccessDbContext db) : IQueryHandler<ListRolesQuery, IReadOnlyList<RoleDto>>
{
    public async Task<IReadOnlyList<RoleDto>> Handle(ListRolesQuery query, CancellationToken ct)
    {
        var roles = await db.Roles.AsNoTracking().OrderBy(r => r.Code).ToListAsync(ct);
        var perms = (await db.RolePermissions.AsNoTracking().ToListAsync(ct)).ToLookup(p => p.RoleId);
        return roles.Select(r => new RoleDto(r.Code, r.Name, perms[r.Id].Select(p => p.PermissionCode).Order().ToList())).ToList();
    }
}

public sealed record AssignRoleCommand(Guid UserId, string RoleCode, ScopeKind Scope, Guid? RootDepartmentId)
    : ICommand<Guid>;

internal sealed class AssignRoleValidator : AbstractValidator<AssignRoleCommand>
{
    public AssignRoleValidator()
    {
        RuleFor(x => x.RoleCode).NotEmpty().WithMessage("Роль обов'язкова.");
        RuleFor(x => x.RootDepartmentId).NotNull()
            .When(x => x.Scope is ScopeKind.Subtree or ScopeKind.Enterprise)
            .WithMessage("Для області «підрозділ з дочірніми» або «підприємство» потрібен корінь області.");
        RuleFor(x => x.RootDepartmentId).Null()
            .When(x => x.Scope is ScopeKind.Own or ScopeKind.All)
            .WithMessage("Для області «власні» або «усе» корінь області не вказується.");
    }
}

/// <summary>
/// Ролі, які роль-адміністратор призначає, хоч сама не має всіх їхніх прав (Q-360, рішення Сергія). Явний перелік: решту ролей
/// (C&amp;B, служба безпеки, військові, ветеранські, фінанси) перевіряє правило «підмножини».
/// </summary>
internal static class RoleDelegation
{
    private const string HrAdmin = "hr_admin";
    private static readonly HashSet<string> ByHrAdmin = new(StringComparer.Ordinal) { "employee", "hiring_manager", "hrbp", "learning_admin" };

    /// <summary>Призначення виконавця, від яких він делегує роль; порожньо — роль не делегується.</summary>
    public static IReadOnlyList<RoleGrant> Grants(IEnumerable<RoleGrant> own, string roleCode) =>
        ByHrAdmin.Contains(roleCode)
            ? own.Where(g => g.RoleCode == HrAdmin && g.Permissions.Contains(AccessPermissions.AssignmentWrite)).ToList()
            : [];
}

internal sealed class AssignRoleHandler(AccessDbContext db, ICurrentUser caller, IOrgDirectory org, PermissionCatalog catalog)
    : ICommandHandler<AssignRoleCommand, Guid>
{
    public async Task<Guid> Handle(AssignRoleCommand command, CancellationToken ct)
    {
        if (caller.UserId is not { } callerId) throw new ForbiddenException();
        if (command.UserId == callerId)
            throw new AppException("self_assignment", "Не можна призначати ролі собі.", StatusCodes.Status403Forbidden);

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == command.UserId, ct)
            ?? throw new NotFoundException("user_not_found", "Користувача не знайдено.");
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Code == command.RoleCode, ct)
            ?? throw new NotFoundException("role_not_found", $"Роль «{command.RoleCode}» не знайдено.");

        if (command.RootDepartmentId is { } root && !await org.DepartmentExists(root, ct))
            throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");

        // Роль, закріплену за модулем (психолог, головний психолог), видає лише модуль-власник; адміністратор — ні.
        if (role.ManagedBy is not null)
            throw new AppException("role_managed_by_module",
                "Цю роль видає лише модуль-власник; адміністратор її призначити не може.");

        var rolePermissions = await db.RolePermissions.AsNoTracking()
            .Where(p => p.RoleId == role.Id).Select(p => p.PermissionCode).ToListAsync(ct);
        // Виняток із перевірки «підмножини» — лише явно позначені дозволи (Permission.GrantedWithRole; єдиний —
        // recruiting.psych-conclusion.read у recruiter і hiring_manager, ADR-0024): їх додає до ролі лише міграція, тож склад ролі вже
        // рецензований, а адміністратор доступу, який сам не має права на висновок психолога, мусить і далі призначати рекрутерів і
        // керівників. Наслідок: адміністратор фактично вирішує, хто бачить висновок (Q-195). Решта ізольованих дозволів (psych.*)
        // перевіряються як звичайно.
        var grantedWithRole = catalog.All.Where(p => p.Isolated && p.GrantedWithRole).Select(p => p.Code).ToHashSet(StringComparer.Ordinal);
        // Область делегованої ролі обмежує саме призначення hr_admin, а не ширша область іншої ролі виконавця.
        var exceeds = !rolePermissions.Where(p => !grantedWithRole.Contains(p)).All(caller.Permissions.Contains);
        var grants = exceeds
            ? RoleDelegation.Grants(caller.Grants, role.Code)
            : caller.Grants.Where(g => g.Permissions.Contains(AccessPermissions.AssignmentWrite)).ToList();
        if (exceeds && grants.Count == 0)
            throw new AppException("role_exceeds_permissions",
                "Не можна призначити роль із правами, яких немає у вас.", StatusCodes.Status403Forbidden);

        if (!await CanGrantScope(grants, command.Scope, command.RootDepartmentId, ct))
            throw new AppException("scope_exceeds_permissions",
                "Не можна призначити область ширшу за вашу.", StatusCodes.Status403Forbidden);

        var exists = await db.RoleAssignments.AnyAsync(a => a.UserId == user.Id && a.RoleId == role.Id
            && a.Scope == command.Scope && a.RootDepartmentId == command.RootDepartmentId, ct);
        if (exists) throw new AppException("assignment_exists", "Така роль із такою областю вже призначена.", StatusCodes.Status409Conflict);

        var assignment = new RoleAssignment(user.Id, role.Id, command.Scope, command.RootDepartmentId);
        db.RoleAssignments.Add(assignment);
        await db.SaveChangesAsync(ct);
        return assignment.Id;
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

public sealed record AddRolePermissionCommand(string RoleCode, string Permission) : ICommand<bool>;

/// <summary>
/// Додає дозвіл до ролі в редакторі матриці. Ізольований дозвіл (<c>Permission.Isolated</c>, напр. <c>psych.*</c>) не додається
/// до жодної ролі, крім закріплених за модулем (422 <c>permission_isolated</c>); ролі модуля не редагуються адміністратором;
/// виконавець може додати лише дозвіл, який має сам (як і при призначенні ролі).
/// </summary>
internal sealed class AddRolePermissionHandler(AccessDbContext db, ICurrentUser caller, PermissionCatalog catalog, TimeProvider time, ICorrelation correlation)
    : ICommandHandler<AddRolePermissionCommand, bool>
{
    public async Task<bool> Handle(AddRolePermissionCommand command, CancellationToken ct)
    {
        var permission = catalog.All.FirstOrDefault(p => p.Code == command.Permission)
            ?? throw new AppException("permission_unknown", $"Дозвіл «{command.Permission}» не існує.");
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Code == command.RoleCode, ct)
            ?? throw new NotFoundException("role_not_found", $"Роль «{command.RoleCode}» не знайдено.");
        if (role.ManagedBy is not null)
            throw new AppException("role_managed_by_module", "Дозволи цієї ролі змінює лише модуль-власник.");
        if (permission.Isolated)
            throw new AppException("permission_isolated", "Ізольований дозвіл не можна додати до цієї ролі.");
        if (!caller.Has(command.Permission))
            throw new AppException("role_exceeds_permissions", "Не можна додати дозвіл, якого немає у вас.", StatusCodes.Status403Forbidden);

        if (await db.RolePermissions.AnyAsync(p => p.RoleId == role.Id && p.PermissionCode == command.Permission, ct)) return true;
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionCode = command.Permission });
        db.AuditEntries.Add(new AuditEntry
        {
            Module = db.Schema, EntityType = nameof(RolePermission), EntityId = role.Id, Action = "create",
            Changes = new System.Text.Json.Nodes.JsonObject { ["permission"] = new System.Text.Json.Nodes.JsonObject { ["new"] = command.Permission } }.ToJsonString(),
            UserId = caller.UserId?.ToString() ?? "system", OccurredAt = time.GetUtcNow(), CorrelationId = correlation.Id
        });
        await db.SaveChangesAsync(ct);
        return true;
    }
}
