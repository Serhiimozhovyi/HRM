using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Platform.Persistence;

public abstract class HrmDbContext(DbContextOptions options, string schema) : DbContext(options)
{
    public string Schema { get; } = schema;

    /// <summary>true лише в PlatformDbContext: він створює platform.outbox_message / inbox_message.</summary>
    protected virtual bool OwnsPlatformTables => false;

    /// <summary>true лише в контексті Audit: він створює audit.change_log.</summary>
    protected virtual bool OwnsAuditTable => false;

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected abstract void ConfigureModule(ModelBuilder modelBuilder);

    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        ConfigureModule(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_message", "platform", t => { if (!OwnsPlatformTables) t.ExcludeFromMigrations(); });
            b.HasKey(x => x.Id);
            b.Property(x => x.Type).HasMaxLength(300).IsRequired();
            b.Property(x => x.Payload).HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox_message", "platform", t => { if (!OwnsPlatformTables) t.ExcludeFromMigrations(); });
            b.HasKey(x => new { x.MessageId, x.Handler });
            b.Property(x => x.Handler).HasMaxLength(300);
        });
        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("change_log", "audit", t => { if (!OwnsAuditTable) t.ExcludeFromMigrations(); });
            b.HasKey(x => x.Id);
            b.Property(x => x.Module).HasMaxLength(50);
            b.Property(x => x.EntityType).HasMaxLength(200);
            b.Property(x => x.Action).HasMaxLength(32);
            b.Property(x => x.Changes).HasColumnType("jsonb");
            b.Property(x => x.UserId).HasMaxLength(64);
            b.Property(x => x.CorrelationId).HasMaxLength(64);
            b.HasIndex(x => new { x.EntityType, x.EntityId, x.OccurredAt });
        });

        foreach (var entity in modelBuilder.Model.GetEntityTypes()
                     .Where(e => typeof(Entity).IsAssignableFrom(e.ClrType) && e.BaseType is null))
        {
            modelBuilder.Entity(entity.ClrType).Property<uint>("xmin").IsRowVersion();
            modelBuilder.Entity(entity.ClrType).Ignore(nameof(Entity.DomainEvents));
            modelBuilder.Entity(entity.ClrType).Ignore(nameof(Entity.IntegrationEvents));
        }
    }

    /// <summary>Додає подію в outbox у поточній транзакції (для дій, які не належать сутності).</summary>
    public void Publish(IIntegrationEvent evt, TimeProvider time, string? correlationId = null) =>
        OutboxMessages.Add(OutboxMessage.From(evt, time.GetUtcNow(), correlationId));
}
