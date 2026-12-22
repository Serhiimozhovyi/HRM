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

    /// <summary>Перегляд списку записів із персональними даними (по рядку на кожен показаний запис; фільтр і кількість — у <c>details</c>).</summary>
    public const string List = "list";

    /// <summary>Відкриття імені й контактів особи за кодом запису (ветеранський супровід: у списках лише коди).</summary>
    public const string ViewPerson = "view_person";

    /// <summary>Перегляд історії справи.</summary>
    public const string ViewHistory = "view_history";

    /// <summary>Читання стрічки статусу служби модулем Veterans (ADR-0020): по рядку на кожен запис військового обліку сторінки, виконавець — система.</summary>
    public const string FeedRead = "feed_read";

    /// <summary>Розсилка допису ветеранського напряму (PR 3): по рядку на кожну картку-адресата, контакти якої прочитано під час доставки; виконавець — система.</summary>
    public const string Distribution = "distribution";

    /// <summary>Читання агрегатів військового обліку (лічильники підприємств) джобою знімків Reports (ADR-0017); виконавець — система. Сутність — <c>military_enterprise</c>.</summary>
    public const string MilitaryAggregateRead = "aggregate_read";

    /// <summary>Кадровий резерв (Development): список наступників ключової посади чи сторінка номінацій — по рядку на кожну показану номінацію.</summary>
    public const string ReserveList = "reserve_list";

    /// <summary>Кадровий резерв (Development): картка номінації (з обґрунтуванням і переглядами для ролей ведення резерву).</summary>
    public const string ReserveView = "reserve_view";

    /// <summary>ІПР (Development): картка плану з цілями, діями й переглядами для <c>development.idp.manage</c> (не <c>/me</c>).</summary>
    public const string IdpView = "idp_view";

    /// <summary>Оцінка 360 (Development): картка оцінюваного — оцінювачі, результат, коментарі, висновок (не <c>/me</c>).</summary>
    public const string AssessmentView = "assessment_view";

    /// <summary>Оцінка 360 (Development): список результатів — по рядку на кожного показаного оцінюваного.</summary>
    public const string AssessmentList = "assessment_list";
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
