using System.Security.Cryptography;
using System.Text;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.AiTasks.Domain;

/// <summary>Токени агентів і задач (ADR-0013): 256 біт випадкових, у БД лише SHA-256.</summary>
public static class AgentTokens
{
    public const string AgentPrefix = "hrmak_";
    public const string TaskPrefix = "hrmtt_";

    public static string NewAgentToken() => AgentPrefix + Random();
    public static string NewTaskToken() => TaskPrefix + Random();

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Перші 8 символів для впізнавання в адмінці (не секрет: префікс схеми + кілька символів).</summary>
    public static string PrefixOf(string token) => token.Length <= 8 ? token : token[..8];

    public static bool LooksLike(string? token, string prefix) =>
        token is { Length: > 20 and < 100 } && token.StartsWith(prefix, StringComparison.Ordinal)
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static string Random() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Зареєстрований агент (AgriChain Агенти одного середовища). Токен показується один раз.</summary>
public sealed class AgentClient : Entity
{
    public string Name { get; private set; } = "";
    public string TokenHash { get; private set; } = "";
    public string TokenPrefix { get; private set; } = "";
    public List<string> AllowedTypes { get; private set; } = [];
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public DateTimeOffset? LastUsedAt { get; private set; }
    public string? WebhookUrl { get; private set; }

    /// <summary>Секрет підпису вебхука, зашифрований IFieldProtector (контекст <see cref="WebhookContext"/>).</summary>
    [Sensitive] public string? WebhookSecret { get; private set; }

    private AgentClient() { }

    public AgentClient(string name, string tokenHash, string tokenPrefix, IEnumerable<string> allowedTypes, DateTimeOffset expiresAt, string? webhookUrl)
    {
        Name = name.Trim();
        TokenHash = tokenHash;
        TokenPrefix = tokenPrefix;
        AllowedTypes = allowedTypes.Distinct().ToList();
        ExpiresAt = expiresAt;
        WebhookUrl = webhookUrl;
    }

    public string WebhookContext => $"ai.agent_client:{Id}:webhook";

    public void SetWebhookSecret(string protectedSecret) => WebhookSecret = protectedSecret;

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;

    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    public void Touch(DateTimeOffset now) => LastUsedAt = now;
}

public static class AiTaskErrors
{
    public const string InvalidResult = "invalid_result";
    public const string LeaseExpired = "lease_expired";
    public const string SubjectUnavailable = "subject_unavailable";
    public const string TypeDisabled = "type_disabled";
}

public enum FailureOutcome { Requeued, Failed }

/// <summary>
/// Вільний текст від агента йде в журнал змін (незмінний) і в UI: код збою, модель і id запуску — лише з білого списку символів,
/// інакше замінюються.
/// </summary>
public static partial class AgentText
{
    public const string DefaultFailureCode = "agent_failure";
    public const string UnknownModel = "unknown";

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9_.-]{1,50}$")]
    private static partial System.Text.RegularExpressions.Regex CodePattern();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_.:/@-]{1,100}$")]
    private static partial System.Text.RegularExpressions.Regex IdPattern();

    /// <summary>Код збою агента: <c>^[a-z0-9_.-]{1,50}$</c>, інакше <see cref="DefaultFailureCode"/>.</summary>
    public static string FailureCode(string? code) =>
        code?.Trim() is { } c && CodePattern().IsMatch(c) ? c : DefaultFailureCode;

    /// <summary>Id моделі: латиниця, цифри й <c>_.:/@-</c>, до 100 символів, інакше <see cref="UnknownModel"/>.</summary>
    public static string Model(string? model) => model?.Trim() is { } m && IdPattern().IsMatch(m) ? m : UnknownModel;

    /// <summary>Id запуску агента: той самий білий список, інакше null.</summary>
    public static string? RunId(string? runId) => runId?.Trim() is { } r && IdPattern().IsMatch(r) ? r : null;
}

/// <summary>
/// Задача в черзі. Життєвий цикл: queued → claimed → completed | failed; claimed → queued (оренда минула чи збій з повтором);
/// queued/claimed → expired | cancelled. Кінцеві стани піднімають <see cref="AiTaskFinished"/> (outbox у тій самій транзакції).
/// </summary>
public sealed class AiTask : Entity
{
    public const int MaxInvalidSubmissions = 3;

