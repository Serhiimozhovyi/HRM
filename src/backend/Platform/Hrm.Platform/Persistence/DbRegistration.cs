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

    /// <summary>Рядок підключення ролі-власника схем (hrm_migrator): його читає лише Hrm.Migrator (SDR-0001, п. 1).</summary>
    public const string MigratorConnectionStringName = "HrmMigrator";

    /// <summary>Деталі помилок Postgres (значення полів) потрапляють у виняток лише в Local.</summary>
    public static string WithErrorDetail(string connectionString, bool includeErrorDetail) =>
        new NpgsqlConnectionStringBuilder(connectionString) { IncludeErrorDetail = includeErrorDetail }.ConnectionString;

    public static void Configure(DbContextOptionsBuilder options, string connectionString, string schema) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", schema))
            .UseSnakeCaseNamingConvention();

    public static IServiceCollection AddHrmDbContext<TContext>(
        this IServiceCollection services, IConfiguration configuration, string schema)
        where TContext : HrmDbContext =>
        services.AddHrmDbContext<TContext>(configuration, schema, ConnectionStringName);

    /// <summary>
    /// Контекст з власним рядком підключення (напр. <c>HrmPsych</c> для ролі hrm_psych). У Hrm.Migrator
    /// (<see cref="MigratorHostMarker"/>) усі контексти, зокрема з власним рядком, працюють під рядком <c>HrmMigrator</c>:
    /// міграції виконує роль-власник схем.
    /// </summary>
    public static IServiceCollection AddHrmDbContext<TContext>(
        this IServiceCollection services, IConfiguration configuration, string schema, string connectionStringName)
        where TContext : HrmDbContext
    {
        services.TryAddHrmInterceptors();
        services.AddDbContext<TContext>((sp, o) =>
        {
            var name = sp.GetService<MigratorHostMarker>() is null ? connectionStringName : MigratorConnectionStringName;
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(name);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                // Власний рядок модуля (напр. HrmPsych) може бути не заданий: модуль тоді недоступний (503), а контекст не має
                // падати вже при створенні — сервіси модуля резолвляться під час прив'язки параметрів, раніше за фільтр 503.
                // Без рядка контекст кине лише при першому зверненні до БД.
                if (name == connectionStringName && name != ConnectionStringName)
                {
                    o.UseNpgsql(npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", schema)).UseSnakeCaseNamingConvention();
                    o.AddInterceptors(sp.GetRequiredService<HrmSaveChangesInterceptor>());
                    return;
                }
                throw new InvalidOperationException($"Не задано ConnectionStrings:{name}.");
            }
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

/// <summary>Реєструється лише в Hrm.Migrator: усі DbContext хоста підключаються рядком HrmMigrator.</summary>
public sealed class MigratorHostMarker;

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
