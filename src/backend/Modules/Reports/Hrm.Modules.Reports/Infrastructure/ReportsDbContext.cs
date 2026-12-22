using Hrm.Modules.Reports.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Reports.Infrastructure;

/// <summary>
/// Схема <c>reports</c> (ADR-0022): щомісячні знімки (рядки без імен і сум) і журнал побудов. Знімки пишуться пакетом (<see cref="SnapshotWriter"/>) і не
/// потрапляють у <c>audit.change_log</c>: це похідні дані. <see cref="SnapshotRun"/> аудитується (ручна перебудова з виконавцем і причиною).
/// Первинні ключі починаються з <c>month</c>: таблиці готові до партиціювання за роком (правило RFC, 5 млн рядків).
/// </summary>
public sealed class ReportsDbContext(DbContextOptions<ReportsDbContext> options) : HrmDbContext(options, "reports")
{
    public DbSet<SnapshotRun> Runs => Set<SnapshotRun>();

    /// <summary>Частковий унікальний індекс: щонайбільше один рядок <c>snapshot_run</c> зі статусом <c>building</c>.</summary>
    public const string BuildingRunIndex = "ux_snapshot_run_building";

    public DbSet<EnterpriseMonth> EnterpriseMonths => Set<EnterpriseMonth>();
    public DbSet<DepartmentMonth> DepartmentMonths => Set<DepartmentMonth>();
    public DbSet<PositionMonth> PositionMonths => Set<PositionMonth>();
    public DbSet<StaffingMonth> StaffingMonths => Set<StaffingMonth>();
    public DbSet<EmploymentMonth> EmploymentMonths => Set<EmploymentMonth>();
    public DbSet<VacancyMonth> VacancyMonths => Set<VacancyMonth>();
    public DbSet<MilitaryMonth> MilitaryMonths => Set<MilitaryMonth>();
    public DbSet<MilitaryQuota> MilitaryQuotas => Set<MilitaryQuota>();
    public DbSet<MetricAlert> Alerts => Set<MetricAlert>();

    /// <summary>Частковий унікальний індекс: щонайбільше один незакритий алерт на (code, subject_key).</summary>
    public const string ActiveAlertIndex = "ux_metric_alert_active";

    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.Entity is SnapshotRun or MetricAlert or MilitaryQuota;

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SnapshotRun>(b =>
        {
            b.ToTable("snapshot_run");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Trigger).HasMaxLength(16);
            b.Property(x => x.FactsHash).HasMaxLength(64);
            b.Property(x => x.Reason).HasMaxLength(1000);
            b.Property(x => x.ErrorCode).HasMaxLength(64);
            b.Property(x => x.Approximate).HasColumnType("text[]");
            b.Property(x => x.Rows).HasColumnType("jsonb");
            b.Property(x => x.Sources).HasColumnType("jsonb");
            b.HasIndex(x => new { x.Month, x.FinishedAt });
            b.HasIndex(x => x.StartedAt);
            // Не більше однієї ручної перебудови в черзі: паралельні POST /rebuild між перевіркою й записом отримують порушення унікальності → 409.
            b.HasIndex(x => x.Status).IsUnique().HasFilter("status = 'building'").HasDatabaseName(BuildingRunIndex);
        });
        modelBuilder.Entity<MetricAlert>(b =>
        {
            b.ToTable("metric_alert");
            b.Property(x => x.Code).HasMaxLength(32);
            b.Property(x => x.SubjectKey).HasMaxLength(200);
            b.Property(x => x.Value).HasPrecision(12, 2);
            b.Property(x => x.Threshold).HasPrecision(12, 2);
            b.Property(x => x.Details).HasColumnType("jsonb");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.ClosedReason).HasMaxLength(32);
            b.HasIndex(x => new { x.Code, x.SubjectKey }).IsUnique().HasFilter("status <> 'closed'").HasDatabaseName(ActiveAlertIndex);
            b.HasIndex(x => new { x.Status, x.LastSeenOn });
            b.HasIndex(x => x.ClosedAt);
        });
        modelBuilder.Entity<EnterpriseMonth>(b =>
        {
            b.ToTable("enterprise_month");
            b.HasKey(x => new { x.Month, x.EnterpriseId });
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Segment).HasMaxLength(64);
        });
        modelBuilder.Entity<DepartmentMonth>(b =>
        {
            b.ToTable("department_month");
            b.HasKey(x => new { x.Month, x.DepartmentId });
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Path).HasColumnType("text");
        });
        modelBuilder.Entity<PositionMonth>(b =>
        {
            b.ToTable("position_month");
            b.HasKey(x => new { x.Month, x.PositionId });
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Category).HasMaxLength(100);
            b.Property(x => x.Function).HasMaxLength(64);
        });
        modelBuilder.Entity<StaffingMonth>(b =>
        {
            b.ToTable("staffing_month");
            b.HasKey(x => new { x.Month, x.StaffingUnitId });
            b.Property(x => x.Rate).HasPrecision(6, 2);
            b.Property(x => x.FilledFte).HasPrecision(8, 2);
            b.Property(x => x.ActiveFte).HasPrecision(8, 2).HasDefaultValue(0m);
            b.Property(x => x.HeldFte).HasPrecision(8, 2).HasDefaultValue(0m);
        });
        modelBuilder.Entity<MilitaryQuota>(b =>
        {
            b.ToTable("military_quota");
            b.HasIndex(x => x.EnterpriseId).IsUnique();
        });
        modelBuilder.Entity<EmploymentMonth>(b =>
        {
            b.ToTable("employment_month");
            b.HasKey(x => new { x.Month, x.EmploymentId });
            b.Property(x => x.Fte).HasPrecision(4, 2);
            b.Property(x => x.OvertimeHours).HasPrecision(6, 2);
            b.Property(x => x.EmploymentType).HasMaxLength(32);
            b.Property(x => x.Segment).HasMaxLength(64);
            b.Property(x => x.Function).HasMaxLength(64);
            b.Property(x => x.Category).HasMaxLength(100);
            b.Property(x => x.ExitKind).HasMaxLength(16);
            b.Property(x => x.ExitReason).HasMaxLength(32);
            b.HasIndex(x => new { x.Month, x.DepartmentId });
            b.HasIndex(x => new { x.PersonId, x.Month });
        });
        modelBuilder.Entity<VacancyMonth>(b =>
        {
            b.ToTable("vacancy_month");
            b.HasKey(x => new { x.Month, x.VacancyId });
        });
        modelBuilder.Entity<MilitaryMonth>(b =>
        {
            b.ToTable("military_month");
            b.HasKey(x => new { x.Month, x.EnterpriseId });
        });
    }
}

public sealed class ReportsDbContextFactory : IDesignTimeDbContextFactory<ReportsDbContext>
{
    public ReportsDbContext CreateDbContext(string[] args) => new(DesignTime.Options<ReportsDbContext>("reports"));
}
