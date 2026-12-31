using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Ретенція (TDD «Ретенція», Q-94): працює й з вимкненими тоглами. Видаляє пачками, подія <c>hr-control.purged</c> несе лише id.</summary>
internal sealed class RetentionJobs(
    HrAdminDbContext db, IEmploymentFacts facts, ISettings settings, TimeProvider time, ILogger<RetentionJobs> logger)
{
    private const int Batch = 200;
    private const int EventChunk = 500;
    private const int ReminderRetentionDays = 400;

    public async Task<int> Run(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var run = new CheckRun(CheckJobs.Retention, now, false);
        var taskIds = new List<Guid>();
        var deadlineIds = new List<Guid>();
        var removed = 0;

        // Позначки нагадувань про облікові дані потрібні лише до наступної річниці.
        var reminderCutoff = today.AddDays(-ReminderRetentionDays);
        while (true)
        {
            db.ChangeTracker.Clear();
            var old = await db.PersonalDataReminders.Where(r => r.DueOn < reminderCutoff).OrderBy(r => r.Id).Take(Batch).ToListAsync(ct);
            if (old.Count == 0) break;
            db.PersonalDataReminders.RemoveRange(old);
            await db.SaveChangesAsync(ct);
            removed += old.Count;
        }

        // Задачі, закриті понад task-retention-days тому.
        var taskCutoff = now.AddDays(-await settings.Get(HrControlSettings.TaskRetentionDays, HrControlSettings.DefaultTaskRetentionDays, ct));
        while (true)
        {
            db.ChangeTracker.Clear();
            var tasks = await db.ControlTasks.Where(t => t.Status != ControlTaskStatuses.Open && t.Status != ControlTaskStatuses.Dismissed && t.ClosedAt < taskCutoff)
                .OrderBy(t => t.Id).Take(Batch).ToListAsync(ct);
            if (tasks.Count == 0) break;
            await RemoveTasks(tasks, ct);
            taskIds.AddRange(tasks.Select(t => t.Id));
            removed += tasks.Count;
            await db.SaveChangesAsync(ct);
        }

        // Строки: закриті, прострочені й замінені понад deadline-retention-days тому (за датою строку). Строк із живою задачею (відкрита чи «не
        // помилка») лишається: його задачу ще ведуть. Закриті задачі строку видаляє лише ретенція задач (task-retention-days), не ця.
        var deadlineCutoff = today.AddDays(-await settings.Get(HrControlSettings.DeadlineRetentionDays, HrControlSettings.DefaultDeadlineRetentionDays, ct));
        var afterDeadline = Guid.Empty;
        while (true)
        {
            db.ChangeTracker.Clear();
            var cursor = afterDeadline;
            var deadlines = await db.Deadlines.Where(d => d.Id.CompareTo(cursor) > 0 && d.Status != DeadlineStatuses.Active && d.DueOn < deadlineCutoff
                                                          && !db.ControlTasks.Any(t => t.DeadlineId == d.Id && (t.Status == ControlTaskStatuses.Open || t.Status == ControlTaskStatuses.Dismissed)))
                .OrderBy(d => d.Id).Take(Batch).ToListAsync(ct);
            if (deadlines.Count == 0) break;
            afterDeadline = deadlines[^1].Id;
            await RemoveDeadlines(deadlines, ct);
            deadlineIds.AddRange(deadlines.Select(d => d.Id));
            removed += deadlines.Count;
            await db.SaveChangesAsync(ct);
        }

        // Записи військового обліку: знято з джерела або працівник не працює понад retention-days-after-exit.
        var exitDays = await settings.Get(HrControlSettings.MilitaryRetentionDaysAfterExit, HrControlSettings.DefaultMilitaryRetentionDaysAfterExit, ct);
        var exitCutoff = now.AddDays(-exitDays);
        var purged = new HashSet<Guid>();
        db.ChangeTracker.Clear();
        var removedRecords = await db.MilitaryRecords.Where(r => r.RemovedFromSourceAt != null && r.RemovedFromSourceAt < exitCutoff).Select(r => r.Id).ToListAsync(ct);
        purged.UnionWith(removedRecords);
        var after = Guid.Empty;
        while (true)
        {
            var page = await db.MilitaryRecords.AsNoTracking().Where(r => r.Id.CompareTo(after) > 0 && r.RemovedFromSourceAt == null).OrderBy(r => r.Id)
                .Select(r => new { r.Id, r.PersonId }).Take(Batch).ToListAsync(ct);
            if (page.Count == 0) break;
            after = page[^1].Id;
            var placements = (await facts.GetPlacements(page.Select(p => p.PersonId).Distinct().ToList(), today, ct)).ToDictionary(p => p.PersonId);
            foreach (var p in page)
                if (placements.TryGetValue(p.PersonId, out var pl) && !pl.Active && pl.LastEnd is { } end && end < today.AddDays(-exitDays)) purged.Add(p.Id);
            if (page.Count < Batch) break;
        }
        foreach (var chunk in purged.Chunk(50))
        {
            db.ChangeTracker.Clear();
            var ids = chunk.ToList();
            var records = await db.MilitaryRecords.Where(r => ids.Contains(r.Id)).ToListAsync(ct);
            db.MilitaryChanges.RemoveRange(await db.MilitaryChanges.Where(c => ids.Contains(c.RecordId)).ToListAsync(ct));
            var tasks = await db.ControlTasks.Where(t => t.MilitaryRecordId != null && ids.Contains(t.MilitaryRecordId.Value)).ToListAsync(ct);
            await RemoveTasks(tasks, ct);
            taskIds.AddRange(tasks.Select(t => t.Id));
            var refs = ids.SelectMany(i => MilitaryTerm.All.Select(t => t.RefOf(i))).ToList();
            var deadlines = await db.Deadlines.Where(d => refs.Contains(d.SourceRef)).ToListAsync(ct);
            await RemoveDeadlines(deadlines, ct);
            deadlineIds.AddRange(deadlines.Select(d => d.Id));
            db.MilitaryRecords.RemoveRange(records);
            removed += records.Count;
            await db.SaveChangesAsync(ct);
        }

        // Журнали: зміни, імпорти й запуски.
        db.ChangeTracker.Clear();
        var changeDays = await settings.Get(HrControlSettings.MilitaryChangeRetentionDays, HrControlSettings.DefaultMilitaryChangeRetentionDays, ct);
        removed += await Drain(db.MilitaryChanges.Where(c => c.At < now.AddDays(-changeDays)), ct);
        var importDays = await settings.Get(HrControlSettings.MilitaryImportRetentionDays, HrControlSettings.DefaultMilitaryImportRetentionDays, ct);
        removed += await Drain(db.MilitaryImports.Where(i => i.StartedAt < now.AddDays(-importDays)), ct);
        var runDays = await settings.Get(HrControlSettings.RunRetentionDays, HrControlSettings.DefaultRunRetentionDays, ct);
        removed += await Drain(db.CheckRuns.Where(r => r.StartedAt < now.AddDays(-runDays)), ct);

        db.ChangeTracker.Clear();
        run.Finish(time.GetUtcNow(), removed, 0, removed, 0, null);
        var taskChunks = taskIds.Distinct().Chunk(EventChunk).ToList();
        var deadlineChunks = deadlineIds.Distinct().Chunk(EventChunk).ToList();
        for (var i = 0; i < Math.Max(taskChunks.Count, deadlineChunks.Count); i++)
            run.RaisePurged(i < taskChunks.Count ? taskChunks[i] : [], i < deadlineChunks.Count ? deadlineChunks[i] : []);
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        if (removed > 0) logger.LogInformation("Ретенція контролю: видалено {Count} рядків", removed);
        return removed;
    }

    private async Task RemoveTasks(List<ControlTask> tasks, CancellationToken ct)
    {
        var ids = tasks.Select(t => t.Id).ToList();
        db.ControlTaskEvents.RemoveRange(await db.ControlTaskEvents.Where(e => ids.Contains(e.TaskId)).ToListAsync(ct));
        db.ControlTasks.RemoveRange(tasks.Where(t => db.Entry(t).State != EntityState.Deleted));
    }

    /// <summary>Строки разом із кроками. Задачі не чіпає: закриту задачу без строку видалить ретенція задач (зв'язку FK немає, картка це витримує).</summary>
    private async Task RemoveDeadlines(List<Deadline> deadlines, CancellationToken ct)
    {
        var ids = deadlines.Select(d => d.Id).ToList();
        db.DeadlineSteps.RemoveRange(await db.DeadlineSteps.Where(s => ids.Contains(s.DeadlineId)).ToListAsync(ct));
        db.Deadlines.RemoveRange(deadlines);
    }

    private async Task<int> Drain<T>(IQueryable<T> query, CancellationToken ct) where T : class
    {
        var total = 0;
        while (true)
        {
            db.ChangeTracker.Clear();
            var rows = await query.Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) return total;
            db.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            total += rows.Count;
        }
    }
}

