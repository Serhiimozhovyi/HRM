using Hrm.Modules.Processes.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Processes.Infrastructure;

public sealed class ProcessesDbContext(DbContextOptions<ProcessesDbContext> options) : HrmDbContext(options, "proc")
{
    public DbSet<ProcessRun> Runs => Set<ProcessRun>();
    public DbSet<RunEvent> Events => Set<RunEvent>();

    /// <summary>Примушує UPDATE з перевіркою xmin, навіть якщо полів не змінено.</summary>
    public void Touch(Hrm.Platform.Domain.Entity entity) =>
        Entry(entity).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProcessRun>(b =>
        {
            b.ToTable("process_run");
            b.Property(x => x.ProcessKey).HasMaxLength(100);
            b.Property(x => x.SourceModule).HasMaxLength(50);
            b.Property(x => x.Engine).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DecidePermission).HasMaxLength(100);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Subject).HasMaxLength(500);
            b.Property(x => x.Link).HasMaxLength(300);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.Property(x => x.ExternalId).HasMaxLength(200);
            b.Property(x => x.LastError).HasMaxLength(64);
            b.Property(x => x.Outcome).HasMaxLength(16);
            b.Property(x => x.ExcludedUserIds).HasColumnType("uuid[]");
            b.HasIndex(x => new { x.SourceModule, x.CorrelationId }).IsUnique();
            b.HasIndex(x => new { x.Status, x.Engine });
            b.HasIndex(x => x.AssigneeUserId);
            b.HasIndex(x => x.ExternalId).HasFilter("external_id is not null");
            b.HasIndex(x => x.CompletedAt).HasFilter("completed_at is not null");
        });
        modelBuilder.Entity<RunEvent>(b =>
        {
            b.ToTable("run_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.HasOne<ProcessRun>().WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RunId, x.At });
        });
    }
}

public sealed class ProcessesDbContextFactory : IDesignTimeDbContextFactory<ProcessesDbContext>
{
    public ProcessesDbContext CreateDbContext(string[] args) => new(DesignTime.Options<ProcessesDbContext>("proc"));
}
