using Hrm.Modules.Files.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Files.Infrastructure;

public sealed class FilesDbContext(DbContextOptions<FilesDbContext> options) : HrmDbContext(options, "files")
{
    public DbSet<FileRecord> Files => Set<FileRecord>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FileRecord>(b =>
        {
            b.ToTable("file");
            b.Property(x => x.OwnerModule).HasMaxLength(50);
            b.Property(x => x.OwnerType).HasMaxLength(50);
            b.Property(x => x.Name).HasMaxLength(255);
            b.Property(x => x.ContentType).HasMaxLength(150);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.StorageKey).HasMaxLength(300);
            b.Property(x => x.ScanStatus).HasMaxLength(16);
            b.HasIndex(x => new { x.OwnerModule, x.OwnerType, x.OwnerId });
            b.HasIndex(x => x.StorageKey).IsUnique();
        });
    }
}

public sealed class FilesDbContextFactory : IDesignTimeDbContextFactory<FilesDbContext>
{
    public FilesDbContext CreateDbContext(string[] args) => new(DesignTime.Options<FilesDbContext>("files"));
}
