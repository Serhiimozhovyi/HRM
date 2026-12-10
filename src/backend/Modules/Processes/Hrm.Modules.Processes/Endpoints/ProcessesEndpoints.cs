using Hrm.Modules.Processes.Application;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.Extensions.Hosting;

namespace Hrm.Modules.Processes.Endpoints;

public sealed record ProcessStubCompleteBody(bool Approve, string? Comment);

internal static class ProcessesEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/processes").WithTags("Processes");
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/runs", (bool? attention, IDispatcher d, CancellationToken ct) => d.Query(new ListProcessRunsQuery(attention == true), ct))
            .WithName("listProcessRuns").RequirePermission(ProcessesPermissionCodes.RunManage);

        g.MapPost("/runs/{id:guid}/fallback-manual", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new FallbackManualCommand(id), ct))
            .WithName("fallbackProcessRunToManual").RequirePermission(ProcessesPermissionCodes.RunManage);

        // Імітація відповіді BPMS: ендпоінта немає ніде, крім Local і Testing з клієнтом-заглушкою (ADR-0016).
        var configuration = api.ServiceProvider.GetRequiredService<IConfiguration>();
        var environment = api.ServiceProvider.GetRequiredService<IHostEnvironment>();
        if (BpmsClients.IsStub(configuration) && BpmsClients.StubAllowed(environment.EnvironmentName))
            g.MapPost("/runs/{id:guid}/stub-complete", (Guid id, ProcessStubCompleteBody body, IDispatcher d, CancellationToken ct) =>
                    d.Send(new StubCompleteCommand(id, body.Approve, body.Comment), ct))
                .WithName("completeProcessRunStub").RequirePermission(ProcessesPermissionCodes.RunManage);
    }
}
