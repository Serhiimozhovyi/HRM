using System.Security.Claims;
using System.Text.Encodings.Web;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Modules.AiTasks.Application;

public static class AgentSchemes
{
    public const string Client = "AgentClient";
    public const string Task = "AgentTask";

    /// <summary>Політика токена задачі: лише токен, що ще діє.</summary>
    public const string TaskPolicy = "AgentTask";

    /// <summary>Політика /mcp: токен, відкликаний завершенням, ще проходить (ідемпотентний повтор submit_result); решта інструментів його відхиляють.</summary>
    public const string TaskOrCompletedPolicy = "AgentTaskOrCompleted";
    public const string ClientPolicy = "AgentClient";

    public const string FeatureOffItem = "ai.feature_off";
    public const string StateClaim = "ai_task_state";
}

/// <summary>Маркер для архітектурного тесту: ендпоінт агента захищено схемою токена, а не дозволом працівника.</summary>
public sealed record RequireAgentAuthMetadata(string Scheme);

/// <summary>
/// Спільна частина схем <c>AgentClient</c> і <c>AgentTask</c>: Bearer, хеш у БД, перевірка на кожному запиті (без кешу).
/// Відмова — 401 без подробиць, рядок у tool_call_log (denied); вимкнений тогл <c>ai.tasks</c> — 404.
/// </summary>
internal abstract class AgentAuthHandlerBase(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected abstract string TokenPrefix { get; }

    protected string? BearerToken()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = header["Bearer ".Length..].Trim();
        return AgentTokens.LooksLike(token, TokenPrefix) ? token : null;
    }

    protected sealed override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var services = Context.RequestServices;
        if (!await services.GetRequiredService<IFeatureToggles>().IsEnabled(AiFeatureKeys.Tasks, Context.RequestAborted))
        {
            Context.Items[AgentSchemes.FeatureOffItem] = true;
            return AuthenticateResult.Fail("feature_disabled");
        }
        var token = BearerToken();
        if (token is null) return AuthenticateResult.NoResult();
        return await Authenticate(token, services);
    }

    protected abstract Task<AuthenticateResult> Authenticate(string token, IServiceProvider services);

    protected sealed override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = Context.Items.ContainsKey(AgentSchemes.FeatureOffItem)
            ? StatusCodes.Status404NotFound : StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    protected sealed override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    protected async Task Denied(AiDbContext db, Guid? taskId, Guid? tokenId, Guid? clientId, TimeProvider time)
    {
        AiMetrics.Denied.Add(1);
        db.ToolCalls.Add(new ToolCallLog
        {
            TaskId = taskId, TokenId = tokenId, ClientId = clientId, Endpoint = EndpointName(Request), Outcome = ToolOutcomes.Denied,
            Ip = Context.Connection.RemoteIpAddress?.ToString(), At = time.GetUtcNow()
        });
        await db.SaveChangesAsync(Context.RequestAborted);
    }

    public static string EndpointName(HttpRequest request) =>
        request.Path.StartsWithSegments("/mcp") ? "mcp" : $"rest:{request.Method} {request.Path.Value}";

    protected static AuthenticateResult Success(string scheme, IEnumerable<Claim> claims) =>
        AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)), scheme));
}

internal sealed class AgentClientAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AgentAuthHandlerBase(options, logger, encoder)
{
    protected override string TokenPrefix => AgentTokens.AgentPrefix;

    protected override async Task<AuthenticateResult> Authenticate(string token, IServiceProvider services)
    {
        var db = services.GetRequiredService<AiDbContext>();
        var time = services.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var hash = AgentTokens.Hash(token);
        var client = await db.AgentClients.AsNoTracking().FirstOrDefaultAsync(c => c.TokenHash == hash, Context.RequestAborted);
        if (client is null || !client.IsActive(now))
        {
            await Denied(db, null, null, client?.Id, time);
            return AuthenticateResult.Fail("denied");
        }
        // last_used_at — сирим SQL і не частіше за хвилину: інакше кожен опит додавав би рядок аудиту.
        if (client.LastUsedAt is null || now - client.LastUsedAt > TimeSpan.FromMinutes(1))
            await db.Database.ExecuteSqlAsync($"update ai.agent_client set last_used_at = {now} where id = {client.Id}", Context.RequestAborted);

        var context = services.GetRequiredService<AgentContext>();
        context.ClientId = client.Id;
        context.AllowedTypes = client.AllowedTypes;
        return Success(AgentSchemes.Client, [new Claim("client_id", client.Id.ToString())]);
    }
}

internal sealed class AgentTaskAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AgentAuthHandlerBase(options, logger, encoder)
{
    protected override string TokenPrefix => AgentTokens.TaskPrefix;

    protected override async Task<AuthenticateResult> Authenticate(string token, IServiceProvider services)
    {
        var db = services.GetRequiredService<AiDbContext>();
        var time = services.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var hash = AgentTokens.Hash(token);
        var row = await db.TaskTokens.AsNoTracking().FirstOrDefaultAsync(t => t.TokenHash == hash, Context.RequestAborted);
        if (row is null)
        {
            await Denied(db, null, null, null, time);
            return AuthenticateResult.Fail("denied");
        }
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TaskId, Context.RequestAborted);
        var client = await db.AgentClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == row.ClientId, Context.RequestAborted);
        var type = task is null ? null : services.GetRequiredService<AiAvailability>().Find(task.Type);

        var active = task is { Status: AiTaskStatuses.Claimed } && row.RevokedAt is null && row.ExpiresAt > now && row.Attempt == task.Attempts;
        // Токен, відкликаний завершенням: лише для ідемпотентного повтору результату (інші виклики відхиляє AgentContext.TaskState).
        var completed = task is { Status: AiTaskStatuses.Completed } && row.RevokeReason == TokenRevokeReasons.Completed && row.Attempt == task.Attempts;
        var clientOk = client is not null && client.IsActive(now) && type is not null && client.AllowedTypes.Contains(type.Type);
        var available = type is not null
            && await services.GetRequiredService<AiAvailability>().Check(type, task!.SubjectType, Context.RequestAborted) == Availability.Available;

        if (!clientOk || !available || !(active || completed))
        {
            await Denied(db, row.TaskId, row.Id, row.ClientId, time);
            return AuthenticateResult.Fail("denied");
        }

        var context = services.GetRequiredService<AgentContext>();
        context.ClientId = row.ClientId;
        context.TaskId = row.TaskId;
        context.TokenId = row.Id;
        context.TaskState = active ? AgentContext.TaskActive : AgentContext.TaskCompleted;
        context.AllowedTypes = client!.AllowedTypes;
        services.GetRequiredService<CurrentActor>().SetAgent(row.ClientId, row.TaskId);
        return Success(AgentSchemes.Task,
        [
            new Claim("client_id", row.ClientId.ToString()), new Claim("task_id", row.TaskId.ToString()),
            new Claim(AgentSchemes.StateClaim, context.TaskState)
        ]);
    }
}
