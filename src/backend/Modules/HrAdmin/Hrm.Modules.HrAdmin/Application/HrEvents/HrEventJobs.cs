using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// <c>hr-events-daily</c> (07:20 за Києвом): прострочені активні кроки — подія <c>hr-events.step-overdue</c> раз на крок і активацію (не для
/// подій наздоганяння), прострочений <c>confirm</c> — <c>mismatch_code = not_found_after_days</c>. Кожен крок — у власному DI-scope, вибірка
/// сторінками за keyset, підсумок — рядок <c>check_run</c>. Тогл <c>hr-events</c> вимкнено — нічого.
/// </summary>
internal sealed class HrEventJobs(
    HrAdminDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, TimeProvider time, ILogger<HrEventJobs> logger) : IHrEventJobs
{
    private const int Batch = 200;

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct)) return 0;
        var today = Kyiv.Today(time);
        var run = new CheckRun(CheckJobs.HrEventsDaily, time.GetUtcNow(), false);
        int found = 0, done = 0, failed = 0;
        string? error = null;
        var current = HrEventStepStatuses.Current.ToList();
        var live = HrEventStatuses.Live.ToList();
        try
        {
            var after = Guid.Empty;
            while (true)
            {
                var page = await db.HrEventSteps.AsNoTracking()
                    .Where(s => s.Id.CompareTo(after) > 0 && current.Contains(s.Status) && s.DueOn < today && s.OverdueNotifiedOn == null
                                && db.HrEvents.Any(e => e.Id == s.EventId && live.Contains(e.Status)))
                    .OrderBy(s => s.Id).Select(s => s.Id).Take(Batch).ToListAsync(ct);
                foreach (var stepId in page)
                {
                    found++;
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().Overdue(stepId, today, ct)) done++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        logger.LogWarning("Крок кадрової події {StepId} не оброблено ({ErrorType}); наступний запуск спробує знову", stepId, ex.GetType().Name);
                    }
                }
                if (page.Count < Batch) break;
                after = page[^1];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "job_failed";
            logger.LogError("Джоба hr-events-daily не завершилась ({ErrorType})", ex.GetType().Name);
        }
        run.Finish(time.GetUtcNow(), found, done, 0, failed, error ?? (failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return done;
    }

    private const string SyncLockKey = "hradmin.hr-events-sync";

    public async Task<int> Sync(CancellationToken ct = default) => await TrySync(false, ct) ?? 0;

    /// <summary>
    /// <c>hr-events-sync</c> під session-level advisory lock (джоба й «Оновити зараз» взаємовиключні); <c>null</c> — блокування тримає інший запуск.
    /// Фази: <c>requests</c> (PR 2, тогл <c>hr-events.requests</c>); <c>adapters</c> і <c>feed</c> додадуть PR 3–4. Підсумок — рядок <c>check_run</c>.
    /// </summary>
    public async Task<int?> TrySync(bool manual, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct)) return 0;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var locked = await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock(hashtext({SyncLockKey})) as \"Value\"").SingleAsync(ct);
            if (!locked) return null;
            try { return await RunSync(manual, ct); }
            finally { await db.Database.SqlQuery<bool>($"select pg_advisory_unlock(hashtext({SyncLockKey})) as \"Value\"").SingleAsync(CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    /// <summary>
    /// Рядок <c>check_run</c> пишеться, лише коли фаза працювала й є що записати: ручний запуск (на ньому тримається пауза 60 с), знайдені запити чи збій.
    /// Вимкнені фази й порожні планові запуски (раз на 15 хв) рядків не пишуть.
    /// </summary>
    private async Task<int> RunSync(bool manual, CancellationToken ct)
    {
        // PR 2 має одну фазу (requests); вимкнено — нічого не робимо й нічого не пишемо.
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct)) return 0;
        var now = time.GetUtcNow();
        var run = new CheckRun(CheckJobs.HrEventsSync, now, manual);
        int found = 0, done = 0, failed = 0;
        string? error = null;
        try
        {
            // Фаза requests: погоджені переведення й зміни окладу без передачі (погоджено, коли тогл був вимкнений).
            var types = new[] { HrRequestTypes.Transfer, HrRequestTypes.SalaryChange };
            var after = long.MinValue;
            while (true)
            {
                var page = await db.Requests.AsNoTracking()
                    .Where(r => r.Number > after && types.Contains(r.TypeCode) && r.Status == HrRequestStatuses.Approved && r.Handover == null && r.PurgedAt == null)
                    .OrderBy(r => r.Number).Select(r => new { r.Id, r.Number }).Take(Batch).ToListAsync(ct);
                foreach (var row in page)
                {
                    found++;
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().OpenFromRequest(row.Id, ct)) done++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        logger.LogWarning("Запит {RequestId} не передано в кадрову подію ({ErrorType}); наступний запуск спробує знову", row.Id, ex.GetType().Name);
                    }
                }
                if (page.Count < Batch) break;
                after = page[^1].Number;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "job_failed";
            logger.LogError("Джоба hr-events-sync не завершилась ({ErrorType})", ex.GetType().Name);
        }
        if (!manual && found == 0 && error is null) return done;
        run.Finish(time.GetUtcNow(), found, done, 0, failed, error ?? (failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return done;
    }
}

