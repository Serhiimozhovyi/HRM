using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Джоби HR Admin. Кожен запит — у власному DI-scope (збій одного не зупиняє решту; DbContext не ділиться між запитами).
/// <c>Sync</c> довершує збої між двома контекстами (ADR-0016): Start без запуску, Cancel запуску скасованого запиту, втрачений результат.
/// </summary>
internal sealed class HrRequestJobs(
    HrAdminDbContext db, IProcessEngine engine, IServiceScopeFactory scopes, IFeatureToggles toggles, ISettings settings, TimeProvider time,
    ILogger<HrRequestJobs> logger) : IHrRequestJobs
{
    private const int Batch = 100;

    public async Task<int> Sync(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return 0;
        var now = time.GetUtcNow();
        var done = 0;

        // 1. Надіслані без запуску (не раніше ніж за хвилину: хендлер надсилання міг ще не встигнути).
        var stale = now.AddMinutes(-1);
        var unstarted = await db.Requests.AsNoTracking()
            .Where(r => r.Status == HrRequestStatuses.Submitted && r.ProcessRunId == null && r.SubmittedAt < stale)
            .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in unstarted) done += await Each(id, (w, c) => w.StartOne(id, c), ct);

        // 2. Скасовані, чий запуск ще відкритий.
        var since = now.AddDays(-2);
        var cancelled = await db.Requests.AsNoTracking()
            .Where(r => r.Status == HrRequestStatuses.Cancelled && r.ProcessRunId != null && r.CancelledAt > since)
            .OrderBy(r => r.Id).Select(r => new { r.Id, RunId = r.ProcessRunId!.Value }).Take(Batch).ToListAsync(ct);
        if (cancelled.Count > 0)
        {
            var runs = (await engine.Get(cancelled.Select(c => c.RunId).ToList(), ct)).ToDictionary(x => x.RunId);
            foreach (var c in cancelled.Where(c => runs.TryGetValue(c.RunId, out var info) && info.Status is ProcessRunStatuses.Starting or ProcessRunStatuses.Running))
                done += await Each(c.Id, (w, ct2) => w.CancelOne(c.Id, ct2), ct);
        }

        // 3. Результат, що не дійшов подією, і зміна рушія.
        var open = await db.Requests.AsNoTracking()
            .Where(r => (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval) && r.ProcessRunId != null)
            .OrderBy(r => r.Id).Select(r => new { r.Id, RunId = r.ProcessRunId!.Value, r.Engine }).Take(Batch * 5).ToListAsync(ct);
        if (open.Count > 0)
        {
            var runs = (await engine.Get(open.Select(c => c.RunId).Distinct().ToList(), ct)).ToDictionary(x => x.RunId);
            foreach (var c in open)
                if (runs.TryGetValue(c.RunId, out var info) && (info.Status == ProcessRunStatuses.Completed || info.Engine != c.Engine))
                    done += await Each(c.Id, (w, ct2) => w.ReconcileOne(c.Id, ct2), ct);
        }
        return done;
    }

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return 0;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var done = 0;

        var overdue = await db.Requests.AsNoTracking()
            .Where(r => (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved)
                        && r.DueOn < today && !db.Events.Any(e => e.RequestId == r.Id && e.Kind == RequestEventKinds.Overdue))
            .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch * 5).ToListAsync(ct);
        foreach (var id in overdue) done += await Each(id, (w, c) => w.OverdueOne(id, c), ct);

        var draftCutoff = now.AddDays(-await settings.Get(HrAdminSettings.DraftRetentionDays, HrAdminSettings.DefaultDraftRetentionDays, ct));
        var drafts = await db.Requests.AsNoTracking()
            .Where(r => r.Status == HrRequestStatuses.Draft && (r.UpdatedAt ?? r.CreatedAt) < draftCutoff)
            .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in drafts) done += await Each(id, (w, c) => w.DeleteDraft(id, c), ct);

        var cutoff = now.AddDays(-await settings.Get(HrAdminSettings.RetentionDays, HrAdminSettings.DefaultRetentionDays, ct));
        var expired = await db.Requests.AsNoTracking()
            .Where(r => r.PurgedAt == null
                        && ((r.Status == HrRequestStatuses.Done && r.DoneAt < cutoff) || (r.Status == HrRequestStatuses.Rejected && r.DecidedAt < cutoff)
                            || (r.Status == HrRequestStatuses.Cancelled && r.CancelledAt < cutoff)))
            .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in expired) done += await Each(id, (w, c) => w.PurgeOne(id, c), ct);
        return done;
    }

    private async Task<int> Each(Guid id, Func<RequestJobWorker, CancellationToken, Task<bool>> action, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<RequestJobWorker>(), ct) ? 1 : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Запит {RequestId} не оброблено джобою ({ErrorType}); наступний запуск спробує знову", id, ex.GetType().Name);
            return 0;
        }
    }
}

