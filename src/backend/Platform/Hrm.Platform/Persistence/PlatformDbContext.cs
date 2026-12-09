using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Platform.Persistence;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : HrmDbContext(options, "platform")
{
    protected override bool OwnsPlatformTables => true;
    protected override void ConfigureModule(ModelBuilder modelBuilder) { }
}

public sealed class PlatformDbContextFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args) =>
        new(DesignTime.Options<PlatformDbContext>("platform"));
}
