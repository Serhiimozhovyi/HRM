using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Access.Application;

/// <summary>Призначена роль. <c>canRevoke</c> — чи може зняти її той, хто дивиться.</summary>
public sealed record UserRoleDto(Guid AssignmentId, string RoleCode, string RoleName, string Scope, Guid? RootDepartmentId, string? RootDepartmentName, bool CanRevoke);

public sealed record AccessUserDto(
    Guid Id, [property: Sensitive] string Name, [property: Sensitive] string? Email, bool IsActive, bool IsMe, bool LinkedToEmployee, IReadOnlyList<UserRoleDto> Roles);

public sealed record AccessUserPage(IReadOnlyList<AccessUserDto> Items, int? NextOffset);

/// <summary>Роль, яку може видати той, хто дивиться; <c>canAll</c> — чи й з областю «усі підрозділи».</summary>
public sealed record AssignableRoleDto(string Code, string Name, bool CanAll);

public sealed record ListAssignableRolesQuery : IQuery<IReadOnlyList<AssignableRoleDto>>;

internal sealed class ListAssignableRolesHandler(AccessDbContext db, RoleGranting granting) : IQueryHandler<ListAssignableRolesQuery, IReadOnlyList<AssignableRoleDto>>
{
    public async Task<IReadOnlyList<AssignableRoleDto>> Handle(ListAssignableRolesQuery query, CancellationToken ct)
    {
        var result = new List<AssignableRoleDto>();
        foreach (var role in await db.Roles.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct))
            if (await granting.Grants(role, ct) is { Count: > 0 } grants)
                result.Add(new AssignableRoleDto(role.Code, role.Name, grants.Any(g => g.Scope == ScopeKind.All)));
        return result;
    }
}

/// <summary>Пошук користувачів. ПІБ і email — у тілі запиту, а не в адресі. <c>filter</c>: null — усі, <c>no-roles</c> — без ролей.</summary>
public sealed record SearchUsersQuery([property: Sensitive] string? Query, string? RoleCode, string? Filter, int? Offset) : IQuery<AccessUserPage>;

internal sealed class SearchUsersHandler(
    AccessDbContext db, ICurrentUser caller, UserVisibility visibility, RoleGranting granting, IEmploymentFacts facts)
    : IQueryHandler<SearchUsersQuery, AccessUserPage>
{
    private const int PageSize = 50;
    private const int ReadSize = 200;
    private const int MaxReads = 10;

    public async Task<AccessUserPage> Handle(SearchUsersQuery query, CancellationToken ct)
    {
        var text = query.Query?.Trim().ToLowerInvariant() ?? "";
        if (text.Length is 1 or > 100) throw new AppException("validation", "Введіть від 2 до 100 символів.");
        if (query.Filter is not (null or "" or "no-roles")) throw new AppException("validation", "Фільтр має бути no-roles.");
        var users = db.Users.AsNoTracking();
        if (text.Length > 0) users = users.Where(u => u.Name.ToLower().Contains(text) || (u.Email != null && u.Email.ToLower().Contains(text)));
        if (query.Filter == "no-roles") users = users.Where(u => !db.RoleAssignments.Any(a => a.UserId == u.Id));
        if (!string.IsNullOrEmpty(query.RoleCode))
            users = users.Where(u => db.RoleAssignments.Any(a => a.UserId == u.Id && db.Roles.Any(r => r.Id == a.RoleId && r.Code == query.RoleCode)));
        var ordered = users.OrderBy(u => u.Name).ThenBy(u => u.Id);

        // Видимість залежить від місця роботи (модуль Org), тож читаємо порціями й відсіюємо, доки не набереться сторінка.
        var offset = Math.Max(query.Offset ?? 0, 0);
        var page = new List<AccessUser>();
        int? next = null;
        for (var read = 0; read < MaxReads; read++)
        {
            var rows = await ordered.Skip(offset).Take(ReadSize).ToListAsync(ct);
            var visible = (await visibility.Visible(rows, ct)).Select(u => u.Id).ToHashSet();
            var full = false;
            foreach (var u in rows)
            {
                if (page.Count == PageSize) { full = true; break; }
                offset++;
                if (visible.Contains(u.Id)) page.Add(u);
            }
            if (full || rows.Count == ReadSize) next = offset;
            else { next = null; break; }
            if (full) break;
        }
        return new AccessUserPage(await Items(page, ct), next);
    }

    private async Task<IReadOnlyList<AccessUserDto>> Items(List<AccessUser> page, CancellationToken ct)
    {
        var ids = page.Select(u => u.Id).ToList();
        var assignments = await db.RoleAssignments.AsNoTracking().Where(a => ids.Contains(a.UserId)).ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().ToDictionaryAsync(r => r.Id, ct);
        var departments = await facts.GetDepartmentNames(assignments.Where(a => a.RootDepartmentId is not null).Select(a => a.RootDepartmentId!.Value).Distinct().ToList(), ct);
        var items = new List<AccessUserDto>();
        foreach (var u in page)
        {
            var own = new List<UserRoleDto>();
            foreach (var a in assignments.Where(a => a.UserId == u.Id).OrderBy(a => roles[a.RoleId].Name).ThenBy(a => a.Id))
            {
                var role = roles[a.RoleId];
                own.Add(new UserRoleDto(a.Id, role.Code, role.Name, a.Scope.ToString().ToLowerInvariant(), a.RootDepartmentId,
                    a.RootDepartmentId is { } d ? departments.GetValueOrDefault(d) : null,
                    u.Id != caller.UserId && await granting.Can(role, a.Scope, a.RootDepartmentId, ct)));
            }
            items.Add(new AccessUserDto(u.Id, u.Name, u.Email, u.IsActive, u.Id == caller.UserId, u.EmployeeId is not null, own));
        }
        return items;
    }
}