    public string Type { get; private set; } = "";
    public int TypeVersion { get; private set; }
    public string Status { get; private set; } = AiTaskStatuses.Queued;
    public string SubjectType { get; private set; } = "";
    public Guid SubjectId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public Guid? RequestedBy { get; private set; }

    /// <summary>Лише id й псевдоніми, без ПД; стирається ретенцією.</summary>
    [Sensitive] public string InputRef { get; private set; } = "{}";
    public string? DedupeKey { get; private set; }
    public int Priority { get; private set; }
    public int Attempts { get; private set; }
    public int MaxAttempts { get; private set; }
    public int InvalidSubmissions { get; private set; }
    public DateTimeOffset NextAttemptAt { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    public DateTimeOffset DeadlineAt { get; private set; }
    public Guid? ClaimedByClientId { get; private set; }
    [Sensitive] public string? Result { get; private set; }
    public string? ResultSha256 { get; private set; }
    public string? Model { get; private set; }
    public string? AgentRunId { get; private set; }
    public string? ErrorCode { get; private set; }

    /// <summary>Текст збою від агента: може містити фрагменти резюме, тому не логується й не показується.</summary>
    [Sensitive] public string? ErrorMessage { get; private set; }
    public DateTimeOffset? ClaimedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }

    private AiTask() { }

    public static AiTask Enqueue(
        string type, int typeVersion, string subjectType, Guid subjectId, Guid? departmentId, Guid? requestedBy, string inputRefJson,
        string dedupeKey, int maxAttempts, DateTimeOffset now, TimeSpan deadline)
    {
        var task = new AiTask
        {
            Type = type, TypeVersion = typeVersion, SubjectType = subjectType, SubjectId = subjectId, DepartmentId = departmentId,
            RequestedBy = requestedBy, InputRef = inputRefJson, DedupeKey = dedupeKey, MaxAttempts = Math.Max(1, maxAttempts),
            NextAttemptAt = now, DeadlineAt = now + deadline
        };
        task.Raise(new AiTaskCreated(task.Id, type));
        return task;
    }

    public bool IsFinal => AiTaskStatuses.IsFinal(Status);

    /// <summary>Захоплення агентом: нова спроба й оренда (не довша за строк задачі). Повертає кінець оренди.</summary>
    public DateTimeOffset Claim(DateTimeOffset now, TimeSpan lease, Guid clientId)
    {
        Require(AiTaskStatuses.Queued, "Захопити можна лише задачу в черзі.");
        Status = AiTaskStatuses.Claimed;
        Attempts++;
        ClaimedByClientId = clientId;
        ClaimedAt = now;
        LeaseUntil = Min(now + lease, DeadlineAt);
        return LeaseUntil.Value;
    }

    public DateTimeOffset ExtendLease(DateTimeOffset now, TimeSpan lease)
    {
        Require(AiTaskStatuses.Claimed, "Продовжити оренду можна лише в обробці.");
        LeaseUntil = Min(now + lease, DeadlineAt);
        return LeaseUntil.Value;
    }

    public void Complete(string resultJson, string sha256, string model, string? agentRunId, DateTimeOffset now)
    {
        Require(AiTaskStatuses.Claimed, "Результат приймається лише для задачі в обробці.");
        Status = AiTaskStatuses.Completed;
        Result = resultJson;
        ResultSha256 = sha256;
        Model = AgentText.Model(model);
        AgentRunId = AgentText.RunId(agentRunId);
        Finish(now);
    }

    /// <summary>Невалідний результат: після <see cref="MaxInvalidSubmissions"/> задача <c>failed</c>. Повертає true, якщо вона завершена.</summary>
    public bool RegisterInvalidSubmission(DateTimeOffset now)
    {
        Require(AiTaskStatuses.Claimed, "Результат приймається лише для задачі в обробці.");
        InvalidSubmissions++;
        if (InvalidSubmissions < MaxInvalidSubmissions) return false;
        Fail(AiTaskErrors.InvalidResult, null, now);
        return true;
    }

    /// <summary>Відмова агента: з повтором і спробами в запасі — знову в чергу з затримкою спроби × 1 хв, інакше failed.</summary>
    public FailureOutcome ReportFailure(string? code, string? message, bool retryable, DateTimeOffset now)
    {
        Require(AiTaskStatuses.Claimed, "Відмову можна повідомити лише для задачі в обробці.");
        code = AgentText.FailureCode(code);
        if (retryable && Attempts < MaxAttempts && now + TimeSpan.FromMinutes(Attempts) < DeadlineAt)
        {
            BackToQueue(now + TimeSpan.FromMinutes(Attempts));
            ErrorCode = Trim(code, 100);
            return FailureOutcome.Requeued;
        }
        Fail(code, message, now);
        return FailureOutcome.Failed;
    }

