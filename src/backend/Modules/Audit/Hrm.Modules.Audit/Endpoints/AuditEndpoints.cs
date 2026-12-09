using Hrm.Modules.Audit.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Audit.Endpoints;

internal static class AuditEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/audit", (string? entity, Guid? id, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListAuditQuery(entity, id), ct))
            .WithTags("Audit")
            .WithName("listAudit")
            .RequirePermission(AuditPermissions.ReadAll);
    }
}
