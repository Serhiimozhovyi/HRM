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
    public const string TaskLost = "lost";

    public Guid ClientId { get; set; }
    public Guid? TaskId { get; set; }
    public Guid? TokenId { get; set; }

    /// <summary>
    /// <see cref="TaskActive"/>, <see cref="TaskCompleted"/> (токен відкликано завершенням: лише ідемпотентний повтор результату) або
    /// <see cref="TaskLost"/> (оренду втрачено: кожна дія — 409 lease_lost).
    /// </summary>
    public string TaskState { get; set; } = TaskActive;
    public IReadOnlyList<string> AllowedTypes { get; set; } = [];
}

public sealed record QueuedTaskDto(Guid TaskId, string Type, int TypeVersion, DateTimeOffset CreatedAt, DateTimeOffset DeadlineAt);

public sealed record ClaimedTaskDto(
    Guid TaskId, string Type, int TypeVersion, string TaskToken, DateTimeOffset LeaseUntil, DateTimeOffset DeadlineAt, string McpUrl);

public sealed record TaskStateDto(Guid TaskId, string Status, DateTimeOffset? LeaseUntil, DateTimeOffset DeadlineAt);

/// <summary>
/// <see cref="WebDomains"/> — домени, які обгортка агента дозволяє через <c>WebFetch(domain:…)</c>; порожньо — без веб-доступу (договір агента, TDD ветеранів
/// «Договір агента для типів з webDomains»).
/// </summary>
public sealed record TaskInfoDto(
    Guid TaskId, string Type, int TypeVersion, string Instructions, DateTimeOffset DeadlineAt, DateTimeOffset? LeaseUntil,
    IReadOnlyList<AiResourceInfo> Resources, JsonNode ResultSchema, IReadOnlyList<string> WebDomains);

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
    TimeProvider time, IAccessLog accessLog, IHttpContextAccessor http, AgentResourceCache resources)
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
        // Пари (тип, предмет), які замок закриває (питання за заявкою): виключаються в SQL, тож блокується рівно один рядок.
        var closedTypes = usable.Closed.Select(c => c.Type).ToArray();
        var closedSubjects = usable.Closed.Select(c => c.SubjectType).ToArray();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = (await db.Tasks.FromSql($"""
                select t.*, t.xmin from ai.task t
                where t.status = 'queued' and t.type = any({typeArray}) and t.next_attempt_at <= {now} and t.deadline_at > {now}
                  and ({taskId}::uuid is null or t.id = {taskId}::uuid)
                  and not exists (select 1 from unnest({closedTypes}::text[], {closedSubjects}::text[]) as c(type, subject_type)
                                  where c.type = t.type and c.subject_type = t.subject_type)
                order by t.priority, t.created_at
                limit 1
                for update skip locked
                """).ToListAsync(ct)).FirstOrDefault();
        if (task is null)
        {
            // Конкретна задача, яку замок виключає (тип з ПД або ПД лише в заявці), — 409, а не тиша.
            if (taskId is not null && usable.BlockedByGate)
            {
                var queued = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId && t.Status == AiTaskStatuses.Queued, ct);
                if (queued is not null && (usable.BlockedTypes.Contains(queued.Type) || usable.GateClosedFor(queued)))
                    throw new AgentCallException("ai_pd_not_approved", "Задача обробляє ПД кандидатів: немає висновку юриста.", 409);
            }
            return null;
        }

        // Інваріант веб-читання (захист у глибину до перевірки під час старту): задача з ПД кандидатів і доменами не захоплюється, а завершується збоєм.
        if (availability.Find(task.Type) is { } claimedType && AiWebDomains.Violates(claimedType, AiTaskQueue.Ref(task)))
        {
            task.Fail(AiWebDomains.ErrorCode, null, now);
            await db.SaveChangesAsync(ct);
            await transitions.Notify(task, ct);
            await tx.CommitAsync(ct);
            AiMetrics.Failures.Add(1, new KeyValuePair<string, object?>("code", AiWebDomains.ErrorCode));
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

    private sealed record ClosedSubject(string Type, string SubjectType);

    private sealed record Usable(HashSet<string> Types, IReadOnlyList<ClosedSubject> Closed, bool BlockedByGate, HashSet<string> BlockedTypes)
    {
        public bool GateClosedFor(AiTask t) => Closed.Any(c => c.Type == t.Type && c.SubjectType == t.SubjectType);
    }

    /// <summary>
    /// Типи, які агент може брати: allowed_types ∩ запитані ∩ типи з увімкненим тоглом. Типи з ПД кандидатів при закритому
    /// замку виключаються цілком; для типу, де ПД залежать від предмета (<see cref="IAiTaskType.SubjectTypes"/>), закриваються
    /// лише предмети з ПД.
    /// </summary>
    private async Task<Usable> UsableTypes(IReadOnlyList<string>? requested, CancellationToken ct)
    {
        var result = new HashSet<string>();
        var closed = new List<ClosedSubject>();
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
                blockedTypes.Add(type.Type);
                continue;
            }
            foreach (var subject in type.SubjectTypes)
                if (await availability.Check(type, subject, ct) == Availability.NotApproved)
                {
                    blocked = true;
                    closed.Add(new ClosedSubject(type.Type, subject));
                }
            result.Add(type.Type);
        }
        return new Usable(result, closed, blocked, blockedTypes);
    }

    // ---- Токен задачі ----

    private static AgentCallException TokenNotActive() => new("token_not_active", "Токен задачі більше не дійсний.", 401);

    private static AgentCallException LeaseLost() => new("lease_lost", "Оренду задачі втрачено: зупиніть обробку, результат не приймається.", 409);

    /// <summary>
    /// Задача поточної спроби під блокуванням рядка: токен не відкликано й не прострочено, спроба токена = спроба задачі, агент
    /// той самий. Перевірка тут, а не лише в автентифікації: між ними задачу могли повернути в чергу й захопити знову
    /// (старий токен не повинен діяти на нову спробу). <paramref name="forUpdate"/> — FOR UPDATE у транзакції викликача;
    /// інакше FOR SHARE у власній короткій транзакції.
    /// </summary>
    private async Task<AiTask> LoadActive(CancellationToken ct, bool forUpdate = false)
    {
        if (agent.TaskId is not { } id || agent.TokenId is not { } tokenId) throw TokenNotActive();
        if (agent.TaskState == AgentContext.TaskLost) throw LeaseLost();
        if (agent.TaskState != AgentContext.TaskActive) throw TokenNotActive();
        if (forUpdate) return await EnsureCurrent(await transitions.Lock(id, ct), tokenId, ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await EnsureCurrent(await transitions.Lock(id, ct, shared: true), tokenId, ct);
        await tx.CommitAsync(ct);
        return task;
    }

    private async Task<AiTask> EnsureCurrent(AiTask? task, Guid tokenId, CancellationToken ct)
    {
        var token = await db.TaskTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId, ct);
        var now = time.GetUtcNow();
        if (task is null || token is null || token.TaskId != task.Id || task.Status != AiTaskStatuses.Claimed
            || token.RevokedAt is not null || token.ExpiresAt <= now || token.Attempt != task.Attempts || task.ClaimedByClientId != agent.ClientId)
            throw LeaseLost();
        return task;
    }

    public async Task<TaskStateDto> GetState(CancellationToken ct)
    {
        if (agent.TaskState == AgentContext.TaskLost) throw LeaseLost();
        var task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == agent.TaskId, ct) ?? throw TokenNotActive();
        return new TaskStateDto(task.Id, task.Status, task.LeaseUntil, task.DeadlineAt);
    }

    public async Task<TaskInfoDto> GetTask(CancellationToken ct)
    {
        var task = await LoadActive(ct);
        var type = TypeOf(task);
        var input = await Build(task, type, ct);
        return new TaskInfoDto(task.Id, task.Type, task.TypeVersion, type.Instructions, task.DeadlineAt, task.LeaseUntil,
            input.Resources, AiResultSchema.For(type.ResultType), AiWebDomains.For(type, AiTaskQueue.Ref(task)));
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
        // Витяг тексту (PDF/DOCX) дорогий: у межах однієї спроби ресурс береться з обмеженого кешу в пам'яті.
        var cached = resources.Get(task.Id, task.Attempts, resourceRef);
        AiResource? resource = cached;
        try
        {
            resource ??= await type.OpenResource(AiTaskQueue.Ref(task), resourceRef, ct);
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
        if (cached is null) resources.Set(task.Id, task.Attempts, resourceRef, resource, task.LeaseUntil ?? time.GetUtcNow().AddMinutes(10));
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
        if (agent.TaskId is not { } id || agent.TokenId is not { } tokenId) throw TokenNotActive();
        // Токен, відкликаний втратою оренди (або оренда минула до відкликання): 409 lease_lost, а не 401 (контракт агента).
        if (agent.TaskState == AgentContext.TaskLost) throw LeaseLost();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var task = await transitions.Lock(id, ct) ?? throw TokenNotActive();
        var type = TypeOf(task);
        var now = time.GetUtcNow();

        // Повтор результату вже завершеної задачі: той самий SHA-256 — 200 already_completed, інший — 409.
        if (task.Status == AiTaskStatuses.Completed)
        {
            var (typed, errors0) = SafeParse(result, type, task);
            if (typed is not null && errors0.Count == 0 && Sha(typed, type) == task.ResultSha256 && task.ClaimedByClientId == agent.ClientId)
                return new SubmitCompleted(true);
            throw new AgentCallException("task_already_completed", "Задачу вже виконано з іншим результатом.", 409);
        }
        if (agent.TaskState != AgentContext.TaskActive) throw TokenNotActive();
        // Токен відкликано втратою оренди між перевіркою автентифікації й цим викликом, або це токен старої спроби.
        await EnsureCurrent(task, tokenId, ct);

        var max = await settings.Get(AiSettingKeys.ResultMaxBytes, AiSettingKeys.DefaultResultMaxBytes, ct);
        IReadOnlyList<string> errors;
        object? value = null;
        if (Encoding.UTF8.GetByteCount(result.GetRawText()) > max)
            errors = [$"Результат завеликий: не більше {max} байтів."];
        else
            (value, errors) = SafeParse(result, type, task);

        if (errors.Count > 0 || value is null)
        {
            if (errors.Count == 0) errors = ["Результат порожній."];
            var failed = task.RegisterInvalidSubmission(now);
            if (failed) await transitions.RevokeTokens(task.Id, TokenRevokeReasons.Failed, ct);
            await db.SaveChangesAsync(ct);
            if (failed) await transitions.Notify(task, ct);
            await tx.CommitAsync(ct);
            AiMetrics.Failures.Add(1, new KeyValuePair<string, object?>("code", AiTaskErrors.InvalidResult));
            return new SubmitInvalid(errors, failed);
        }

        var json = JsonSerializer.Serialize(value, type.ResultType, AiResultJson.Strict);
        task.Complete(json, Sha(value, type), model, agentRunId, now);
        await transitions.RevokeTokens(task.Id, TokenRevokeReasons.Completed, ct);
        await db.SaveChangesAsync(ct);
        await transitions.Notify(task, ct);
        await tx.CommitAsync(ct);
        if (task.ClaimedAt is { } claimed) AiMetrics.ClaimToComplete.Record((now - claimed).TotalSeconds);
        return new SubmitCompleted(false);
    }

    /// <summary>
    /// Розбір і смислова перевірка; будь-який виняток (null там, де його не чекають, тощо) — невалідний результат, а не 500:
    /// він рахується в ліміт невалідних спроб.
    /// </summary>
    private static (object? Value, IReadOnlyList<string> Errors) SafeParse(JsonElement result, IAiTaskType type, AiTask task)
    {
        try
        {
            var (value, errors) = Parse(result, type);
            if (value is not null && errors.Count == 0) errors = type.Validate(AiTaskQueue.Ref(task), value);
            return (value, errors);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, ["Результат не відповідає схемі: перевірте обов'язкові поля, типи значень і відсутність null."]);
        }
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
        var outcome = task.ReportFailure(code, message, retryable, time.GetUtcNow());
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

/// <summary>
/// Кеш ресурсів задачі в пам'яті процесу: ключ — задача, спроба й ref (нова спроба читає заново), строк — до кінця оренди
/// (не більше 10 хв), сумарний розмір обмежено (<see cref="MaxBytes"/>). На диск і в БД нічого не пишеться.
/// </summary>
internal sealed class AgentResourceCache : IDisposable
{
    public const long MaxBytes = 64L * 1024 * 1024;
    private readonly Microsoft.Extensions.Caching.Memory.MemoryCache _cache = new(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = MaxBytes });

    private static string Key(Guid taskId, int attempt, string resourceRef) => $"{taskId:N}:{attempt}:{resourceRef}";

    public AiResource? Get(Guid taskId, int attempt, string resourceRef) =>
        _cache.TryGetValue(Key(taskId, attempt, resourceRef), out AiResource? value) ? value : null;

    public void Set(Guid taskId, int attempt, string resourceRef, AiResource resource, DateTimeOffset leaseUntil)
    {
        var size = (resource.Bytes?.LongLength ?? 0) + 2L * (resource.Text?.Length ?? 0) + 256;
        if (size > MaxBytes / 4) return;
        var expires = leaseUntil < DateTimeOffset.UtcNow.AddMinutes(10) ? leaseUntil : DateTimeOffset.UtcNow.AddMinutes(10);
        if (expires <= DateTimeOffset.UtcNow) return;
        Microsoft.Extensions.Caching.Memory.CacheExtensions.Set(_cache, Key(taskId, attempt, resourceRef), resource,
            new Microsoft.Extensions.Caching.Memory.MemoryCacheEntryOptions { Size = size, AbsoluteExpiration = expires });
    }

    public void Dispose() => _cache.Dispose();
}
