using Hrm.Platform.Idempotency;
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

    /// <summary>Ключі ідемпотентності POST (ADR-0019). Технічна таблиця: не <c>Entity</c>, в аудит не потрапляє.</summary>
    public DbSet<IdempotencyKey> IdempotencyKeys => Set<IdempotencyKey>();

    protected override void ConfigureModule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys", "platform");
        modelBuilder.Entity<IdempotencyKey>(b =>
        {
            b.ToTable("idempotency_key", "platform");
            b.HasKey(x => x.Id);
            b.Property(x => x.Actor).HasMaxLength(100);
            b.Property(x => x.Key).HasMaxLength(64);
            b.Property(x => x.Operation).HasMaxLength(200);
            b.Property(x => x.RequestHash).HasMaxLength(64);
            b.Property(x => x.Status).HasMaxLength(16);
            b.Property(x => x.Location).HasMaxLength(500);
            b.HasIndex(x => new { x.Actor, x.Key }).IsUnique().HasDatabaseName("ux_idempotency_key_actor_key");
            b.HasIndex(x => x.ExpiresAt).HasDatabaseName("ix_idempotency_key_expires_at");
        });
    }
}

public sealed class PlatformDbContextFactory : IDesignTimeDbContextFactory<PlatformDbContext>
{
    public PlatformDbContext CreateDbContext(string[] args) =>
        new(DesignTime.Options<PlatformDbContext>("platform"));
}
