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

internal sealed class AssignRoleHandler(AccessDbContext db, ICurrentUser caller, IOrgDirectory org, RoleGranting granting)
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

        await granting.Ensure(role, command.Scope, command.RootDepartmentId, ct);

        var exists = await db.RoleAssignments.AnyAsync(a => a.UserId == user.Id && a.RoleId == role.Id
            && a.Scope == command.Scope && a.RootDepartmentId == command.RootDepartmentId, ct);
        if (exists) throw new AppException("assignment_exists", "Така роль із такою областю вже призначена.", StatusCodes.Status409Conflict);

        var assignment = new RoleAssignment(user.Id, role.Id, command.Scope, command.RootDepartmentId);
        db.RoleAssignments.Add(assignment);
        await db.SaveChangesAsync(ct);
        return assignment.Id;
    }
}

public sealed record RevokeRoleCommand(Guid AssignmentId) : ICommand<bool>;

/// <summary>Знімає роль. Межі ті самі, що й для призначення: чого не можна видати, того не можна й зняти; роль із себе не знімають.</summary>
internal sealed class RevokeRoleHandler(AccessDbContext db, ICurrentUser caller, RoleGranting granting, UserVisibility visibility)
    : ICommandHandler<RevokeRoleCommand, bool>
{
    public async Task<bool> Handle(RevokeRoleCommand command, CancellationToken ct)
    {
        if (caller.UserId is not { } callerId) throw new ForbiddenException();
        var assignment = await db.RoleAssignments.FirstOrDefaultAsync(a => a.Id == command.AssignmentId, ct) ?? throw NotFound();
        var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == assignment.UserId, ct);
        if ((await visibility.Visible([user], ct)).Count == 0) throw NotFound();
        if (assignment.UserId == callerId)
            throw new AppException("self_assignment", "Не можна знімати ролі із себе.", StatusCodes.Status403Forbidden);

        var role = await db.Roles.AsNoTracking().FirstAsync(r => r.Id == assignment.RoleId, ct);
        await granting.Ensure(role, assignment.Scope, assignment.RootDepartmentId, ct);
        db.RoleAssignments.Remove(assignment);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw NotFound(); }
        return true;
    }

    private static NotFoundException NotFound() => new("assignment_not_found", "Призначення не знайдено: можливо, його вже зняли.");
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
