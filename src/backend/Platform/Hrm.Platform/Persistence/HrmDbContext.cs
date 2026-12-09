using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Platform.Persistence;

public abstract class HrmDbContext(DbContextOptions options, string schema) : DbContext(options)
{
    public string Schema { get; } = schema;

    /// <summary>true в PlatformDbContext (platform.*) і в модулі з власним outbox/inbox (psych.*): контекст створює таблиці outbox_message / inbox_message.</summary>
    protected virtual bool OwnsPlatformTables => false;

    /// <summary>true в контексті Audit (audit.change_log) і в модулі з власним журналом змін (psych.change_log).</summary>
    protected virtual bool OwnsAuditTable => false;

    /// <summary>Схема таблиць outbox_message / inbox_message контексту (за замовчуванням спільна <c>platform</c>).</summary>
    public virtual string MessagingSchema => "platform";

    /// <summary>Схема таблиці change_log контексту (за замовчуванням спільна <c>audit</c>).</summary>
    public virtual string AuditSchema => "audit";

    /// <summary>
    /// false — у change_log потрапляють лише назви змінених полів, без значень (психологія: навіть статус чи тематика
    /// розкривають зміст). За замовчуванням значення пишуться, окрім [Sensitive] (там маска).
    /// </summary>
    public virtual bool AuditValues => true;

    /// <summary>
    /// false — зміна рядка не пишеться в change_log взагалі (напр. сповіщення <c>care.*</c> у <c>notify</c>: одержувач, код шаблону
    /// й посилання самі розкривають факт звернення до психолога, а <c>audit.change_log</c> читають hr_admin/it_admin).
    /// </summary>
    public virtual bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => true;

    /// <summary>
    /// Хто записується в <c>created_by</c>/<c>updated_by</c> рядка за поточного користувача <paramref name="userId"/>. Психологія
    /// перекриває: id працівника-клієнта в <c>psych</c> відкритим не зберігається.
    /// </summary>
    public virtual Guid? StampUser(Guid? userId) => userId;

    /// <summary>Значення <c>change_log.user_id</c> за поточного користувача (агент обробляється окремо).</summary>
    public virtual string AuditUser(Guid? userId) => userId?.ToString() ?? "system";

    /// <summary>Ім'я події в outbox контексту; за замовчуванням — глобальний реєстр подій Contracts.</summary>
    protected internal virtual string EventName(Type eventType) => IntegrationEventRegistry.NameOf(eventType);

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
            b.ToTable("outbox_message", MessagingSchema, t => { if (!OwnsPlatformTables) t.ExcludeFromMigrations(); });
            b.HasKey(x => x.Id);
            b.Property(x => x.Type).HasMaxLength(300).IsRequired();
            b.Property(x => x.Payload).HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable("inbox_message", MessagingSchema, t => { if (!OwnsPlatformTables) t.ExcludeFromMigrations(); });
            b.HasKey(x => new { x.MessageId, x.Handler });
            b.Property(x => x.Handler).HasMaxLength(300);
        });
        modelBuilder.Entity<AuditEntry>(b =>
        {
            b.ToTable("change_log", AuditSchema, t => { if (!OwnsAuditTable) t.ExcludeFromMigrations(); });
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
        OutboxMessages.Add(OutboxMessage.From(evt, time.GetUtcNow(), correlationId, EventName(evt.GetType())));
}
