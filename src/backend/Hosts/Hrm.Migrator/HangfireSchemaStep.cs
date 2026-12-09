using Hangfire.PostgreSql;
using Hangfire.PostgreSql.Factories;
using Npgsql;
using Hrm.Platform.Persistence;
using Microsoft.Extensions.Hosting;

namespace Hrm.Migrator;

/// <summary>
/// Установлює схему Hangfire від імені власника (hrm_migrator): Hrm.Worker працює роллю hrm_app без права CREATE на БД й схему
/// (<c>PrepareSchemaIfNecessary = false</c>), тож таблиці Hangfire створює Migrator, а <c>AppRoleGrants</c> видає hrm_app DML на них.
/// </summary>
internal sealed class HangfireSchemaStep : IMigrationStep
{
    public const string Schema = "hangfire";
    public string Name => "hangfire";

    public async Task Run(IServiceProvider services, CancellationToken ct)
    {
        var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString(DbRegistration.MigratorConnectionStringName)!;
        var options = new PostgreSqlStorageOptions { SchemaName = Schema, PrepareSchemaIfNecessary = true };
        // Конструктор сховища створює схему й таблиці, якщо їх немає.
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        _ = new PostgreSqlStorage(new ExistingNpgsqlConnectionFactory(connection, options), options);
    }
}
