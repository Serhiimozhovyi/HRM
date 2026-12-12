using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Hrm.Platform.Messaging;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// <c>hr-events-daily</c> (07:20 за Києвом): прострочені активні кроки — подія <c>hr-events.step-overdue</c> раз на крок і активацію (не для
/// подій наздоганяння), прострочений <c>confirm</c> — <c>mismatch_code = not_found_after_days</c>. Кожен крок — у власному DI-scope, вибірка
/// сторінками за keyset, підсумок — рядок <c>check_run</c>. Тогл <c>hr-events</c> вимкнено — нічого.
/// </summary>
internal sealed class HrEventJobs(
    HrAdminDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, HrEventAdapterSet adapters, TimeProvider time, ILogger<HrEventJobs> logger) : IHrEventJobs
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
    /// Фази: <c>requests</c> (PR 2, тогл <c>hr-events.requests</c>), <c>adapters</c> (PR 3); <c>feed</c> додасть PR 4. Підсумок — рядок <c>check_run</c>.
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
    /// Рядок <c>check_run</c> пишеться, лише коли фаза працювала й є що записати: ручний запуск (на ньому тримається пауза 60 с), знайдені записи чи збій.
    /// Вимкнені фази й порожні планові запуски (раз на 15 хв) рядків не пишуть. Фази: <c>requests</c> (тогл <c>hr-events.requests</c>) →
    /// <c>adapters</c> (лише системи з не ручним адаптером).
    /// </summary>
    private async Task<int> RunSync(bool manual, CancellationToken ct)
    {
        var requestsOn = await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct);
        var automated = adapters.Automated();
        if (!requestsOn && automated.Count == 0 && !manual) return 0;
        var now = time.GetUtcNow();
        var run = new CheckRun(CheckJobs.HrEventsSync, now, manual);
        var t = new Tally();
        try
        {
            if (requestsOn) await RequestsPhase(t, ct);
            if (automated.Count > 0) await AdaptersPhase(automated, t, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            t.Error = "job_failed";
            logger.LogError("Джоба hr-events-sync не завершилась ({ErrorType})", ex.GetType().Name);
        }
        if (!manual && t.Found == 0 && t.Error is null) return t.Opened;
        run.Finish(time.GetUtcNow(), t.Found, t.Opened, t.Closed, t.Failed, t.Error ?? (t.Failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return t.Opened;
    }

    private sealed class Tally
    {
        public int Found, Opened, Closed, Failed;
        public string? Error;
    }

    /// <summary>Фаза <c>requests</c>: погоджені переведення й зміни окладу без передачі (погоджено, коли тогл був вимкнений).</summary>
    private async Task RequestsPhase(Tally t, CancellationToken ct)
    {
        var types = new[] { HrRequestTypes.Transfer, HrRequestTypes.SalaryChange };
        var after = long.MinValue;
        while (true)
        {
            var page = await db.Requests.AsNoTracking()
                .Where(r => r.Number > after && types.Contains(r.TypeCode) && r.Status == HrRequestStatuses.Approved && r.Handover == null && r.PurgedAt == null)
                .OrderBy(r => r.Number).Select(r => new { r.Id, r.Number }).Take(Batch).ToListAsync(ct);
            foreach (var row in page)
            {
                t.Found++;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().OpenFromRequest(row.Id, ct)) t.Opened++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    t.Failed++;
                    logger.LogWarning("Запит {RequestId} не передано в кадрову подію ({ErrorType}); наступний запуск спробує знову", row.Id, ex.GetType().Name);
                }
            }
            if (page.Count < Batch) break;
            after = page[^1].Number;
        }
    }

    /// <summary>
    /// Фаза <c>adapters</c>: активні кроки <c>onec</c>/<c>docnet</c> передаються адаптеру (<c>Submit</c> → <c>waiting_adapter</c>), кроки, що чекають, —
    /// опитуються (<c>Poll</c> → <c>done</c> з <c>done_origin = adapter</c>). Кроки <c>failed</c> чекають повтору чи ручного закриття.
    /// </summary>
    private async Task AdaptersPhase(IReadOnlyList<string> systems, Tally t, CancellationToken ct)
    {
        var codes = systems.Select(HrEventSystems.StepOf).ToList();
        var statuses = new[] { HrEventStepStatuses.Active, HrEventStepStatuses.WaitingAdapter };
        var live = HrEventStatuses.Live.ToList();
        var after = Guid.Empty;
        while (true)
        {
            var page = await db.HrEventSteps.AsNoTracking()
                .Where(s => s.Id.CompareTo(after) > 0 && codes.Contains(s.Code) && statuses.Contains(s.Status) && db.HrEvents.Any(e => e.Id == s.EventId && live.Contains(e.Status)))
                .OrderBy(s => s.Id).Select(s => new { s.Id, s.EventId, s.Code }).Take(Batch).ToListAsync(ct);
            foreach (var row in page)
            {
                t.Found++;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var system = row.Code == HrEventSteps.DocNet ? HrEventSystems.DocNet : HrEventSystems.OneC;
                    switch (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().ProcessAdapter(row.EventId, system, ct))
                    {
                        case AdapterOutcome.Done: t.Closed++; break;
                        case AdapterOutcome.Failed: t.Failed++; break;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    t.Failed++;
                    logger.LogWarning("Крок {Step} кадрової події {EventId} не передано адаптеру ({ErrorType}); наступний запуск спробує знову", row.Code, row.EventId,
                        ex.GetType().Name);
                }
            }
            if (page.Count < Batch) break;
            after = page[^1].Id;
        }
    }

    public async Task<int> RunNightly(CancellationToken ct = default) => await Reconcile(true, ct);

    /// <summary>
    /// Звірка з копією 1С (нічна джоба й обробник <c>org.imported</c>): події з активним <c>confirm</c>, keyset-сторінки по 200, кожна подія — у власному scope.
    /// Тогли <c>hr-events</c> і <c>hr-events.reconcile</c>. Нічний запуск завжди пише рядок <c>check_run</c> (<c>hr-events-nightly</c>), запуск після імпорту —
    /// лише якщо було що звіряти. Повертає кількість закритих подій.
    /// </summary>
    public async Task<int> Reconcile(bool nightly, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct) || !await toggles.IsEnabled(HrEventFeatureKeys.Reconcile, ct)) return 0;
        var run = new CheckRun(CheckJobs.HrEventsNightly, time.GetUtcNow(), false);
        var t = new Tally();
        try
        {
            var after = Guid.Empty;
            while (true)
            {
                var page = await db.HrEvents.AsNoTracking()
                    .Where(e => e.Id.CompareTo(after) > 0 && e.Status == HrEventStatuses.AwaitingConfirmation && e.CurrentStep == HrEventSteps.Confirm)
                    .OrderBy(e => e.Id).Select(e => e.Id).Take(Batch).ToListAsync(ct);
                foreach (var id in page)
                {
                    t.Found++;
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().Reconcile(id, ct)) t.Closed++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        t.Failed++;
                        logger.LogWarning("Кадрову подію {EventId} не звірено з копією 1С ({ErrorType}); наступна звірка спробує знову", id, ex.GetType().Name);
                    }
                }
                if (page.Count < Batch) break;
                after = page[^1];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            t.Error = "job_failed";
            logger.LogError("Звірка кадрових подій з копією 1С не завершилась ({ErrorType})", ex.GetType().Name);
        }
        if (!nightly && t.Found == 0 && t.Error is null) return 0;
        run.Finish(time.GetUtcNow(), t.Found, 0, t.Closed, t.Failed, t.Error ?? (t.Failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return t.Closed;
    }
}

