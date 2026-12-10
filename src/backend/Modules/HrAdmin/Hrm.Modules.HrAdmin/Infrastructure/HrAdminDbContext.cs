using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.HrAdmin.Infrastructure;

public sealed class HrAdminDbContext(DbContextOptions<HrAdminDbContext> options) : HrmDbContext(options, "hradmin")
{
    public const string NumberSequence = "hr_request_number_seq";

    public DbSet<RequestType> Types => Set<RequestType>();
    public DbSet<HrRequest> Requests => Set<HrRequest>();
    public DbSet<HrRequestEvent> Events => Set<HrRequestEvent>();
    public DbSet<HrRequestComment> Comments => Set<HrRequestComment>();
    public DbSet<HrRequestFile> Files => Set<HrRequestFile>();
    public DbSet<MilitaryRecord> MilitaryRecords => Set<MilitaryRecord>();
    public DbSet<MilitaryChange> MilitaryChanges => Set<MilitaryChange>();
    public DbSet<MilitaryImport> MilitaryImports => Set<MilitaryImport>();
    public DbSet<Deadline> Deadlines => Set<Deadline>();
    public DbSet<DeadlineStep> DeadlineSteps => Set<DeadlineStep>();
    public DbSet<ControlTask> ControlTasks => Set<ControlTask>();
    public DbSet<ControlTaskEvent> ControlTaskEvents => Set<ControlTaskEvent>();
    public DbSet<CheckRun> CheckRuns => Set<CheckRun>();

    /// <summary>
    /// Військовий облік у <c>audit.change_log</c> не потрапляє, окрім назв полів запису: журнал змін, імпорти, кроки строків і задачі військових
    /// дозволів (вид і ключ розкривають факт обліку) мають власні журнали. Запис військового обліку пишеться з масками ([Sensitive]).
    /// </summary>
    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.Entity switch
    {
        MilitaryChange or DeadlineStep or ControlTaskEvent or CheckRun => false,
        MilitaryImport => false,
        Deadline d => !d.IsMilitary,
        ControlTask t => !t.IsMilitary,
        _ => true
    };

