using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Знімок налаштувань одного запуску <c>offboarding-daily</c>: однаковий для всіх справ запуску.</summary>
internal sealed record ExitRun(DateTimeOffset Now, DateOnly Today, TimeOnly DeactivateAt, bool Reconcile, bool Deactivate);

internal sealed partial class OnboardingJobs
{
    /// <summary>Закриті й відкликані звернення про намір звільнитися зберігаються 180 днів, незакриті — рік (ADR-0041). Працює й з вимкненим тоглом.</summary>
    public async Task<int> PurgeLeaveIntents(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var (closed, stale) = (now.AddDays(-180), now.AddDays(-365));
        var old = await db.LeaveIntents.Where(i => i.ClosedAt < closed || i.SubmittedAt < stale).OrderBy(i => i.SubmittedAt).Take(500).ToListAsync(ct);
        if (old.Count == 0) return 0;
        db.LeaveIntents.RemoveRange(old);
        await db.SaveChangesAsync(ct);
        return old.Count;
    }

    /// <summary>
    /// Звільнення, щогодини о :15 за Києвом (Worker): перехід справи настає з першим запуском, не раніше за (останній день + 1) о
    /// <c>offboarding.deactivate-at</c>. Кожна справа обробляється у власному DI-скоупі й DbContext (<see cref="ExitCaseWorker"/>): збій однієї справи
    /// (Org, Access, конфлікт збереження) не зачіпає інших, а наступний запуск повторює. Усе ідемпотентне:
    /// <list type="bullet">
    /// <item>незавершене повернення облікового запису (справу повернули в роботу, а Reactivate чи друге збереження не відбулися) — довершується;</item>
    /// <item>знімок дати закінчення з Org для звірки (тогл <c>offboarding.org-reconcile</c>; в Org нічого не пишемо);</item>
    /// <item><c>in_progress</c> → <c>separated</c>; відкриті пункти працівника переходять до керівника;</item>
    /// <item>вимкнення облікового запису (тогл <c>offboarding.deactivate-account</c>) окремим збереженням після переходу; наздоганяє й закриті
    /// справи, у яких обліковий запис ще не вимкнено (тогл був вимкнений чи Access був недоступний);</item>
    /// <item>нагадування «завтра останній день» — один раз на останній день.</item>
    /// </list>
    /// </summary>
    public async Task<int> RunOffboardingDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return 0;
        var run = new ExitRun(time.GetUtcNow(), Kyiv.Today(time), await OffboardingSettings.ReadDeactivateAt(settings, ct),
            await toggles.IsEnabled(OnboardingFeatureKeys.OrgReconcile, ct), await toggles.IsEnabled(OnboardingFeatureKeys.DeactivateAccount, ct));
        var changes = 0;
        Guid? after = null;
        while (true)
        {
            var query = db.ExitCases.AsNoTracking().Where(c => c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated
                || (run.Deactivate && c.Status == ExitStatuses.Closed && c.AccountDeactivatedAt == null && c.LeaverUserId != null && c.AccountIssue == null));
            if (after is { } last) query = query.Where(c => c.Id.CompareTo(last) > 0);
            var ids = await query.OrderBy(c => c.Id).Select(c => c.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0) break;
            after = ids[^1];
            foreach (var id in ids)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    changes += await scope.ServiceProvider.GetRequiredService<ExitCaseWorker>().Daily(id, run, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Справу звільнення {CaseId} не оброблено; повтор на наступному запуску", id);
                }
            }
        }
        if (changes > 0) logger.LogInformation("Обробка звільнень: змін {Count}", changes);
        return changes;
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
    /// Ретенція звільнення: скасовані справи знеособлюються за <c>offboarding.cancelled-retention-days</c> від скасування (файли пунктів
    /// видаляються), кожна у власному скоупі; відповіді анкет стираються за <c>offboarding.interview-retention-days</c> від останнього дня
    /// (TDD, «Ретенція»). Сама закрита справа, її дати й пункти не чіпаються.
    /// </summary>
    private async Task<int> PurgeExit(DateTimeOffset now, CancellationToken ct)
    {
        var total = 0;
        var cancelledBefore = now.AddDays(-await OffboardingSettings.ReadCancelledRetentionDays(settings, ct));
        Guid? after = null;
        while (true)
        {
            var query = db.ExitCases.AsNoTracking().Where(c => c.Status == ExitStatuses.Cancelled && c.PurgedAt == null && c.CancelledAt < cancelledBefore);
            if (after is { } last) query = query.Where(c => c.Id.CompareTo(last) > 0);
            var ids = await query.OrderBy(c => c.Id).Select(c => c.Id).Take(Batch).ToListAsync(ct);
            if (ids.Count == 0) break;
            after = ids[^1];
            foreach (var id in ids)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    total += await scope.ServiceProvider.GetRequiredService<ExitCaseWorker>().PurgeCancelled(id, now, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Справу звільнення {CaseId} не знеособлено; повтор наступної доби", id);
                }
            }
        }

        var lastDayBefore = Kyiv.Today(time).AddDays(-await OffboardingSettings.ReadInterviewRetentionDays(settings, ct));
        while (true)
        {
            var batch = await (from i in db.ExitInterviews
                               join c in db.ExitCases on i.CaseId equals c.Id
                               where i.AnswersPurgedAt == null && c.LastDay < lastDayBefore
                               orderby i.Id
                               select i).Take(Batch).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var interview in batch) interview.Wipe(now);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count;
        }
        if (total > 0) logger.LogInformation("Ретенція звільнень: оброблено {Count}", total);
        return total;
    }
}

