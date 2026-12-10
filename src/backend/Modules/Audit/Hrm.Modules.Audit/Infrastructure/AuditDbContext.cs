using Hrm.Modules.Audit.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Audit.Infrastructure;

public sealed class AuditDbContext(DbContextOptions<AuditDbContext> options) : HrmDbContext(options, "audit")
{
    protected override bool OwnsAuditTable => true;
    public DbSet<AccessLogEntry> AccessLog => Set<AccessLogEntry>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AccessLogEntry>(b =>
        {
            b.ToTable("access_log");
            b.HasKey(x => x.Id);
            b.Property(x => x.UserId).HasMaxLength(64);
            b.Property(x => x.EntityType).HasMaxLength(100);
            b.Property(x => x.Action).HasMaxLength(16);
            b.Property(x => x.ActorKind).HasMaxLength(16).HasDefaultValue("user");
            b.HasIndex(x => x.AiTaskId).HasFilter("ai_task_id is not null");
            b.Property(x => x.Ip).HasMaxLength(64);
            b.Property(x => x.Details).HasMaxLength(500);
            b.HasIndex(x => new { x.EntityType, x.EntityId, x.OccurredAt });
            b.HasIndex(x => new { x.UserId, x.OccurredAt });
        });
    }
}

public sealed class AuditDbContextFactory : IDesignTimeDbContextFactory<AuditDbContext>
{
    public AuditDbContext CreateDbContext(string[] args) => new(DesignTime.Options<AuditDbContext>("audit"));
}
