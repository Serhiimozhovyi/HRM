using Hrm.Modules.Access.Application;
using Hrm.Modules.Access.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Access.Endpoints;

public sealed record AddRolePermissionRequest(string Permission);
public sealed record AssignRoleRequest(Guid UserId, string RoleCode, ScopeKind Scope, Guid? RootDepartmentId);

public sealed record SearchUsersRequest([property: Sensitive] string? Query, string? RoleCode, string? Filter, int? Offset);

public sealed record UserNamesRequest(IReadOnlyList<Guid>? Ids);

public sealed record UserNameDto(Guid Id, string Name);

internal static class AccessEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/me", (IDispatcher d, CancellationToken ct) => d.Query(new GetMeQuery(), ct))
            .WithTags("Access").WithName("getMe")
            .RequirePermission(AccessPermissions.MeRead);

        var g = api.MapGroup("/access").WithTags("Access");

        g.MapGet("/roles", (IDispatcher d, CancellationToken ct) => d.Query(new ListRolesQuery(), ct))
            .WithName("listRoles")
            .RequirePermission(AccessPermissions.RoleRead);

        g.MapPost("/roles/{code}/permissions", async (string code, AddRolePermissionRequest body, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new AddRolePermissionCommand(code, body.Permission), ct);
                return TypedResults.NoContent();
            })
            .WithName("addRolePermission")
            .RequirePermission(AccessPermissions.RoleWrite);

        g.MapPost("/assignments", async (AssignRoleRequest body, IDispatcher d, CancellationToken ct) =>
            {
                var id = await d.Send(new AssignRoleCommand(body.UserId, body.RoleCode, body.Scope, body.RootDepartmentId), ct);
                return TypedResults.Created($"/api/v1/access/assignments/{id}", new { id });
            })
            .WithName("assignRole")
            .RequirePermission(AccessPermissions.AssignmentWrite);

        g.MapDelete("/assignments/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new RevokeRoleCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("revokeRole")
            .WithDescription("Знімає роль у тих самих межах, що й призначення: не із себе, не роль модуля, не ширшу область. Поза областю — 404 assignment_not_found.")
            .RequireFeature(AccessFeatureKeys.UserAdmin)
            .RequirePermission(AccessPermissions.AssignmentWrite);

        g.MapPost("/users/search", (SearchUsersRequest body, IDispatcher d, CancellationToken ct) =>
                d.Query(new SearchUsersQuery(body.Query, body.RoleCode, body.Filter, body.Offset), ct))
            .WithName("searchAccessUsers")
            .WithDescription("Користувачі з ролями за ПІБ чи email (у тілі), роллю або без ролей. Адміністратор з обмеженою областю бачить тих, хто працює чи має роль у його підрозділах.")
            .RequireFeature(AccessFeatureKeys.UserAdmin)
            .RequirePermission(AccessPermissions.AssignmentWrite);

        g.MapPost("/users/names", async (UserNamesRequest body, IAccessDirectory directory, CancellationToken ct) =>
                (await directory.GetUsers((body.Ids ?? []).Distinct().Take(200).ToList(), ct)).Select(u => new UserNameDto(u.UserId, u.Name)).ToList())
            .WithName("getAccessUserNames")
            .WithDescription("Імена користувачів за id для журналу змін (до 200 за раз). Лише ім'я: без email і ролей.")
            .RequirePermission("audit.read.all");

        g.MapGet("/assignable-roles", (IDispatcher d, CancellationToken ct) => d.Query(new ListAssignableRolesQuery(), ct))
            .WithName("listAssignableRoles")
            .WithDescription("Ролі, які може призначити той, хто дивиться.")
            .RequireFeature(AccessFeatureKeys.UserAdmin)
            .RequirePermission(AccessPermissions.AssignmentWrite);
    }
}