    /// <summary>Примушує UPDATE з перевіркою xmin, навіть якщо полів не змінено.</summary>
    public void Touch(Hrm.Platform.Domain.Entity entity) =>
        Entry(entity).Property(nameof(Hrm.Platform.Domain.Entity.UpdatedAt)).IsModified = true;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>(NumberSequence);
        modelBuilder.Entity<RequestType>(b =>
        {
            b.ToTable("request_type");
            b.HasKey(x => x.Code);
            b.Property(x => x.Code).HasMaxLength(32);
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.Description).HasMaxLength(1000);
            b.Property(x => x.Category).HasMaxLength(16);
            b.Property(x => x.DecidePermission).HasMaxLength(100);
            b.Property(x => x.Visibility).HasMaxLength(16);
            b.Property(x => x.Subject).HasMaxLength(16);
            b.Property(x => x.Fulfilment).HasMaxLength(16);
            b.Property(x => x.FeatureKey).HasMaxLength(100);
        });
        modelBuilder.Entity<HrRequest>(b =>
        {
            b.ToTable("hr_request");
            b.Property(x => x.Number).HasDefaultValueSql($"nextval('hradmin.{NumberSequence}')").ValueGeneratedOnAdd();
            b.Property(x => x.TypeCode).HasMaxLength(32);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.Engine).HasMaxLength(16);
            b.Property(x => x.Awaiting).HasMaxLength(16);
            b.Property(x => x.Outcome).HasMaxLength(16);
            b.Property(x => x.Handover).HasMaxLength(16);
            // Шифротекст (SDR-0001): довжина залежить від тексту, тож колонки без обмеження (text).
            b.HasOne<RequestType>().WithMany().HasForeignKey(x => x.TypeCode).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.Number).IsUnique();
            b.HasIndex(x => new { x.Status, x.DepartmentId });
            b.HasIndex(x => new { x.InitiatorUserId, x.Status });
            b.HasIndex(x => x.SubjectPersonId);
            b.HasIndex(x => new { x.HandlerUserId, x.Status });
            b.HasIndex(x => x.ProcessRunId).IsUnique().HasFilter("process_run_id is not null");
        });
        modelBuilder.Entity<HrRequestEvent>(b =>
        {
            b.ToTable("hr_request_event");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.FromStatus).HasMaxLength(16);
            b.Property(x => x.ToStatus).HasMaxLength(16);
            b.Property(x => x.DataJson).HasColumnName("data").HasColumnType("jsonb");
            b.HasOne<HrRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RequestId, x.At });
        });
        modelBuilder.Entity<HrRequestComment>(b =>
        {
            b.ToTable("hr_request_comment");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<HrRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.RequestId);
        });
        ConfigureControl(modelBuilder);
        modelBuilder.Entity<HrRequestFile>(b =>
        {
            b.ToTable("hr_request_file");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<HrRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RequestId, x.FileId }).IsUnique();
        });
    }

    private static void ConfigureControl(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MilitaryRecord>(b =>
        {
            b.ToTable("military_record");
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.ExtRef).HasMaxLength(100);
            b.Property(x => x.RegistrationStatus).HasMaxLength(16);
            b.Property(x => x.ServiceStatus).HasMaxLength(16);
            // Шифротекст (SDR-0001): довжина залежить від тексту, тож колонки без обмеження (text).
            b.HasIndex(x => new { x.Source, x.ExtRef }).IsUnique();
            b.HasIndex(x => new { x.Reserved, x.ReservedUntil });
            b.HasIndex(x => x.PersonId);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<MilitaryChange>(b =>
        {
            b.ToTable("military_change");
            b.Property(x => x.Kind).HasMaxLength(24);
            b.Property(x => x.Fields).HasColumnType("text[]");
            b.HasOne<MilitaryRecord>().WithMany().HasForeignKey(x => x.RecordId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RecordId, x.At });
            b.HasIndex(x => x.At);
        });
        modelBuilder.Entity<MilitaryImport>(b =>
        {
            b.ToTable("military_import");
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.ErrorsJson).HasColumnName("errors").HasColumnType("jsonb");
            b.HasIndex(x => x.StartedAt);
        });
        modelBuilder.Entity<Deadline>(b =>
        {
            b.ToTable("deadline");
            b.Property(x => x.Area).HasMaxLength(16);
            b.Property(x => x.Kind).HasMaxLength(32);
            b.Property(x => x.SourceRef).HasMaxLength(200);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.ClosedReason).HasMaxLength(24);
            b.HasIndex(x => new { x.SourceRef, x.DueOn }).IsUnique();
            b.HasIndex(x => new { x.Area, x.Status, x.DueOn });
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<DeadlineStep>(b =>
        {
            b.ToTable("deadline_step");
            b.Property(x => x.Status).HasMaxLength(8);
            b.Property(x => x.Audiences).HasColumnType("text[]");
            b.Property(x => x.RecipientUserIds).HasColumnType("uuid[]");
            b.Property(x => x.Recipients).HasColumnType("jsonb");
            b.HasOne<Deadline>().WithMany().HasForeignKey(x => x.DeadlineId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.DeadlineId, x.ThresholdDays }).IsUnique();
        });
        modelBuilder.Entity<ControlTask>(b =>
        {
            b.ToTable("control_task");
            b.Property(x => x.Area).HasMaxLength(16);
            b.Property(x => x.Kind).HasMaxLength(48);
            b.Property(x => x.SubjectKey).HasMaxLength(260);
            b.Property(x => x.Permission).HasMaxLength(100);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Stage).HasMaxLength(16);
            b.Property(x => x.Resolution).HasMaxLength(24);
            // Примітка — шифротекст (SDR-0001): колонка без обмеження.
            b.HasIndex(x => new { x.Kind, x.SubjectKey }).IsUnique().HasFilter("status in ('open', 'dismissed')").HasDatabaseName("ux_control_task_live");
            b.HasIndex(x => new { x.Area, x.Status, x.DepartmentId });
            b.HasIndex(x => new { x.AssigneeUserId, x.Status });
            b.HasIndex(x => x.DeadlineId);
            b.HasIndex(x => x.MilitaryRecordId);
            b.HasIndex(x => new { x.Kind, x.SubjectKey, x.ClosedAt });
        });
        modelBuilder.Entity<ControlTaskEvent>(b =>
        {
            b.ToTable("control_task_event");
            b.Property(x => x.Kind).HasMaxLength(24);
            b.Property(x => x.Code).HasMaxLength(32);
            b.HasOne<ControlTask>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TaskId, x.At });
        });
        modelBuilder.Entity<CheckRun>(b =>
        {
            b.ToTable("check_run");
            b.Property(x => x.Job).HasMaxLength(24);
            b.Property(x => x.ErrorCode).HasMaxLength(32);
            b.HasIndex(x => new { x.Job, x.StartedAt });
        });
    }
}

public sealed class HrAdminDbContextFactory : IDesignTimeDbContextFactory<HrAdminDbContext>
{
    public HrAdminDbContext CreateDbContext(string[] args) => new(DesignTime.Options<HrAdminDbContext>("hradmin"));
}
