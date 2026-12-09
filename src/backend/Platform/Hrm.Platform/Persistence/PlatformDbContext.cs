using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Platform.Persistence;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options)
    : HrmDbContext(options, "platform"), IDataProtectionKeyContext
{
    protected override bool OwnsPlatformTables => true;

    /// <summary>Ключі Data Protection (cookie-сесія, antiforgery) спільні для всіх екземплярів BFF.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void ConfigureModule(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys", "platform");
}

public sealed class PlatformDbContextFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args) =>
        new(DesignTime.Options<PlatformDbContext>("platform"));
}
