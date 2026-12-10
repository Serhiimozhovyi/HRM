using Hrm.Modules.Development.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Development.Infrastructure;

public sealed class DevelopmentDbContext(DbContextOptions<DevelopmentDbContext> options) : HrmDbContext(options, "develop")
{
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<AssignmentBatch> Batches => Set<AssignmentBatch>();
    public DbSet<Completion> Completions => Set<Completion>();
    public DbSet<ReminderStep> ReminderSteps => Set<ReminderStep>();
    public DbSet<LearnerLink> LearnerLinks => Set<LearnerLink>();
    public DbSet<LearningRequest> Requests => Set<LearningRequest>();
    public DbSet<LmsExchange> Exchanges => Set<LmsExchange>();

    /// <summary>Примушує UPDATE з перевіркою xmin, навіть якщо полів не змінено.</summary>
    public void Touch(Hrm.Platform.Domain.Entity entity) =>
        Entry(entity).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Course>(b =>
        {
            b.ToTable("course");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.ExtRef).HasMaxLength(200);
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.Provider).HasMaxLength(200);
            b.Property(x => x.Direction).HasMaxLength(16);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Hours).HasColumnType("numeric(6,2)");
            b.Property(x => x.Url).HasMaxLength(500);
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => new { x.Source, x.ExtRef }).IsUnique().HasFilter("ext_ref is not null");
            b.HasIndex(x => new { x.Status, x.Title });
        });
        modelBuilder.Entity<Assignment>(b =>
        {
            b.ToTable("assignment");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.SourceRef).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.CompletionSource).HasMaxLength(16);
            b.Property(x => x.CancelReason).HasMaxLength(32);
            b.Property(x => x.LmsEnrolStatus).HasMaxLength(16);
            b.Property(x => x.LmsLastError).HasMaxLength(64);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CourseId, x.PersonId }).IsUnique().HasFilter("status in ('assigned','in_progress')");
            b.HasIndex(x => new { x.DepartmentId, x.Status });
            b.HasIndex(x => new { x.PersonId, x.Status });
            b.HasIndex(x => new { x.Status, x.DueOn });
            b.HasIndex(x => new { x.LmsEnrolStatus, x.LmsNextAttemptAt });
        });
        modelBuilder.Entity<AssignmentBatch>(b =>
        {
            b.ToTable("assignment_batch");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.FilterJson).HasColumnName("filter").HasColumnType("jsonb");
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Completion>(b =>
        {
            b.ToTable("completion");
            b.Property(x => x.Score).HasColumnType("numeric(5,2)");
            b.Property(x => x.Hours).HasColumnType("numeric(6,2)");
            b.Property(x => x.Source).HasMaxLength(16);
            b.Property(x => x.ExtRef).HasMaxLength(200);
            b.HasOne<Course>().WithMany().HasForeignKey(x => x.CourseId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CourseId, x.PersonId, x.CompletedOn }).IsUnique();
            b.HasIndex(x => new { x.PersonId, x.CompletedOn });
        });
        modelBuilder.Entity<ReminderStep>(b =>
        {
            b.ToTable("reminder_step");
            b.Property(x => x.Step).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(24);
            b.HasOne<Assignment>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.AssignmentId, x.Step }).IsUnique();
        });
        modelBuilder.Entity<LearnerLink>(b =>
        {
            b.ToTable("learner_link");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.LearnerKey).HasMaxLength(320);
            b.Property(x => x.MatchedBy).HasMaxLength(16);
            b.HasIndex(x => new { x.Source, x.PersonId }).IsUnique();
        });
        modelBuilder.Entity<LearningRequest>(b =>
        {
            b.ToTable("learning_request");
            b.Property(x => x.HrRequestNumber).HasMaxLength(32);
            b.Property(x => x.ProgramTitle).HasMaxLength(300);
            b.Property(x => x.Provider).HasMaxLength(200);
            b.Property(x => x.Format).HasMaxLength(16);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasIndex(x => x.HrRequestId).IsUnique();
            b.HasIndex(x => new { x.Status, x.DepartmentId });
        });
        modelBuilder.Entity<LmsExchange>(b =>
        {
            b.ToTable("lms_exchange");
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Kind).HasMaxLength(24);
            b.Property(x => x.ErrorsJson).HasColumnName("errors").HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16).HasDefaultValue(ExchangeStatuses.Done);
            b.Property(x => x.AssignmentIds).HasColumnType("uuid[]");
            b.HasIndex(x => x.StartedAt);
        });
    }
}

public sealed class DevelopmentDbContextFactory : IDesignTimeDbContextFactory<DevelopmentDbContext>
{
    public DevelopmentDbContext CreateDbContext(string[] args) => new(DesignTime.Options<DevelopmentDbContext>("develop"));
}
