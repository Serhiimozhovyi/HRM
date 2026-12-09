using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Audit.Application;

public sealed record AuditEntryDto(
    Guid Id, string Module, string EntityType, Guid EntityId, string Action,
    System.Text.Json.JsonElement Changes, string UserId, DateTimeOffset OccurredAt, string? CorrelationId);

public sealed record ListAuditQuery(string? Entity, Guid? Id) : IQuery<IReadOnlyList<AuditEntryDto>>;

internal sealed class ListAuditHandler(AuditDbContext db) : IQueryHandler<ListAuditQuery, IReadOnlyList<AuditEntryDto>>
{
    public async Task<IReadOnlyList<AuditEntryDto>> Handle(ListAuditQuery query, CancellationToken ct)
    {
        var q = db.AuditEntries.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.Entity)) q = q.Where(a => a.EntityType == query.Entity);
        if (query.Id is { } id) q = q.Where(a => a.EntityId == id);
        var rows = await q.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id).Take(200).ToListAsync(ct);
        return rows.Select(a => new AuditEntryDto(
            a.Id, a.Module, a.EntityType, a.EntityId, a.Action,
            System.Text.Json.JsonDocument.Parse(a.Changes).RootElement.Clone(), a.UserId, a.OccurredAt, a.CorrelationId)).ToList();
    }
}
