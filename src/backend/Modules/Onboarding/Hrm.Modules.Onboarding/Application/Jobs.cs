using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Щоденні задачі Worker (TDD, «Події й фонова робота»). Строки рахуються в календарних днях за Києвом; усі переходи
/// ідемпотентні й наздоганяють пропущені доби (початок «не пізніше сьогодні»), кожне повідомлення — один раз (позначка в рядку).
/// </summary>
internal sealed partial class OnboardingJobs(
    OnboardingDbContext db, ISettings settings, IFeatureToggles toggles, IFutureEmployeeLookup futureEmployees,
    IFileStore files, TimeProvider time, ILogger<OnboardingJobs> logger, IServiceScopeFactory scopes) : IOnboardingJobs
{
    private const int Batch = 100;

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        var today = Kyiv.Today(time);
        var now = time.GetUtcNow();
        var changes = 0;
        var probation = await toggles.IsEnabled(OnboardingModule.ProbationFeature.Key, ct);
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var seen = new List<Guid>();
        while (true)
        {
            var cases = await db.Cases.Where(c => (c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)
                && !seen.Contains(c.Id)).OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (cases.Count == 0) break;
            seen.AddRange(cases.Select(c => c.Id));
            var ids = cases.Select(c => c.Id).ToList();
            var checkpoints = (await db.Checkpoints.Where(x => ids.Contains(x.CaseId)).ToListAsync(ct)).ToLookup(x => x.CaseId);
            foreach (var c in cases)
            {
                if (c.PersonId is null && c.ApplicationId is { } applicationId && await futureEmployees.Get(applicationId, ct) is { } person)
                {
                    c.SetPerson(person);
                    changes++;
                }
                if (c.Status == CaseStatuses.Preboarding && c.StartDate is { } start && start <= today)
                {
                    c.StartProbation();
                    CaseLog.Add(db, c.Id, "started", null, now, new { startDate = start });
                    changes++;
                }
                if (!probation) continue;
                foreach (var checkpoint in checkpoints[c.Id].Where(x => x.Status != CheckpointStatuses.Done))
                {
                    var status = CheckpointRules.StatusFor(checkpoint.Status, checkpoint.DueDate, today, grace);
                    if (status == checkpoint.Status && !(status == CheckpointStatuses.Due && checkpoint.DueNotifiedAt is null)
                        && !(status == CheckpointStatuses.Missed && checkpoint.MissedNotifiedAt is null)) continue;
                    if (status == CheckpointStatuses.Missed)
                    {
                        if (checkpoint.MissedNotifiedAt is null) checkpoint.MarkMissed(now, c);
                        else checkpoint.SetStatus(status);
                    }
                    else
                    {
                        checkpoint.SetStatus(status);
                        if (status == CheckpointStatuses.Due && checkpoint.DueNotifiedAt is null && c.Status != CaseStatuses.Preboarding)
                            checkpoint.MarkDueNotified(now, c);
                    }
                    changes++;
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        if (changes > 0) logger.LogInformation("Щоденна обробка адаптації: змін {Count}", changes);
        return changes;
    }

    public async Task<int> SendReminders(CancellationToken ct = default)
    {
        var today = Kyiv.Today(time);
        var now = time.GetUtcNow();
        var before = await settings.Get(OnboardingSettings.RemindBeforeDays, OnboardingSettings.DefaultRemindBeforeDays, ct);
        var escalateAfter = await settings.Get(OnboardingSettings.EscalateAfterDays, OnboardingSettings.DefaultEscalateAfterDays, ct);
        // Виключеному з автоматизації новачку (БВ-7) про його пункти не нагадуємо й не ескалюємо; пункти інших виконавців — як завжди.
        var exclusions = await AutomationExclusions.Enabled(toggles, ct);
        var events = 0;
        var seen = new List<Guid>();
        while (true)
        {
            var rows = await (from t in db.Tasks
                              join c in db.Cases on t.CaseId equals c.Id
                              where (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval) && t.DueDate != null && !seen.Contains(t.Id)
                                    && (c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)
                                    && ((t.RemindedAt == null && t.DueDate <= today.AddDays(before)) || t.OverdueNotifiedAt == null && t.DueDate < today
                                        || t.EscalatedAt == null && t.DueDate < today.AddDays(-escalateAfter))
                                    && !(exclusions && t.AssigneeKind == AssigneeKinds.Newcomer && db.AutomationExclusions.Any(x => x.CaseId == c.Id && x.ResumedAt == null))
                              orderby t.Id
                              select new { Task = t, Case = c }).Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) break;
            seen.AddRange(rows.Select(r => r.Task.Id));
            foreach (var row in rows)
            {
                var task = row.Task;
                var due = task.DueDate!.Value;
                // Пункт чекає погодження: одне нагадування погоджувачу (керівнику або, без керівника, кадровику), коли строк близько.
                if (task.Status == TaskStatuses.PendingApproval)
                {
                    if (task.RemindedAt is null) { task.RaiseApprovalReminder(row.Case, now); events++; }
                    // Прострочення й ескалація рахуються виконавцю після погодження (Approve скидає позначки).
                    task.MarkOverdue(now);
                    task.MarkEscalated(now);
                    continue;
                }
                if (due < today)
                {
                    if (task.OverdueNotifiedAt is null) { task.RaiseOverdue(row.Case, now, false); events++; }
                    if (task.EscalatedAt is null && (today.DayNumber - due.DayNumber) > escalateAfter) { task.RaiseOverdue(row.Case, now, true); events++; }
                    // Прострочена задача вже не «наближається»: окреме нагадування за N днів не потрібне.
                    task.MarkReminded(now);
                }
                else if (task.RemindedAt is null && due <= today.AddDays(before))
                {
                    task.RaiseDueSoon(row.Case, now);
                    events++;
                }
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        if (await toggles.IsEnabled(OnboardingModule.WorkplaceReminderFeature.Key, ct)) events += await RemindWorkplace(today, ct);
        if (await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) events += await RemindExitTasks(today, now, before, escalateAfter, ct);
        if (await toggles.IsEnabled(OnboardingModule.ProbationFeature.Key, ct)) events += await RemindDecisions(today, ct);
        if (events > 0) logger.LogInformation("Нагадувань адаптації: {Count}", events);
        return events;
    }

    /// <summary>
    /// Керівнику за N днів до виходу (поріг Settings) — підготувати робоче місце; один раз на дату виходу. Якщо всі пункти «Робоче місце» вже
    /// закрито, нагадувати нема про що.
    /// </summary>
    private async Task<int> RemindWorkplace(DateOnly today, CancellationToken ct)
    {
        var days = await settings.Get(OnboardingSettings.WorkplaceRemindDays, OnboardingSettings.DefaultWorkplaceRemindDays, ct);
        if (days <= 0) return 0;
        var horizon = today.AddDays(days);
        var events = 0;
        while (true)
        {
            var cases = await db.Cases.Where(c => c.Status == CaseStatuses.Preboarding && c.StartDate > today && c.StartDate <= horizon
                    && (c.WorkplaceRemindedFor == null || c.WorkplaceRemindedFor != c.StartDate)
                    && (!db.Tasks.Any(t => t.CaseId == c.Id && t.Category == Categories.Workplace)
                        || db.Tasks.Any(t => t.CaseId == c.Id && t.Category == Categories.Workplace
                            && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval))))
                .OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (cases.Count == 0) return events;
            foreach (var c in cases) c.RaiseWorkplaceDue(c.StartDate!.Value);
            events += cases.Count;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Керівнику за 14 і 3 дні (пороги Settings) до кінця ВТ — по одному нагадуванню на поріг.</summary>
    private async Task<int> RemindDecisions(DateOnly today, CancellationToken ct)
    {
        var thresholds = OnboardingSettings.ParseDays(
            await settings.Get(OnboardingSettings.DecisionRemindDays, OnboardingSettings.DefaultDecisionRemindDays, ct), OnboardingSettings.DefaultDecisionRemindDays);
        var maxThreshold = thresholds.Max();
        var horizon = today.AddDays(maxThreshold);
        var events = 0;
        var seen = new List<Guid>();
        while (true)
        {
            var cases = await db.Cases.Where(c => (c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)
                && c.ProbationEndDate != null && c.ProbationEndDate <= horizon && !seen.Contains(c.Id)).OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (cases.Count == 0) break;
            seen.AddRange(cases.Select(c => c.Id));
            foreach (var c in cases)
            {
                var left = c.ProbationEndDate!.Value.DayNumber - today.DayNumber;
                var due = thresholds.Where(t => left <= t && !c.WasDecisionReminded(t)).ToList();
                if (due.Count == 0) continue;
                foreach (var t in due) c.MarkDecisionReminded(t);
                c.RaiseDecisionDue(left);
                events++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return events;
    }

    public async Task<int> PurgeCancelled(CancellationToken ct = default)
    {
        var days = await settings.Get(OnboardingSettings.RetentionDays, OnboardingSettings.DefaultRetentionDays, ct);
        var threshold = time.GetUtcNow().AddDays(-Math.Max(1, days));
        var now = time.GetUtcNow();
        var total = 0;
        var skipped = new List<Guid>();
        while (true)
        {
            var batch = await db.Cases.Where(c => c.Status == CaseStatuses.Cancelled && c.PurgedAt == null && c.CancelledAt < threshold && !skipped.Contains(c.Id))
                .OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var c in batch)
            {
                var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
                try
                {
                    // Файл (об'єкт сховища, потім метадані) видаляється першим: збій лишає справу не знеособленою, і наступна доба повторить.
                    foreach (var task in tasks.Where(t => t.FileId is not null))
                    {
                        await files.Delete(task.FileId!.Value, ct);
                        task.ClearFile();
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Файли справи {CaseId} не видалено; повтор наступної доби", c.Id);
                    skipped.Add(c.Id);
                    db.ChangeTracker.Clear();
                    continue;
                }
                foreach (var task in tasks) task.WipeComment();
                foreach (var x in await db.AutomationExclusions.Where(x => x.CaseId == c.Id).ToListAsync(ct)) x.Wipe();
                var checkpointIds = await db.Checkpoints.Where(x => x.CaseId == c.Id).Select(x => x.Id).ToListAsync(ct);
                // Подія забирає з Notifications листи й повідомлення справи (ПІБ у тексті): ключі містять id справи, задач і точок.
                c.Purge(now, tasks.Select(t => t.Id).ToList(), checkpointIds);
                CaseLog.Add(db, c.Id, "retention", null, now);
                await db.SaveChangesAsync(ct);
                total++;
            }
        }
        if (total > 0) logger.LogInformation("Знеособлено скасованих справ адаптації: {Count}", total);
        if (await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) total += await PurgeExit(now, ct);
        return total;
    }
}