/// <summary>Синхронізація військового обліку через адаптер з конфігурації (джоба <c>hr-military-sync</c>).</summary>
internal sealed class MilitarySyncJob(
    MilitaryBatchApplier applier, IEnumerable<IMilitarySource> sources, HrAdminDbContext db, IFeatureToggles toggles, MilitaryGate military, TimeProvider time, ILogger<MilitarySyncJob> logger)
{
    public async Task<int> Run(CancellationToken ct)
    {
        if (!await military.IsOn(ct) || !await toggles.IsEnabled(HrControlFeatureKeys.MilitarySync, ct)) return 0;
        var source = sources.FirstOrDefault();
        if (source is null) return 0;
        var run = new CheckRun(CheckJobs.MilitarySync, time.GetUtcNow(), false);
        string? error = null;
        MilitaryImportReport? report = null;
        try
        {
            var batch = await source.Fetch(ct);
            report = await applier.Apply(source.Name, source.Source, batch, new MilitaryApplyOptions(), ct);
            if (report.ConfirmationRequired) error = "confirmation_required";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "sync_failed";
            logger.LogError("Синхронізація військового обліку не вдалась ({ErrorType})", ex.GetType().Name);
        }
        db.ChangeTracker.Clear();
        run.Finish(time.GetUtcNow(), report is null ? 0 : report.Created + report.Updated + report.Unchanged, report?.Created ?? 0, report?.Removed ?? 0, report?.Rejected ?? 0, error);
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return report is null || report.ConfirmationRequired ? 0 : report.Created + report.Updated + report.Removed + report.Restored;
    }
}