/// <summary>Обробка одного кроку джобою (власний scope = власний <see cref="HrAdminDbContext"/>).</summary>
internal sealed class HrEventWorker(HrAdminDbContext db, HrEventOpener opener, TimeProvider time)
{
    /// <summary>Подія наздоганяння для погодженого запиту без передачі; запит, погоджений понад добу тому, — <c>backfilled</c> (без повідомлень про прострочення).</summary>
    public async Task<bool> OpenFromRequest(Guid requestId, CancellationToken ct)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null || r.Status != HrRequestStatuses.Approved || r.Handover is not null || HrEventOpener.KindOf(r.TypeCode) is not { } kind) return false;
        var sourceRef = HrEvent.RequestSourceRef(r.Id);
        if (await db.HrEvents.AnyAsync(e => e.SourceRef == sourceRef, ct)) return false;
        var seed = await opener.Seed(r, kind, ct);
        var now = time.GetUtcNow();
        if (seed is null || !r.HandOverToHrEvent(now)) return false;
        opener.Open(r, seed, now, (r.DecidedAt ?? r.CreatedAt) < now - HrEventSettings.BackfillAge);
        db.Touch(r);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DecisionRules.IsHrEventDuplicate(ex))
        {
            // Подію паралельно відкрив інший шлях (рішення, звірка): нічого не відкрито.
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }

    public async Task<bool> Overdue(Guid stepId, DateOnly today, CancellationToken ct)
    {
        var eventId = await db.HrEventSteps.AsNoTracking().Where(s => s.Id == stepId).Select(s => s.EventId).FirstOrDefaultAsync(ct);
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        var step = e?.Steps.FirstOrDefault(s => s.Id == stepId);
        if (e is null || step is null || !e.IsLive || !step.IsOverdue(today) || step.OverdueNotifiedOn is not null) return false;
        step.MarkOverdueNotified(today);
        if (!e.Backfilled) e.RaiseOverdue(step);
        if (step.Code == HrEventSteps.Confirm) e.FlagMismatch(HrEventMismatchCodes.NotFoundAfterDays, time.GetUtcNow());
        db.TrackNewLog(e);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Дані для повідомлень Notifications: номер, вид, активний крок і термін, підрозділ, адресати. Без ПІБ, сум і приміток.</summary>
internal sealed class HrEventNoticeDirectory(HrAdminDbContext db, IEmploymentFacts facts, IAccessDirectory directory) : IHrEventNoticeDirectory
{
    public async Task<HrEventNotice?> Get(Guid eventId, CancellationToken ct = default)
    {
        var e = await db.HrEvents.AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null || e.PurgedAt is not null) return null;
        var name = (await facts.GetDepartmentNames([e.DepartmentId], ct)).GetValueOrDefault(e.DepartmentId, "");
        var handlers = (await directory.FindUsersByPermission(HrEventPermissionCodes.Handle, e.DepartmentId, ct)).Select(u => u.UserId).ToList();
        if (e.TargetDepartmentId is { } target && target != e.DepartmentId)
            handlers.AddRange((await directory.FindUsersByPermission(HrEventPermissionCodes.Handle, target, ct)).Select(u => u.UserId));
        var steps = e.Steps.OrderBy(s => s.Seq).Select(s => new HrEventNoticeStep(s.Code, HrEventCatalog.StepName(s.Code), s.DueOn)).ToList();
        return new HrEventNotice(e.Id, HrEventNumber.Format(e.Number), e.Kind, HrEventCatalog.KindName(e.Kind), e.CurrentStep, steps, name, $"/hr-events/{e.Id}", e.Backfilled, e.CreatedBy, e.HandlerUserId,
            handlers.Distinct().ToList());
    }
}
