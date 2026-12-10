using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Org.Application.Absences;

/// <summary>Задачі Worker: синхронізація через порт (адаптер з <c>Org:Absences:Adapter</c>) і ретенція відсутностей.</summary>
internal sealed class AbsenceJobs(
    OrgDbContext db, AbsenceBatchApplier applier, IEnumerable<IAbsenceSource> sources, IConfiguration configuration, IHostEnvironment environment,
    ISettings settings, TimeProvider time, ICurrentUser user, ICorrelation correlation, ILogger<AbsenceJobs> logger) : IAbsenceJobs
{
    private const int PurgeBatch = 1000;

    public async Task<AbsenceSyncResult> Sync(CancellationToken ct = default)
    {
        var adapterName = configuration["Org:Absences:Adapter"]?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(adapterName)) return Skipped("adapter-not-configured");
        // Захист у глибину: перевірка старту вже заборонила заглушку поза Local/CI/Testing, але джобу можна викликати й напряму.
        AbsenceAdapters.Validate(adapterName, environment.EnvironmentName, syncEnabled: true, AbsenceAdapters.AllowStubFlag(configuration));
        var adapter = sources.FirstOrDefault(s => s.Name == adapterName) ?? throw new InvalidOperationException($"Адаптер відсутностей «{adapterName}» не зареєстровано.");

        var today = Kyiv.Today(time);
        var back = Math.Clamp(await settings.Get(OrgAbsenceSettings.WindowBackDays, OrgAbsenceSettings.DefaultWindowBackDays, ct), 0, 366);
        var forward = Math.Clamp(await settings.Get(OrgAbsenceSettings.WindowForwardDays, OrgAbsenceSettings.DefaultWindowForwardDays, ct), 0, 731);
        var startedAt = time.GetUtcNow();
        try
        {
            var batch = await adapter.Fetch(today.AddDays(-back), today.AddDays(forward), ct);
            var report = await applier.Apply(adapter.Source, batch, ct: ct);
            return new AbsenceSyncResult(true, report.Created, report.Updated, report.Deleted, report.Failed, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Дані лишаються попередніми; невдалий запуск видно в import_run (без часу завершення, давність не оновлює).
            logger.LogError(ex, "Синхронізація відсутностей через адаптер {Adapter} не вдалася", adapterName);
            db.ChangeTracker.Clear();
            db.ImportRuns.Add(ImportRun.AdapterFailed(Guid.CreateVersion7(), adapter.Source, ImportRun.Datasets.Absences, startedAt));
            await db.SaveChangesAsync(ct);
            return new AbsenceSyncResult(false, 0, 0, 0, 1, "adapter-failed");
        }
    }

    public async Task<int> PurgeExpired(CancellationToken ct = default)
    {
        var months = Math.Clamp(await settings.Get(OrgAbsenceSettings.RetentionMonths, OrgAbsenceSettings.DefaultRetentionMonths, ct), 1, 240);
        var cutoff = Kyiv.Today(time).AddMonths(-months);
        var total = 0;
        while (true)
        {
            db.ChangeTracker.Clear();
            var batch = await db.Absences.Where(a => a.EndDate < cutoff).OrderBy(a => a.Id).Take(PurgeBatch).ToListAsync(ct);
            if (batch.Count == 0) break;
            db.Absences.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            total += batch.Count;
        }
        if (total > 0)
        {
            db.ChangeTracker.Clear();
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(),
                Module = db.Schema,
                EntityType = "AbsenceRetention",
                EntityId = Guid.CreateVersion7(),
                Action = "purge",
                Changes = JsonSerializer.Serialize(new { Deleted = total, Before = cutoff.ToString("yyyy-MM-dd") }),
                UserId = user.UserId?.ToString() ?? "system",
                OccurredAt = time.GetUtcNow(),
                CorrelationId = correlation.Id
            });
            await db.SaveChangesAsync(ct);
        }
        return total;
    }

    private static AbsenceSyncResult Skipped(string reason) => new(false, 0, 0, 0, 0, reason);
}

/// <summary>
/// Перевірка старту (Web і Worker): заглушка відсутностей дозволена лише в Local/CI/Testing і з <c>Org:Absences:AllowStub=true</c>, <c>onec</c>
/// поки не реалізовано. Застосунок не стартує з такою конфігурацією — вигадані дані не потраплять на PredProd/Prod. Помилка конфігурації
/// зупиняє хост; недоступна БД (для читання тоглу <c>org.absence-sync</c> при <c>onec</c>) — ні: хост стартує, помилка пишеться в журнал, а
/// перевірку повторює кожен запуск джоби (<see cref="AbsenceJobs.Sync"/> викликає її сам).
/// </summary>
public sealed class AbsenceAdapterStartupCheck(
    IConfiguration configuration, IHostEnvironment environment, IServiceProvider services, ILogger<AbsenceAdapterStartupCheck>? logger = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var adapter = configuration["Org:Absences:Adapter"];
        var syncEnabled = false;
        if (string.Equals(adapter?.Trim(), AbsenceAdapters.OneC, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                syncEnabled = await scope.ServiceProvider.GetRequiredService<IFeatureToggles>().IsEnabled(OrgModule.AbsenceSyncFeature.Key, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // БД недоступна під час старту: не валимо хост, перевірка повториться на запуску джоби.
                logger?.LogError(ex, "Не вдалося прочитати тогол {Toggle} під час старту: перевірку адаптера відсутностей «onec» відкладено до запуску джоби",
                    OrgModule.AbsenceSyncFeature.Key);
                return;
            }
        }
        AbsenceAdapters.Validate(adapter, environment.EnvironmentName, syncEnabled, AbsenceAdapters.AllowStubFlag(configuration));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