    /// <summary>Оренда минула: назад у чергу (спроби є) або failed <c>lease_expired</c>.</summary>
    public FailureOutcome ExpireLease(DateTimeOffset now)
    {
        Require(AiTaskStatuses.Claimed, "Оренда є лише в задачі в обробці.");
        if (Attempts < MaxAttempts)
        {
            BackToQueue(now);
            ErrorCode = AiTaskErrors.LeaseExpired;
            return FailureOutcome.Requeued;
        }
        Fail(AiTaskErrors.LeaseExpired, null, now);
        return FailureOutcome.Failed;
    }

    public void Fail(string code, string? message, DateTimeOffset now)
    {
        if (IsFinal) return;
        Status = AiTaskStatuses.Failed;
        ErrorCode = Trim(code, 100);
        ErrorMessage = message is null ? null : Trim(message, 500);
        Finish(now);
    }

    public void Expire(DateTimeOffset now)
    {
        if (IsFinal) return;
        Status = AiTaskStatuses.Expired;
        Finish(now);
    }

    public void Cancel(DateTimeOffset now)
    {
        if (IsFinal) throw new AppException("ai_task_final", "Задачу вже завершено.", 409);
        Status = AiTaskStatuses.Cancelled;
        Finish(now);
    }

    /// <summary>Ретенція: результат і вхід кінцевої задачі стираються (прийняте вже лежить у модулі-власнику).</summary>
    public void Erase()
    {
        Result = null;
        InputRef = "{}";
        ErrorMessage = null;
    }

    private void BackToQueue(DateTimeOffset nextAttemptAt)
    {
        Status = AiTaskStatuses.Queued;
        NextAttemptAt = nextAttemptAt;
        LeaseUntil = null;
        ClaimedByClientId = null;
    }

    private void Finish(DateTimeOffset now)
    {
        FinishedAt = now;
        LeaseUntil = null;
        Raise(new AiTaskFinished(Id, Type, Status, SubjectType, SubjectId, RequestedBy));
    }

    private void Require(string status, string message)
    {
        if (Status != status) throw new AppException("ai_task_invalid_status", message, 409);
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
    private static string Trim(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>Токен задачі: одна спроба, один агент; відкликається на кінцевому стані чи втраті оренди.</summary>
public sealed class TaskToken : Entity
{
    public Guid TaskId { get; private set; }
    public Guid ClientId { get; private set; }
    public int Attempt { get; private set; }
    public string TokenHash { get; private set; } = "";
    public DateTimeOffset IssuedAt { get; private set; }
    public DateTimeOffset ExpiresAt { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }
    public string? RevokeReason { get; private set; }

    private TaskToken() { }

    public TaskToken(Guid taskId, Guid clientId, int attempt, string tokenHash, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        TaskId = taskId;
        ClientId = clientId;
        Attempt = attempt;
        TokenHash = tokenHash;
        IssuedAt = now;
        ExpiresAt = expiresAt;
    }

    public void Extend(DateTimeOffset expiresAt) => ExpiresAt = expiresAt;

    public void Revoke(DateTimeOffset now, string reason)
    {
        if (RevokedAt is not null) return;
        RevokedAt = now;
        RevokeReason = reason;
    }
}

public static class TokenRevokeReasons
{
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Requeued = "requeued";
    public const string LeaseExpired = "lease_expired";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";
    public const string ClientRevoked = "client_revoked";
}

public static class ToolOutcomes
{
    public const string Ok = "ok";
    public const string Denied = "denied";
    public const string Invalid = "invalid";
    public const string Error = "error";
}

/// <summary>Журнал викликів агента: що викликано й з яким результатом; значень аргументів немає (патерн Harvest.Api).</summary>
public sealed class ToolCallLog
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid? TaskId { get; init; }
    public Guid? TokenId { get; init; }
    public Guid? ClientId { get; init; }
    public string Endpoint { get; init; } = "";
    public string Outcome { get; init; } = ToolOutcomes.Ok;
    public int DurationMs { get; init; }
    public string? Ip { get; init; }
    public DateTimeOffset At { get; init; }
}
