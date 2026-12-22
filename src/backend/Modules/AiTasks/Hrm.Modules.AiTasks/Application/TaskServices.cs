using System.Diagnostics.Metrics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.AiTasks.Application;

/// <summary>Метрики (System.Diagnostics.Metrics; експорт — на боці хоста): задачі за станом і типом, відмови, denied.</summary>
internal static class AiMetrics
{
    public static readonly Meter Meter = new("Hrm.AiTasks");
    public static readonly Counter<long> Transitions = Meter.CreateCounter<long>("hrm.ai.task.transitions");
    public static readonly Counter<long> Failures = Meter.CreateCounter<long>("hrm.ai.task.failures");
    public static readonly Counter<long> Denied = Meter.CreateCounter<long>("hrm.ai.tool.denied");
    public static readonly Histogram<double> ClaimToComplete = Meter.CreateHistogram<double>("hrm.ai.task.claim_to_complete_seconds");

    public static void Transition(AiTask task) =>
        Transitions.Add(1, new KeyValuePair<string, object?>("type", task.Type), new KeyValuePair<string, object?>("status", task.Status));
}

/// <summary>Спільна частина станів задачі: сигнал реального часу автору в тій самій транзакції й відкликання токенів.</summary>
internal sealed class TaskTransitions(AiDbContext db, IRealtimePublisher realtime, TimeProvider time)
{
    public async Task Notify(AiTask task, CancellationToken ct)
    {
        AiMetrics.Transition(task);
        if (task.RequestedBy is { } user)
            await realtime.Publish(db, new RealtimeMessage(user, "aiTaskUpdated",
                new { taskId = task.Id, type = task.Type, status = task.Status, subjectType = task.SubjectType, subjectId = task.SubjectId }), ct);
    }

    public async Task RevokeTokens(Guid taskId, string reason, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var token in await db.TaskTokens.Where(t => t.TaskId == taskId && t.RevokedAt == null).ToListAsync(ct))
            token.Revoke(now, reason);
    }

    public static string RevokeReasonFor(AiTask task) => task.Status switch
    {
        AiTaskStatuses.Completed => TokenRevokeReasons.Completed,
        AiTaskStatuses.Failed => TokenRevokeReasons.Failed,
        AiTaskStatuses.Expired => TokenRevokeReasons.Expired,
        AiTaskStatuses.Cancelled => TokenRevokeReasons.Cancelled,
        _ => TokenRevokeReasons.Requeued
    };

    /// <summary>Блокує рядок задачі до кінця транзакції (серіалізує submit, продовження й джоби).</summary>
    public Task<AiTask?> Lock(Guid id, CancellationToken ct, bool shared = false) => shared
        ? db.Tasks.FromSql($"select t.*, t.xmin from ai.task t where id = {id} for share").FirstOrDefaultAsync(ct)
        : db.Tasks.FromSql($"select t.*, t.xmin from ai.task t where id = {id} for update").FirstOrDefaultAsync(ct);
}

internal sealed class AiTaskQueue(
    AiDbContext db, AiAvailability availability, ISettings settings, TimeProvider time, TaskTransitions transitions)
    : IAiTaskQueue, IAiTaskResults, IAiTaskEraser
{
    public async Task<AiTaskHandle> Enqueue(EnqueueAiTask request, CancellationToken ct = default)
    {
        var type = availability.Find(request.Type) ?? throw new AppException("ai_type_unknown", "Невідомий тип AI-задачі.", 400);
        switch (await availability.Check(type, request.SubjectType, ct))
        {
            case Availability.Disabled:
                throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
            case Availability.NotApproved:
                throw new AppException("ai_pd_not_approved",
                    "Обробка персональних даних кандидатів AI потребує висновку юриста: тип задач у цьому середовищі недоступний.", 409);
        }

        var active = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(
            t => t.DedupeKey == request.DedupeKey && (t.Status == AiTaskStatuses.Queued || t.Status == AiTaskStatuses.Claimed), ct);
        if (active is not null) return new AiTaskHandle(active.Id, active.Status, false);

        // Ліміт — на користувача; системні задачі (RequestedBy = null, розклад) його не рахують і не займають: їх обмежує дедуплікація типу.
        if (request.RequestedBy is { } author)
        {
            var limit = await settings.Get(AiSettingKeys.MaxActivePerUser, AiSettingKeys.DefaultMaxActivePerUser, ct);
            if (await db.Tasks.CountAsync(t => t.RequestedBy == author
                    && (t.Status == AiTaskStatuses.Queued || t.Status == AiTaskStatuses.Claimed), ct) >= limit)
                throw new AppException("ai_too_many_tasks", "Забагато активних AI-задач. Дочекайтеся завершення попередніх.", 429);
        }

        var deadline = TimeSpan.FromMinutes(await settings.Get(AiSettingKeys.DeadlineMinutesPrefix + type.Type, (int)type.Deadline.TotalMinutes, ct));
        var maxAttempts = await settings.Get(AiSettingKeys.MaxAttempts, AiSettingKeys.DefaultMaxAttempts, ct);
        var task = AiTask.Enqueue(type.Type, type.Version, request.SubjectType, request.SubjectId, request.DepartmentId, request.RequestedBy,
            request.InputRef.ToJsonString(), request.DedupeKey, maxAttempts, time.GetUtcNow(), deadline);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Tasks.Add(task);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельне натискання виграло: повертаємо його задачу.
            db.ChangeTracker.Clear();
            var existing = await db.Tasks.AsNoTracking().FirstAsync(t => t.DedupeKey == request.DedupeKey
                && (t.Status == AiTaskStatuses.Queued || t.Status == AiTaskStatuses.Claimed), ct);
            return new AiTaskHandle(existing.Id, existing.Status, false);
        }
        await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        return new AiTaskHandle(task.Id, task.Status, true);
    }

    public async Task<AiTaskView?> Get(Guid taskId, CancellationToken ct = default) =>
        View(await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId, ct));

    public async Task<AiTaskView?> Latest(string type, string subjectType, Guid subjectId, CancellationToken ct = default) =>
        View(await db.Tasks.AsNoTracking().Where(t => t.Type == type && t.SubjectType == subjectType && t.SubjectId == subjectId)
            .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id).FirstOrDefaultAsync(ct));

    public async Task Erase(string type, string subjectType, Guid subjectId, CancellationToken ct = default)
    {
        foreach (var task in await db.Tasks.Where(t => t.Type == type && t.SubjectType == subjectType && t.SubjectId == subjectId).ToListAsync(ct))
        {
            if (!task.IsFinal) task.Cancel(time.GetUtcNow());
            task.Erase();
        }
        await db.SaveChangesAsync(ct);
    }

    private static AiTaskView? View(AiTask? t) => t is null ? null : new AiTaskView(
        t.Id, t.Type, t.TypeVersion, t.Status, t.SubjectType, t.SubjectId, t.RequestedBy, t.Attempts, t.MaxAttempts, t.CreatedAt,
        t.FinishedAt, t.DeadlineAt, t.ErrorCode, t.Model,
        t.Result is null ? null : Clone(t.Result), Clone(t.InputRef));

    public static JsonElement Clone(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static AiTaskRef Ref(AiTask t) =>
        new(t.Id, t.Type, t.TypeVersion, t.SubjectType, t.SubjectId, t.DepartmentId, Clone(t.InputRef), t.RequestedBy);
}
