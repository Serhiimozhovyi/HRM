using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Domain;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Audit.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.AiTasks.Application;

/// <summary>Хто викликає: заповнює схема автентифікації агента (токен агента або токен задачі).</summary>
public sealed class AgentContext
{
    public const string TaskActive = "active";
    public const string TaskCompleted = "completed";

    public Guid ClientId { get; set; }
    public Guid? TaskId { get; set; }
    public Guid? TokenId { get; set; }

    /// <summary><see cref="TaskActive"/> або <see cref="TaskCompleted"/> (токен відкликано завершенням: лише ідемпотентний повтор результату).</summary>
    public string TaskState { get; set; } = TaskActive;
    public IReadOnlyList<string> AllowedTypes { get; set; } = [];
}

public sealed record QueuedTaskDto(Guid TaskId, string Type, int TypeVersion, DateTimeOffset CreatedAt, DateTimeOffset DeadlineAt);

public sealed record ClaimedTaskDto(
    Guid TaskId, string Type, int TypeVersion, string TaskToken, DateTimeOffset LeaseUntil, DateTimeOffset DeadlineAt, string McpUrl);

public sealed record TaskStateDto(Guid TaskId, string Status, DateTimeOffset? LeaseUntil, DateTimeOffset DeadlineAt);

public sealed record TaskInfoDto(
    Guid TaskId, string Type, int TypeVersion, string Instructions, DateTimeOffset DeadlineAt, DateTimeOffset? LeaseUntil,
    IReadOnlyList<AiResourceInfo> Resources, JsonNode ResultSchema);

public abstract record SubmitOutcome;
public sealed record SubmitCompleted(bool AlreadyCompleted) : SubmitOutcome;
public sealed record SubmitInvalid(IReadOnlyList<string> Errors, bool TaskFailed) : SubmitOutcome;

/// <summary>Помилка виклику агента з кодом: REST віддає її статусом, MCP — помилкою інструмента.</summary>
public sealed class AgentCallException(string code, string message, int status) : AppException(code, message, status);

