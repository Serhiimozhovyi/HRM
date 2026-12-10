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
        modelBuilder.Entity<HrRequestFile>(b =>
        {
            b.ToTable("hr_request_file");
            b.Property(x => x.Kind).HasMaxLength(16);
            b.HasOne<HrRequest>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.RequestId, x.FileId }).IsUnique();
        });
    }
}

public sealed class HrAdminDbContextFactory : IDesignTimeDbContextFactory<HrAdminDbContext>
{
    public HrAdminDbContext CreateDbContext(string[] args) => new(DesignTime.Options<HrAdminDbContext>("hradmin"));
}
