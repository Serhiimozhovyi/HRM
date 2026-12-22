using Hrm.Modules.Org.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Org.Infrastructure;

public sealed class OrgDbContext(DbContextOptions<OrgDbContext> options) : HrmDbContext(options, "org")
{
    public DbSet<Enterprise> Enterprises => Set<Enterprise>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<StaffingUnit> StaffingUnits => Set<StaffingUnit>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<Employment> Employments => Set<Employment>();
    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();
    public DbSet<Absence> Absences => Set<Absence>();
    public DbSet<VacationBalance> VacationBalances => Set<VacationBalance>();
    public DbSet<EmploymentTerm> EmploymentTerms => Set<EmploymentTerm>();
    public DbSet<ImportRejection> ImportRejections => Set<ImportRejection>();
    public DbSet<OvertimeMonth> OvertimeMonths => Set<OvertimeMonth>();
    public DbSet<OvertimeImport> OvertimeImports => Set<OvertimeImport>();

    /// <summary>
    /// Відсутності й залишки замінюються пакетами (до 100 тис. рядків) і стосуються здоров'я (лікарняні): рядкового журналу змін
    /// немає, підсумок імпорту (кількості, помилки без даних) пише <c>AbsenceBatchApplier</c>. Строкові умови й відмови імпорту (без сум і
    /// значень полів) теж оновлюються пакетом файлу оргструктури: їхній підсумок — у звіті й журналі імпорту, а не в <c>change_log</c>.
    /// </summary>
    public override bool ShouldAudit(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) =>
        entry.Entity is not (Absence or VacationBalance or EmploymentTerm or ImportRejection or OvertimeMonth);

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Enterprise>(b =>
        {
            b.ToTable("enterprise");
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Edrpou).HasMaxLength(10);
            b.Property(x => x.Segment).HasMaxLength(64);
            b.Property(x => x.Cluster).HasMaxLength(100);
            b.Property(x => x.ClusterSource).HasMaxLength(8);
        });
        modelBuilder.Entity<Department>(b =>
        {
            b.ToTable("department");
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Path).HasColumnType("text");
            b.HasIndex(x => x.Path);
            b.HasOne<Enterprise>().WithMany().HasForeignKey(x => x.EnterpriseId);
            b.HasOne<Department>().WithMany().HasForeignKey(x => x.ParentId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.HeadPersonId);
        });
        modelBuilder.Entity<Position>(b =>
        {
            b.ToTable("position");
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Category).HasMaxLength(100);
            b.Property(x => x.Function).HasMaxLength(64);
            b.Property(x => x.CategorySource).HasMaxLength(8);
            b.Property(x => x.FunctionName).HasMaxLength(200);
            b.Property(x => x.Grade).HasMaxLength(32);
        });
        modelBuilder.Entity<StaffingUnit>(b =>
        {
            b.ToTable("staffing_unit");
            b.Property(x => x.Rate).HasPrecision(6, 2);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId);
            b.HasOne<Position>().WithMany().HasForeignKey(x => x.PositionId);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<Person>(b =>
        {
            b.ToTable("person");
            b.Property(x => x.LastName).HasMaxLength(100);
            b.Property(x => x.FirstName).HasMaxLength(100);
            b.Property(x => x.MiddleName).HasMaxLength(100);
            b.Property(x => x.Email).HasMaxLength(300);
            b.Property(x => x.TaxId).HasMaxLength(12);
            b.Property(x => x.TaxIdHash).HasMaxLength(64);
            // Одна фізособа — один РНОКПП: повторне створення «майбутнього працівника» знаходить наявного за хешем.
            b.HasIndex(x => x.TaxIdHash).IsUnique().HasFilter("tax_id_hash is not null").HasDatabaseName("ux_person_tax_id_hash");
            b.Ignore(x => x.FullName);
        });
        modelBuilder.Entity<Employment>(b =>
        {
            b.ToTable("employment");
            b.Property(x => x.Fte).HasPrecision(4, 2);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.Property(x => x.EmploymentType).HasMaxLength(32);
            b.Property(x => x.ExitBasis).HasMaxLength(32);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
            b.HasOne<StaffingUnit>().WithMany().HasForeignKey(x => x.StaffingUnitId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.ManagerPersonId);
        });

        modelBuilder.Entity<Absence>(b =>
        {
            b.ToTable("absence");
            b.Property(x => x.Kind).HasMaxLength(20);
            b.HasOne<Employment>().WithMany().HasForeignKey(x => x.EmploymentId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
            b.HasIndex(x => x.EmploymentId);
            b.HasIndex(x => new { x.StartDate, x.EndDate });
        });
        modelBuilder.Entity<VacationBalance>(b =>
        {
            b.ToTable("vacation_balance");
            b.Property(x => x.Id).HasColumnName("employment_id");
            b.Ignore(x => x.EmploymentId);
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.AnnualDaysLeft).HasPrecision(6, 2);
            b.HasOne<Employment>().WithOne().HasForeignKey<VacationBalance>(x => x.Id);
            b.HasIndex(x => x.Source);
        });

        modelBuilder.Entity<EmploymentTerm>(b =>
        {
            b.ToTable("employment_term");
            b.Property(x => x.Kind).HasMaxLength(32);
            b.HasOne<Employment>().WithMany().HasForeignKey(x => x.EmploymentId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
            b.HasIndex(x => x.EmploymentId);
            b.HasIndex(x => x.EndDate);
        });
        modelBuilder.Entity<ImportRejection>(b =>
        {
            b.ToTable("import_rejection");
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.Dataset).HasMaxLength(20);
            b.Property(x => x.Sheet).HasMaxLength(40);
            b.Property(x => x.ExtRef).HasMaxLength(100);
            b.Property(x => x.StaffingUnitExtRef).HasMaxLength(100);
            b.Property(x => x.Code).HasMaxLength(32);
            b.HasIndex(x => new { x.Source, x.Dataset });
        });

        modelBuilder.Entity<OvertimeMonth>(b =>
        {
            b.ToTable("overtime_month");
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.Hours).HasPrecision(6, 2);
            b.HasOne<Employment>().WithMany().HasForeignKey(x => x.EmploymentId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
            b.HasIndex(x => new { x.EmploymentId, x.Month }).IsUnique();
            b.HasIndex(x => x.Month);
        });
        modelBuilder.Entity<OvertimeImport>(b =>
        {
            b.ToTable("overtime_import");
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.Errors).HasColumnType("jsonb");
            b.HasIndex(x => x.StartedAt);
        });

        modelBuilder.Entity<ImportRun>(b =>
        {
            b.ToTable("import_run");
            b.Property(x => x.Source).HasMaxLength(200);
            b.Property(x => x.Dataset).HasMaxLength(20).HasDefaultValue(ImportRun.Datasets.Structure);
            b.HasIndex(x => x.FinishedAt);
        });

        foreach (var type in new[] { typeof(Enterprise), typeof(Department), typeof(Position), typeof(StaffingUnit), typeof(Person), typeof(Employment), typeof(Absence), typeof(EmploymentTerm) })
        {
            var b = modelBuilder.Entity(type);
            b.Property(nameof(ExternalEntity.Source)).HasMaxLength(200);
            b.Property(nameof(ExternalEntity.ExtRef)).HasMaxLength(100);
            b.HasIndex(nameof(ExternalEntity.Source), nameof(ExternalEntity.ExtRef)).IsUnique();
        }
    }
}

public sealed class OrgDbContextFactory : IDesignTimeDbContextFactory<OrgDbContext>
{
    public OrgDbContext CreateDbContext(string[] args) => new(DesignTime.Options<OrgDbContext>("org"));
}
