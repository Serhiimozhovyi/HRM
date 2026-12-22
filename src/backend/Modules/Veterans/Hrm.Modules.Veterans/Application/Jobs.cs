using Hrm.Modules.Access.Contracts;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Veterans.Application;

/// <summary>
/// Джоби Veterans. Кожен елемент — у власному DI-scope (збій одного не зупиняє решту), вибірки — keyset-сторінками до кінця. Нагадування й синхронізація
/// працюють лише з увімкненим супроводом (через <see cref="VeteransGate"/>, тобто й з висновком юриста поза Local, CI і Testing), ретенція — з тоглом модуля.
/// </summary>
internal sealed class VeteransJobs(
    VeteransDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, VeteransGate gate, ISettings settings, IEmploymentFacts facts, IAccessDirectory users,
    TimeProvider time, ILogger<VeteransJobs> logger) : IVeteransJobs
{
    private const int Batch = 200;

    public async Task<int> RunReminders(CancellationToken ct = default)
    {
        if (!await gate.IsRemindersOn(ct)) return 0;
        var today = Kyiv.Today(time);
        var yesterday = today.AddDays(-1);
        var days = Math.Clamp(await settings.Get(VeteransSettings.MeetingReminderDays, VeteransSettings.DefaultMeetingReminderDays, ct), 0, 60);
        var edge = today.AddDays(days);
        var open = RequestStatuses.Open.ToList();
        var closed = VeteranStages.Closed;
        var done = 0;

        // 1. Наступні дії: у день строку й наступного дня після нього.
        var after = Guid.Empty;
        while (true)
        {
            var ids = await db.Requests.AsNoTracking().Where(r => r.Id.CompareTo(after) > 0 && open.Contains(r.Status) && r.NextActionText != ""
                                                                  && (r.NextActionDueOn == today || r.NextActionDueOn == yesterday)
                                                                  && db.Cases.Any(c => c.Id == r.CaseId && c.Stage != closed))
                .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.RemindAction(id, today, c), ct);
            if (ids.Count < Batch) break;
            after = ids[^1];
        }

        // 2. Зустрічі: від N днів до зустрічі; кожну дату — один раз.
        after = Guid.Empty;
        while (true)
        {
            var ids = await db.Cases.AsNoTracking().Where(c => c.Id.CompareTo(after) > 0 && c.Stage != closed && c.NextMeetingOn != null && c.NextMeetingOn >= today && c.NextMeetingOn <= edge)
                .OrderBy(c => c.Id).Select(c => c.Id).Take(Batch).ToListAsync(ct);
            foreach (var id in ids) done += await Each(id.ToString(), (w, c) => w.RemindMeeting(id, today, days, c), ct);
            if (ids.Count < Batch) break;
            after = ids[^1];
        }
        return done;
    }

    public async Task<int> RunSync(CancellationToken ct = default)
    {
        if (!await gate.IsSupportOn(ct)) return 0;
        var today = Kyiv.Today(time);
        var closed = VeteranStages.Closed;
        var done = 0;
        var after = Guid.Empty;
        while (true)
        {
            var batch = await db.Cases.AsNoTracking().Where(c => c.Id.CompareTo(after) > 0 && c.Stage != closed).OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.PersonId, c.DepartmentId, c.CoordinatorUserId }).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            var placements = (await facts.GetPlacements(batch.Select(b => b.PersonId).Distinct().ToList(), today, ct)).ToDictionary(p => p.PersonId);
            // Хто має case.write у підрозділі картки після звірки: один пакетний запит на сторінку (без запиту на кожну картку).
            Guid? Target(Guid? current, PersonPlacement? p) => p is { Active: true } ? p.DepartmentId : current;
            var targets = batch.Select(b => Target(b.DepartmentId, placements.GetValueOrDefault(b.PersonId))).Where(d => d is not null).Select(d => d!.Value).Distinct().ToList();
            var writers = targets.Count == 0 ? new Dictionary<Guid, IReadOnlyList<UserRef>>() : await users.FindUsersByPermission(VeteransPermissionCodes.CaseWrite, targets, ct);
            var everywhere = (await users.FindUsersByPermissionInAllScope(VeteransPermissionCodes.CaseWrite, ct)).Select(u => u.UserId).ToHashSet();
            foreach (var item in batch)
            {
                if (!placements.TryGetValue(item.PersonId, out var placement)) continue;
                var target = Target(item.DepartmentId, placement);
                var inScope = everywhere.Contains(item.CoordinatorUserId)
                              || (target is { } t && writers.TryGetValue(t, out var list) && list.Any(u => u.UserId == item.CoordinatorUserId));
                done += await Each(item.Id.ToString(), (w, c) => w.Sync(item.Id, placement, inScope, today, c), ct);
            }
            if (batch.Count < Batch) break;
            after = batch[^1].Id;
        }
        return done;
    }

    public async Task<int> RunRetention(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(VeteransFeatureKeys.Module, ct)) return 0;
        var days = Math.Clamp(await settings.Get(VeteransSettings.CaseRetentionDays, VeteransSettings.DefaultCaseRetentionDays, ct), 30, 3650);
        var before = Kyiv.Today(time).AddDays(-days);
        var done = 0;
        while (true)
        {
            var ids = await db.Cases.AsNoTracking().Where(c => c.Stage == VeteranStages.Closed && c.ClosedOn != null && c.ClosedOn < before).OrderBy(c => c.Id)
                .Select(c => c.Id).Take(Batch).ToListAsync(ct);
            var removed = 0;
            foreach (var id in ids) removed += await Each(id.ToString(), (w, c) => w.Purge(id, before, c), ct);
            done += removed;
            if (ids.Count < Batch || removed == 0) break;
        }

        // Оброблені підказки з військового обліку (прийняті й відхилені) — за veterans.suggestion-retention-days після рішення; відкриті лишаються.
        var suggestionDays = Math.Clamp(await settings.Get(VeteransSettings.SuggestionRetentionDays, VeteransSettings.DefaultSuggestionRetentionDays, ct), 1, 3650);
        var handledBefore = time.GetUtcNow().AddDays(-suggestionDays);
        var open = SuggestionStatuses.Open;
        while (true)
        {
            var batch = await db.Suggestions.Where(x => x.Status != open && x.HandledAt != null && x.HandledAt < handledBefore).OrderBy(x => x.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            db.Suggestions.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            done += batch.Count;
            if (batch.Count < Batch) break;
        }

        done += await PurgePosts(ct);
        return done;
    }

    /// <summary>
    /// Дописи (PR 3): відхилені — за <c>veterans.rejected-post-retention-days</c> після рішення, опубліковані — за <c>veterans.post-retention-days</c> після публікації
    /// (з історією й публікаціями; знахідка лишається для дедуплікації; подія <see cref="VeteranPostPurged"/> — Notifications стирає листи й повідомлення
    /// розсилки); знахідки без допису — за <c>veterans.dedupe-days</c>. Через відстежувані сутності (аудит).
    /// </summary>
    private async Task<int> PurgePosts(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rejectedBefore = now.AddDays(-Math.Clamp(await settings.Get(VeteransSettings.RejectedPostRetentionDays, VeteransSettings.DefaultRejectedPostRetentionDays, ct), 1, 3650));
        var publishedBefore = now.AddDays(-Math.Clamp(await settings.Get(VeteransSettings.PostRetentionDays, VeteransSettings.DefaultPostRetentionDays, ct), 30, 3650));
        var foundBefore = now.AddDays(-Math.Clamp(await settings.Get(VeteransSettings.DedupeDays, VeteransSettings.DefaultDedupeDays, ct), 1, 3650));
        string rejected = PostStatuses.Rejected, published = PostStatuses.Published;
        var done = 0;
        while (true)
        {
            var posts = await db.Posts.Where(p => (p.Status == rejected && p.ReviewedAt != null && p.ReviewedAt < rejectedBefore)
                                                  || (p.Status == published && p.PublishedAt != null && p.PublishedAt < publishedBefore))
                .OrderBy(p => p.Id).Take(Batch).ToListAsync(ct);
            if (posts.Count == 0) break;
            var ids = posts.Select(p => p.Id).ToList();
            db.PostEvents.RemoveRange(await db.PostEvents.Where(e => ids.Contains(e.PostId)).ToListAsync(ct));
            var publications = await db.Publications.Where(x => ids.Contains(x.PostId)).ToListAsync(ct);
            db.Publications.RemoveRange(publications);
            db.Posts.RemoveRange(posts);
            // Notifications стирає листи й повідомлення розсилки цих публікацій у тій самій транзакції з видаленням (outbox).
            var distributed = publications.Where(x => x.Adapter != PublicationAdapters.Manual).Select(x => x.Id).ToList();
            if (distributed.Count > 0) db.Publish(new VeteranPostPurged(distributed), time);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            done += posts.Count;
            if (posts.Count < Batch) break;
        }
        while (true)
        {
            var items = await db.FoundItems.Where(f => f.FoundAt < foundBefore && !db.Posts.Any(p => p.FoundItemId == f.Id)).OrderBy(f => f.Id).Take(Batch).ToListAsync(ct);
            if (items.Count == 0) break;
            db.FoundItems.RemoveRange(items);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            done += items.Count;
            if (items.Count < Batch) break;
        }
        return done;
    }

    /// <summary>
    /// <c>veterans-monitoring</c> (кожні 15 хв): спершу завислі запуски стають <c>failed</c> (<see cref="VeteranMonitoringStarter.FailStale"/>); після
    /// <c>veterans.monitoring-time</c> за Києвом — один запуск за розкладом на день (унікальний ключ), AI-задача без автора. Поки триває ручна перевірка, запуск
    /// дня не ставиться (наступний прохід джоби). Запуск без задачі (збій між збереженням і постановкою) ставиться повторно тим самим ключем дедуплікації. Без
    /// активних джерел нічого не робить.
    /// </summary>
    public async Task<int> RunMonitoring(CancellationToken ct = default)
    {
        if (!await gate.IsMonitoringOn(ct) || !await toggles.IsEnabled(AiFeatureKeys.Tasks, ct)) return 0;
        var now = time.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var vdb = sp.GetRequiredService<VeteransDbContext>();
        var starter = sp.GetRequiredService<VeteranMonitoringStarter>();
        await starter.FailStale(ct);
        var at = await settings.Get(VeteransSettings.MonitoringTime, VeteransSettings.DefaultMonitoringTime, ct);
        if (TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Kyiv.Zone).DateTime) < at) return 0;
        var today = Kyiv.Today(time);
        var run = await vdb.Runs.FirstOrDefaultAsync(r => r.Trigger == MonitoringTriggers.Schedule && r.RunOn == today, ct);
        if (run is not null && (run.AiTaskId is not null || !run.IsActive)) return 0;
        // Ручна перевірка ще триває: запуск дня чекає наступного проходу джоби (кожні 15 хв), щоб дві задачі не йшли паралельно.
        string queued = MonitoringRunStatuses.Queued, manual = MonitoringTriggers.Manual;
        if (await vdb.Runs.AnyAsync(r => r.Status == queued && r.Trigger == manual, ct)) return 0;
        var sources = await starter.ActiveSources(ct);
        if (sources.Count == 0) return 0;
        if (run is null)
        {
            run = new MonitoringRun(MonitoringTriggers.Schedule, null, today);
            vdb.Runs.Add(run);
            try
            {
                await vdb.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (VeteranDb.IsUnique(ex))
            {
                // Паралельний Worker уже створив запуск дня.
                return 0;
            }
        }
        try
        {
            var handle = await starter.Enqueue(run, sources, ct);
            run.Queued(handle.TaskId);
            await vdb.SaveChangesAsync(ct);
            return 1;
        }
        catch (Hrm.Platform.Domain.AppException ex)
        {
            // Задачу не поставлено (тип вимкнено між перевіркою й постановкою тощо): запуск дня failed, керівник моніторингу отримує повідомлення.
            logger.LogWarning("veterans-monitoring: AI-задачу не поставлено ({Code})", ex.Code);
            run.Fail(time.GetUtcNow());
            await vdb.SaveChangesAsync(ct);
            return 0;
        }
    }

    public async Task<int> RunMilitaryLink(CancellationToken ct = default)
    {
        if (!await gate.IsMilitaryLinkOn(ct)) return 0;
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<VeteranMilitaryLink>().Run(ct);
    }

    private async Task<int> Each(string key, Func<VeteransWorker, CancellationToken, Task<bool>> action, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<VeteransWorker>(), ct) ? 1 : 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Лише id й тип помилки: тексти запитів і нотаток у журнал не йдуть.
            logger.LogWarning("Елемент {Key} не оброблено джобою ({ErrorType}); наступний запуск спробує знову", key, ex.GetType().Name);
            return 0;
        }
    }
}

