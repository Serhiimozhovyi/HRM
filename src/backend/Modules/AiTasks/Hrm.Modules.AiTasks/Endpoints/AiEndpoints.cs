using System.Text.Json;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.AiTasks.Endpoints;

public sealed record CreateAgentClientRequest(string Name, IReadOnlyList<string> AllowedTypes, int? ExpiresInDays, string? WebhookUrl, string? WebhookSecret);
public sealed record ClaimRequest(IReadOnlyList<string>? Types, Guid? TaskId);
public sealed record FailureRequest(string Code, string? Message, bool Retryable);
public sealed record LeaseDto(DateTimeOffset LeaseUntil);

internal static class AiEndpoints
{
    /// <summary>Працівники: <c>/api/v1/ai</c>.</summary>
    public static void MapStaff(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/ai").WithTags("AiTasks");
        var feature = AiFeatureKeys.Tasks;

        g.MapGet("/tasks/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetAiTaskQuery(id), ct))
            .WithName("getAiTask").RequireFeature(feature).RequirePermission(AiPermissions.TaskView);

        g.MapPost("/tasks/{id:guid}/cancel", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new CancelAiTaskCommand(id), ct))
            .WithName("cancelAiTask").RequireFeature(feature).RequirePermission(AiPermissions.TaskView);

        g.MapGet("/admin/tasks", (string? status, string? type, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListAdminTasksQuery(status, type, limit ?? 100), ct))
            .WithName("listAiAdminTasks").RequireFeature(feature).RequirePermission(AiPermissions.TaskRead);

        g.MapGet("/agent-clients", (IDispatcher d, CancellationToken ct) => d.Query(new ListAgentClientsQuery(), ct))
            .WithName("listAgentClients").RequireFeature(feature).RequirePermission(AiPermissions.AgentClientManage);

        g.MapPost("/agent-clients", async (CreateAgentClientRequest body, IDispatcher d, CancellationToken ct) =>
                TypedResults.Created("/api/v1/ai/agent-clients",
                    await d.Send(new CreateAgentClientCommand(body.Name, body.AllowedTypes ?? [], body.ExpiresInDays, body.WebhookUrl, body.WebhookSecret), ct)))
            .WithName("createAgentClient").RequireFeature(feature).RequirePermission(AiPermissions.AgentClientManage);

        g.MapPost("/agent-clients/{id:guid}/revoke", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new RevokeAgentClientCommand(id), ct))
            .WithName("revokeAgentClient").RequireFeature(feature).RequirePermission(AiPermissions.AgentClientManage);

        g.MapGet("/tool-calls", (Guid? taskId, Guid? clientId, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListToolCallsQuery(taskId, clientId, limit ?? 100), ct))
            .WithName("listAiToolCalls").RequireFeature(feature).RequirePermission(AiPermissions.ToolLogRead);

        // Для UI (кожна роль має access.me.read): які типи задач доступні зараз. Працює й при вимкненому ai.tasks; лише стани.
        g.MapGet("/availability", (IDispatcher d, CancellationToken ct) => d.Query(new GetAiAvailabilityQuery(), ct))
            .WithName("getAiAvailability").RequirePermission("access.me.read");

        // Сторінка тоглів показує стан юридичного замка (не залежить від ai.tasks: замок потрібен саме до вмикання).
        g.MapGet("/legal-gate", (IDispatcher d, CancellationToken ct) => d.Query(new GetLegalGateQuery(), ct))
            .WithName("getAiLegalGate").RequirePermission("settings.toggle.read");
    }

    /// <summary>Агент: <c>/agent/v1</c> (поза /api/v1, без cookie й antiforgery); токен агента або токен задачі.</summary>
    public static void MapAgent(IEndpointRouteBuilder root)
    {
        var g = root.MapGroup("/agent/v1").WithTags("Agent").WithMetadata(new RequestBodyLimit(AiTasksModule.MaxAgentRequestBytes));

        var client = g.MapGroup("").RequireAuthorization(AgentSchemes.ClientPolicy).RequireRateLimiting(AiRateLimits.Agent)
            .WithMetadata(new RequireAgentAuthMetadata(AgentSchemes.Client));
        client.MapGet("/tasks", (string? types, AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) =>
                r.Run("rest:list", () => w.ListQueued(Split(types), ct)))
            .WithName("agentListTasks");
        client.MapPost("/tasks/claim", async (ClaimRequest? body, AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) =>
            {
                var claimed = await r.Run("rest:claim", () => w.Claim(body?.Types, body?.TaskId, ct));
                return claimed is null ? Results.NoContent() : Results.Ok(claimed);
            })
            .WithName("agentClaimTask");

        // Токен, відкликаний завершенням чи втратою оренди, впізнається (15 хв): стан задачі — або 409 lease_lost, а не 401.
        var task = g.MapGroup("/task").RequireAuthorization(AgentSchemes.TaskOrCompletedPolicy).RequireRateLimiting(AiRateLimits.Task)
            .WithMetadata(new RequireAgentAuthMetadata(AgentSchemes.Task));
        task.MapGet("", (AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) => r.Run("rest:task", () => w.GetState(ct)))
            .WithName("agentGetTask");
        task.MapPost("/lease", (AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) =>
                r.Run("rest:lease", async () => new LeaseDto(await w.ExtendLease(ct))))
            .WithName("agentExtendLease");
        task.MapGet("/resources/{reference}", async (string reference, AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) =>
            {
                var resource = await r.Run("rest:resource", () => w.GetResource(reference, ct));
                return resource.Text is { } text
                    ? Results.Text(text, "text/plain; charset=utf-8")
                    : Results.File(resource.Bytes ?? [], resource.ContentType, resource.Name);
            })
            .WithName("agentGetResource");
        task.MapPost("/failure", async (FailureRequest body, AgentWorkflow w, ToolCallRecorder r, CancellationToken ct) =>
            {
                await r.Run("rest:failure", async () => { await w.ReportFailure(body.Code, body.Message, body.Retryable, ct); return true; });
                return Results.NoContent();
            })
            .WithName("agentReportFailure");
    }

    private static IReadOnlyList<string>? Split(string? types) =>
        string.IsNullOrWhiteSpace(types) ? null : types.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public static class AiRateLimits
{
    public const string Agent = "ai-agent";
    public const string Task = "ai-task";
}
