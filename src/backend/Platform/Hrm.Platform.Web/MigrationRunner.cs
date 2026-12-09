using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Platform.Web;

public static class MigrationRunner
{
    /// <summary>Платформні схеми поза модулями каталогу (створює Мігратор): входять і в allow-list грантів hrm_app.</summary>
    public static IReadOnlyList<string> ExtraSchemas { get; } = ["hangfire"];

    /// <summary>Застосовує міграції всіх модулів у порядку каталогу. Помилка зупиняє процес.</summary>
    public static async Task Run(IServiceProvider services, CancellationToken ct = default)
    {
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger("Migrator");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            // Імена схем — лише константи модулів у коді, не користувацький ввід.
#pragma warning disable EF1002
            foreach (var schema in ModuleCatalog.All.Select(m => m.Schema).Concat(ExtraSchemas))
                await db.Database.ExecuteSqlRawAsync($"create schema if not exists \"{schema}\"", ct);
#pragma warning restore EF1002
        }

        foreach (var module in ModuleCatalog.All.Where(m => m.DbContextType is not null))
        {
            await using var scope = services.CreateAsyncScope();
            var context = (DbContext)scope.ServiceProvider.GetRequiredService(module.DbContextType!);
            log.LogInformation("Міграції {Module}", module.Name);
            await context.Database.MigrateAsync(ct);
        }

        foreach (var step in services.GetServices<IMigrationStep>())
        {
            log.LogInformation("Крок міграції {Name}", step.Name);
            await step.Run(services, ct);
        }

        // Гранти ролей хостів — щоразу, ідемпотентно (не лише в міграції, яка виконується один раз).
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            foreach (var grants in scope.ServiceProvider.GetServices<DatabaseGrants>())
            {
                log.LogInformation("Гранти {Name}", grants.Name);
#pragma warning disable EF1002 // Скрипт — константа модуля в коді, без користувацького вводу.
                await db.Database.ExecuteSqlRawAsync(grants.Sql, ct);
#pragma warning restore EF1002
            }
        }

        await VerifyRoleMatrix(services, log, ct);
    }

    /// <summary>
    /// Матриця ролей після грантів (SDR-0001, п. 1; ADR-0014): hrm_app без прав в ізольованих схемах, роль модуля — лише у своїй,
    /// жодна не власник/superuser/BYPASSRLS. Порушення поза Local зупиняють деплой (виняток), у Local — помилка в журналі.
    /// </summary>
    public static async Task VerifyRoleMatrix(IServiceProvider services, ILogger log, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var isolated = scope.ServiceProvider.GetServices<IsolatedSchemaRole>().ToList();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        var opened = connection.State != System.Data.ConnectionState.Open;
        if (opened) await connection.OpenAsync(ct);
        try
        {
            var problems = await RoleMatrix.VerifyAll(connection, isolated, ct);
            if (problems.Count == 0) { log.LogInformation("Матрицю ролей БД перевірено"); return; }
            foreach (var problem in problems) log.LogError("Матриця ролей: {Problem}", problem);
            if (scope.ServiceProvider.GetService<IHostEnvironment>()?.IsEnvironment("Local") != true)
                throw new InvalidOperationException("Матрицю ролей БД порушено: " + string.Join(" ", problems));
        }
        finally
        {
            if (opened) await connection.CloseAsync();
        }
    }
}
