using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Onboarding.Application;

internal sealed partial class OnboardingJobs
{
    /// <summary>
    /// Звільнення, щодоби о 00:15 за Києвом. Усе ідемпотентне й наздоганяє пропущені доби:
    /// <list type="bullet">
    /// <item>знімок дати закінчення з Org для звірки (тогл <c>offboarding.org-reconcile</c>; в Org нічого не пишемо);</item>
    /// <item><c>in_progress</c> → <c>separated</c>, коли київський час ≥ (останній день + 1) о 00:15 (Settings <c>offboarding.deactivate-at</c>);
    /// відкриті пункти працівника переходять до керівника;</item>
    /// <item>вимкнення облікового запису (тогл <c>offboarding.deactivate-account</c>): один раз, із позначкою, чия справа вимкнула;</item>
    /// <item>нагадування «завтра останній день» — один раз на останній день.</item>
    /// </list>
    /// </summary>
    public async Task<int> RunOffboardingDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return 0;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var at = await OffboardingSettings.ReadDeactivateAt(settings, ct);
        var reconcile = await toggles.IsEnabled(OnboardingFeatureKeys.OrgReconcile, ct);
        var deactivate = await toggles.IsEnabled(OnboardingFeatureKeys.DeactivateAccount, ct);
        var changes = 0;
        var seen = new List<Guid>();
        while (true)
        {
            var cases = await db.ExitCases.Where(c => (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated) && !seen.Contains(c.Id))
                .OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (cases.Count == 0) break;
            seen.AddRange(cases.Select(c => c.Id));
            foreach (var c in cases)
            {
                if (reconcile && c.EmploymentId is { } employmentId)
                {
                    var employment = await employees.GetEmployment(employmentId, ct);
                    var end = employment?.EndDate;
                    if (end != c.OrgEndDate) { c.SetOrgEndDate(end); changes++; }
                }
                if (c.Status == ExitStatuses.InProgress && ExitRules.SeparationDue(c.LastDay, at, now, Kyiv.Zone))
                {
                    var tasks = await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
                    foreach (var task in tasks) task.ReassignLeaverToManager(c);
                    c.Separate(tasks.Count(t => t.IsUnfinished));
                    ExitLog.Add(db, c.Id, "separated", null, now, new { lastDay = c.LastDay });
                    changes++;
                }
                else if (c.Status == ExitStatuses.InProgress && c.LastDay == today.AddDays(1) && c.LastDayRemindedFor != c.LastDay)
                {
                    c.MarkLastDayReminded();
                    changes++;
                }
                // Збереження перед зовнішнім викликом: стан справи не залежить від успіху вимкнення, а наступна доба повторить спробу.
                await db.SaveChangesAsync(ct);
                if (deactivate && c.Status == ExitStatuses.Separated && c.AccountDeactivatedAt is null && c.LeaverUserId is { } leaver)
                    changes += await Deactivate(c, leaver, now, ct);
            }
            db.ChangeTracker.Clear();
        }
        if (changes > 0) logger.LogInformation("Щоденна обробка звільнень: змін {Count}", changes);
        return changes;
    }

    private async Task<int> Deactivate(ExitCase c, Guid leaver, DateTimeOffset now, CancellationToken ct)
    {
        try
        {
            var result = await accounts.Deactivate(leaver, ExitRulesHelper.AccountModule, c.Id.ToString(), ct);
            switch (result)
            {
                case AccountLifecycleResult.Deactivated or AccountLifecycleResult.AlreadyDeactivatedBySame:
                    c.MarkAccountDeactivated(now, true);
                    break;
                case AccountLifecycleResult.AlreadyInactiveByOther:
                    // Обліковий запис уже вимкнено не цією справою: фіксуємо, але назад його ця справа не ввімкне.
                    c.MarkAccountDeactivated(now, false);
                    break;
                default:
                    return 0;
            }
            ExitLog.Add(db, c.Id, "account_deactivated", null, now, new { byCase = c.AccountDeactivatedByCase });
            await db.SaveChangesAsync(ct);
            return 1;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Обліковий запис справи {CaseId} не вимкнено; повтор наступної доби", c.Id);
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    private async Task<int> RemindExitTasks(DateOnly today, DateTimeOffset now, int before, int escalateAfter, CancellationToken ct)
    {
        var events = 0;
        var seen = new List<Guid>();
        while (true)
        {
            var rows = await (from t in db.ExitTasks
                              join c in db.ExitCases on t.CaseId equals c.Id
                              where (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval) && t.DueDate != null && !seen.Contains(t.Id)
                                    && (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated)
                                    && ((t.RemindedAt == null && t.DueDate <= today.AddDays(before)) || t.OverdueNotifiedAt == null && t.DueDate < today
                                        || t.EscalatedAt == null && t.DueDate < today.AddDays(-escalateAfter))
                              orderby t.Id
                              select new { Task = t, Case = c }).Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) break;
            seen.AddRange(rows.Select(r => r.Task.Id));
            foreach (var row in rows)
            {
                var task = row.Task;
                var due = task.DueDate!.Value;
                if (task.Status == TaskStatuses.PendingApproval)
                {
                    if (task.RemindedAt is null) { task.RaiseApprovalReminder(row.Case, now); events++; }
                    task.MarkOverdue(now);
                    task.MarkEscalated(now);
                    continue;
                }
                if (due < today)
                {
                    if (task.OverdueNotifiedAt is null) { task.RaiseOverdue(row.Case, now, false); events++; }
                    if (task.EscalatedAt is null && (today.DayNumber - due.DayNumber) > escalateAfter) { task.RaiseOverdue(row.Case, now, true); events++; }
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
        return events;
    }

    /// <summary>
    /// Ретенція звільнення: скасовані справи знеособлюються за <c>offboarding.cancelled-retention-days</c> (файли пунктів видаляються), а
    /// відповіді анкет стираються за <c>offboarding.interview-retention-days</c>; сама закрита справа, її дати й пункти не чіпаються.
    /// </summary>
    private async Task<int> PurgeExit(DateTimeOffset now, CancellationToken ct)
    {
        var total = 0;
        var cancelledDays = await settings.Get(OffboardingSettings.CancelledRetentionDays, OffboardingSettings.DefaultCancelledRetentionDays, ct);
        var cancelledBefore = now.AddDays(-Math.Max(1, cancelledDays));
        var skipped = new List<Guid>();
        while (true)
        {
            var batch = await db.ExitCases.Where(c => c.Status == ExitStatuses.Cancelled && c.PurgedAt == null && c.CancelledAt < cancelledBefore && !skipped.Contains(c.Id))
                .OrderBy(c => c.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var c in batch)
            {
                var tasks = await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
                try
                {
                    foreach (var task in tasks.Where(t => t.FileId is not null))
                    {
                        await files.Delete(task.FileId!.Value, ct);
                        task.ClearFile();
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Файли справи звільнення {CaseId} не видалено; повтор наступної доби", c.Id);
                    skipped.Add(c.Id);
                    db.ChangeTracker.Clear();
                    continue;
                }
                foreach (var task in tasks) task.WipeComment();
                foreach (var interview in await db.ExitInterviews.Where(i => i.CaseId == c.Id && i.AnswersPurgedAt == null).ToListAsync(ct)) interview.Wipe(now);
                c.Purge(now, tasks.Select(t => t.Id).ToList());
                ExitLog.Add(db, c.Id, "retention", null, now);
                await db.SaveChangesAsync(ct);
                total++;
            }
        }

        var interviewDays = await settings.Get(OffboardingSettings.InterviewRetentionDays, OffboardingSettings.DefaultInterviewRetentionDays, ct);
        var interviewBefore = now.AddDays(-Math.Max(1, interviewDays));
        while (true)
        {
            var batch = await db.ExitInterviews.Where(i => i.AnswersPurgedAt == null && i.SubmittedAt < interviewBefore).OrderBy(i => i.Id).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var interview in batch) interview.Wipe(now);
            await db.SaveChangesAsync(ct);
            total += batch.Count;
        }
        if (total > 0) logger.LogInformation("Ретенція звільнень: оброблено {Count}", total);
        return total;
    }
}
