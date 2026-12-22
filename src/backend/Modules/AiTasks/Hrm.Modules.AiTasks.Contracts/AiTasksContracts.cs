using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.AiTasks.Contracts;

public static class AiTaskStatuses
{
    public const string Queued = "queued";
    public const string Claimed = "claimed";
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";

    public static bool IsFinal(string status) => status is Completed or Failed or Expired or Cancelled;
}

/// <summary>Задача для типу: непрозорий вхід без ПД (id і псевдоніми), предмет і автор.</summary>
public sealed record AiTaskRef(
    Guid TaskId, string Type, int TypeVersion, string SubjectType, Guid SubjectId, Guid? DepartmentId, JsonElement InputRef,
    Guid? RequestedBy);

/// <summary>Ресурс задачі: <see cref="Ref"/> — непрозорий рядок у межах задачі (<c>resume</c>, <c>profile:c03</c>), не id в БД.</summary>
public sealed record AiResourceInfo(string Ref, string Kind, string ContentType, string Description);

/// <summary>
/// Мінімізований вхід для агента. <see cref="CandidateIds"/> агенту не віддається: це кандидати, чиї ПД він читає (журнал
/// доступу, по рядку на кандидата).
/// </summary>
public sealed record AiTaskInput(JsonNode Data, IReadOnlyList<AiResourceInfo> Resources, IReadOnlyList<Guid> CandidateIds);

/// <summary>Вміст ресурсу: текст (витягнутий із файлу) або байти файлу, якщо тексту немає (скани, зображення).</summary>
public sealed record AiResource(string? Text, byte[]? Bytes, string ContentType, string Name, IReadOnlyList<Guid> CandidateIds);

/// <summary>Предмет задачі зник або недоступний (кандидата об'єднано, заявку закрито): задача завершується <c>subject_unavailable</c>.</summary>
public sealed class AiSubjectUnavailableException(string message = "Предмет задачі недоступний.") : Exception(message);

/// <summary>
/// Тип AI-задачі, який реалізує доменний модуль (білий список зрізу = реалізації порту). AI Tasks про домен нічого не знає:
/// що читає задача, які інструкції, схема результату й смислова перевірка — тут.
/// </summary>
public interface IAiTaskType
{
    string Type { get; }
    int Version { get; }

    /// <summary>Ключ тоглу типу (FeatureDefinition модуля-власника).</summary>
    string FeatureKey { get; }

    /// <summary>Тип читає ПД кандидатів: підпадає під юридичний замок.</summary>
    bool ContainsCandidatePersonalData { get; }

    /// <summary>true, якщо задачі цього предмета читають ПД кандидатів (для типу з предметом-вакансією — інакше).</summary>
    bool ReadsCandidateData(string subjectType) => ContainsCandidatePersonalData;

    /// <summary>
    /// Предмети задач типу (<c>subject_type</c>). Для типу, де ПД залежать від предмета (<see cref="ReadsCandidateData"/>),
    /// замок і доступність рахуються окремо для кожного предмета (і в SQL захоплення).
    /// </summary>
    IReadOnlyList<string> SubjectTypes => [];

    /// <summary>Строк за замовчуванням; Settings <c>ai.deadline-minutes.&lt;type&gt;</c> перекриває.</summary>
    TimeSpan Deadline { get; }

    string Instructions { get; }

    /// <summary>C#-запис результату: з нього генерується JSON Schema й виконується строгий розбір.</summary>
    Type ResultType { get; }

    Task<AiTaskInput> BuildInput(AiTaskRef task, CancellationToken ct);
    Task<AiResource?> OpenResource(AiTaskRef task, string resourceRef, CancellationToken ct);

    /// <summary>Смислова перевірка розібраного результату (псевдоніми, формати); порожньо — гаразд.</summary>
    IReadOnlyList<string> Validate(AiTaskRef task, object result);

    /// <summary>Працівник (поточний користувач) має право бачити задачу.</summary>
    Task<bool> CanView(AiTaskRef task, CancellationToken ct);

    /// <summary>
    /// Працівник (поточний користувач, не автор задачі) може скасувати задачу (<c>POST /ai/tasks/{id}/cancel</c>). За замовчуванням — як <see cref="CanView"/>
    /// (рекрутингові типи не змінились); тип може вимагати сильнішого дозволу (напр. <c>veterans.monitoring</c> — <c>veterans.monitoring.manage</c>).
    /// Автор задачі може скасувати її завжди.
    /// </summary>
    Task<bool> CanCancel(AiTaskRef task, CancellationToken ct) => CanView(task, ct);

    /// <summary>
    /// Домени, які агент може читати через <c>WebFetch(domain:…)</c> (<c>webDomains</c> у <c>get_task</c>); порожньо — без веб-доступу (як і раніше).
    /// Інваріант: для задачі, що читає ПД кандидатів (<see cref="ReadsCandidateData"/>), список мусить бути порожній — інакше хост не стартує, а задача не
    /// захоплюється (<c>AiWebDomains</c>). Обмеження діє на боці агента (договір агента), HRM перевіряє URL у результаті (<see cref="Validate"/>).
    /// </summary>
    IReadOnlyList<string> WebDomains(AiTaskRef task) => [];
}

/// <summary>
/// <see cref="RequestedBy"/> = null — системна задача за розкладом (ADR-0007, «заплановані задачі»): ліміт <c>ai.max-active-per-user</c> її не рахує, від повторів
/// захищає <see cref="DedupeKey"/>, а <c>GET /ai/tasks/{id}</c> бачить лише той, кому дозволяє <see cref="IAiTaskType.CanView"/>.
/// </summary>
public sealed record EnqueueAiTask(
    string Type, string SubjectType, Guid SubjectId, Guid? DepartmentId, JsonNode InputRef, string DedupeKey, Guid? RequestedBy);

