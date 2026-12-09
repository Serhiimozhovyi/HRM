using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Platform.Web;

public static class MigrationRunner
{
    private static readonly string[] ExtraSchemas = ["hangfire"];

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
    }
}
