using System.Runtime.CompilerServices;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Фази <c>hr-deadlines-daily</c> (TDD «Рушій строків»): строки <c>employment</c>, строки бронювання <c>military</c>, військові події з даних Org,
/// ранковий дайджест задач даних. Кожен строк обробляється у власному DI-scope (збій одного не зупиняє інших), вибірки — сторінками за keyset.
/// У логах лише id, коди й кількості.
/// </summary>
internal sealed class DeadlineJobs(
    HrAdminDbContext db, IEmploymentFacts facts, IServiceScopeFactory scopes, IFeatureToggles toggles, MilitaryGate military, ISettings settings, TimeProvider time,
    ILogger<DeadlineJobs> logger)
{
    private const int Batch = 200;
    private const int PlacementBatch = 1000;

    public async Task<int> Run(CancellationToken ct)
    {
        var total = 0;
        var deadlinesOn = await toggles.IsEnabled(HrControlFeatureKeys.Deadlines, ct);
        var militaryOn = await military.IsOn(ct);
        var dataOn = await toggles.IsEnabled(HrControlFeatureKeys.DataCheck, ct);
        var reminderOn = await toggles.IsEnabled(HrControlFeatureKeys.PersonalDataReminder, ct);
        if (!deadlinesOn && !militaryOn && !dataOn && !reminderOn) return 0;
        var today = Kyiv.Today(time);
        var cfg = await ControlConfig.Load(settings, ct);

        if (deadlinesOn) total += await Phase(CheckJobs.Deadlines, cfg, c => Employment(today, cfg, c), ct);
        if (militaryOn)
        {
            total += await Phase(CheckJobs.MilitaryDeadlines, cfg, c => Reservations(today, cfg, c), ct);
            total += await Phase(CheckJobs.MilitaryEvents, cfg, c => MilitaryEvents(today, c), ct);
        }
        if (reminderOn) total += await Phase(CheckJobs.PersonalDataReminder, cfg, c => PersonalDataReminders(today, c), ct);
        if (dataOn) total += await Digest(ct);
        return total;
    }

    private async Task<int> Phase(string job, ControlConfig cfg, Func<CancellationToken, Task<(int Found, int Opened, int Closed, int Failed)>> body, CancellationToken ct)
    {
        var run = new CheckRun(job, time.GetUtcNow(), false);
        string? error = cfg.BadSetting ? "bad_setting" : null;
        (int Found, int Opened, int Closed, int Failed) r = default;
        try { r = await body(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "job_failed";
            logger.LogError("Фаза {Job} не завершилась ({ErrorType})", job, ex.GetType().Name);
        }
        run.Finish(time.GetUtcNow(), r.Found, r.Opened, r.Closed, r.Failed, r.Failed > 0 && error is null ? "item_failed" : error);
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return r.Opened + r.Closed;
    }

    // ---- Строки трудових відносин ----

    /// <summary>Як далеко вперед дивимось, звіряючи живі строки з джерелом (дата могла переїхати за вікно порогів).</summary>
    private const int ReconcileYearsAhead = 10;

    private async Task<(int, int, int, int)> Employment(DateOnly today, ControlConfig cfg, CancellationToken ct)
    {
        var low = today.AddDays(-ControlConfig.MilitaryWindowBack);
        var high = today.AddDays(cfg.MaxThreshold);
        var ends = (await facts.ListTermEnds(low, high, today, ct)).Where(e => !cfg.DisabledKinds.Contains(e.Kind)).ToList();
        int opened = 0, closed = 0, failed = 0;
        foreach (var end in ends)
        {
            var (done, ok) = await Each(w => w.ProcessTerm(end, today, cfg, ct), end.SourceRef);
            opened += done;
            if (!ok) failed++;
        }

        // Звірка всіх живих строків з джерелом, без нижньої межі: строк, що минув понад 7 днів тому, теж закривається, коли трудові відносини
        // закінчились чи строк зник із джерела (інакше його задача висіла б відкритою назавжди). Строк, дата якого переїхала за вікно порогів,
        // замінюється (date_changed), а не закривається як «джерело зникло».
        var oldest = await db.Deadlines.AsNoTracking()
            .Where(d => d.Area == DeadlineAreas.Employment && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired))
            .MinAsync(d => (DateOnly?)d.DueOn, ct);
        if (oldest is not { } from) return (ends.Count, opened, closed, failed);
        var source = (await facts.ListTermEnds(from < low ? from : low, today.AddYears(ReconcileYearsAhead), today, ct))
            .Where(e => !cfg.DisabledKinds.Contains(e.Kind)).ToList();
        var keys = source.Select(e => (e.SourceRef, e.DueOn)).ToHashSet();
        var refs = source.Select(e => e.SourceRef).ToHashSet(StringComparer.Ordinal);
        await foreach (var page in Pages(after => db.Deadlines.AsNoTracking()
                           .Where(d => d.Id.CompareTo(after) > 0 && d.Area == DeadlineAreas.Employment && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired))
                           .OrderBy(d => d.Id).Select(d => new IdRef(d.Id, d.SourceRef, d.DueOn)).Take(Batch).ToListAsync(ct), ct))
            foreach (var row in page.Where(p => !keys.Contains((p.Key, p.DueOn))))
            {
                var moved = refs.Contains(row.Key);
                var (done, ok) = await Each(w => w.CloseMissing(row.Id, today, moved, ct), row.Key);
                closed += done;
                if (!ok) failed++;
            }
        return (ends.Count, opened, closed, failed);
    }

    // ---- Строки бронювання й відстрочки ----

    private async Task<(int, int, int, int)> Reservations(DateOnly today, ControlConfig cfg, CancellationToken ct)
    {
        int found = 0, opened = 0, closed = 0, failed = 0;
        var high = today.AddDays(cfg.MaxThreshold);
        var low = today.AddDays(-ControlConfig.MilitaryWindowBack);
        foreach (var term in MilitaryTerm.All)
        {
            var kind = term.TaskKind;
            var due = term == MilitaryTerm.Reservation
                ? db.MilitaryRecords.Where(r => r.Reserved && r.ReservedUntil != null).Select(r => new { r.Id, r.RemovedFromSourceAt, Until = r.ReservedUntil })
                : db.MilitaryRecords.Where(r => r.Deferred && r.DeferredUntil != null).Select(r => new { r.Id, r.RemovedFromSourceAt, Until = r.DeferredUntil });
            await foreach (var page in Pages(after => due.AsNoTracking()
                               .Where(r => r.Id.CompareTo(after) > 0 && r.RemovedFromSourceAt == null && r.Until <= high
                                           && (r.Until >= low || db.ControlTasks.Any(t => t.MilitaryRecordId == r.Id && t.Kind == kind && t.Status == ControlTaskStatuses.Open)))
                               .OrderBy(r => r.Id).Select(r => new IdRef(r.Id, "", default)).Take(Batch).ToListAsync(ct), ct))
                foreach (var row in page)
                {
                    found++;
                    var (done, ok) = await Each(w => w.ProcessMilitaryTerm(term, row.Id, today, cfg, ct), row.Id.ToString());
                    opened += done;
                    if (!ok) failed++;
                }
        }
        // Закриття: броні чи відстрочки більше немає, запис знятий з джерела чи дата змінилась.
        await foreach (var page in Pages(after => db.Deadlines.AsNoTracking()
                           .Where(d => d.Id.CompareTo(after) > 0 && d.Area == DeadlineAreas.Military && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired))
                           .OrderBy(d => d.Id).Select(d => new IdRef(d.Id, d.SourceRef)).Take(Batch).ToListAsync(ct), ct))
            foreach (var row in page)
            {
                var (done, ok) = await Each(w => w.CloseReservationIfGone(row.Id, today, ct), row.Id.ToString());
                closed += done;
                if (!ok) failed++;
            }
        return (found, opened, closed, failed);
    }

    // ---- Військові події з даних Org ----

    private async Task<(int, int, int, int)> MilitaryEvents(DateOnly today, CancellationToken ct)
    {
        var lookback = Math.Clamp(await settings.Get(HrControlSettings.EventLookbackDays, HrControlSettings.DefaultEventLookbackDays, ct), 1, 366);
        int found = 0, opened = 0, failed = 0;
        var hires = await facts.ListNewHires(today.AddDays(-lookback), today, ct);
        foreach (var hire in hires)
        {
            found++;
            var (done, ok) = await Each(w => w.NewHire(hire, today, ct), hire.EmploymentId.ToString());
            opened += done;
            if (!ok) failed++;
        }
        await foreach (var page in Pages(after => db.MilitaryRecords.AsNoTracking()
                           .Where(r => r.Id.CompareTo(after) > 0 && r.RemovedFromSourceAt == null && r.RegistrationStatus != RegistrationStatuses.Removed)
                           .OrderBy(r => r.Id).Select(r => new IdRef(r.Id, "")).Take(Batch).ToListAsync(ct), ct))
        {
            var ids = page.Select(p => p.Id).ToList();
            var persons = await db.MilitaryRecords.AsNoTracking().Where(r => ids.Contains(r.Id)).Select(r => new { r.Id, r.PersonId }).ToListAsync(ct);
            var placements = (await facts.GetPlacements(persons.Select(p => p.PersonId).Distinct().ToList(), today, ct)).ToDictionary(p => p.PersonId);
            foreach (var p in persons)
            {
                if (!placements.TryGetValue(p.PersonId, out var pl) || pl.Active || pl.LastEnd is not { } end || end < today.AddDays(-lookback)) continue;
                found++;
                var (done, ok) = await Each(w => w.Dismissed(p.Id, today, ct), p.Id.ToString());
                opened += done;
                if (!ok) failed++;
            }
        }
        return (found, opened, 0, failed);
    }

    // ---- Нагадування про зміну облікових даних (ТЗ 3 §19, Q-309) ----

    private async Task<(int, int, int, int)> PersonalDataReminders(DateOnly today, CancellationToken ct)
    {
        int found = 0, opened = 0, failed = 0;
        Guid? after = null;
        while (true)
        {
            var page = await facts.ListMainPlacements(after, PlacementBatch, today, ct);
            if (page.LastPersonId is null) break;
            after = page.LastPersonId;
            var due = page.Items.Select(p => (p.PersonId, DueOn: PersonalDataReminder.DueDate(p.StartDate, today)))
                .Where(p => p.DueOn is not null).Select(p => (p.PersonId, p.DueOn!.Value)).ToList();
            if (due.Count == 0) continue;
            found += due.Count;
            var (done, ok) = await Each(w => w.RemindPersonalData(due, ct), CheckJobs.PersonalDataReminder);
            opened += done;
            if (!ok) failed += due.Count;
        }
        return (found, opened, 0, failed);
    }

    // ---- Ранковий дайджест задач даних ----

    /// <summary>
    /// Нові задачі даних (ще не в дайджесті) піднімають <c>hr-control.task-opened</c> одним збереженням: Notifications збирає з них одне повідомлення
    /// на користувача й добу. Задачі військових правил у дайджест не йдуть (їх бачить стіл у вхідних, текст нейтральний).
    /// </summary>
    private async Task<int> Digest(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var tasks = await db.ControlTasks.Where(t => t.Area == ControlAreas.Data && t.Status == ControlTaskStatuses.Open && t.NotifiedAt == null).ToListAsync(ct);
        if (tasks.Count == 0) return 0;
        var now = time.GetUtcNow();
        foreach (var task in tasks)
        {
            if (!task.IsMilitary) task.RaiseOpened();   // без підрозділу — адресати з областю «все»
            task.MarkNotified(now);
        }
        await db.SaveChangesAsync(ct);
        return tasks.Count;
    }

    private sealed record IdRef(Guid Id, string Key, DateOnly DueOn = default);

    private static async IAsyncEnumerable<List<IdRef>> Pages(Func<Guid, Task<List<IdRef>>> page, [EnumeratorCancellation] CancellationToken ct)
    {
        var after = Guid.Empty;
        while (true)
        {
            var rows = await page(after);
            if (rows.Count == 0) yield break;
            yield return rows;
            if (rows.Count < Batch) yield break;
            after = rows[^1].Id;
        }
    }

    private async Task<(int Done, bool Ok)> Each(Func<DeadlineWorker, Task<int>> action, string key)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return (await action(scope.ServiceProvider.GetRequiredService<DeadlineWorker>()), true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Строк {Key} не оброблено ({ErrorType}); наступний запуск спробує знову", key, ex.GetType().Name);
            return (0, false);
        }
    }
}

