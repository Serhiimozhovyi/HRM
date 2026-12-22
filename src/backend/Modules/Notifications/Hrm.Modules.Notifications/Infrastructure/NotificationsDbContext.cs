using Hrm.Modules.Notifications.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Notifications.Infrastructure;

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : HrmDbContext(options, "notify")
{
    public DbSet<Template> Templates => Set<Template>();
    public DbSet<InboxItem> InboxItems => Set<InboxItem>();
    public DbSet<EmailOutboxItem> EmailOutbox => Set<EmailOutboxItem>();

    /// <summary>
    /// Повідомлення й листи <c>care.*</c> (психологічна служба) не пишуться в <c>audit.change_log</c>: одержувач, код шаблону, посилання
    /// й ключ дедуплікації там читали б hr_admin/it_admin (<c>audit.read.all</c>), і зберігались би вони без строку. Самі рядки
    /// видаляє ретенція <c>notify.care-retention-days</c>. Так само — коди з <see cref="Contracts.EngagementTemplateCodes.Private"/>.
    /// </summary>
    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.Entity switch
    {
        InboxItem i => !IsPrivate(i.TemplateCode),
        EmailOutboxItem e => !IsPrivate(e.TemplateCode),
        _ => true
    };

    private static bool IsPrivate(string? templateCode) =>
        templateCode is not null && (templateCode.StartsWith(Contracts.CareTemplateCodes.Prefix, StringComparison.Ordinal) || Contracts.EngagementTemplateCodes.Private.Contains(templateCode));

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Template>(b =>
        {
            b.ToTable("template");
            b.Property(x => x.Code).HasMaxLength(100);
            b.Property(x => x.Channel).HasMaxLength(16);
            b.Property(x => x.Subject).HasMaxLength(500);
            b.HasIndex(x => new { x.Code, x.Channel }).IsUnique();
        });
        modelBuilder.Entity<InboxItem>(b =>
        {
            b.ToTable("inbox_item");
            b.Property(x => x.Title).HasMaxLength(500);
            b.Property(x => x.Link).HasMaxLength(500);
            b.Property(x => x.DedupeKey).HasMaxLength(200);
            b.Property(x => x.TemplateCode).HasMaxLength(100);
            b.HasIndex(x => new { x.UserId, x.DedupeKey }).IsUnique();
            b.HasIndex(x => x.TemplateCode).HasFilter("template_code is not null");
        });
        modelBuilder.Entity<EmailOutboxItem>(b =>
        {
            b.ToTable("email_outbox");
            b.Property(x => x.ToEmail).HasMaxLength(300);
            b.Property(x => x.Subject).HasMaxLength(500);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DedupeKey).HasMaxLength(200);
            b.Property(x => x.TemplateCode).HasMaxLength(100);
            b.Property(x => x.RecipientKind).HasMaxLength(16).HasDefaultValue(RecipientKinds.User);
            b.Ignore(x => x.BodyContext);
            b.HasIndex(x => x.DedupeKey);
            b.HasIndex(x => new { x.ToEmail, x.DedupeKey }).IsUnique();
            b.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
    }
}

public sealed class NotificationsDbContextFactory : IDesignTimeDbContextFactory<NotificationsDbContext>
{
    public NotificationsDbContext CreateDbContext(string[] args) =>
        new(DesignTime.Options<NotificationsDbContext>("notify"));
}
