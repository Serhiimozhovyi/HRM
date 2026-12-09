using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.AiTasks.Application;

internal sealed class AiTaskJobs(
    AiDbContext db, TaskTransitions transitions, ISettings settings, TimeProvider time, ILogger<AiTaskJobs> log) : IAiTaskJobs
{
    private const int Batch = 100;

    public async Task<int> ExpireTasks(CancellationToken ct = default)
    {
        var changed = 0;
        var now = time.GetUtcNow();

        // Оренда минула: назад у чергу або failed (спроби вичерпано).
        var leaseIds = await db.Tasks.AsNoTracking().Where(t => t.Status == AiTaskStatuses.Claimed && t.LeaseUntil < now)
            .OrderBy(t => t.LeaseUntil).Select(t => t.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in leaseIds)
            changed += await InTransaction(id, ct, task =>
            {
                if (task.Status != AiTaskStatuses.Claimed || task.LeaseUntil >= now) return null;
                task.ExpireLease(now);
                return TokenRevokeReasons.LeaseExpired;
            });

        // Строк задачі минув: expired (черга й обробка).
        var deadlineIds = await db.Tasks.AsNoTracking().Where(t => (t.Status == AiTaskStatuses.Queued || t.Status == AiTaskStatuses.Claimed) && t.DeadlineAt < now)
            .OrderBy(t => t.DeadlineAt).Select(t => t.Id).Take(Batch).ToListAsync(ct);
        foreach (var id in deadlineIds)
            changed += await InTransaction(id, ct, task =>
            {
                if (task.IsFinal || task.DeadlineAt >= now) return null;
                task.Expire(now);
                return TokenRevokeReasons.Expired;
            });
        return changed;
    }

    private async Task<int> InTransaction(Guid id, CancellationToken ct, Func<AiTask, string?> change)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await transitions.Lock(id, ct);
        var reason = task is null ? null : change(task);
        if (task is null || reason is null)
        {
            db.ChangeTracker.Clear();
            return 0;
        }
        await transitions.RevokeTokens(task.Id, reason, ct);
        await db.SaveChangesAsync(ct);
        if (task.IsFinal) await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return 1;
    }

    public async Task<int> Retention(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var taskCutoff = now.AddDays(-await settings.Get(AiSettingKeys.TaskRetentionDays, AiSettingKeys.DefaultTaskRetentionDays, ct));
        var logCutoff = now.AddDays(-await settings.Get(AiSettingKeys.ToolLogRetentionDays, AiSettingKeys.DefaultToolLogRetentionDays, ct));

        var erased = 0;
        List<AiTask> old;
        do
        {
            old = await db.Tasks.Where(t => t.FinishedAt < taskCutoff && (t.Result != null || t.InputRef != "{}" || t.ErrorMessage != null)).Take(Batch).ToListAsync(ct);
            foreach (var task in old) task.Erase();
            await db.SaveChangesAsync(ct);
            erased += old.Count;
            db.ChangeTracker.Clear();
        } while (old.Count == Batch);

        // Токени живуть ще 30 днів після строку (розслідування інцидентів), далі видаляються.
        var tokenCutoff = now.AddDays(-30);
        List<TaskToken> tokens;
        do
        {
            tokens = await db.TaskTokens.Where(t => t.ExpiresAt < tokenCutoff).Take(500).ToListAsync(ct);
            db.TaskTokens.RemoveRange(tokens);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        } while (tokens.Count == 500);

        List<ToolCallLog> logs;
        do
        {
            logs = await db.ToolCalls.Where(l => l.At < logCutoff).Take(1000).ToListAsync(ct);
            db.ToolCalls.RemoveRange(logs);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        } while (logs.Count == 1000);

        if (erased > 0) log.LogInformation("Ретенція AI-задач: очищено результат і вхід у {Count} задач", erased);
        return erased;
    }
}
