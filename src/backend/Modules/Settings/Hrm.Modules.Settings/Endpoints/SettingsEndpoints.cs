using Hrm.Modules.Settings.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Settings.Endpoints;

public sealed record SetToggleRequest(bool Enabled);

internal static class SettingsEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/settings").WithTags("Settings");

        g.MapGet("/toggles", (IDispatcher d, CancellationToken ct) => d.Query(new ListTogglesQuery(), ct))
            .WithName("listToggles")
            .RequirePermission(SettingsPermissions.ToggleRead);

        g.MapPut("/toggles/{key}", (string key, SetToggleRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new SetToggleCommand(key, body.Enabled), ct))
            .WithName("setToggle")
            .RequirePermission(SettingsPermissions.ToggleWrite);
    }
}
