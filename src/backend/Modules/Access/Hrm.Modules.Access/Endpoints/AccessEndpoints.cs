using Hrm.Modules.Access.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Access.Endpoints;

public sealed record AddRolePermissionRequest(string Permission);
public sealed record AssignRoleRequest(Guid UserId, string RoleCode, ScopeKind Scope, Guid? RootDepartmentId);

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
    }
}
