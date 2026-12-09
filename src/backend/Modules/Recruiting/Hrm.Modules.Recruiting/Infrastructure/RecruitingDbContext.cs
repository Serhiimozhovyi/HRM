using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Recruiting.Infrastructure;

public sealed class RecruitingDbContext(DbContextOptions<RecruitingDbContext> options) : HrmDbContext(options, "recruit")
{
    public DbSet<Requisition> Requisitions => Set<Requisition>();
    public DbSet<Vacancy> Vacancies => Set<Vacancy>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Requisition>(b =>
        {
            b.ToTable("requisition");
            b.Property(x => x.Status).HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.PositionName).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.ManagerName).HasMaxLength(300);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.Property(x => x.FieldsJson).HasColumnName("fields").HasColumnType("jsonb");
            b.Property(x => x.DecisionComment).HasMaxLength(2000);
            b.HasIndex(x => x.DepartmentId);
        });
        modelBuilder.Entity<Vacancy>(b =>
        {
            b.ToTable("vacancy");
            b.Property(x => x.Title).HasMaxLength(300);
            b.Property(x => x.DepartmentName).HasMaxLength(300);
            b.Property(x => x.Salary).HasPrecision(12, 2);
            b.Property(x => x.Status).HasMaxLength(16);
            b.HasOne<Requisition>().WithMany().HasForeignKey(x => x.RequisitionId);
            b.HasIndex(x => x.RequisitionId).IsUnique();
            b.HasIndex(x => x.DepartmentId);
        });
    }
}

public sealed class RecruitingDbContextFactory : IDesignTimeDbContextFactory<RecruitingDbContext>
{
    public RecruitingDbContext CreateDbContext(string[] args) => new(DesignTime.Options<RecruitingDbContext>("recruit"));
}
