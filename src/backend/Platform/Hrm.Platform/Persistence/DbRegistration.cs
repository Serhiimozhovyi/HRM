using Microsoft.EntityFrameworkCore;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Hrm.Platform.Persistence;

public static class DbRegistration
{
    public const string ConnectionStringName = "Hrm";

    /// <summary>Деталі помилок Postgres (значення полів) потрапляють у виняток лише в Local.</summary>
    public static string WithErrorDetail(string connectionString, bool includeErrorDetail) =>
        new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = includeErrorDetail }.ConnectionString;

    public static void Configure(DbContextOptionsBuilder options, string connectionString, string schema) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", schema))
            .UseSnakeCaseNamingConvention();

    public static IServiceCollection AddHrmDbContext<TContext>(
        this IServiceCollection services, IConfiguration configuration, string schema)
        where TContext : HrmDbContext
    {
        services.TryAddHrmInterceptors();
        services.AddDbContext<TContext>((sp, o) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Не задано ConnectionStrings:{ConnectionStringName}.");
            var local = sp.GetService<IHostEnvironment>()?.IsEnvironment("Local") == true;
            Configure(o, WithErrorDetail(connectionString, local), schema);
            o.AddInterceptors(sp.GetRequiredService<HrmSaveChangesInterceptor>());
        });
        return services;
    }

    private static void TryAddHrmInterceptors(this IServiceCollection services)
    {
        services.TryAddScoped<IdempotencyScope>();
        services.AddScoped<HrmSaveChangesInterceptor>();
    }
}

/// <summary>Для фабрик design-time (dotnet ef): без інтерцепторів і реального підключення.</summary>
public static class DesignTime
{
    public static DbContextOptions<T> Options<T>(string schema) where T : DbContext
    {
        var builder = new DbContextOptionsBuilder<T>();
        Configure(builder, schema);
        return builder.Options;
    }

    private static void Configure(DbContextOptionsBuilder builder, string schema) =>
        DbRegistration.Configure(builder, "Host=localhost;Database=hrm_design;Username=postgres", schema);
}
