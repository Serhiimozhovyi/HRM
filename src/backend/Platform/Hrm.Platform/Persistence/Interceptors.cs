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
public sealed class HrmSaveChangesInterceptor(TimeProvider time, ICurrentUser user, ICorrelation correlation)
    : SaveChangesInterceptor
{
    private static readonly Dictionary<PropertyInfo, bool> SensitiveCache = new();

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
        ClearEvents(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
    {
        ClearEvents(eventData.Context);
        return ValueTask.FromResult(result);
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
        var entries = db.ChangeTracker.Entries<Entity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        var audit = new List<AuditEntry>();

        foreach (var entry in entries)
        {
            if (entry.State == EntityState.Added)
            {
                entry.Entity.CreatedAt = now;
                entry.Entity.CreatedBy = user.UserId;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.UpdatedAt = now;
                entry.Entity.UpdatedBy = user.UserId;
            }
            audit.Add(ToAudit(db, entry, now));

            foreach (var evt in entry.Entity.IntegrationEvents)
                db.OutboxMessages.Add(OutboxMessage.From(evt, now, correlation.Id));
        }
        db.AuditEntries.AddRange(audit);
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
            Changes = AuditDiff.Build(fields),
            UserId = user.UserId?.ToString() ?? "system",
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
