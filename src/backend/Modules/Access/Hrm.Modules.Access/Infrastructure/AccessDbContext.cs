using Hrm.Modules.Access.Domain;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hrm.Modules.Access.Infrastructure;

public sealed class AccessDbContext(DbContextOptions<AccessDbContext> options) : HrmDbContext(options, "access")
{
    public DbSet<AccessUser> Users => Set<AccessUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AccessUser>(b =>
        {
            b.ToTable("user");
            b.Property(x => x.KeycloakId).HasMaxLength(64);
            b.Property(x => x.Name).HasMaxLength(300);
            b.Property(x => x.Email).HasMaxLength(300);
            b.Property(x => x.DeactivatedByModule).HasMaxLength(50);
            b.Property(x => x.DeactivationRef).HasMaxLength(100);
            b.HasIndex(x => x.KeycloakId).IsUnique();
        });
        modelBuilder.Entity<Role>(b =>
        {
            b.ToTable("role");
            b.Property(x => x.Code).HasMaxLength(50);
            b.Property(x => x.Name).HasMaxLength(200);
            b.Property(x => x.ManagedBy).HasMaxLength(50);
            b.HasIndex(x => x.Code).IsUnique();
        });
        modelBuilder.Entity<RolePermission>(b =>
        {
            b.ToTable("role_permission");
            b.HasKey(x => new { x.RoleId, x.PermissionCode });
            b.Property(x => x.PermissionCode).HasMaxLength(100);
            b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId);
        });
        modelBuilder.Entity<RoleAssignment>(b =>
        {
            b.ToTable("role_assignment");
            b.Property(x => x.Scope)
                .HasConversion(v => v.ToString().ToLowerInvariant(), v => Enum.Parse<ScopeKind>(v, true))
                .HasMaxLength(16);
            b.HasOne<AccessUser>().WithMany().HasForeignKey(x => x.UserId);
            b.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId);
            b.HasIndex(x => x.UserId);
            b.HasIndex(x => new { x.UserId, x.RoleId, x.Scope, x.RootDepartmentId }).IsUnique().AreNullsDistinct(false);
        });
    }
}

public sealed class AccessDbContextFactory : IDesignTimeDbContextFactory<AccessDbContext>
{
    public AccessDbContext CreateDbContext(string[] args) => new(DesignTime.Options<AccessDbContext>("access"));
}
