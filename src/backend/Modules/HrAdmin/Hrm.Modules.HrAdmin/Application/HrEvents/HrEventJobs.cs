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
    HrAdminDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, HrEventAdapterSet adapters, IEnumerable<IHrEventSourceFeed> feeds, ISettings settings,
    TimeProvider time, ILogger<HrEventJobs> logger) : IHrEventJobs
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
    /// Фази: <c>requests</c> (PR 2, тогл <c>hr-events.requests</c>), <c>adapters</c> (PR 3), <c>feed</c> (PR 4, тогл <c>hr-events.onboarding</c>). Підсумок —
    /// рядок <c>check_run</c>.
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
    /// Рядок <c>check_run</c> пишеться, лише коли фаза працювала й є що записати: ручний запуск (на ньому тримається пауза 60 с), знайдені записи, збій чи
    /// зміна доступності стрічки (<see cref="FeedStateChanged"/>; постійне <c>feed_unavailable</c> планових запусків рядків не множить).
    /// Вимкнені фази й порожні планові запуски (раз на 15 хв) рядків не пишуть. Фази: <c>requests</c> (тогл <c>hr-events.requests</c>) →
    /// <c>adapters</c> (лише системи з не ручним адаптером) → <c>feed</c> (тогл <c>hr-events.onboarding</c>; стрічка недоступна — код <c>feed_unavailable</c>).
    /// </summary>
    private async Task<int> RunSync(bool manual, CancellationToken ct)
    {
        var requestsOn = await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct);
        var feedOn = await toggles.IsEnabled(HrEventFeatureKeys.Onboarding, ct);
        var automated = adapters.Automated();
        if (!requestsOn && automated.Count == 0 && !feedOn && !manual) return 0;
        var now = time.GetUtcNow();
        var run = new CheckRun(CheckJobs.HrEventsSync, now, manual);
        var t = new Tally();
        try
        {
            if (requestsOn) await RequestsPhase(t, ct);
            if (automated.Count > 0) await AdaptersPhase(automated, t, ct);
            if (feedOn) await FeedPhase(t, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            t.Error = "job_failed";
            logger.LogError("Джоба hr-events-sync не завершилась ({ErrorType})", ex.GetType().Name);
        }
        if (!manual && t.Found == 0 && t.Failed == 0 && !await FeedStateChanged(t, ct) && t.Error is null or FeedUnavailable) return t.Opened;
        run.Finish(time.GetUtcNow(), t.Found, t.Opened, t.Closed, t.Failed, t.Error ?? (t.Failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return t.Opened;
    }

    /// <summary>
    /// Плановий запуск без знахідок пише рядок лише при зміні доступності стрічки (ревʼю PR 4): стала недоступною (попередній рядок <c>hr-events-sync</c> —
    /// не <c>feed_unavailable</c>) чи знову працює (попередній — <c>feed_unavailable</c>). Інакше недоступна стрічка давала б рядок кожні 15 хвилин.
    /// </summary>
    private async Task<bool> FeedStateChanged(Tally t, CancellationToken ct)
    {
        if (!t.FeedUnavailable && !t.FeedRan) return false;
        var last = await db.CheckRuns.AsNoTracking().Where(r => r.Job == CheckJobs.HrEventsSync).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id)
            .Select(r => r.ErrorCode).FirstOrDefaultAsync(ct);
        return t.FeedUnavailable != (last == FeedUnavailable);
    }

    /// <summary>
    /// Лічильники запуску. <see cref="Updated"/> — події, які стрічка лише оновила (дата, стан джерела, закриття <c>onec</c> з джерела, повторна передача):
    /// у <c>check_run</c> вони входять лише в <c>found</c>, а <c>closed</c> — це закриті кроки (адаптери), не оновлення.
    /// </summary>
    private sealed class Tally
    {
        public int Found, Opened, Closed, Updated, Failed;
        public string? Error;
        public bool FeedRan, FeedUnavailable;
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

    /// <summary>
    /// Фаза <c>feed</c> (PR 4): спершу активні справи прийому й звільнення зі стрічки (нові — події чи приєднання до ручних, наявні — оновлення), потім живі
    /// події зі справ Onboarding, яких серед активних не було (справу завершено, скасовано чи не знайдено). Кожна справа — у власному scope. Знайденим
    /// рахується лише те, що змінило подію, тож незмінна стрічка рядка <c>check_run</c> не дає. Реалізації немає чи тогли Onboarding вимкнено — код
    /// <c>feed_unavailable</c>.
    /// </summary>
    private async Task FeedPhase(Tally t, CancellationToken ct)
    {
        var feed = feeds.FirstOrDefault();
        if (feed is null || !await feed.Enabled(ct))
        {
            t.FeedUnavailable = true;
            t.Error ??= FeedUnavailable;
            return;
        }
        t.FeedRan = true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in new[] { HrEventKinds.Hire, HrEventKinds.Dismissal })
        {
            Guid? after = null;
            while (true)
            {
                var page = await feed.ListActive(kind, after, Batch, ct);
                foreach (var state in page.Items)
                {
                    seen.Add(state.SourceRef);
                    await ApplyFeed(state, true, t, ct);
                }
                if (page.NextAfterCaseId is null || page.Items.Count == 0) break;
                after = page.NextAfterCaseId;
            }
        }
        var live = HrEventStatuses.Live.ToList();
        var lastId = Guid.Empty;
        while (true)
        {
            var page = await db.HrEvents.AsNoTracking()
                .Where(e => e.Id.CompareTo(lastId) > 0 && live.Contains(e.Status) && e.SourceRef != null && e.SourceRef.StartsWith("onboard."))
                .OrderBy(e => e.Id).Select(e => new { e.Id, e.SourceRef, e.Kind }).Take(Batch).ToListAsync(ct);
            var rest = page.Where(r => !seen.Contains(r.SourceRef!)).ToList();
            if (rest.Count > 0)
            {
                var states = (await feed.Get(rest.Select(r => r.SourceRef!).ToList(), ct)).ToDictionary(x => x.SourceRef, StringComparer.Ordinal);
                foreach (var row in rest)
                {
                    // Справи, якої стрічка не повернула, немає: позначка «джерело не знайдено» без скасування.
                    var state = states.GetValueOrDefault(row.SourceRef!) ?? new HrEventSourceState(row.SourceRef!, row.Kind, HrEventSourceStatuses.Missing, null, null,
                        Guid.Empty, null, null, null, null, DateTimeOffset.MinValue, null, null);
                    await ApplyFeed(state, false, t, ct);
                }
            }
            if (page.Count < Batch) break;
            lastId = page[^1].Id;
        }
    }

    public const string FeedUnavailable = "feed_unavailable";

    private async Task ApplyFeed(HrEventSourceState state, bool allowNew, Tally t, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            switch (await scope.ServiceProvider.GetRequiredService<HrEventFeedWorker>().Apply(state, allowNew, ct))
            {
                case FeedOutcome.Opened: t.Found++; t.Opened++; break;
                case FeedOutcome.Changed: t.Found++; t.Updated++; break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            t.Found++;
            t.Failed++;
            // Без ПД: лише вид джерела й тип винятку (посилання містить id справи — не ПД).
            logger.LogWarning("Справу {SourceRef} стрічки Onboarding не застосовано до кадрової події ({ErrorType}); наступний запуск спробує знову", state.SourceRef,
                ex.GetType().Name);
        }
    }

    /// <summary><c>hr-events-nightly</c>: фаза <c>reconcile</c> (тогл <c>hr-events.reconcile</c>), потім <c>retention</c> (PR 4). Повертає кількість закритих звіркою подій.</summary>
    public async Task<int> RunNightly(CancellationToken ct = default)
    {
        var closed = await Reconcile(true, ct);
        await Retention(ct);
        return closed;
    }

    /// <summary>
    /// Session-level advisory lock звірки (<see cref="ReconcileLockKey"/>): звірка й ретенція — по черзі (кілька екземплярів Worker, обробник
    /// <c>org.imported</c>). Чекаємо, а не пропускаємо.
    /// </summary>
    private async Task<T> UnderReconcileLock<T>(Func<Task<T>> body, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"select pg_advisory_lock(hashtext({ReconcileLockKey}))", ct);
            try { return await body(); }
            finally { await db.Database.SqlQuery<bool>($"select pg_advisory_unlock(hashtext({ReconcileLockKey})) as \"Value\"").SingleAsync(CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    /// <summary>
    /// Фаза <c>retention</c> (PR 4, Q-208): закриті події, старші за <c>hr-events.retention-days</c> (1095), знеособлюються (примітки й причини стираються,
    /// <c>hr-events.purged</c>); рядки журналу обмінів, старші за той самий строк, і успішні опитування адаптера, старші за 90 днів, видаляються, щоб таблиця й
    /// GIN-індекс <c>event_ids</c> не росли безмежно. Рядок <c>check_run</c> (<c>hr-events-retention</c>) — лише якщо щось зроблено чи збій. Тогл
    /// <c>hr-events</c> вимкнено — нічого. Повертає кількість знеособлених подій.
    /// </summary>
    public async Task<int> Retention(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct)) return 0;
        return await UnderReconcileLock(() => RetentionLocked(ct), ct);
    }

    private async Task<int> RetentionLocked(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var days = Math.Clamp(await settings.Get(HrEventSettings.RetentionDays, HrEventSettings.DefaultRetentionDays, ct), 30, 36500);
        var before = now.AddDays(-days);
        var pollBefore = now.AddDays(-Math.Min(days, HrEventSettings.PollRetentionDays));
        var run = new CheckRun(CheckJobs.HrEventsRetention, now, false);
        int found = 0, purged = 0, removed = 0, failed = 0;
        string? error = null;
        try
        {
            var after = Guid.Empty;
            while (true)
            {
                var page = await db.HrEvents.AsNoTracking()
                    .Where(e => e.Id.CompareTo(after) > 0 && e.PurgedAt == null
                                && ((e.Status == HrEventStatuses.Done && e.DoneAt < before) || (e.Status == HrEventStatuses.Cancelled && e.CancelledAt < before)))
                    .OrderBy(e => e.Id).Select(e => e.Id).Take(Batch).ToListAsync(ct);
                foreach (var id in page)
                {
                    found++;
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (await scope.ServiceProvider.GetRequiredService<HrEventFeedWorker>().Purge(id, ct)) purged++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        logger.LogWarning("Кадрову подію {EventId} не знеособлено ({ErrorType}); наступна ретенція спробує знову", id, ex.GetType().Name);
                    }
                }
                if (page.Count < Batch) break;
                after = page[^1];
            }
            var live = HrEventStatuses.Live.ToList();
            while (true)
            {
                // Рядки живих подій не видаляються ніколи (журнал обмінів потрібен, поки подію ведуть), навіть якщо їм понад строк.
                var rows = await db.HrEventExchanges
                    .Where(x => (x.At < before || (x.Operation == HrEventExchangeOperations.Poll && x.Status == HrEventExchangeStatuses.Ok && x.At < pollBefore))
                                && !db.HrEvents.Any(e => x.EventIds.Contains(e.Id) && live.Contains(e.Status)))
                    .OrderBy(x => x.Id).Take(ExchangeBatch).ToListAsync(ct);
                if (rows.Count == 0) break;
                db.HrEventExchanges.RemoveRange(rows);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                removed += rows.Count;
                if (rows.Count < ExchangeBatch) break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "job_failed";
            logger.LogError("Ретенція кадрових подій не завершилась ({ErrorType})", ex.GetType().Name);
        }
        if (found == 0 && removed == 0 && error is null) return 0;
        run.Finish(time.GetUtcNow(), found + removed, 0, purged + removed, failed, error ?? (failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return purged;
    }

    private const int ExchangeBatch = 1000;

    /// <summary>
    /// Звірка з копією 1С (нічна джоба й обробник <c>org.imported</c>): події з активним <c>confirm</c>, keyset-сторінки по 200, кожна подія — у власному scope.
    /// Тогли <c>hr-events</c> і <c>hr-events.reconcile</c>. Нічний запуск завжди пише рядок <c>check_run</c> (<c>hr-events-nightly</c>), запуск після імпорту —
    /// лише якщо були події з активним <c>confirm</c> чи збій. Запуски — по черзі під advisory lock. Повертає кількість закритих подій.
    /// </summary>
    public async Task<int> Reconcile(bool nightly, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct) || !await toggles.IsEnabled(HrEventFeatureKeys.Reconcile, ct)) return 0;
        // Нічна джоба й обробники org.imported (кілька імпортів поспіль, кілька екземплярів Worker) — по черзі: session-level advisory lock, як у
        // hr-events-sync. Тут чекаємо, а не пропускаємо: запуск після імпорту має побачити свіжу копію, навіть якщо щойно звіряв інший.
        return await UnderReconcileLock(() => ReconcileLocked(nightly, ct), ct);
    }

    private const string ReconcileLockKey = "hradmin.hr-events-reconcile";

    private async Task<int> ReconcileLocked(bool nightly, CancellationToken ct)
    {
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
    IEmploymentFacts facts, IEnumerable<IHrEventSourceFeed> feeds, ISettings settings, TimeProvider time, ILogger<HrEventWorker> logger)
{
    /// <summary>
    /// Один крок адаптера: активний крок — <c>Submit</c> (пакет без окладу, ключ ідемпотентності <see cref="HrEventAdapterRules.SubmitKey"/>), крок, що чекає, —
    /// <c>Poll</c>. Кожен виклик — рядок журналу обмінів, збережений окремо й до змін події (виклик відбувся, навіть якщо подію зберегти не вдасться). Виняток
    /// адаптера — невдала спроба (<c>adapter_exception</c>); після <c>hr-events.adapter-max-attempts</c>, відмови, прийняття без id
    /// (<c>adapter_no_ref</c>) чи очікування понад <c>hr-events.adapter-wait-days</c> (<c>adapter_wait_timeout</c>) — <c>failed</c>. Конфлікт версії
    /// після успішного виклику (кадровик саме змінив подію) — подія перечитується, і відповідь застосовується до свіжого стану, якщо крок той самий.
    /// </summary>
    public async Task<AdapterOutcome> ProcessAdapter(Guid eventId, string system, CancellationToken ct)
    {
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        var code = HrEventSystems.StepOf(system);
        var step = e?.Active;
        var adapter = adapters.For(system);
        if (e is null || !e.IsLive || step is null || step.Code != code || adapter is null || adapter.Name == HrEventAdapters.Manual) return AdapterOutcome.None;
        if (step.Status is not (HrEventStepStatuses.Active or HrEventStepStatuses.WaitingAdapter)) return AdapterOutcome.None;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var max = Math.Clamp(await settings.Get(HrEventSettings.AdapterMaxAttempts, HrEventSettings.DefaultAdapterMaxAttempts, ct), 1, 100);
        var waitDays = Math.Clamp(await settings.Get(HrEventSettings.AdapterWaitDays, HrEventSettings.DefaultAdapterWaitDays, ct), 1, 60);
        var cfg = await HrEventConfig.Load(settings, ct);
        var state = await StateOf(e, step, ct);

        string operation;
        ExchangeResult result;
        if (step.Status == HrEventStepStatuses.WaitingAdapter && step.ExternalRef is null)
        {
            // Крок чекає без id у зовнішній системі (прийнято без id до виправлення): опитувати нічого — одразу failed з вхідною дією.
            operation = HrEventExchangeOperations.Poll;
            result = new ExchangeResult(ExchangeStatuses.Failed, null, null, null, HrEventAdapterRules.NoRef);
        }
        else
        {
            operation = step.Status == HrEventStepStatuses.Active ? HrEventExchangeOperations.Submit : HrEventExchangeOperations.Poll;
            try
            {
                if (operation == HrEventExchangeOperations.Submit)
                {
                    // Адаптеру — пакет без окладу: суму отримує лише кадровик з дозволом pay (передача окладу в 1С — після контракту, Q-206).
                    var package = await packages.Build([e], system, true, _ => false, now, ct);
                    result = await adapter.Submit(package, state.Key, ct);
                }
                else result = await adapter.Poll(step.ExternalRef!, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Адаптер {Adapter} не відповів для кадрової події {EventId} ({ErrorType})", adapter.Name, e.Id, ex.GetType().Name);
                result = new ExchangeResult(ExchangeStatuses.Failed, step.ExternalRef, null, null, "adapter_exception");
            }
        }

        var verdict = step.Status == HrEventStepStatuses.WaitingAdapter && step.ExternalRef is null
            ? HrEventAdapterVerdict.Fail(HrEventAdapterRules.NoRef, true)
            : HrEventAdapterRules.Classify(operation, result, state.WaitingSince, now, waitDays);
        if (verdict == HrEventAdapterVerdict.None) return AdapterOutcome.None;
        if (verdict == HrEventAdapterVerdict.Register && e.ReferenceProblem(code, HrEventDoneOrigins.Adapter, result.Reference, result.ReferenceDate ?? today, today) is { } problem)
            // Номер чи дата від адаптера не проходять перевірку: так само, як відмова, — крок на ручне закриття.
            verdict = HrEventAdapterVerdict.Fail("invalid_reference:" + problem.Code, true);

        // Журнал обмінів — окремим збереженням до змін події: виклик уже відбувся, навіть якщо подію зберегти не вдасться.
        var ok = verdict.Error is null;
        db.HrEventExchanges.Add(new HrEventExchange([e.Id], true, system, adapter.Name, operation, null, ok ? HrEventExchangeStatuses.Ok : HrEventExchangeStatuses.Failed,
            ok ? null : verdict.Error, result.ExternalRef ?? step.ExternalRef, null, now));
        await db.SaveChangesAsync(ct);
        if (verdict == HrEventAdapterVerdict.Wait) return AdapterOutcome.Progress;

        var (status, externalRef) = (step.Status, step.ExternalRef);
        var outcome = Apply(e, code, verdict, result, max, now, today, cfg);
        try
        {
            await SaveAdapterChange(e, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Подію паралельно змінили (кадровик узяв її в роботу тощо): відповідь адаптера застосовуємо до свіжого стану, якщо крок той самий — інакше
            // наступна передача прийшла б з тим самим ключем і адаптер повернув би ту саму відповідь.
            db.ChangeTracker.Clear();
            var fresh = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
            if (fresh?.Active is not { } again || !fresh.IsLive || again.Code != code || again.Status != status || again.ExternalRef != externalRef
                || (await StateOf(fresh, again, ct)).Key != state.Key)
                return AdapterOutcome.None;
            outcome = Apply(fresh, code, verdict, result, max, now, today, cfg);
            await SaveAdapterChange(fresh, ct);
        }
        return outcome;
    }

    private sealed record AdapterState(string Key, DateTimeOffset? WaitingSince);

    /// <summary>Ключ передачі (активація кроку й повернення з неї) і момент останньої передачі (історія <c>adapter_submitted</c>) для межі очікування.</summary>
    private async Task<AdapterState> StateOf(HrEvent e, HrEventStep step, CancellationToken ct)
    {
        var activated = step.ActivatedAt ?? DateTimeOffset.MinValue;
        var logs = db.HrEventLogs.AsNoTracking().Where(l => l.EventId == e.Id && l.Step == step.Code && l.At >= activated);
        var reopened = await logs.CountAsync(l => l.Kind == HrEventLogKinds.StepReopened, ct);
        var submitted = await logs.Where(l => l.Kind == HrEventLogKinds.AdapterSubmitted).OrderByDescending(l => l.At).Select(l => (DateTimeOffset?)l.At).FirstOrDefaultAsync(ct);
        return new AdapterState(HrEventAdapterRules.SubmitKey(e.Id, step.Code, activated, reopened), submitted ?? step.ActivatedAt);
    }

    private static AdapterOutcome Apply(
        HrEvent e, string code, HrEventAdapterVerdict verdict, ExchangeResult result, int max, DateTimeOffset now, DateOnly today, HrEventConfig cfg)
    {
        switch (verdict.Kind)
        {
            case "accept":
                e.AdapterAccepted(code, result.ExternalRef, now);
                return AdapterOutcome.Progress;
            case "register":
                e.AdapterRegistered(code, result.Reference, result.ReferenceDate, now, today, cfg.Terms);
                return AdapterOutcome.Done;
            default:
                return e.AdapterAttemptFailed(code, verdict.Error, verdict.Terminal, max, now) ? AdapterOutcome.Failed : AdapterOutcome.Progress;
        }
    }

    private async Task SaveAdapterChange(HrEvent e, CancellationToken ct)
    {
        db.Touch(e);
        db.TrackNewLog(e);
        await requests.AfterChange(e, ct);
        await db.SaveChangesAsync(ct);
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
                    .Select(h => new HrEventPlacementFact(h.DepartmentId, h.PositionId, h.StartDate, h.EndDate, h.EmploymentId)), e.EmploymentId);
                break;
            case HrEventKinds.Dismissal when e.EmploymentId is not null || HrEventSourceRefs.ExitCaseId(e.SourceRef) is not null:
                // Відомі трудові відносини — дата з Org наживо (свіжа копія після org.imported). Знімок Onboarding (OrgEndDate зі стрічки) — лише запасний
                // варіант, коли відносин у події немає чи Org їх не знайшов: знімок може відставати від імпорту (ревʼю PR 4).
                DateOnly? end = null;
                var fromOrg = false;
                if (e.EmploymentId is { } employment && await people.GetEmployment(employment, ct) is { } current)
                {
                    end = current.EndDate;
                    fromOrg = true;
                }
                if (!fromOrg && HrEventSourceRefs.ExitCaseId(e.SourceRef) is not null && feeds.FirstOrDefault() is { } feed
                    && (await feed.Get([e.SourceRef!], ct)).FirstOrDefault() is { Status: not HrEventSourceStatuses.Missing, OrgEndDate: { } orgEnd })
                    end = orgEnd;
                if (end is null && e.EmploymentId is null) return false;
                result = HrEventReconcile.Dismissal(e.EffectiveDate, end);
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
        // Суб'єкт події, навіть кадровик, повідомлень про неї не отримує (Q-80).
        if (e.PersonId is { } subject && (await directory.FindUsersByEmployees([subject], ct)).TryGetValue(subject, out var self)) handlers.RemoveAll(u => u == self);
        var steps = e.Steps.OrderBy(s => s.Seq).Select(s => new HrEventNoticeStep(s.Code, HrEventCatalog.StepName(s.Code), s.DueOn)).ToList();
        return new HrEventNotice(e.Id, HrEventNumber.Format(e.Number), e.Kind, HrEventCatalog.KindName(e.Kind), e.CurrentStep, steps, name, $"/hr-events/{e.Id}", e.Backfilled, e.CreatedBy, e.HandlerUserId,
            handlers.Distinct().ToList());
    }
}