/// <summary><see cref="Created"/> = false: така задача вже активна, повернуто її (повторне натискання).</summary>
public sealed record AiTaskHandle(Guid TaskId, string Status, bool Created);

public interface IAiTaskQueue
{
    /// <summary>
    /// Перевіряє тогли (ai.tasks і тип), юридичний замок, ліміт активних задач на користувача й дедуплікацію; ставить задачу.
    /// 404 feature_disabled, 409 ai_pd_not_approved, 429 ai_too_many_tasks.
    /// </summary>
    Task<AiTaskHandle> Enqueue(EnqueueAiTask request, CancellationToken ct = default);
}

public sealed record AiTaskView(
    Guid Id, string Type, int TypeVersion, string Status, string SubjectType, Guid SubjectId, Guid? RequestedBy,
    int Attempts, int MaxAttempts, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, DateTimeOffset DeadlineAt,
    string? ErrorCode, string? Model, JsonElement? Result, JsonElement? InputRef);

/// <summary>Читання результату для модуля-власника типу; права перевіряє викликач.</summary>
public interface IAiTaskResults
{
    Task<AiTaskView?> Get(Guid taskId, CancellationToken ct = default);
    Task<AiTaskView?> Latest(string type, string subjectType, Guid subjectId, CancellationToken ct = default);
}

/// <summary>Стирання на вимогу модуля-власника (кандидат відкликав згоду), не чекаючи загальної ретенції.</summary>
public interface IAiTaskEraser
{
    /// <summary>Скасовує активні задачі предмета й стирає вхід і результат усіх його задач цього типу; повторний виклик безпечний.</summary>
    Task Erase(string type, string subjectType, Guid subjectId, CancellationToken ct = default);
}

[IntegrationEvent("ai.task-created")]
public sealed record AiTaskCreated(Guid TaskId, string Type) : IIntegrationEvent;

/// <summary>Кінцевий стан задачі (completed, failed, expired, cancelled). Без ПД: лише id.</summary>
[IntegrationEvent("ai.task-finished")]
public sealed record AiTaskFinished(
    Guid TaskId, string Type, string Status, string SubjectType, Guid SubjectId, Guid? RequestedBy) : IIntegrationEvent;

/// <summary>Підказка одному агенту (<see cref="ClientId"/>) про нову задачу.</summary>
public sealed record AgentHookMessage(string Type, Guid TaskId, DateTimeOffset At, Guid ClientId);

/// <summary>Порт (ADR-0011): підказка агенту про нову задачу. Реалізація — вебхук; ручного адаптера немає (працює опитування).</summary>
public interface IAgentHook
{
    /// <summary>Доставка одному агенту; виняток — outbox повторить лише цю доставку.</summary>
    Task Notify(AgentHookMessage message, CancellationToken ct = default);
}

/// <summary>
/// Вебхук-підказка одному агенту: окреме повідомлення outbox на кожного агента, щоб збій одного не повторював доставку іншим.
/// Без ПД: лише id задачі, тип і id агента.
/// </summary>
[IntegrationEvent("ai.agent-webhook-due")]
public sealed record AgentWebhookDue(Guid TaskId, string Type, Guid ClientId) : IIntegrationEvent;

/// <summary>Джоби Worker: <c>ai-task-expiry</c> і <c>ai-retention</c>.</summary>
public interface IAiTaskJobs
{
    /// <summary>Орендa минула → queued/failed; строк минув → expired. Повертає кількість змінених задач.</summary>
    Task<int> ExpireTasks(CancellationToken ct = default);

    /// <summary>Стирає результат і вхід старих кінцевих задач, прострочені токени й журнал викликів. Повертає кількість задач.</summary>
    Task<int> Retention(CancellationToken ct = default);
}

public static class AiResultJson
{
    /// <summary>
    /// Строгі налаштування: зайві поля, числа-рядки, null у ненульових полях і відсутні <c>required</c>-поля недопустимі
    /// (null-елементи списків відхиляє <see cref="AiResultSchema.Validate"/>).
    /// </summary>
    public static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };
}

public static class AssemblyMarker;

/// <summary>Ключі Settings модуля й дефолт-константи (міграція Settings сідить ті самі значення).</summary>
public static class AiSettingKeys
{
    public const string LeaseMinutes = "ai.lease-minutes";
    public const int DefaultLeaseMinutes = 10;
    public const string MaxAttempts = "ai.max-attempts";
    public const int DefaultMaxAttempts = 3;
    public const string DeadlineMinutesPrefix = "ai.deadline-minutes.";
    public const string ShortlistMaxCandidates = "ai.shortlist.max-candidates";
    public const int DefaultShortlistMaxCandidates = 50;
    public const string ResultMaxBytes = "ai.result-max-bytes";
    public const int DefaultResultMaxBytes = 262144;
    public const string FileMaxBytes = "ai.file-max-bytes";
    public const int DefaultFileMaxBytes = 10485760;
    public const string MaxActivePerUser = "ai.max-active-per-user";
    public const int DefaultMaxActivePerUser = 20;
    public const string ClientTokenMaxDays = "ai.client-token-max-days";
    public const int DefaultClientTokenMaxDays = 90;
    public const string TaskRetentionDays = "ai.task-retention-days";
    public const int DefaultTaskRetentionDays = 90;
    public const string ToolLogRetentionDays = "ai.tool-log-retention-days";
    public const int DefaultToolLogRetentionDays = 365;
}

/// <summary>Тогли модуля (ключі потрібні Recruiting для перевірок і тестам).</summary>
public static class AiFeatureKeys
{
    public const string Tasks = "ai.tasks";
    public const string AgentWebhook = "ai.agent-webhook";
}
