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

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Enterprise>(b =>
        {
            b.ToTable("enterprise");
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Edrpou).HasMaxLength(10);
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
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId);
            b.HasOne<StaffingUnit>().WithMany().HasForeignKey(x => x.StaffingUnitId);
            b.HasOne<Person>().WithMany().HasForeignKey(x => x.ManagerPersonId);
        });

        modelBuilder.Entity<ImportRun>(b =>
        {
            b.ToTable("import_run");
            b.Property(x => x.Source).HasMaxLength(200);
            b.HasIndex(x => x.FinishedAt);
        });

        foreach (var type in new[] { typeof(Enterprise), typeof(Department), typeof(Position), typeof(StaffingUnit), typeof(Person), typeof(Employment) })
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
