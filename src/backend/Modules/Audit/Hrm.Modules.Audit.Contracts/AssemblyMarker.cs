namespace Hrm.Modules.Audit.Contracts;

/// <summary>Дія в журналі доступу до персональних даних.</summary>
public static class AccessActions
{
    public const string View = "view";
    public const string Download = "download";
    public const string Export = "export";

    /// <summary>Перегляд відповідей анкет адаптації й рішень по випробувальному терміну (оцінка працівника).</summary>
    public const string FeedbackRead = "feedback_read";

    /// <summary>Перегляд індивідуальних відповідей exit interview (звільнення): лише HRBP підрозділу, по рядку на кожен перегляд.</summary>
    public const string InterviewRead = "interview_read";

    /// <summary>Читання ПД зовнішнім агентом у межах AI-задачі (виконавець agent:&lt;clientId&gt;, ai_task_id).</summary>
    public const string AiRead = "ai_read";

    /// <summary>Імпорт файлу з персональними даними (напр. знімок військового обліку): хто завантажив і що застосовано.</summary>
    public const string Import = "import";
}

/// <summary>
/// Журнал доступу (хто що переглянув, завантажив чи вивантажив): окремо від audit.change_log, лише на вставку.
/// Користувач і IP беруться з поточного запиту; без запиту — «system».
/// </summary>
public interface IAccessLog
{
    Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default);

    /// <summary>По рядку на кожен об'єкт, одним збереженням (напр. кандидати short list).</summary>
    Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default);

    /// <summary>
    /// Те саме з коротким описом запиту (<paramref name="details"/>: коди фільтрів і кількість, до 500 символів). Опис — без персональних даних:
    /// не пишіть туди пошуковий текст, ПІБ чи значення полів.
    /// </summary>
    Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default);
}

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;