/// <summary>Обробка одного запиту джобою (власний scope = власний <see cref="HrAdminDbContext"/>).</summary>
internal sealed class RequestJobWorker(
    HrAdminDbContext db, RequestWorkflow workflow, IProcessEngine engine, IFileStore files, TimeProvider time)
{
    public async Task<bool> StartOne(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || r.Status != HrRequestStatuses.Submitted || r.ProcessRunId is not null) return false;
        var type = await db.Types.AsNoTracking().FirstAsync(t => t.Code == r.TypeCode, ct);
        return await workflow.StartProcess(r, type, ct);
    }

    public async Task<bool> CancelOne(Guid id, CancellationToken ct)
    {
        var runId = await db.Requests.AsNoTracking().Where(x => x.Id == id && x.Status == HrRequestStatuses.Cancelled).Select(x => x.ProcessRunId).FirstOrDefaultAsync(ct);
        if (runId is null) return false;
        await engine.Cancel(runId.Value, ct);
        return true;
    }

    public async Task<bool> ReconcileOne(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r?.ProcessRunId is not { } runId || r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval)) return false;
        var info = (await engine.Get([runId], ct)).FirstOrDefault();
        if (info is null) return false;
        var type = await db.Types.AsNoTracking().FirstAsync(t => t.Code == r.TypeCode, ct);
        if (await workflow.Reconcile(r, type, info, ct)) return true;
        if (info.Engine == r.Engine || info.Status == ProcessRunStatuses.Completed) return false;
        // Рушій змінився (fallback на ручний режим): лише позначка в запиті й історії.
        var from = r.Engine;
        r.SetEngine(info.Engine);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.EngineChanged, null, null, null, time.GetUtcNow(), new { from, to = info.Engine }));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> OverdueOne(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !r.IsOpen) return false;
        if (await db.Events.AnyAsync(e => e.RequestId == id && e.Kind == RequestEventKinds.Overdue, ct)) return false;
        r.RaiseOverdue();
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Overdue, r.Status, r.Status, null, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DeleteDraft(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == HrRequestStatuses.Draft, ct);
        if (r is null) return false;
        var rows = await db.Files.Where(f => f.RequestId == id).ToListAsync(ct);
        db.Files.RemoveRange(rows);
        db.Events.RemoveRange(await db.Events.Where(e => e.RequestId == id).ToListAsync(ct));
        db.Comments.RemoveRange(await db.Comments.Where(c => c.RequestId == id).ToListAsync(ct));
        db.Requests.Remove(r);
        await db.SaveChangesAsync(ct);
        foreach (var f in rows) await files.Delete(f.FileId, ct);
        return true;
    }

    /// <summary>Ретенція: стирає зміст запиту, коментарі, файли й дані запуску; вид, підрозділ, дати, статуси й історія лишаються.</summary>
    public async Task<bool> PurgeOne(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || r.PurgedAt is not null || !r.IsClosed) return false;
        if (r.ProcessRunId is { } runId) await engine.Purge(runId, ct);
        var rows = await db.Files.Where(f => f.RequestId == id).ToListAsync(ct);
        db.Files.RemoveRange(rows);
        db.Comments.RemoveRange(await db.Comments.Where(c => c.RequestId == id).ToListAsync(ct));
        var now = time.GetUtcNow();
        r.Purge(now);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Purged, r.Status, r.Status, null, now));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
        foreach (var f in rows) await files.Delete(f.FileId, ct);
        return true;
    }
}
