using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Compensation.Infrastructure;

/// <summary>
/// Схема <c>comp</c> (ADR-0021): зарплатні діапазони, журнал їх імпорту й щомісячний знімок окладів. Діапазони й журнал імпорту аудитуються (суми з
/// <c>[Sensitive]</c> — лише назви полів); знімок окладів пишеться пакетом (<see cref="CompBulkWriter"/>) і в <c>audit.change_log</c> не потрапляє.
/// Первинний ключ знімка починається з <c>month</c> (партиціювання за роком — за правилом RFC).
/// </summary>
public sealed class CompensationDbContext(DbContextOptions<CompensationDbContext> options) : HrmDbContext(options, "comp")
{
    public DbSet<SalaryRange> Ranges => Set<SalaryRange>();
    public DbSet<ImportRun> Imports => Set<ImportRun>();
    public DbSet<SalaryMonth> SalaryMonths => Set<SalaryMonth>();

    /// <summary>Частковий унікальний індекс чинних діапазонів: (джерело, посада чи грейд, підприємство, дата початку).</summary>
    public const string ActiveRangeIndex = "ux_salary_range_active";

    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) => entry.Entity is not SalaryMonth;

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
    }
}

public sealed class CompensationDbContextFactory : IDesignTimeDbContextFactory<CompensationDbContext>
{
    public CompensationDbContext CreateDbContext(string[] args) => new(DesignTime.Options<CompensationDbContext>("comp"));
}