/// <summary>Обробка одного елемента джобою (власний scope = власний <see cref="VeteransDbContext"/>).</summary>
internal sealed class VeteransWorker(VeteransDbContext db, VeteranHistory history, TimeProvider time)
{
    /// <summary>
    /// Крок спершу вставляється разом з подією в одній транзакції: конфлікт унікального ключа <c>(subject_key, kind, due_on)</c> означає «уже надіслано».
    /// Зміна строку (новий <c>due_on</c>) дає новий ключ, тож нове нагадування буде.
    /// </summary>
    public async Task<bool> RemindAction(Guid requestId, DateOnly today, CancellationToken ct)
    {
        var r = await db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestId && RequestStatuses.Open.Contains(x.Status), ct);
        if (r is not { HasNextAction: true }) return false;
        var c = await db.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.CaseId && x.Stage != VeteranStages.Closed, ct);
        if (c is null) return false;
        var due = r.NextActionDueOn!.Value;
        if (VeteranRules.ActionReminderKind(due, today) is not { } kind) return false;
        var recipient = VeteranRules.ReminderRecipient(r.NextActionAssigneeUserId, c.CoordinatorUserId);
        if (await db.ReminderSteps.AnyAsync(s => s.SubjectKey == ReminderSubjects.Request(r.Id) && s.Kind == kind && s.DueOn == due, ct)) return false;
        db.ReminderSteps.Add(new ReminderStep(ReminderSubjects.Request(r.Id), kind, due, recipient, time.GetUtcNow()));
        db.Publish(new VeteranNextActionDue(r.Id, c.Id, recipient, due, kind == ReminderKinds.Overdue), time);
        return await SaveOnce(ct);
    }

    public async Task<bool> RemindMeeting(Guid caseId, DateOnly today, int days, CancellationToken ct)
    {
        var c = await db.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == caseId && x.Stage != VeteranStages.Closed, ct);
        if (c?.NextMeetingOn is not { } meeting || !VeteranRules.MeetingReminderDue(meeting, today, days)) return false;
        var subject = ReminderSubjects.Meeting(c.Id);
        if (await db.ReminderSteps.AnyAsync(s => s.SubjectKey == subject && s.Kind == ReminderKinds.Meeting && s.DueOn == meeting, ct)) return false;
        db.ReminderSteps.Add(new ReminderStep(subject, ReminderKinds.Meeting, meeting, c.CoordinatorUserId, time.GetUtcNow()));
        db.Publish(new VeteranMeetingSoon(c.Id, c.CoordinatorUserId, meeting), time);
        return await SaveOnce(ct);
    }

    private async Task<bool> SaveOnce(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (VeteranDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>
    /// Підрозділ (область картки) з Org; закінчення трудових відносин лише позначається (<c>employment_ended_on</c>, подія історії, вид вхідних) — картку джоба не
    /// закриває (Q-129). Кожна зміна має подію історії: <c>department_changed</c>, <c>employment_ended</c>, <c>employment_resumed</c> (повторний прийом знімає
    /// позначку), <c>coordinator_out_of_scope</c> (координатор без <c>case.write</c> у підрозділі картки: він і далі бачить і веде свою картку, а керівник супроводу
    /// отримує вид вхідних). Версію картки не змінює: відкрита картка не отримує хибного 409.
    /// </summary>
    public async Task<bool> Sync(Guid caseId, PersonPlacement placement, bool coordinatorInScope, DateOnly today, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == caseId && x.Stage != VeteranStages.Closed, ct);
        if (c is null) return false;
        var changed = false;
        if (placement.Active)
        {
            if (c.DepartmentId != placement.DepartmentId)
            {
                history.Add(c.Id, null, null, CaseEventKinds.DepartmentChanged, [VeteranHistory.Change("department", c.DepartmentId?.ToString(), placement.DepartmentId?.ToString())]);
                changed = true;
            }
            if (c.EmploymentEndedOn is { } was)
            {
                history.Add(c.Id, null, null, CaseEventKinds.EmploymentResumed, [VeteranHistory.Change("employmentEndedOn", was, null)]);
                changed = true;
            }
            if (changed) c.SyncPlacement(placement.DepartmentId, null);
        }
        else if (c.EmploymentEndedOn is null && placement.LastEnd is { } ended)
        {
            c.SyncPlacement(c.DepartmentId, ended);
            history.Add(c.Id, null, null, CaseEventKinds.EmploymentEnded, [VeteranHistory.Change("employmentEndedOn", null, ended)]);
            changed = true;
        }

        DateOnly? mark = coordinatorInScope ? null : c.CoordinatorOutOfScopeSince ?? today;
        if (mark != c.CoordinatorOutOfScopeSince)
        {
            if (mark is not null)
                history.Add(c.Id, null, null, CaseEventKinds.CoordinatorOutOfScope, [VeteranHistory.Change("coordinatorInScope", "true", "false")]);
            c.MarkCoordinatorScope(mark);
            changed = true;
        }
        if (!changed) return false;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Закрита картка за строком ретенції: історія, кроки нагадувань, запити й сама картка (через відстежувані сутності, щоб аудит бачив видалення; EF видаляє
    /// залежні рядки раніше за картку, FK <c>Restrict</c>) і подія <see cref="VeteranCasePurged"/> для Notifications.
    /// </summary>
    public async Task<bool> Purge(Guid caseId, DateOnly before, CancellationToken ct)
    {
        var c = await db.Cases.FirstOrDefaultAsync(x => x.Id == caseId && x.Stage == VeteranStages.Closed && x.ClosedOn != null && x.ClosedOn < before, ct);
        if (c is null) return false;
        var requests = await db.Requests.Where(r => r.CaseId == caseId).ToListAsync(ct);
        var subjects = requests.Select(r => ReminderSubjects.Request(r.Id)).Append(ReminderSubjects.Meeting(caseId)).ToList();
        db.ReminderSteps.RemoveRange(await db.ReminderSteps.Where(s => subjects.Contains(s.SubjectKey)).ToListAsync(ct));
        db.Events.RemoveRange(await db.Events.Where(e => e.CaseId == caseId).ToListAsync(ct));
        db.Requests.RemoveRange(requests);
        // Підказки, що посилаються на картку (update_category чи прийнята), стираються разом з нею (FK Restrict).
        db.Suggestions.RemoveRange(await db.Suggestions.Where(x => x.CaseId == caseId).ToListAsync(ct));
        db.Cases.Remove(c);
        // Notifications стирає повідомлення картки й запитів у тій самій транзакції з видаленням (outbox).
        db.Publish(new VeteranCasePurged(caseId, requests.Select(r => r.Id).ToList()), time);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
