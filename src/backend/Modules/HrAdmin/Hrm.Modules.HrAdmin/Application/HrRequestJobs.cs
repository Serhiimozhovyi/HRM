using System.Runtime.CompilerServices;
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
/// Джоби HR Admin. Кожен запит — у власному DI-scope (збій одного не зупиняє решту; DbContext не ділиться між запитами). Вибірки йдуть сторінками
/// за номером запиту (keyset) до кінця, а не лише першою сторінкою: жоден запит не «застрягає» за першими сотнями.
/// <c>Sync</c> довершує збої між двома контекстами (ADR-0016): Start без запуску, Cancel запуску скасованого запиту (і запуску, створеного під час
/// скасування), втрачений результат, зміна рушія, виконавець, що взяв запит лише в Processes, передача погодженого звільнення в Onboarding.
/// </summary>
internal sealed class HrRequestJobs(
    HrAdminDbContext db, IProcessEngine engine, IServiceScopeFactory scopes, IFeatureToggles toggles, ISettings settings, RequestAvailability availability,
    IEnumerable<IDismissalCaseLookup> dismissalCases, IEnumerable<ITrainingIntakeLookup> trainingIntakes, TimeProvider time, ILogger<HrRequestJobs> logger) : IHrRequestJobs
{
    private const int Batch = 100;

    /// <summary>Скільки днів після скасування запиту sync перевіряє, що скасування запуску запитано (повтори в BPMS далі веде Processes).</summary>
    internal const int CancelLookbackDays = 30;

    /// <summary>Скільки днів шукати запуск, створений під час скасування (гонка триває секунди; запас — на простій джоби).</summary>
    internal const int OrphanLookbackDays = 7;

    public async Task<int> Sync(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return 0;
        var now = time.GetUtcNow();
        var done = 0;

        // 1. Надіслані без запуску (не раніше ніж за хвилину: хендлер надсилання міг ще не встигнути).
        var stale = now.AddMinutes(-1);
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.Status == HrRequestStatuses.Submitted && r.ProcessRunId == null && r.SubmittedAt < stale)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
            foreach (var row in page) done += await Each(row.Id, (w, c) => w.StartOne(row.Id, c), ct);

        // 2. Скасовані, чий запуск ще відкритий: скасування запуску (повтори BPMS з паузою й увагою адміністратора веде Processes).
        var since = now.AddDays(-CancelLookbackDays);
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.Status == HrRequestStatuses.Cancelled && r.ProcessRunId != null && r.CancelledAt > since)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number, r.ProcessRunId)).Take(Batch).ToListAsync(c), ct))
        {
            var runs = (await engine.Get(page.Select(c => c.RunId!.Value).ToList(), ct)).ToDictionary(x => x.RunId);
            foreach (var c in page.Where(c => runs.TryGetValue(c.RunId!.Value, out var info) && info.Status is ProcessRunStatuses.Starting or ProcessRunStatuses.Running))
                done += await Each(c.Id, (w, ct2) => w.CancelOne(c.Id, ct2), ct);
        }

        // 2a. Скасовані без запуску: запуск міг з'явитися під час скасування (гонка Start і Cancel) — знаходимо за кореляцією, прив'язуємо й скасовуємо.
        var orphanSince = now.AddDays(-OrphanLookbackDays);
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.Status == HrRequestStatuses.Cancelled && r.ProcessRunId == null && r.SubmittedAt != null
                                       && r.CancelledAt > orphanSince)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
        {
            var runs = await engine.FindByCorrelation(HrAdminProcess.SourceModule, page.Select(r => r.Id).ToList(), ct);
            foreach (var run in runs)
                done += await Each(run.CorrelationId, (w, c) => w.LinkCancelledRun(run.CorrelationId, run.RunId, run.Engine, c), ct);
        }

        // 3. Результат, що не дійшов подією, зміна рушія, виконавець, що взяв запит лише в Processes (збереження HR Admin не вдалося).
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval) && r.ProcessRunId != null)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number, r.ProcessRunId, r.Engine, r.HandlerUserId)).Take(Batch).ToListAsync(c), ct))
        {
            var runs = (await engine.Get(page.Select(c => c.RunId!.Value).Distinct().ToList(), ct)).ToDictionary(x => x.RunId);
            foreach (var c in page)
                if (runs.TryGetValue(c.RunId!.Value, out var info) && RequestJobWorker.NeedsReconcile(info, c.Engine, c.HandlerUserId))
                    done += await Each(c.Id, (w, ct2) => w.ReconcileOne(c.Id, ct2), ct);
        }

        // 4. Погоджене звільнення → справа в Onboarding. Без процесу звільнення чекаємо (подію не губимо), без реалізації порту — нічого.
        done += await Handover(now, ct);

        // 5. Погоджене навчання → запис у Development: повтор втраченої події; вимкнений тогл повертає запит кадровику.
        done += await TrainingHandover(now, ct);
        return done;
    }

    /// <summary>
    /// Передача погодженого навчання. Тогли ввімкнено: запису в Development немає — повтор події (до <see cref="RequestJobWorker.MaxHandoverRetries"/>),
    /// далі запит повертається кадровику (<c>handover_failed</c>). Тогли вимкнено: кадровику повертаються лише запити, які Development ще не обробив (запису немає,
    /// він <c>new</c> чи <c>returned</c>); запит із призначеним курсом лишається за Development — його закриє <c>development-sync</c>.
    /// </summary>
    private async Task<int> TrainingHandover(DateTimeOffset now, CancellationToken ct)
    {
        var done = 0;
        var on = await availability.DevelopmentOn(ct);
        var lookup = trainingIntakes.FirstOrDefault();
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.Status == HrRequestStatuses.Approved && r.Handover == RequestHandovers.Development && r.PurgedAt == null)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
        {
            var intakes = lookup is null ? new Dictionary<Guid, string>() : await lookup.Intakes(page.Select(r => r.Id).ToList(), ct);
            foreach (var row in page)
            {
                var intake = intakes.GetValueOrDefault(row.Id);
                if (!on)
                {
                    if (intake is null or TrainingIntakeStatuses.New or TrainingIntakeStatuses.Returned)
                        done += await Each(row.Id, (w, c) => w.ReturnTrainingHandover(row.Id, "toggle_off", c), ct);
                }
                else if (intake is null) done += await Each(row.Id, (w, c) => w.RetryTrainingHandover(row.Id, now, c), ct);
            }
        }
        return done;
    }

    private async Task<int> Handover(DateTimeOffset now, CancellationToken ct)
    {
        var lookup = dismissalCases.FirstOrDefault();
        if (lookup is null || !await availability.OffboardingOn(ct)) return 0;
        var types = await db.Types.AsNoTracking().Where(t => t.Fulfilment == RequestFulfilment.Offboarding).Select(t => t.Code).ToListAsync(ct);
        if (types.Count == 0) return 0;
        var done = 0;
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && types.Contains(r.TypeCode) && r.Status == HrRequestStatuses.Done && r.Outcome == HrRequestOutcomes.Approved
                                       && r.PurgedAt == null && !db.Events.Any(e => e.RequestId == r.Id && e.Kind == RequestEventKinds.HandedOver))
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
        {
            var withCase = (await lookup.WithCase(page.Select(r => r.Id).ToList(), ct)).ToHashSet();
            foreach (var row in page)
                done += await Each(row.Id, (w, c) => withCase.Contains(row.Id) ? w.ConfirmHandover(row.Id, c) : w.RetryHandover(row.Id, now, c), ct);
        }
        return done;
    }

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return 0;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var done = 0;
        // Запит, переданий у кадрову подію, прострочується як подія (hr-events-daily), поки ввімкнено тогли; вимкнули — він знову в кадровика, як до зрізу.
        var eventsOn = await availability.HrEventsOn(ct);
        var hrEvent = RequestHandovers.HrEvent;

        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after
                                       && (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved)
                                       && (r.Handover == null || (!eventsOn && r.Handover == hrEvent))
                                       && r.DueOn < today && !db.Events.Any(e => e.RequestId == r.Id && e.Kind == RequestEventKinds.Overdue))
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
            foreach (var row in page) done += await Each(row.Id, (w, c) => w.OverdueOne(row.Id, c), ct);

        var draftCutoff = now.AddDays(-await settings.Get(HrAdminSettings.DraftRetentionDays, HrAdminSettings.DefaultDraftRetentionDays, ct));
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.Status == HrRequestStatuses.Draft && (r.UpdatedAt ?? r.CreatedAt) < draftCutoff)
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
            foreach (var row in page) done += await Each(row.Id, (w, c) => w.DeleteDraft(row.Id, c), ct);

        var cutoff = now.AddDays(-await settings.Get(HrAdminSettings.RetentionDays, HrAdminSettings.DefaultRetentionDays, ct));
        await foreach (var page in Pages((after, c) => db.Requests.AsNoTracking()
                           .Where(r => r.Number > after && r.PurgedAt == null
                                       && ((r.Status == HrRequestStatuses.Done && r.DoneAt < cutoff) || (r.Status == HrRequestStatuses.Rejected && r.DecidedAt < cutoff)
                                           || (r.Status == HrRequestStatuses.Cancelled && r.CancelledAt < cutoff)))
                           .OrderBy(r => r.Number).Select(r => new Row(r.Id, r.Number)).Take(Batch).ToListAsync(c), ct))
            foreach (var row in page) done += await Each(row.Id, (w, c) => w.PurgeOne(row.Id, c), ct);
        return done;
    }

    private sealed record Row(Guid Id, long Number, Guid? RunId = null, string? Engine = null, Guid? HandlerUserId = null);

    /// <summary>Усі сторінки вибірки за номером запиту (keyset): наступна сторінка починається після останнього номера попередньої.</summary>
    private static async IAsyncEnumerable<List<Row>> Pages(Func<long, CancellationToken, Task<List<Row>>> page, [EnumeratorCancellation] CancellationToken ct)
    {
        long after = long.MinValue;
        while (true)
        {
            var rows = await page(after, ct);
            if (rows.Count == 0) yield break;
            yield return rows;
            if (rows.Count < Batch) yield break;
            after = rows[^1].Number;
        }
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

    /// <summary>Запуск, створений під час скасування запиту: прив'язка до запиту й скасування (далі — як звичайний скасований запит).</summary>
    public async Task<bool> LinkCancelledRun(Guid id, Guid runId, string engineName, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == HrRequestStatuses.Cancelled, ct);
        if (r is null) return false;
        if (r.LinkRun(runId, engineName))
        {
            db.Touch(r);
            await db.SaveChangesAsync(ct);
        }
        await engine.Cancel(runId, ct);
        return true;
    }

    /// <summary>Чи треба звірити запит із запуском: результат, рушій або виконавець (ручний рушій) розходяться.</summary>
    public static bool NeedsReconcile(ProcessRunInfo info, string? engineName, Guid? handler) =>
        info.Status == ProcessRunStatuses.Completed || info.Engine != engineName
        || (info.Engine == ProcessEngines.Manual && info.Status == ProcessRunStatuses.Running && info.AssigneeUserId is { } a && a != handler);

    public async Task<bool> ReconcileOne(Guid id, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r?.ProcessRunId is not { } runId || r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval)) return false;
        var info = (await engine.Get([runId], ct)).FirstOrDefault();
        if (info is null) return false;
        var type = await db.Types.AsNoTracking().FirstAsync(t => t.Code == r.TypeCode, ct);
        if (await workflow.Reconcile(r, type, info, ct)) return true;
        if (info.Status == ProcessRunStatuses.Completed) return false;
        var changed = false;
        if (info.Engine != r.Engine)
        {
            // Рушій змінився (fallback на ручний режим): лише позначка в запиті й історії.
            var from = r.Engine;
            r.SetEngine(info.Engine);
            db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.EngineChanged, null, null, null, time.GetUtcNow(), new { from, to = info.Engine }));
            changed = true;
        }
        // «Взяти в роботу» збереглося в Processes, а збереження HR Admin не вдалося (конфлікт): виконавець — той, хто взяв у запуску.
        if (info.Engine == ProcessEngines.Manual && info.AssigneeUserId is { } assignee && r.SyncHandler(assignee))
        {
            db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Claimed, r.Status, r.Status, assignee, info.ClaimedAt ?? time.GetUtcNow(), new { synced = true }));
            changed = true;
        }
        if (!changed) return false;
        db.Touch(r);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Onboarding підтвердив справу звільнення за запитом: позначка в історії, далі запит не перевіряється. Це облік, а не довершення збою, тож у
    /// лічильник джоби не йде (false).
    /// </summary>
    public async Task<bool> ConfirmHandover(Guid id, CancellationToken ct)
    {
        if (await db.Events.AnyAsync(e => e.RequestId == id && e.Kind == RequestEventKinds.HandedOver, ct)) return false;
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == HrRequestStatuses.Done, ct);
        if (r is null) return false;
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandedOver, r.Status, r.Status, null, time.GetUtcNow(), new { to = "offboarding" }));
        await db.SaveChangesAsync(ct);
        return false;
    }

    /// <summary>Пауза між повторами передачі звільнення: дати першій доставці (outbox) і попередньому повтору дійти.</summary>
    internal static readonly TimeSpan HandoverPause = TimeSpan.FromMinutes(30);

    /// <summary>Скільки разів повторювати передачу, поки процес звільнення ввімкнено (далі справу кадровик створює вручну).</summary>
    internal const int MaxHandoverRetries = 10;

    /// <summary>Справи за погодженим звільненням немає: повторна подія <c>dismissal-approved</c> (обробник Onboarding ідемпотентний за запитом).</summary>
    public async Task<bool> RetryHandover(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == HrRequestStatuses.Done, ct);
        if (r is null) return false;
        var retries = await db.Events.Where(e => e.RequestId == id && e.Kind == RequestEventKinds.HandoverRetry).Select(e => e.At).ToListAsync(ct);
        if (retries.Count >= MaxHandoverRetries) return false;
        var last = retries.Count > 0 ? retries.Max() : r.DoneAt ?? r.DecidedAt ?? r.CreatedAt;
        if (now - last < HandoverPause) return false;
        r.RaiseDismissalHandover();
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandoverRetry, r.Status, r.Status, null, now, new { attempt = retries.Count + 1 }));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Запису в Development немає: повтор події (пауза й межа — як у звільнення). Після <see cref="MaxHandoverRetries"/> повторів і ще однієї паузи запит
    /// повертається кадровику з подією <c>handover_failed</c>: подія не дійшла або Development не прийняв запит (напр., у запиті немає даних форми).
    /// </summary>
    public async Task<bool> RetryTrainingHandover(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.Status == HrRequestStatuses.Approved && x.Handover == RequestHandovers.Development, ct);
        if (r is null) return false;
        if (now - (r.HandoverAt ?? r.DecidedAt ?? r.CreatedAt) < HandoverPause) return false;
        if (r.HandoverAttempts >= MaxHandoverRetries) return await ReturnTrainingHandover(id, "handover_failed", ct);
        r.RetryTrainingHandover(now);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandoverRetry, r.Status, r.Status, null, now, new { attempt = r.HandoverAttempts, to = "development" }));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Запит знову видно кадровику (вхідна дія <c>hr-requests.fulfil</c>): тогли розвитку вимкнено (<c>handover_returned</c>, причина <c>toggle_off</c>) або
    /// передача не вдалася (<c>handover_failed</c>).
    /// </summary>
    public async Task<bool> ReturnTrainingHandover(Guid id, string reason, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return false;
        var attempts = r.HandoverAttempts;
        if (!r.ReturnHandover()) return false;
        var failed = reason == "handover_failed";
        db.Events.Add(new HrRequestEvent(r.Id, failed ? RequestEventKinds.HandoverFailed : RequestEventKinds.HandoverReturned, r.Status, r.Status, null, time.GetUtcNow(),
            failed ? (object)new { reason, attempts } : new { reason }));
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