/// <summary>
/// Обробка однієї справи звільнення у власному скоупі (свій <see cref="OnboardingDbContext"/> і Access): стан справи зберігається до зовнішнього
/// виклику, а результат виклику — окремим збереженням. Тож вимкнений обліковий запис без позначки в справі неможливий, а позначка без вимкнення —
/// лише до наступного запуску.
/// </summary>
internal sealed class ExitCaseWorker(
    OnboardingDbContext db, IUserAccountLifecycle accounts, IEmployeeDirectory employees, IFileStore files, ILogger<ExitCaseWorker> logger)
{
    public async Task<int> Daily(Guid id, ExitRun run, CancellationToken ct)
    {
        var c = await db.ExitCases.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return 0;
        var changes = 0;

        // Справу повернули в роботу, але обліковий запис не ввімкнули (збій Access чи другого збереження): довершуємо.
        if (c.Status == ExitStatuses.InProgress && c.AccountDeactivatedAt is not null)
            changes += await Reactivate(c, run.Now, ct);

        if (c.IsActive)
        {
            var dirty = false;
            if (run.Reconcile && c.EmploymentId is { } employmentId)
            {
                var end = (await employees.GetEmployment(employmentId, ct))?.EndDate;
                if (end != c.OrgEndDate) { c.SetOrgEndDate(end); dirty = true; }
            }
            if (c.Status == ExitStatuses.InProgress && ExitRules.SeparationDue(c.LastDay, run.DeactivateAt, run.Now, Kyiv.Zone))
            {
                var tasks = await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
                foreach (var task in tasks) task.ReassignLeaverToManager(c);
                c.Separate(tasks.Count(t => t.IsUnfinished));
                ExitLog.Add(db, c.Id, "separated", null, run.Now, new { lastDay = c.LastDay });
                dirty = true;
            }
            else if (c.Status == ExitStatuses.InProgress && c.LastDay == run.Today.AddDays(1) && c.LastDayRemindedFor != c.LastDay)
            {
                c.MarkLastDayReminded();
                dirty = true;
            }
            if (dirty)
            {
                // Перше збереження — до зовнішнього виклику: перехід справи не залежить від успіху вимкнення.
                await db.SaveChangesAsync(ct);
                changes++;
            }
        }

        if (run.Deactivate && (c.Status == ExitStatuses.Separated || c.Status == ExitStatuses.Closed)
            && c.AccountDeactivatedAt is null && c.AccountIssue is null && c.LeaverUserId is { } leaver)
            changes += await Deactivate(c, leaver, run.Now, ct);
        return changes;
    }

    private async Task<int> Deactivate(ExitCase c, Guid leaver, DateTimeOffset now, CancellationToken ct)
    {
        AccountLifecycleResult result;
        try
        {
            result = await accounts.Deactivate(leaver, ExitRulesHelper.AccountModule, c.Id.ToString(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Справа вже збережена («звільнено»); позначки вимкнення немає — наступний запуск повторить.
            logger.LogWarning(ex, "Обліковий запис справи {CaseId} не вимкнено; повтор на наступному запуску", c.Id);
            return 0;
        }
        switch (result)
        {
            case AccountLifecycleResult.Deactivated or AccountLifecycleResult.AlreadyDeactivatedBySame:
                c.MarkAccountDeactivated(now, true);
                ExitLog.Add(db, c.Id, "account_deactivated", null, now, new { byCase = true });
                break;
            case AccountLifecycleResult.AlreadyInactiveByOther:
                // Обліковий запис уже вимкнено не цією справою: фіксуємо, але назад його ця справа не ввімкне.
                c.MarkAccountDeactivated(now, false);
                ExitLog.Add(db, c.Id, "account_deactivated", null, now, new { byCase = false });
                break;
            case AccountLifecycleResult.NotFound:
                // Автоматично не вийде: кадровик отримує вхідну дію «вимкніть доступ вручну» і може вказати інший обліковий запис.
                c.MarkAccountIssue(ExitAccountIssues.UserNotFound);
                ExitLog.Add(db, c.Id, "account_issue", null, now, new { issue = ExitAccountIssues.UserNotFound });
                break;
            default:
                return 0;
        }
        await db.SaveChangesAsync(ct);
        return 1;
    }

    private async Task<int> Reactivate(ExitCase c, DateTimeOffset now, CancellationToken ct)
    {
        if (c.AccountDeactivatedByCase && c.LeaverUserId is { } leaver)
            // Ідемпотентно: Reactivated, AlreadyActive (уже ввімкнено) чи NotOwner (запис тепер чужий) — справа вимкнення більше не тримає.
            await accounts.Reactivate(leaver, ExitRulesHelper.AccountModule, c.Id.ToString(), ct);
        c.ClearAccountDeactivation();
        ExitLog.Add(db, c.Id, "account_reactivated", null, now);
        await db.SaveChangesAsync(ct);
        return 1;
    }

    /// <summary>Знеособлення скасованої справи: файл (об'єкт сховища, потім метадані) видаляється першим, тож збій лишає справу для повтору.</summary>
    public async Task<int> PurgeCancelled(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var c = await db.ExitCases.FirstOrDefaultAsync(x => x.Id == id && x.Status == ExitStatuses.Cancelled && x.PurgedAt == null, ct);
        if (c is null) return 0;
        var tasks = await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
        foreach (var task in tasks.Where(t => t.FileId is not null))
        {
            await files.Delete(task.FileId!.Value, ct);
            task.ClearFile();
        }
        foreach (var task in tasks) task.WipeComment();
        foreach (var interview in await db.ExitInterviews.Where(i => i.CaseId == c.Id && i.AnswersPurgedAt == null).ToListAsync(ct)) interview.Wipe(now);
        c.Purge(now, tasks.Select(t => t.Id).ToList());
        ExitLog.Add(db, c.Id, "retention", null, now);
        await db.SaveChangesAsync(ct);
        return 1;
    }
}
