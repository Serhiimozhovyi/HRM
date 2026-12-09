using FluentValidation;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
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
    }
}

internal sealed class AssignRoleHandler(AccessDbContext db) : ICommandHandler<AssignRoleCommand, Guid>
{
    public async Task<Guid> Handle(AssignRoleCommand command, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == command.UserId, ct)
            ?? throw new NotFoundException("user_not_found", "Користувача не знайдено.");
        var role = await db.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Code == command.RoleCode, ct)
            ?? throw new NotFoundException("role_not_found", $"Роль «{command.RoleCode}» не знайдено.");
        var assignment = new RoleAssignment(user.Id, role.Id, command.Scope, command.RootDepartmentId);
        db.RoleAssignments.Add(assignment);
        await db.SaveChangesAsync(ct);
        return assignment.Id;
    }
}
