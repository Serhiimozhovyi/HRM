using FluentValidation;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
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

internal sealed class AssignRoleHandler(AccessDbContext db, ICurrentUser caller, IOrgDirectory org)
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

        var rolePermissions = await db.RolePermissions.AsNoTracking()
            .Where(p => p.RoleId == role.Id).Select(p => p.PermissionCode).ToListAsync(ct);
        if (!rolePermissions.All(caller.Permissions.Contains))
            throw new AppException("role_exceeds_permissions",
                "Не можна призначити роль із правами, яких немає у вас.", StatusCodes.Status403Forbidden);

        if (!await CanGrantScope(command.Scope, command.RootDepartmentId, ct))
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
    private async Task<bool> CanGrantScope(ScopeKind scope, Guid? root, CancellationToken ct)
    {
        var own = caller.Grants.Where(g => g.Permissions.Contains(AccessPermissions.AssignmentWrite)).ToList();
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
