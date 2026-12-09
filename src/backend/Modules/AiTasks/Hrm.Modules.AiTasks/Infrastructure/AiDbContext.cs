using Hrm.Modules.AiTasks.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.AiTasks.Infrastructure;

public sealed class AiDbContext(DbContextOptions<AiDbContext> options) : HrmDbContext(options, "ai")
{
    public DbSet<AgentClient> AgentClients => Set<AgentClient>();
    public DbSet<AiTask> Tasks => Set<AiTask>();
    public DbSet<TaskToken> TaskTokens => Set<TaskToken>();
    public DbSet<ToolCallLog> ToolCalls => Set<ToolCallLog>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AgentClient>(b =>
        {
            b.ToTable("agent_client");
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.Property(x => x.TokenPrefix).HasMaxLength(16);
            b.Property(x => x.WebhookUrl).HasMaxLength(1000);
            b.Property(x => x.WebhookSecret).HasMaxLength(1000);
            b.HasIndex(x => x.TokenHash).IsUnique();
        });
        modelBuilder.Entity<AiTask>(b =>
        {
            b.ToTable("task");
            b.Property(x => x.Type).HasMaxLength(100);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.SubjectType).HasMaxLength(50);
            b.Property(x => x.InputRef).HasColumnType("jsonb");
            b.Property(x => x.DedupeKey).HasMaxLength(300);
            b.Property(x => x.Result).HasColumnType("jsonb");
            b.Property(x => x.ResultSha256).HasMaxLength(64);
            b.Property(x => x.Model).HasMaxLength(100);
            b.Property(x => x.AgentRunId).HasMaxLength(100);
            b.Property(x => x.ErrorCode).HasMaxLength(100);
            b.Property(x => x.ErrorMessage).HasMaxLength(500);
            b.HasIndex(x => new { x.Status, x.NextAttemptAt, x.Priority, x.CreatedAt }).HasDatabaseName("ix_task_claim");
            // Повторне натискання, поки задача активна, повертає ту саму задачу.
            b.HasIndex(x => x.DedupeKey).IsUnique().HasFilter("status in ('queued', 'claimed')").HasDatabaseName("ux_task_dedupe_active");
            b.HasIndex(x => new { x.SubjectType, x.SubjectId, x.Type });
            b.HasIndex(x => x.RequestedBy);
        });
        modelBuilder.Entity<TaskToken>(b =>
        {
            b.ToTable("task_token");
            b.Property(x => x.TokenHash).HasMaxLength(64);
            b.Property(x => x.RevokeReason).HasMaxLength(32);
            b.HasOne<AiTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => x.TaskId);
        });
        modelBuilder.Entity<ToolCallLog>(b =>
        {
            b.ToTable("tool_call_log");
            b.HasKey(x => x.Id);
            b.Property(x => x.Endpoint).HasMaxLength(100);
            b.Property(x => x.Outcome).HasMaxLength(16);
            b.Property(x => x.Ip).HasMaxLength(64);
            b.HasIndex(x => new { x.TaskId, x.At });
            b.HasIndex(x => new { x.ClientId, x.At });
            b.HasIndex(x => x.At);
        });
    }
}

public sealed class AiDbContextFactory : IDesignTimeDbContextFactory<AiDbContext>
{
    public AiDbContext CreateDbContext(string[] args) => new(DesignTime.Options<AiDbContext>("ai"));
}
