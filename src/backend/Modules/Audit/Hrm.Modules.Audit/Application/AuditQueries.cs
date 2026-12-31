using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Audit.Application;

public sealed record AuditEntryDto(
    Guid Id, string Module, string EntityType, Guid EntityId, string Action,
    System.Text.Json.JsonElement Changes, string UserId, DateTimeOffset OccurredAt, string? CorrelationId);

/// <summary>Журнал змін, від найновіших, до 200 записів; <c>Before</c> — момент останнього показаного запису для наступної сторінки.</summary>
public sealed record ListAuditQuery(string? Entity, Guid? Id, string? Module = null, string? UserId = null, DateTimeOffset? Before = null, Guid? BeforeId = null, bool PeopleOnly = false) : IQuery<IReadOnlyList<AuditEntryDto>>;

internal sealed class ListAuditHandler(AuditDbContext db) : IQueryHandler<ListAuditQuery, IReadOnlyList<AuditEntryDto>>
{
    public async Task<IReadOnlyList<AuditEntryDto>> Handle(ListAuditQuery query, CancellationToken ct)
    {
        var q = db.AuditEntries.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.Entity)) q = q.Where(a => a.EntityType == query.Entity);
        if (query.Id is { } id) q = q.Where(a => a.EntityId == id);
        if (!string.IsNullOrWhiteSpace(query.Module)) q = q.Where(a => a.Module == query.Module);
        if (!string.IsNullOrWhiteSpace(query.UserId)) q = q.Where(a => a.UserId == query.UserId);
        // Лише зміни людей: без фонових задач (сповіщення, строки) і AI-агентів.
        if (query.PeopleOnly) q = q.Where(a => a.UserId != "system" && !a.UserId.StartsWith("agent:"));
        if (query.Before is { } before)
        {
            // Одне збереження (імпорт) дає багато рядків з однаковим часом: другий ключ — id, інакше частина з них випадала б між сторінками.
            var at = before.ToUniversalTime();
            q = query.BeforeId is { } last ? q.Where(a => a.OccurredAt < at || (a.OccurredAt == at && a.Id.CompareTo(last) < 0)) : q.Where(a => a.OccurredAt < at);
        }
        var rows = await q.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.Id).Take(200).ToListAsync(ct);
        return rows.Select(a => new AuditEntryDto(
            a.Id, a.Module, a.EntityType, a.EntityId, a.Action,
            System.Text.Json.JsonDocument.Parse(a.Changes).RootElement.Clone(), a.UserId, a.OccurredAt, a.CorrelationId)).ToList();
    }
}