internal enum AdapterOutcome
{
    None,
    Progress,
    Done,
    Failed
}

/// <summary>Імпорт Org (<c>org.imported</c>) → звірка подій з активним <c>confirm</c> одразу після імпорту. Ідемпотентно: закриті події вдруге не звіряються.</summary>
internal sealed class OrgImportedHrEventsHandler(HrEventJobs jobs) : IIntegrationEventHandler<OrgImported>
{
    public Task Handle(OrgImported integrationEvent, CancellationToken ct) => jobs.Reconcile(false, ct);
}

/// <summary>Обробка одного кроку джобою (власний scope = власний <see cref="HrAdminDbContext"/>).</summary>
internal sealed class HrEventWorker(
    HrAdminDbContext db, HrEventOpener opener, HrEventAdapterSet adapters, HrEventPackageBuilder packages, HrEventRequestLink requests, IEmployeeDirectory people,
    IEmploymentFacts facts, ISettings settings, TimeProvider time, ILogger<HrEventWorker> logger)
{
    /// <summary>
    /// Один крок адаптера: активний крок — <c>Submit</c> (пакет без окладу), крок, що чекає, — <c>Poll</c>. Кожен виклик — рядок журналу обмінів. Виняток
    /// адаптера — невдала спроба (<c>adapter_exception</c>); після <c>hr-events.adapter-max-attempts</c> чи відмови — <c>failed</c>.
    /// </summary>
    public async Task<AdapterOutcome> ProcessAdapter(Guid eventId, string system, CancellationToken ct)
    {
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        var code = HrEventSystems.StepOf(system);
        var step = e?.Active;
        var adapter = adapters.For(system);
        if (e is null || !e.IsLive || step is null || step.Code != code || adapter is null || adapter.Name == HrEventAdapters.Manual) return AdapterOutcome.None;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        string operation;
        ExchangeResult result;
        try
        {
            if (step.Status == HrEventStepStatuses.Active)
            {
                operation = HrEventExchangeOperations.Submit;
                // Адаптеру — пакет без окладу: суму отримує лише кадровик з дозволом pay (передача окладу в 1С — після контракту, Q-206).
                var package = await packages.Build([e], system, true, _ => false, now, ct);
                result = await adapter.Submit(package, ct);
            }
            else if (step.Status == HrEventStepStatuses.WaitingAdapter && step.ExternalRef is { } externalRef)
            {
                operation = HrEventExchangeOperations.Poll;
                result = await adapter.Poll(externalRef, ct);
            }
            else return AdapterOutcome.None;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Адаптер {Adapter} не відповів для кадрової події {EventId} ({ErrorType})", adapter.Name, e.Id, ex.GetType().Name);
            operation = step.Status == HrEventStepStatuses.Active ? HrEventExchangeOperations.Submit : HrEventExchangeOperations.Poll;
            result = new ExchangeResult(ExchangeStatuses.Failed, step.ExternalRef, null, null, "adapter_exception");
        }
        if (result.Status == ExchangeStatuses.ManualRequired) return AdapterOutcome.None;

        var max = Math.Clamp(await settings.Get(HrEventSettings.AdapterMaxAttempts, HrEventSettings.DefaultAdapterMaxAttempts, ct), 1, 100);
        var cfg = await HrEventConfig.Load(settings, ct);
        var outcome = AdapterOutcome.Progress;
        var error = result.ErrorCode;
        switch (result.Status)
        {
            case ExchangeStatuses.Accepted:
                if (operation == HrEventExchangeOperations.Submit) e.AdapterAccepted(code, result.ExternalRef, now);
                break;
            case ExchangeStatuses.Registered:
                try
                {
                    e.AdapterRegistered(code, result.Reference, result.ReferenceDate, now, today, cfg.Terms);
                    outcome = AdapterOutcome.Done;
                }
                catch (AppException ex)
                {
                    // Номер чи дата від адаптера не проходять перевірку: так само, як відмова, — крок на ручне закриття.
                    error = "invalid_reference:" + ex.Code;
                    if (e.AdapterAttemptFailed(code, error, true, max, now)) outcome = AdapterOutcome.Failed;
                }
                break;
            case ExchangeStatuses.Rejected:
                if (e.AdapterAttemptFailed(code, error ?? "rejected", true, max, now)) outcome = AdapterOutcome.Failed;
                break;
            default:
                if (e.AdapterAttemptFailed(code, error ?? "failed", false, max, now)) outcome = AdapterOutcome.Failed;
                break;
        }
        var ok = result.Status is ExchangeStatuses.Accepted or ExchangeStatuses.Registered && error is null;
        db.HrEventExchanges.Add(new HrEventExchange([e.Id], true, system, adapter.Name, operation, null, ok ? HrEventExchangeStatuses.Ok : HrEventExchangeStatuses.Failed,
            ok ? null : error ?? result.Status, result.ExternalRef ?? step.ExternalRef, null, now));
        db.Touch(e);
        db.TrackNewLog(e);
        await requests.AfterChange(e, ct);
        await db.SaveChangesAsync(ct);
        return outcome;
    }

    /// <summary>
    /// Звірка однієї події з копією 1С (TDD «Звірка з копією 1С»): збіг — <c>confirm</c> закривається (<c>done_origin = reconcile</c>), розбіжність — код і подія
    /// <c>hr-events.mismatch</c> раз на код, «зміни ще немає» — знімається попередня розбіжність звірки. Повертає true, якщо подію закрито.
    /// </summary>
    public async Task<bool> Reconcile(Guid eventId, CancellationToken ct)
    {
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null || !e.IsLive || e.Active is not { Code: HrEventSteps.Confirm, Status: HrEventStepStatuses.Active }) return false;
        var today = Kyiv.Today(time);
        HrEventReconcileResult result;
        switch (e.Kind)
        {
            case HrEventKinds.Hire when e.PersonId is { } person:
                result = HrEventReconcile.Hire(e.EffectiveDate, e.DepartmentId,
                    (await people.GetEmployments(person, ct)).Select(x => new HrEventPlacementFact(x.DepartmentId, x.PositionId, x.StartDate, x.EndDate)));
                break;
            case HrEventKinds.Transfer when e.PersonId is { } person && e.TargetDepartmentId is { } target:
                var from = e.EffectiveDate.AddDays(-HrEventReconcile.WindowDays);
                var asOf = from < today ? from : today;
                result = HrEventReconcile.Transfer(e.EffectiveDate, target, e.TargetPositionId,
                    (await facts.GetHeldPositions([person], asOf, true, ct)).Where(h => h.PersonId == person)
                    .Select(h => new HrEventPlacementFact(h.DepartmentId, h.PositionId, h.StartDate, h.EndDate)));
                break;
            case HrEventKinds.Dismissal when e.EmploymentId is { } employment:
                result = HrEventReconcile.Dismissal(e.EffectiveDate, (await people.GetEmployment(employment, ct))?.EndDate);
                break;
            default:
                // Зміна окладу (якщо її додано в confirm-kinds) й події без особи — лише ручний confirm (окладів HR Admin не читає, ADR-0021).
                return false;
        }
        var now = time.GetUtcNow();
        bool changed;
        if (result.Matched)
        {
            var cfg = await HrEventConfig.Load(settings, ct);
            e.ConfirmByReconcile(now, today, cfg.Terms);
            changed = true;
        }
        else if (result.MismatchCode is { } code) changed = e.FlagReconcileMismatch(code, now);
        else changed = e.ClearReconcileMismatch(now);
        if (!changed) return false;
        db.Touch(e);
        db.TrackNewLog(e);
        await requests.AfterChange(e, ct);
        await db.SaveChangesAsync(ct);
        return result.Matched;
    }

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