/// <summary>Обробка одного строку (власний scope = власний <see cref="HrAdminDbContext"/>). Конфлікт унікальності — крок уже є: нічого не робимо.</summary>
internal sealed class DeadlineWorker(
    HrAdminDbContext db, ControlRecipients recipients, IAccessDirectory directory, IEmployeeDirectory people, IEmploymentFacts facts, IFeatureToggles toggles, TimeProvider time)
{
    /// <summary>Записує нагадування й подію однією транзакцією; кому вже нагадали нещодавно — пропускає.</summary>
    public async Task<int> RemindPersonalData(IReadOnlyList<(Guid PersonId, DateOnly DueOn)> due, CancellationToken ct)
    {
        var ids = due.Select(d => d.PersonId).ToList();
        var since = due.Min(d => d.DueOn).AddDays(-PersonalDataReminder.MinGapDays);
        var recent = (await db.PersonalDataReminders.AsNoTracking().Where(r => ids.Contains(r.PersonId) && r.DueOn > since)
            .Select(r => new { r.PersonId, r.DueOn }).ToListAsync(ct)).ToLookup(r => r.PersonId, r => r.DueOn);
        var fresh = due.Where(d => !recent[d.PersonId].Any(on => on > d.DueOn.AddDays(-PersonalDataReminder.MinGapDays))).ToList();
        if (fresh.Count == 0) return 0;
        db.PersonalDataReminders.AddRange(fresh.Select(d => new PersonalDataReminder(d.PersonId, d.DueOn)));
        await db.SaveChangesAsync(ct);
        return fresh.Count;
    }

    public async Task<int> ProcessTerm(TermEnd t, DateOnly today, ControlConfig cfg, CancellationToken ct)
    {
        try
        {
            return await ProcessTermCore(t, today, cfg, ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    private async Task<int> ProcessTermCore(TermEnd t, DateOnly today, ControlConfig cfg, CancellationToken ct)
    {
        var changes = 0;
        var live = await db.Deadlines.Where(d => d.SourceRef == t.SourceRef && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired)).ToListAsync(ct);
        var deadline = live.FirstOrDefault(d => d.DueOn == t.DueOn);
        foreach (var old in live.Where(d => d.DueOn != t.DueOn))
        {
            old.Supersede();
            await CloseTask(old.Id, ControlResolutions.DateChanged, ct);
            changes++;
        }
        var manager = await ManagerUser(t, ct);
        if (deadline is null)
        {
            if (await db.Deadlines.AnyAsync(d => d.SourceRef == t.SourceRef && d.DueOn == t.DueOn, ct))
            {
                await db.SaveChangesAsync(ct);
                return changes;
            }
            deadline = new Deadline(DeadlineAreas.Employment, t.Kind, t.SourceRef, t.PersonId, t.EmploymentId, t.DepartmentId, t.DueOn, manager);
            db.Deadlines.Add(deadline);
            changes++;
        }
        else deadline.SetPlacement(t.DepartmentId, manager);

        changes += await Advance(deadline, ControlTaskKinds.Deadline(t.Kind), HrControlPermissionCodes.DeadlineHandle, ControlAreas.Deadline, null, null,
            cfg.ChainOf(t.Kind), today, cfg, true, ct);
        await db.SaveChangesAsync(ct);
        return changes;
    }

    /// <summary>Керівник: <c>Employment.ManagerPersonId</c>, далі керівник підрозділу; зв'язку з обліковим записом немає — null (Q-33). Сам працівник — не адресат.</summary>
    private async Task<Guid?> ManagerUser(TermEnd t, CancellationToken ct)
    {
        var own = await directory.FindUserByEmployee(t.PersonId, ct);
        foreach (var person in new[] { t.ManagerPersonId, t.DepartmentHeadPersonId })
        {
            if (person is not { } p || p == t.PersonId) continue;
            if (await directory.FindUserByEmployee(p, ct) is { } user && user != own) return user;
        }
        return null;
    }

    /// <param name="moved">Джерело ще має цей строк, але з іншою датою (поза вікном): замінюємо, а не закриваємо.</param>
    public async Task<int> CloseMissing(Guid deadlineId, DateOnly today, bool moved, CancellationToken ct)
    {
        var d = await db.Deadlines.FirstOrDefaultAsync(x => x.Id == deadlineId && (x.Status == DeadlineStatuses.Active || x.Status == DeadlineStatuses.Expired), ct);
        if (d is null) return 0;
        if (moved)
        {
            d.Supersede();
            await CloseTask(d.Id, ControlResolutions.DateChanged, ct);
            await db.SaveChangesAsync(ct);
            return 1;
        }
        var ended = d.EmploymentId is { } employment && await people.GetEmployment(employment, ct) is { EndDate: { } end } && end < today;
        d.Close(ended ? DeadlineCloseReasons.EmploymentEnded : DeadlineCloseReasons.SourceRemoved);
        await CloseTask(d.Id, ended ? ControlResolutions.EmploymentEnded : ControlResolutions.SourceRemoved, ct);
        await db.SaveChangesAsync(ct);
        return 1;
    }

    // ---- Бронювання й відстрочка ----

    public async Task<int> ProcessMilitaryTerm(MilitaryTerm term, Guid recordId, DateOnly today, ControlConfig cfg, CancellationToken ct)
    {
        try
        {
            var record = await db.MilitaryRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recordId, ct);
            if (record is not { IsLive: true } || term.Until(record) is not { } until) return 0;
            var sourceRef = term.RefOf(recordId);
            var changes = 0;
            var live = await db.Deadlines.Where(d => d.SourceRef == sourceRef && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired)).ToListAsync(ct);
            var deadline = live.FirstOrDefault(d => d.DueOn == until);
            foreach (var old in live.Where(d => d.DueOn != until))
            {
                old.Supersede();
                await CloseTask(old.Id, ControlResolutions.DateChanged, ct);
                changes++;
            }
            var placement = (await facts.GetPlacements([record.PersonId], today, ct)).FirstOrDefault();
            var department = placement?.DepartmentId ?? record.DepartmentId;
            // Про відстрочку керівника не повідомляємо: лише ролі військового обліку.
            var reservation = term == MilitaryTerm.Reservation;
            var manager = reservation ? await ReservationManager(record.PersonId, placement, ct) : null;
            if (deadline is null)
            {
                if (await db.Deadlines.AnyAsync(d => d.SourceRef == sourceRef && d.DueOn == until, ct))
                {
                    await db.SaveChangesAsync(ct);
                    return changes;
                }
                deadline = new Deadline(DeadlineAreas.Military, term.DeadlineKind, sourceRef, record.PersonId, placement?.EmploymentId, department, until, manager);
                db.Deadlines.Add(deadline);
                changes++;
            }
            else deadline.SetPlacement(department, manager);
            var managerNotice = reservation && await toggles.IsEnabled(HrControlFeatureKeys.MilitaryManagerNotice, ct);
            changes += await Advance(deadline, term.TaskKind, HrControlPermissionCodes.MilitaryHandle, ControlAreas.Military, reservation ? ControlTaskStages.Task : null, recordId,
                cfg.Reservation, today, cfg, managerNotice, ct);
            await db.SaveChangesAsync(ct);
            return changes;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    private async Task<Guid?> ReservationManager(Guid personId, PersonPlacement? placement, CancellationToken ct)
    {
        if (placement is null) return null;
        var own = await directory.FindUserByEmployee(personId, ct);
        foreach (var person in new[] { placement.ManagerPersonId, placement.DepartmentHeadPersonId })
        {
            if (person is not { } p || p == personId) continue;
            if (await directory.FindUserByEmployee(p, ct) is { } user && user != own) return user;
        }
        return null;
    }

    public async Task<int> CloseReservationIfGone(Guid deadlineId, DateOnly today, CancellationToken ct)
    {
        var d = await db.Deadlines.FirstOrDefaultAsync(x => x.Id == deadlineId && (x.Status == DeadlineStatuses.Active || x.Status == DeadlineStatuses.Expired), ct);
        if (d is null) return 0;
        var recordId = Guid.TryParse(d.SourceRef.AsSpan(d.SourceRef.IndexOf(':') + 1), out var id) ? id : Guid.Empty;
        var record = await db.MilitaryRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is { IsLive: true } && MilitaryTerm.Of(d.SourceRef).Until(record) is { } until)
        {
            if (until == d.DueOn) return 0;
            // Нова дата поза вікном обробки: старий строк замінено, нова дата підхопиться, коли ввійде у вікно.
            d.Supersede();
            await CloseTask(d.Id, ControlResolutions.DateChanged, ct);
        }
        else
        {
            d.Close(DeadlineCloseReasons.SourceRemoved);
            await CloseTask(d.Id, ControlResolutions.SourceRemoved, ct);
        }
        await db.SaveChangesAsync(ct);
        return 1;
    }

    // ---- Кроки й задача ----

    private async Task<int> Advance(
        Deadline d, string taskKind, string permission, string area, string? stage, Guid? recordId, IReadOnlyList<ChainStep> chain, DateOnly today, ControlConfig cfg,
        bool managerNotice, CancellationToken ct)
    {
        var changes = 0;
        if (d.Status == DeadlineStatuses.Active && d.DueOn < today) d.Expire();
        var task = await db.ControlTasks.FirstOrDefaultAsync(t => t.DeadlineId == d.Id, ct);
        var steps = chain.Select(s => s with
        {
            Audiences = s.Audiences.Where(a => managerNotice || !(d.IsMilitary && a == DeadlineAudiences.MilitaryManager)).ToList()
        }).ToList();
        var done = (await db.DeadlineSteps.AsNoTracking().Where(s => s.DeadlineId == d.Id).Select(s => s.ThresholdDays).ToListAsync(ct)).ToHashSet();
        var plan = DeadlinePlanner.Plan(today, d.DueOn, steps, done, task?.Status == ControlTaskStatuses.Open);
        var daysLeft = DeadlinePlanner.DaysLeft(today, d.DueOn);

        // Задача ставиться на першому кроці будь-якого порогу, і лише одна на строк. Порожній список порогів не губить строк.
        if (task is null && (plan is not null || (chain.Count == 0 && daysLeft <= cfg.TaskOnlyThreshold)))
        {
            task = new ControlTask(area, taskKind, $"deadline:{d.Id}", permission, d.DepartmentId, d.PersonId, d.EmploymentId, recordId, d.Id, d.DueOn, today, stage);
            db.ControlTasks.Add(task);
            db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, time.GetUtcNow(), ControlEventKinds.Opened, null));
            changes++;
        }
        else if (task is { IsLive: true })
        {
            task.SetDue(d.DueOn);
            task.Seen(today, d.DepartmentId);
        }
        if (plan is null) return changes;

        var resolved = await recipients.Resolve(d, plan.Audiences, ct);
        var present = plan.Audiences.Where(resolved.ContainsKey).ToList();
        var ids = resolved.Values.SelectMany(v => v).Distinct().ToList();
        var now = time.GetUtcNow();
        db.DeadlineSteps.Add(d.AddStep(plan.Sent, DeadlineStepStatuses.Sent, present, ids, ControlRecipients.ToJson(resolved), now));
        foreach (var skipped in plan.Skipped) db.DeadlineSteps.Add(d.AddStep(skipped, DeadlineStepStatuses.Skipped, [], [], "{}", now));
        return changes + 1;
    }

    private async Task CloseTask(Guid deadlineId, string resolution, CancellationToken ct)
    {
        var task = await db.ControlTasks.FirstOrDefaultAsync(t => t.DeadlineId == deadlineId && (t.Status == ControlTaskStatuses.Open || t.Status == ControlTaskStatuses.Dismissed), ct);
        if (task is null) return;
        var now = time.GetUtcNow();
        task.AutoClose(resolution, now);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.AutoClosed, null, resolution));
    }

    // ---- Військові події ----

    public async Task<int> NewHire(NewHire hire, DateOnly today, CancellationToken ct)
    {
        if (await db.MilitaryRecords.AnyAsync(r => r.PersonId == hire.PersonId && r.RemovedFromSourceAt == null, ct)) return 0;
        var task = await ControlTaskFactory.EnsureLive(db, ControlAreas.Military, ControlTaskKinds.MilitaryNewHire, $"employment:{hire.EmploymentId}",
            HrControlPermissionCodes.MilitaryHandle, hire.DepartmentId, hire.PersonId, hire.EmploymentId, null, today, time.GetUtcNow(), raiseMilitary: true, onlyOnce: true, ct: ct);
        if (task is null) return 0;
        await Save(ct);
        return 1;
    }

    public async Task<int> Dismissed(Guid recordId, DateOnly today, CancellationToken ct)
    {
        var record = await db.MilitaryRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == recordId, ct);
        if (record is null) return 0;
        var task = await ControlTaskFactory.EnsureLive(db, ControlAreas.Military, ControlTaskKinds.MilitaryDismissed, $"military_record:{recordId}",
            HrControlPermissionCodes.MilitaryHandle, record.DepartmentId, record.PersonId, null, recordId, today, time.GetUtcNow(), raiseMilitary: true, onlyOnce: true, ct: ct);
        if (task is null) return 0;
        await Save(ct);
        return 1;
    }

    private async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { db.ChangeTracker.Clear(); }
    }
}

/// <summary>Строк запису військового обліку з ланцюжком нагадувань: бронювання або відстрочка (Q-324). Ланцюжок спільний.</summary>
internal sealed record MilitaryTerm(string DeadlineKind, string TaskKind, string RefPrefix)
{
    public static readonly MilitaryTerm Reservation = new(DeadlineKinds.Reservation, ControlTaskKinds.Reservation, "hradmin.military_record:");
    public static readonly MilitaryTerm Deferral = new(DeadlineKinds.Deferral, ControlTaskKinds.Deferral, "hradmin.military_deferral:");
    public static readonly IReadOnlyList<MilitaryTerm> All = [Reservation, Deferral];

    public string RefOf(Guid recordId) => RefPrefix + recordId;

    public static MilitaryTerm Of(string sourceRef) => sourceRef.StartsWith(Deferral.RefPrefix, StringComparison.Ordinal) ? Deferral : Reservation;

    /// <summary>Дата закінчення; null — броні чи відстрочки немає або вона без строку.</summary>
    public DateOnly? Until(MilitaryRecord r) => this == Reservation ? (r.Reserved ? r.ReservedUntil : null) : (r.Deferred ? r.DeferredUntil : null);
}
