using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Audit.Domain;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Security;

namespace Hrm.Modules.Audit.Application;

internal sealed class AccessLog(AuditDbContext db, ICurrentUser user, IHttpContextAccessor http, TimeProvider time) : IAccessLog
{
    private static readonly string[] Actions = [AccessActions.View, AccessActions.Download, AccessActions.Export];

    public async Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default)
    {
        if (!Actions.Contains(action)) throw new ArgumentException($"Невідома дія журналу доступу: {action}.", nameof(action));
        db.AccessLog.Add(new AccessLogEntry
        {
            UserId = user.UserId?.ToString() ?? "system",
            EntityType = entityType,
            EntityId = entityId,
            Action = action,
            OccurredAt = time.GetUtcNow(),
            Ip = http.HttpContext?.Connection.RemoteIpAddress?.ToString()
        });
        await db.SaveChangesAsync(ct);
    }
}
