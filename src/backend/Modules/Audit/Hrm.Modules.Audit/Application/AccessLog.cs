using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Audit.Domain;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Security;

namespace Hrm.Modules.Audit.Application;

internal sealed class AccessLog(AuditDbContext db, ICurrentActor actor, IHttpContextAccessor http, TimeProvider time) : IAccessLog
{
    private static readonly string[] Actions = [AccessActions.View, AccessActions.Download, AccessActions.Export, AccessActions.AiRead, AccessActions.FeedbackRead, AccessActions.InterviewRead, AccessActions.Import];

    public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) =>
        RecordMany(entityType, [entityId], action, ct);

    public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) =>
        RecordMany(entityType, entityIds, action, null, ct);

    public async Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default)
    {
        if (details is { Length: > 500 }) details = details[..500];
        if (!Actions.Contains(action)) throw new ArgumentException($"Невідома дія журналу доступу: {action}.", nameof(action));
        var (userId, kind) = actor.AgentClientId is { } agent
            ? ($"agent:{agent}", "agent")
            : (actor.UserId?.ToString() ?? "system", actor.UserId is null ? "system" : "user");
        var now = time.GetUtcNow();
        var ip = http.HttpContext?.Connection.RemoteIpAddress?.ToString();
        foreach (var id in entityIds.Distinct())
            db.AccessLog.Add(new AccessLogEntry
            {
                UserId = userId, ActorKind = kind, AiTaskId = actor.AiTaskId, EntityType = entityType, EntityId = id,
                Action = action, OccurredAt = now, Ip = ip, Details = details
            });
        await db.SaveChangesAsync(ct);
    }
}
