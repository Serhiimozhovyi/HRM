using Hrm.Modules.Notifications.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Notifications.Endpoints;

internal static class NotificationEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/notifications").WithTags("Notifications");

        g.MapGet("", (IDispatcher d, CancellationToken ct) => d.Query(new ListNotificationsQuery(), ct))
            .WithName("listNotifications")
            .RequirePermission(NotificationsPermissions.Read);

        g.MapPost("/{id:guid}/read", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new MarkReadCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("markNotificationRead")
            .RequirePermission(NotificationsPermissions.Read);
    }
}