/// <summary>
/// Дії агента над чергою: список, захоплення, вхід, ресурси, оренда, результат, відмова. Спільні для REST (/agent/v1) і MCP.
/// Кожна дія з токеном задачі перевіряє стан у БД (токен — токен поточної спроби).
/// </summary>
internal sealed class AgentWorkflow(
    AiDbContext db, AgentContext agent, AiAvailability availability, TaskTransitions transitions, ISettings settings,
    TimeProvider time, IAccessLog accessLog, IHttpContextAccessor http)
{
    // ---- Токен агента ----

    public async Task<IReadOnlyList<QueuedTaskDto>> ListQueued(IReadOnlyList<string>? types, CancellationToken ct)
    {
        var usable = await UsableTypes(types, ct);
        var now = time.GetUtcNow();
        return (await db.Tasks.AsNoTracking()
                .Where(t => t.Status == AiTaskStatuses.Queued && usable.Types.Contains(t.Type) && t.NextAttemptAt <= now && t.DeadlineAt > now)
                .OrderBy(t => t.Priority).ThenBy(t => t.CreatedAt).Take(100).ToListAsync(ct))
            .Where(t => !usable.GateClosedFor(t))
            .Select(t => new QueuedTaskDto(t.Id, t.Type, t.TypeVersion, t.CreatedAt, t.DeadlineAt)).ToList();
    }

    public async Task<ClaimedTaskDto?> Claim(IReadOnlyList<string>? types, Guid? taskId, CancellationToken ct)
    {
        var usable = await UsableTypes(types, ct);
        if (usable.Types.Count == 0)
        {
            if (usable.BlockedByGate) throw new AgentCallException("ai_pd_not_approved", "Типи задач з ПД кандидатів недоступні: немає висновку юриста.", 409);
            return null;
        }
        var now = time.GetUtcNow();
        var lease = TimeSpan.FromMinutes(await settings.Get(AiSettingKeys.LeaseMinutes, AiSettingKeys.DefaultLeaseMinutes, ct));
        var typeArray = usable.Types.ToArray();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Задачі, які замок закриває (заявка в питаннях), пропускаємо: беремо кілька кандидатів у порядку черги.
        var candidates = await db.Tasks.FromSql($"""
                select t.*, t.xmin from ai.task t
                where status = 'queued' and type = any({typeArray}) and next_attempt_at <= {now} and deadline_at > {now}
                  and ({taskId}::uuid is null or id = {taskId}::uuid)
                order by priority, created_at
                limit 20
                for update skip locked
                """).ToListAsync(ct);
        var task = candidates.FirstOrDefault(t => !usable.GateClosedFor(t));
        if (task is null)
        {
            // Задача, яку замок виключає (тип з ПД не потрапив до переліку, або ПД лише в заявці), — 409, а не тиша.
            var excluded = taskId is not null && usable.BlockedByGate
                && (candidates.Count > 0 || await db.Tasks.AsNoTracking().AnyAsync(
                    t => t.Id == taskId && t.Status == AiTaskStatuses.Queued && usable.BlockedTypes.Contains(t.Type), ct));
            if (excluded)
                throw new AgentCallException("ai_pd_not_approved", "Задача обробляє ПД кандидатів: немає висновку юриста.", 409);
            return null;
        }

        var leaseUntil = task.Claim(now, lease, agent.ClientId);
        var token = AgentTokens.NewTaskToken();
        db.TaskTokens.Add(new TaskToken(task.Id, agent.ClientId, task.Attempts, AgentTokens.Hash(token), now, leaseUntil));
        await db.SaveChangesAsync(ct);
        await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        return new ClaimedTaskDto(task.Id, task.Type, task.TypeVersion, token, leaseUntil, task.DeadlineAt, McpUrl());
    }

    private string McpUrl()
    {
        var request = http.HttpContext?.Request;
        return request is null ? "/mcp" : $"{request.Scheme}://{request.Host}{request.PathBase}/mcp";
    }

    private sealed record Usable(HashSet<string> Types, Func<AiTask, bool> GateClosedFor, bool BlockedByGate, HashSet<string> BlockedTypes);

    /// <summary>
    /// Типи, які агент може брати: allowed_types ∩ запитані ∩ типи з увімкненим тоглом. Типи з ПД кандидатів при закритому
    /// замку виключаються (для типу, де ПД лише в заявках, такі задачі пропускаються окремо).
    /// </summary>
    private async Task<Usable> UsableTypes(IReadOnlyList<string>? requested, CancellationToken ct)
    {
        var result = new HashSet<string>();
        var closed = new Dictionary<string, IAiTaskType>();
        var blocked = false;
        var blockedTypes = new HashSet<string>();
        foreach (var type in availability.All)
        {
            if (!agent.AllowedTypes.Contains(type.Type) || requested is { Count: > 0 } && !requested.Contains(type.Type)) continue;
            var status = await availability.Check(type, null, ct);
            if (status == Availability.Disabled) continue;
            if (status == Availability.NotApproved)
            {
                blocked = true;
                if (type.ContainsCandidatePersonalData) { blockedTypes.Add(type.Type); continue; }
                // ПД лише в задачах про заявку: тип доступний, такі задачі пропускаються.
                closed[type.Type] = type;
            }
            result.Add(type.Type);
        }
        return new Usable(result, t => closed.TryGetValue(t.Type, out var type) && type.ReadsCandidateData(t.SubjectType), blocked, blockedTypes);
    }

    // ---- Токен задачі ----

    private async Task<AiTask> LoadActive(CancellationToken ct, bool forUpdate = false)
    {
        if (agent.TaskId is not { } id || agent.TaskState != AgentContext.TaskActive)
            throw new AgentCallException("token_not_active", "Токен задачі більше не дійсний.", 401);
        var task = forUpdate ? await transitions.Lock(id, ct) : await db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null || task.Status != AiTaskStatuses.Claimed)
            throw new AgentCallException("lease_lost", "Оренду задачі втрачено.", 409);
        return task;
    }

    public async Task<TaskStateDto> GetState(CancellationToken ct)
    {
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == agent.TaskId, ct)
            ?? throw new AgentCallException("token_not_active", "Токен задачі більше не дійсний.", 401);
        return new TaskStateDto(task.Id, task.Status, task.LeaseUntil, task.DeadlineAt);
    }

    public async Task<TaskInfoDto> GetTask(CancellationToken ct)
    {
        var task = await LoadActive(ct);
        var type = TypeOf(task);
        var input = await Build(task, type, ct);
        return new TaskInfoDto(task.Id, task.Type, task.TypeVersion, type.Instructions, task.DeadlineAt, task.LeaseUntil,
            input.Resources, AiResultSchema.For(type.ResultType));
    }

    public async Task<JsonNode> GetInput(CancellationToken ct)
    {
        var task = await LoadActive(ct);
        var type = TypeOf(task);
        var input = await Build(task, type, ct);
        // Читання ПД кандидатів агентом: рядок журналу доступу на кожного кандидата (виконавець agent:<клієнт>, ai_task_id).
        if (input.CandidateIds.Count > 0) await accessLog.RecordMany("candidate", input.CandidateIds, AccessActions.AiRead, ct);
        return input.Data;
    }

    public async Task<AiResource> GetResource(string resourceRef, CancellationToken ct)
    {
        var task = await LoadActive(ct);
        var type = TypeOf(task);
        AiResource? resource;
        try
        {
            resource = await type.OpenResource(AiTaskQueue.Ref(task), resourceRef, ct);
        }
        catch (AiSubjectUnavailableException)
        {
            await FailUnavailable(task, ct);
            throw new AgentCallException("subject_unavailable", "Предмет задачі недоступний.", 409);
        }
        if (resource is null) throw new AgentCallException("resource_not_found", "Ресурсу з таким ref у задачі немає.", 404);
        var max = await settings.Get(AiSettingKeys.FileMaxBytes, AiSettingKeys.DefaultFileMaxBytes, ct);
        if ((resource.Bytes?.Length ?? 0) > max || Encoding.UTF8.GetByteCount(resource.Text ?? "") > max)
            throw new AgentCallException("resource_too_large", "Ресурс завеликий для передачі агенту.", 413);
        if (resource.CandidateIds.Count > 0) await accessLog.RecordMany("candidate", resource.CandidateIds, AccessActions.AiRead, ct);
        return resource;
    }

    private IAiTaskType TypeOf(AiTask task) =>
        availability.Find(task.Type) ?? throw new AgentCallException("type_unknown", "Тип задачі не підтримується.", 409);

    private async Task<AiTaskInput> Build(AiTask task, IAiTaskType type, CancellationToken ct)
    {
        try
        {
            return await type.BuildInput(AiTaskQueue.Ref(task), ct);
        }
        catch (AiSubjectUnavailableException)
        {
            await FailUnavailable(task, ct);
            throw new AgentCallException("subject_unavailable", "Предмет задачі недоступний: задачу завершено.", 409);
        }
    }

    private async Task FailUnavailable(AiTask task, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await transitions.Lock(task.Id, ct);
        if (locked is not { Status: AiTaskStatuses.Claimed }) return;
        locked.Fail(AiTaskErrors.SubjectUnavailable, null, time.GetUtcNow());
        await transitions.RevokeTokens(locked.Id, TokenRevokeReasons.Failed, ct);
        await db.SaveChangesAsync(ct);
        await transitions.Notify(locked, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<DateTimeOffset> ExtendLease(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await LoadActive(ct, forUpdate: true);
        var now = time.GetUtcNow();
        var lease = TimeSpan.FromMinutes(await settings.Get(AiSettingKeys.LeaseMinutes, AiSettingKeys.DefaultLeaseMinutes, ct));
        var until = task.ExtendLease(now, lease);
        var token = await db.TaskTokens.FirstAsync(t => t.Id == agent.TokenId, ct);
        token.Extend(until);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return until;
    }

    public async Task<SubmitOutcome> Submit(JsonElement result, string model, string? agentRunId, CancellationToken ct)
    {
        if (agent.TaskId is not { } id) throw new AgentCallException("token_not_active", "Токен задачі більше не дійсний.", 401);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await transitions.Lock(id, ct) ?? throw new AgentCallException("token_not_active", "Токен задачі більше не дійсний.", 401);
        var type = TypeOf(task);
        var now = time.GetUtcNow();

        // Повтор результату вже завершеної задачі: той самий SHA-256 — 200 already_completed, інший — 409.
        if (task.Status == AiTaskStatuses.Completed)
        {
            var (typed, _) = Parse(result, type);
            if (typed is not null && Sha(typed, type) == task.ResultSha256 && task.ClaimedByClientId == agent.ClientId)
                return new SubmitCompleted(true);
            throw new AgentCallException("task_already_completed", "Задачу вже виконано з іншим результатом.", 409);
        }
        // Токен відкликано втратою оренди між перевіркою автентифікації й цим викликом.
        var token = await db.TaskTokens.FirstOrDefaultAsync(t => t.Id == agent.TokenId, ct);
        if (agent.TaskState != AgentContext.TaskActive || task.Status != AiTaskStatuses.Claimed
            || token is null || token.RevokedAt is not null || token.Attempt != task.Attempts || task.ClaimedByClientId != agent.ClientId)
            throw new AgentCallException("lease_lost", "Оренду задачі втрачено: результат не приймається.", 409);

        var max = await settings.Get(AiSettingKeys.ResultMaxBytes, AiSettingKeys.DefaultResultMaxBytes, ct);
        IReadOnlyList<string> errors;
        object? value = null;
        if (Encoding.UTF8.GetByteCount(result.GetRawText()) > max)
            errors = [$"Результат завеликий: не більше {max} байтів."];
        else
        {
            (value, errors) = Parse(result, type);
            if (value is not null && errors.Count == 0) errors = type.Validate(AiTaskQueue.Ref(task), value);
        }

        if (errors.Count > 0)
        {
            var failed = task.RegisterInvalidSubmission(now);
            if (failed) await transitions.RevokeTokens(task.Id, TokenRevokeReasons.Failed, ct);
            await db.SaveChangesAsync(ct);
            if (failed) await transitions.Notify(task, ct);
            await tx.CommitAsync(ct);
            AiMetrics.Failures.Add(1, new KeyValuePair<string, object?>("code", AiTaskErrors.InvalidResult));
            return new SubmitInvalid(errors, failed);
        }

        var json = JsonSerializer.Serialize(value, type.ResultType, AiResultJson.Strict);
        task.Complete(json, Sha(value!, type), string.IsNullOrWhiteSpace(model) ? "unknown" : model.Trim(), agentRunId, now);
        await transitions.RevokeTokens(task.Id, TokenRevokeReasons.Completed, ct);
        await db.SaveChangesAsync(ct);
        await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        if (task.ClaimedAt is { } claimed) AiMetrics.ClaimToComplete.Record((now - claimed).TotalSeconds);
        return new SubmitCompleted(false);
    }

    /// <summary>Строгий розбір із прибиранням керівних символів; хеш рахується від типізованого результату.</summary>
    private static (object? Value, IReadOnlyList<string> Errors) Parse(JsonElement result, IAiTaskType type)
    {
        var node = JsonNode.Parse(result.GetRawText());
        AiResultSchema.Sanitize(node);
        using var doc = JsonDocument.Parse(node?.ToJsonString() ?? "null");
        return AiResultSchema.Parse(doc.RootElement, type.ResultType);
    }

    private static string Sha(object value, IAiTaskType type) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, type.ResultType, AiResultJson.Strict))));

    public async Task ReportFailure(string code, string? message, bool retryable, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await LoadActive(ct, forUpdate: true);
        var outcome = task.ReportFailure(string.IsNullOrWhiteSpace(code) ? "agent_failure" : code.Trim(), message, retryable, time.GetUtcNow());
        await transitions.RevokeTokens(task.Id, outcome == FailureOutcome.Requeued ? TokenRevokeReasons.Requeued : TokenRevokeReasons.Failed, ct);
        await db.SaveChangesAsync(ct);
        if (outcome == FailureOutcome.Failed)
        {
            AiMetrics.Failures.Add(1, new KeyValuePair<string, object?>("code", task.ErrorCode));
            await transitions.Notify(task, ct);
        }
        await tx.CommitAsync(ct);
    }
}
