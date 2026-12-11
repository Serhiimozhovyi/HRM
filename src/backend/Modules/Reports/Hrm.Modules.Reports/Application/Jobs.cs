using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Reports.Application;

internal static class ReportsGate
{
    /// <summary>Знімки й API HR-метрик працюють лише з тоглами <c>reports</c> і <c>reports.hr-metrics</c>.</summary>
    public static async Task<bool> IsOn(IFeatureToggles toggles, CancellationToken ct) =>
        await toggles.IsEnabled(ReportsFeatureKeys.Module, ct) && await toggles.IsEnabled(ReportsFeatureKeys.HrMetrics, ct);
}

/// <summary>Нічні джоби Reports: знімок (з тоглами) і ретенція (завжди: старі дані не мають жити довше строку і з вимкненим модулем).</summary>
internal sealed class ReportsJobs(
    ReportsDbContext db, SnapshotBuilder builder, SnapshotWriter writer, ReportsSettings settings, AlertEvaluator alerts, IFeatureToggles toggles, TimeProvider time,
    ILogger<ReportsJobs> log) : IReportsJobs
{
    public Task<int> RunAlerts(CancellationToken ct = default) => alerts.Run(ct);

    public async Task<int> RunSnapshot(CancellationToken ct = default)
    {
        // Завислі ручні перебудови закриваються й з вимкненим модулем: рядок building не має висіти вічно.
        await builder.FailStaleBuilding(ct);
        if (!await ReportsGate.IsOn(toggles, ct)) return 0;
        var result = await builder.Run(new SnapshotRequest(SnapshotScope.Nightly, SnapshotTriggers.Nightly), ct);
        return result.Busy ? -1 : result.Written.Count;
    }

    public async Task<int> RunRetention(CancellationToken ct = default)
    {
        var config = await settings.Read(ct);
        var current = SnapshotBuilder.MonthOf(builder.Today());
        var before = current.AddMonths(-(config.RetentionMonths - 1));
        var months = await writer.PurgeMonthsBefore(before, ct);

        // Журнал побудов: старші за 365 днів, крім останнього успішного рядка кожного збереженого місяця (це стан місяця), і всі рядки місяців поза ретенцією.
        var edge = time.GetUtcNow().AddDays(-ReportsSettingKeys.RunRetentionDays);
        var keep = (await db.Runs.AsNoTracking().Where(r => r.Month >= before && (r.Status == SnapshotStatuses.Open || r.Status == SnapshotStatuses.Closed))
                .Select(r => new { r.Id, r.Month, r.FinishedAt }).ToListAsync(ct))
            .GroupBy(r => r.Month).Select(g => g.OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id).First().Id).ToHashSet();
        // Рядків журналу — тисячі (місяць × ніч), тож вибірка цілком; видалення через EF (аудит видалення рядків журналу).
        var stale = (await db.Runs.Where(r => r.Month < before || r.StartedAt < edge).ToListAsync(ct)).Where(r => !keep.Contains(r.Id)).ToList();
        foreach (var chunk in stale.Chunk(500))
        {
            db.Runs.RemoveRange(chunk);
            await db.SaveChangesAsync(ct);
        }
        var removed = stale.Count;

        // Закриті алерти — 1095 днів від закриття (через EF: видалення аудитується).
        var alertEdge = time.GetUtcNow().AddDays(-ReportsSettingKeys.ClosedAlertRetentionDays);
        var oldAlerts = await db.Alerts.Where(a => a.Status == AlertStatuses.Closed && a.ClosedAt < alertEdge).ToListAsync(ct);
        foreach (var chunk in oldAlerts.Chunk(500))
        {
            db.Alerts.RemoveRange(chunk);
            await db.SaveChangesAsync(ct);
        }
        if (months + removed + oldAlerts.Count > 0)
            log.LogInformation("HR-метрики: ретенція — місяців {Months}, рядків журналу побудов {Runs}, закритих алертів {Alerts}", months, removed, oldAlerts.Count);
        return months + removed + oldAlerts.Count;
    }
}

/// <summary>
/// Імпорт Org (<c>org.imported</c>) → перебудова відкритих місяців. Триває інша побудова — пропуск (наступна ніч або наступний імпорт перебудує).
/// Ідемпотентно: повторна доставка лише перебудовує ті самі місяці.
/// </summary>
internal sealed class OrgImportedSnapshotHandler(ReportsDbContext db, SnapshotBuilder builder, IFeatureToggles toggles) : IIntegrationEventHandler<OrgImported>
{
    public async Task Handle(OrgImported integrationEvent, CancellationToken ct)
    {
        _ = db;
        if (!await ReportsGate.IsOn(toggles, ct)) return;
        await builder.Run(new SnapshotRequest(SnapshotScope.OpenMonths, SnapshotTriggers.OrgImported), ct);
    }
}

/// <summary>
/// Ручна перебудова (<c>reports.snapshot-rebuild-requested</c>). Замок зайнятий — виняток, диспетчер повторить доставку пізніше; рядок <c>building</c>, який уже
/// оброблено, повторно не будується.
/// </summary>
internal sealed class SnapshotRebuildHandler(ReportsDbContext db, SnapshotBuilder builder, IFeatureToggles toggles, TimeProvider time, ILogger<SnapshotRebuildHandler> log)
    : IIntegrationEventHandler<HrSnapshotRebuildRequested>
{
    public async Task Handle(HrSnapshotRebuildRequested integrationEvent, CancellationToken ct)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == integrationEvent.RunId, ct);
        if (run is null || run.Status != SnapshotStatuses.Building) return;
        if (!await ReportsGate.IsOn(toggles, ct))
        {
            run.Fail("feature_disabled", time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }
        SnapshotResult result;
        try
        {
            result = await builder.Run(new SnapshotRequest(SnapshotScope.Manual, SnapshotTriggers.Manual, run.Id), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Збій до побудови місяця (читання фактів): рядок не лишається «building» назавжди.
            log.LogError("Ручна перебудова знімка HR-метрик: збій ({Error})", ex.GetType().Name);
            db.ChangeTracker.Clear();
            var failed = await db.Runs.FirstAsync(r => r.Id == integrationEvent.RunId, CancellationToken.None);
            if (failed.Status == SnapshotStatuses.Building)
            {
                failed.Fail("build_failed", time.GetUtcNow());
                await db.SaveChangesAsync(CancellationToken.None);
            }
            return;
        }
        if (result.Busy)
            throw new AppException(HrMetricErrors.SnapshotRunning, "Триває інша побудова знімків.", StatusCodes.Status409Conflict);
    }
}
