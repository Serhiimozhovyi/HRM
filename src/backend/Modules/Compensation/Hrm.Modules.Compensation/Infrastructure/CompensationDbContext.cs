using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Compensation.Infrastructure;

/// <summary>
/// Схема <c>comp</c> (ADR-0021): зарплатні діапазони, журнал їх імпорту й щомісячний знімок окладів. Діапазони й журнал імпорту аудитуються (суми з
/// <c>[Sensitive]</c> — лише назви полів); знімок окладів пишеться пакетом (<see cref="CompBulkWriter"/>) і в <c>audit.change_log</c> не потрапляє.
/// Рядки ФОП (бюджет і зведені нарахування) — теж пакетом і без журналу змін: факт заміни — у <c>payroll_import</c>.
/// Первинний ключ знімка починається з <c>month</c> (партиціювання за роком — за правилом RFC).
/// </summary>
public sealed class CompensationDbContext(DbContextOptions<CompensationDbContext> options) : HrmDbContext(options, "comp")
{
    public DbSet<SalaryRange> Ranges => Set<SalaryRange>();
    public DbSet<ImportRun> Imports => Set<ImportRun>();
    public DbSet<SalaryMonth> SalaryMonths => Set<SalaryMonth>();
    public DbSet<PayrollLine> PayrollLines => Set<PayrollLine>();
    public DbSet<PayrollImport> PayrollImports => Set<PayrollImport>();
    public DbSet<PayrollReport> PayrollReports => Set<PayrollReport>();

    public DbSet<RewardStatement> RewardStatements => Set<RewardStatement>();
    public DbSet<RewardLine> RewardLines => Set<RewardLine>();
    public DbSet<RewardImport> RewardImports => Set<RewardImport>();

    /// <summary>Одна чернетка звіту ФОП на (місяць, підприємство).</summary>
    public const string PayrollDraftIndex = "ux_payroll_report_draft";

    /// <summary>Частковий унікальний індекс чинних діапазонів: (джерело, посада чи грейд, підприємство, дата початку).</summary>
    public const string ActiveRangeIndex = "ux_salary_range_active";

    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.Entity is not (SalaryMonth or PayrollLine or RewardLine);

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SalaryRange>(b =>
        {
            b.ToTable("salary_range");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Grade).HasMaxLength(100);
            b.Property(x => x.Min).HasPrecision(12, 2);
            b.Property(x => x.Mid).HasPrecision(12, 2);
            b.Property(x => x.Max).HasPrecision(12, 2);
            b.HasIndex(x => new { x.PositionId, x.ValidFrom });
            b.HasIndex(x => x.ReplacedAt);
        });
        modelBuilder.Entity<ImportRun>(b =>
        {
            b.ToTable("import_run");
            b.Ignore(x => x.Applied);
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Warnings).HasColumnType("jsonb");
            b.Property(x => x.Errors).HasColumnType("jsonb");
            b.HasIndex(x => x.StartedAt);
        });
        modelBuilder.Entity<SalaryMonth>(b =>
        {
            b.ToTable("salary_month");
            b.HasKey(x => new { x.Month, x.EmploymentId });
            b.Property(x => x.Fte).HasPrecision(4, 2);
            b.Property(x => x.SalaryFullRate).HasPrecision(12, 2);
            b.Property(x => x.RangeMin).HasPrecision(12, 2);
            b.HasIndex(x => new { x.Month, x.DepartmentId });
            b.HasIndex(x => new { x.Month, x.PositionId, x.EnterpriseId });
        });
        modelBuilder.Entity<PayrollLine>(b =>
        {
            b.ToTable("payroll_line");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.Property(x => x.Article).HasMaxLength(16);
            b.Property(x => x.Amount).HasPrecision(16, 2);
            b.Property(x => x.Rate).HasPrecision(10, 2);
            b.HasIndex(x => new { x.Kind, x.Month, x.EnterpriseId, x.DepartmentId, x.PositionId, x.Article }).IsUnique().AreNullsDistinct(false);
        });
        modelBuilder.Entity<PayrollImport>(b =>
        {
            b.ToTable("payroll_import");
            b.Property(x => x.Adapter).HasMaxLength(16);
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Errors).HasColumnType("jsonb");
            b.HasIndex(x => x.StartedAt);
        });
        modelBuilder.Entity<RewardStatement>(b =>
        {
            b.ToTable("reward_statement");
            b.Ignore(x => x.Figures);
            b.Property(x => x.MonthlySalary).HasPrecision(12, 2);
            b.Property(x => x.SalaryTotal).HasPrecision(14, 2);
            b.Property(x => x.Parts).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            b.HasIndex(x => new { x.EmploymentId, x.Year }).IsUnique();
            b.HasIndex(x => x.PersonId);
        });
        modelBuilder.Entity<RewardLine>(b =>
        {
            b.ToTable("reward_line");
            b.Property(x => x.Article).HasMaxLength(16);
            b.Property(x => x.Name).HasMaxLength(RewardRowRules.MaxNameLength);
            b.Property(x => x.Amount).HasPrecision(12, 2);
            b.HasIndex(x => new { x.Year, x.EnterpriseId, x.PersonId, x.Article, x.Name }).IsUnique();
            b.HasIndex(x => new { x.PersonId, x.Year });
        });
        modelBuilder.Entity<RewardImport>(b =>
        {
            b.ToTable("reward_import");
            b.Property(x => x.Source).HasMaxLength(64);
            b.Property(x => x.Errors).HasColumnType("jsonb");
            b.HasIndex(x => x.StartedAt);
        });
        modelBuilder.Entity<PayrollReport>(b =>
        {
            b.ToTable("payroll_report");
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.AnalysisStatus).HasMaxLength(16);
            b.Property(x => x.Figures).HasColumnType("jsonb");
            b.Property(x => x.Analysis).HasColumnType("jsonb");
            b.Property(x => x.DataStamp).HasMaxLength(64);
            b.Property(x => x.Model).HasMaxLength(100);
            b.Property(x => x.Summary).HasMaxLength(PayrollReport.SummaryMax);
            b.HasIndex(x => new { x.Month, x.EnterpriseId }).IsUnique().HasFilter("status = 'draft'").HasDatabaseName(PayrollDraftIndex);
            b.HasIndex(x => new { x.EnterpriseId, x.Month });
        });
    }
}

public sealed class CompensationDbContextFactory : IDesignTimeDbContextFactory<CompensationDbContext>
{
    public CompensationDbContext CreateDbContext(string[] args) => new(DesignTime.Options<CompensationDbContext>("comp"));
}
