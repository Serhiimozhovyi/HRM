using Hrm.Modules.Settings.Domain;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Settings.Infrastructure;

public sealed class SettingsDbContext(DbContextOptions<SettingsDbContext> options) : HrmDbContext(options, "settings")
{
    public DbSet<FeatureToggle> FeatureToggles => Set<FeatureToggle>();
    public DbSet<Setting> Settings => Set<Setting>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FeatureToggle>(b =>
        {
            b.ToTable("feature_toggle");
            b.Property(x => x.Key).HasMaxLength(100);
            b.Property(x => x.Ticket).HasMaxLength(50);
            b.Property(x => x.Title).HasMaxLength(200);
            b.Property(x => x.Purpose).HasMaxLength(1000);
            b.HasIndex(x => x.Key).IsUnique();
        });
        modelBuilder.Entity<Setting>(b =>
        {
            b.ToTable("setting");
            b.Property(x => x.Key).HasMaxLength(100);
            b.HasIndex(x => x.Key).IsUnique();
        });
    }
}

public sealed class SettingsDbContextFactory : IDesignTimeDbContextFactory<SettingsDbContext>
{
    public SettingsDbContext CreateDbContext(string[] args) => new(DesignTime.Options<SettingsDbContext>("settings"));
}