internal sealed class HrControlJobs(DeadlineJobs deadlines, DataCheckJobs dataCheck, MilitarySyncJob military, RetentionJobs retention) : IHrControlJobs
{
    public Task<int> RunDeadlines(CancellationToken ct = default) => deadlines.Run(ct);
    public Task<int> RunDataCheck(bool manual = false, CancellationToken ct = default) => dataCheck.Run(manual, ct);
    public Task<int> RunMilitarySync(CancellationToken ct = default) => military.Run(ct);
    public Task<int> RunRetention(CancellationToken ct = default) => retention.Run(ct);
}

/// <summary>
/// Дані кроку й задачі для Notifications (id, коди, дати; без ПІБ, статусу й реквізитів). Військовий облік без юридичного дозволу
/// (<see cref="MilitaryGate"/>) — як вимкнений: даних для повідомлень немає.
/// </summary>
internal sealed class HrControlNoticeDirectory(HrAdminDbContext db, IEmploymentFacts facts, IAccessDirectory directory, IEmployeeDirectory people, MilitaryGate military, TimeProvider time)
    : IHrControlNoticeDirectory
{
    public async Task<HrControlStepNotice?> GetStep(Guid deadlineId, int threshold, CancellationToken ct = default)
    {
        var d = await db.Deadlines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deadlineId, ct);
        if (d is { IsMilitary: true } && !await military.IsOn(ct)) return null;
        var step = await db.DeadlineSteps.AsNoTracking().FirstOrDefaultAsync(s => s.DeadlineId == deadlineId && s.ThresholdDays == threshold, ct);
        if (d is null || step is null) return null;
        var recipients = ControlRecipients.FromJson(step.Recipients);
        var taskId = await db.ControlTasks.AsNoTracking().Where(t => t.DeadlineId == deadlineId).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        var name = d.DepartmentId is { } dep ? (await facts.GetDepartmentNames([dep], ct)).GetValueOrDefault(dep, "") : "";
        var links = new Dictionary<string, string>();
        foreach (var audience in recipients.Keys)
            links[audience] = audience is DeadlineAudiences.Manager or DeadlineAudiences.Cnb
                ? $"/hr-control/notices/{d.Id}"
                : d.IsMilitary ? $"/military/tasks/{taskId}" : $"/hr-control/tasks/{taskId}";
        return new HrControlStepNotice(d.Id, d.Area, d.Kind, DeadlineKinds.Name(d.Kind), name, d.DueOn, DeadlinePlanner.DaysLeft(Kyiv.Today(time), d.DueOn), recipients, links);
    }

    public async Task<PersonalDataReminderRecipient?> GetPersonalDataReminder(Guid reminderId, CancellationToken ct = default)
    {
        var personId = await db.PersonalDataReminders.AsNoTracking().Where(r => r.Id == reminderId).Select(r => (Guid?)r.PersonId).FirstOrDefaultAsync(ct);
        if (personId is not { } person) return null;
        // Між подією й доставкою людину могли звільнити.
        if ((await facts.GetPlacements([person], Kyiv.Today(time), ct)).FirstOrDefault() is not { Active: true }) return null;
        if (await directory.FindUserByEmployee(person, ct) is { } user && (await directory.GetActiveUsers([user], ct)).Count > 0)
            return new PersonalDataReminderRecipient(user, null);
        var email = (await people.GetContacts([person], ct)).FirstOrDefault()?.Email;
        return string.IsNullOrWhiteSpace(email) ? null : new PersonalDataReminderRecipient(null, email);
    }

    public async Task<HrControlTaskNotice?> GetTask(Guid taskId, CancellationToken ct = default)
    {
        var t = await db.ControlTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == taskId, ct);
        if (t is null || (t.IsMilitary && !await military.IsOn(ct))) return null;
        // Задача без підрозділу видима лише з областю «все» — їм і повідомлення.
        var recipients = (t.DepartmentId is { } dep
            ? await directory.FindUsersByPermission(t.Permission, dep, ct)
            : await directory.FindUsersByPermissionInAllScope(t.Permission, ct)).Select(u => u.UserId).Distinct().ToList();
        var name = t.DepartmentId is { } d2 ? (await facts.GetDepartmentNames([d2], ct)).GetValueOrDefault(d2, "") : "";
        var link = t.IsMilitary ? $"/military/tasks/{t.Id}" : $"/hr-control/tasks/{t.Id}";
        var kindName = t.IsMilitary ? ControlTaskKinds.NeutralMilitaryName(t.Kind) : ControlTaskKinds.Name(t.Kind);
        return new HrControlTaskNotice(t.Id, t.Area, t.Kind, kindName, name, link, recipients);
    }

    public async Task<int> CountOpenedTasks(Guid userId, DateOnly day, CancellationToken ct = default)
    {
        var from = Kyiv.StartOf(day);
        var to = Kyiv.StartOf(day.AddDays(1));
        var groups = await db.ControlTasks.AsNoTracking()
            .Where(t => t.Area == ControlAreas.Data && t.NotifiedAt >= from && t.NotifiedAt < to && !t.Permission.StartsWith("hradmin.military."))
            .GroupBy(t => new { t.Permission, t.DepartmentId }).Select(g => new { g.Key.Permission, g.Key.DepartmentId, Count = g.Count() }).ToListAsync(ct);
        var total = 0;
        foreach (var g in groups)
        {
            var users = g.DepartmentId is { } dep
                ? await directory.FindUsersByPermission(g.Permission, dep, ct)
                : await directory.FindUsersByPermissionInAllScope(g.Permission, ct);
            if (users.Any(u => u.UserId == userId)) total += g.Count;
        }
        return total;
    }
}
