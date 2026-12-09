using System.Reflection;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Hrm.Platform.Persistence;

/// <summary>
/// Заповнює службові поля, пише аудит і outbox у тій самій транзакції, що й зміну.
/// </summary>
public sealed class HrmSaveChangesInterceptor(
    TimeProvider time, ICurrentUser user, ICurrentActor actor, ICorrelation correlation, IdempotencyScope idempotency)
    : SaveChangesInterceptor
{
    private static readonly Dictionary<PropertyInfo, bool> SensitiveCache = new();

    /// <summary>Рядки, додані Apply для поточного SaveChanges; при збої їх прибираємо, щоб повтор не дублював.</summary>
    private readonly Dictionary<DbContext, List<object>> _added = [];
    private readonly HashSet<DbContext> _consumedInbox = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is HrmDbContext db) Apply(db);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
    {
        if (eventData.Context is HrmDbContext db) Apply(db);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Completed(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
    {
        Completed(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Rollback(eventData.Context);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken ct = default)
    {
        Rollback(eventData.Context);
        return Task.CompletedTask;
    }

    private void Completed(DbContext? db)
    {
        if (db is null) return;
        _added.Remove(db);
        _consumedInbox.Remove(db);
        ClearEvents(db);
    }

    private void Rollback(DbContext? db)
    {
        if (db is null) return;
        if (_added.Remove(db, out var rows))
            foreach (var row in rows) db.Entry(row).State = EntityState.Detached;
        if (_consumedInbox.Remove(db)) idempotency.Consumed = false;
    }

    private static void ClearEvents(DbContext? db)
    {
        if (db is null) return;
        foreach (var e in db.ChangeTracker.Entries<Entity>()) e.Entity.ClearEvents();
    }

    private void Apply(HrmDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        var now = time.GetUtcNow();
        // Подію може підняти й незмінена сутність (повторний запит на погодження новому керівнику): її теж не губимо.
        var entries = db.ChangeTracker.Entries<Entity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                || (e.State == EntityState.Unchanged && e.Entity.IntegrationEvents.Count > 0))
            .ToList();
        var audit = new List<AuditEntry>();
        var added = new List<object>();

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.CreatedBy = db.StampUser(user.UserId);
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
                entry.Entity.UpdatedBy = db.StampUser(user.UserId);
            }
            // Службова зміна (лише UpdatedAt/UpdatedBy, напр. «торкання» рядка для перевірки xmin) змін для журналу не несе.
            if (entry.State != EntityState.Unchanged && db.ShouldAudit(entry))
            {
                var record = ToAudit(db, entry, now);
                if (entry.State != EntityState.Modified || record.Changes != "{}") audit.Add(record);
            }

            foreach (var evt in entry.Entity.IntegrationEvents)
            {
                var message = OutboxMessage.From(evt, now, correlation.Id, db.EventName(evt.GetType()));
                db.OutboxMessages.Add(message);
                added.Add(message);
            }
        }
        db.AuditEntries.AddRange(audit);
        added.AddRange(audit);

        // Перший SaveChanges власного DbContext обробника події фіксує inbox у тій самій транзакції, що й наслідки.
        // Збереження чужого модуля (через Contracts) inbox не забирає: див. IdempotencyScope.
        if (idempotency is { Key: { } key, Consumed: false } && idempotency.Owns(db.GetType()))
        {
            var inbox = new InboxMessage { MessageId = key.MessageId, Handler = key.Handler, ProcessedAt = now };
            db.InboxMessages.Add(inbox);
            added.Add(inbox);
            idempotency.Consumed = true;
            _consumedInbox.Add(db);
        }
        _added[db] = added;
    }

    private AuditEntry ToAudit(HrmDbContext db, EntityEntry entry, DateTimeOffset now)
    {
        var fields = entry.Properties
            .Where(p => !p.Metadata.IsShadowProperty() && (entry.State != EntityState.Modified || p.IsModified))
            .Where(p => p.Metadata.Name is not (nameof(Entity.UpdatedAt) or nameof(Entity.UpdatedBy)
                or nameof(Entity.CreatedAt) or nameof(Entity.CreatedBy) or nameof(Entity.Id)))
            .Select(p => new FieldChange(
                p.Metadata.Name,
                entry.State == EntityState.Added ? null : p.OriginalValue,
                entry.State == EntityState.Deleted ? null : p.CurrentValue,
                IsSensitive(p.Metadata.PropertyInfo)));

        return new AuditEntry
        {
            Module = db.Schema,
            EntityType = entry.Metadata.ClrType.Name,
            EntityId = (Guid)entry.Property(nameof(Entity.Id)).CurrentValue!,
            Action = entry.State switch
            {
                EntityState.Added => "create",
                EntityState.Deleted => "delete",
                _ => "update"
            },
            Changes = db.AuditValues ? AuditDiff.Build(fields) : AuditDiff.BuildNames(fields),
            UserId = actor.AgentClientId is { } agent ? $"agent:{agent}" : db.AuditUser(user.UserId),
            OccurredAt = now,
            CorrelationId = correlation.Id
        };
    }

    private static bool IsSensitive(PropertyInfo? property)
    {
        if (property is null) return false;
        lock (SensitiveCache)
        {
            if (!SensitiveCache.TryGetValue(property, out var value))
                SensitiveCache[property] = value = property.GetCustomAttribute<SensitiveAttribute>() is not null;
            return value;
        }
    }
}
