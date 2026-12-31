using Hrm.Platform.Messaging;

namespace Hrm.Modules.HrAdmin.Contracts;

// ---- Кадрові події: журнал обробки наказу (TDD «hr-events-orders», ADR-0025) ----
// Події несуть лише id, коди й дати: ні ПІБ, ні сум, ні приміток. Тексти Notifications бере через IHrEventNoticeDirectory.

public static class HrEventFeatureKeys
{
    /// <summary>Журнал кадрових подій, ендпоінти <c>/hr-events</c>, ручні події, кроки, джоба <c>hr-events-daily</c>.</summary>
    public const string Module = "hr-events";

    /// <summary>
    /// Подія з погодженого запиту HR на переведення чи зміну окладу (<c>Handover = hr_event</c>), 409 <c>use_hr_event</c> на ручному «Виконано», фаза
    /// <c>requests</c> джоби <c>hr-events-sync</c> (наздоганяння).
    /// </summary>
    public const string Requests = "hr-events.requests";

    /// <summary>Автоматичне закриття кроку <c>confirm</c> звіркою з копією 1С (обробник <c>org.imported</c> і нічна джоба <c>hr-events-nightly</c>) і розбіжності.</summary>
    public const string Reconcile = "hr-events.reconcile";

    /// <summary>
    /// Стрічка справ Onboarding (фаза <c>feed</c> джоби <c>hr-events-sync</c>): прийом і звільнення як кадрові події, закриття <c>onec</c> з джерела, реакції
    /// Onboarding на <c>hr-events.*</c> («наказ оформлено», пункти кроків 4/5) і приглушення дублів у вхідних Onboarding.
    /// </summary>
    public const string Onboarding = "hr-events.onboarding";

    /// <summary>Задача ІТ «змінити доступи» після наказу про переведення (БВ-2): сторінка, вхідна дія, стан у картці події.</summary>
    public const string AccessChanges = "hr-events.access-changes";
}

public static class HrEventPermissionCodes
{
    public const string Read = "hradmin.hr-event.read";
    public const string Handle = "hradmin.hr-event.handle";

    /// <summary>Колонка нового окладу в пакеті для 1С (одиночному й пакетному); кожне вивантаження пишеться в журнал доступу.</summary>
    public const string Pay = "hradmin.hr-event.pay";
}

/// <summary>Види кадрових подій (каталог розширюється кодом без зміни схеми).</summary>
public static class HrEventKinds
{
    public const string Hire = "hire";
    public const string Transfer = "transfer";
    public const string SalaryChange = "salary_change";
    public const string Dismissal = "dismissal";

    public static readonly IReadOnlyList<string> All = [Hire, Transfer, SalaryChange, Dismissal];
}

/// <summary>Кроки обробки наказу: дані й документи → наказ у 1С → підписання в DocNet → зміна видна в копії 1С.</summary>
public static class HrEventSteps
{
    public const string Prepare = "prepare";
    public const string OneC = "onec";
    public const string DocNet = "docnet";
    public const string Confirm = "confirm";

    public static readonly IReadOnlyList<string> All = [Prepare, OneC, DocNet, Confirm];
}

/// <summary>Подію відкрито (вручну, з джерела чи стрічка приєднала справу): Notifications повідомляє кадровиків області в застосунку.</summary>
[IntegrationEvent("hr-events.opened")]
public sealed record HrEventOpened(Guid EventId, string Kind, Guid DepartmentId, string? SourceRef) : IIntegrationEvent;

/// <summary>
/// Активний крок прострочено (раз на крок і активацію; не для подій наздоганяння): виконавцю або кадровикам області — лист і в застосунку.
/// <see cref="ActivatedAt"/> — момент активації кроку: з ним ключ дедуплікації повідомлень різний для кожної активації.
/// </summary>
[IntegrationEvent("hr-events.step-overdue")]
public sealed record HrEventStepOverdue(Guid EventId, string Step, Guid DepartmentId, Guid? HandlerUserId, DateTimeOffset? ActivatedAt = null) : IIntegrationEvent;

/// <summary>
/// Звірка з копією 1С знайшла розбіжність (<see cref="Code"/>: <c>date_differs</c>, <c>position_differs</c>), раз на код: виконавцю або кадровикам області —
/// лист і в застосунку.
/// </summary>
[IntegrationEvent("hr-events.mismatch")]
public sealed record HrEventMismatch(Guid EventId, string Code, Guid DepartmentId, Guid? HandlerUserId) : IIntegrationEvent;

/// <summary>
/// Дані події для повідомлень: номер, назва виду, активний крок і його термін, підрозділ і посилання. Адресати — id користувачів: виконавець
/// (<see cref="HandlerUserId"/>) і кадровики областей події з <c>hradmin.hr-event.handle</c> (<see cref="Handlers"/>). Без ПІБ, сум і приміток.
/// </summary>
public sealed record HrEventNotice(
    Guid EventId, string Number, string Kind, string KindName, string? CurrentStep, IReadOnlyList<HrEventNoticeStep> Steps, string DepartmentName, string Link,
    bool Backfilled, Guid? CreatedBy, Guid? HandlerUserId, IReadOnlyList<Guid> Handlers);

/// <summary>Крок події для тексту повідомлення: код, назва й термін.</summary>
public sealed record HrEventNoticeStep(string Code, string Name, DateOnly? DueOn);

public interface IHrEventNoticeDirectory
{
    Task<HrEventNotice?> Get(Guid eventId, CancellationToken ct = default);
}

/// <summary>Службові операції кадрових подій для Worker. Кожна сама перевіряє тогли.</summary>
public interface IHrEventJobs
{
    /// <summary><c>hr-events-daily</c>: прострочені кроки (подія раз на крок), прострочений <c>confirm</c> → <c>not_found_after_days</c>. Повертає кількість змін.</summary>
    Task<int> RunDaily(CancellationToken ct = default);

    /// <summary>
    /// <c>hr-events-sync</c> (кожні 15 хв): фаза <c>requests</c> — події для погоджених запитів без передачі (тогл увімкнули пізніше). Повертає кількість
    /// відкритих подій; блокування тримає інший запуск — 0.
    /// </summary>
    Task<int> Sync(CancellationToken ct = default);

    /// <summary>
    /// <c>hr-events-nightly</c> (03:25): фаза <c>reconcile</c> — звірка подій з активним <c>confirm</c> з копією 1С (тогл <c>hr-events.reconcile</c>).
    /// Повертає кількість закритих подій.
    /// </summary>
    Task<int> RunNightly(CancellationToken ct = default);
}

/// <summary>
/// Подія закрита (<see cref="Status"/>: <c>done</c> чи <c>cancelled</c>): Onboarding знімає посилання на скасовану подію в справі (<c>hr_event_id</c>).
/// </summary>
[IntegrationEvent("hr-events.closed")]
public sealed record HrEventClosed(Guid EventId, string? SourceRef, string Status) : IIntegrationEvent;

/// <summary>
/// Крок <c>onec</c> виконано в події (вручну чи адаптером, не з джерела): Onboarding ставить «наказ оформлено» в справі звільнення чи закриває пункти кроку 4
/// справи адаптації. Закриття з джерела цієї події не дає (петлі немає).
/// </summary>
[IntegrationEvent("hr-events.order-registered")]
public sealed record HrEventOrderRegistered(Guid EventId, string Kind, string? SourceRef, DateOnly ReferenceDate) : IIntegrationEvent;

/// <summary>Крок <c>docnet</c> виконано чи пропущено (<see cref="Skipped"/>): Onboarding закриває пункти кроку 5 справи адаптації.</summary>
[IntegrationEvent("hr-events.order-signed")]
public sealed record HrEventOrderSigned(Guid EventId, string Kind, string? SourceRef, bool Skipped) : IIntegrationEvent;

/// <summary>Після наказу про переведення ІТ має змінити доступи до <see cref="DueOn"/>. Лише id і дата.</summary>
[IntegrationEvent("hr-events.access-change-opened")]
public sealed record HrEventAccessChangeOpened(Guid EventId, Guid DepartmentId, Guid? TargetDepartmentId, Guid? PersonId, DateOnly DueOn) : IIntegrationEvent;

/// <summary>Ретенція знеособила подію: Notifications видаляє повідомлення про неї.</summary>
[IntegrationEvent("hr-events.purged")]
public sealed record HrEventPurged(Guid EventId) : IIntegrationEvent;

/// <summary>Стан джерела події зі стрічки Onboarding (TDD «Входи», п. 2): лише <c>cancelled</c> скасовує подію чи дає «скасуйте наказ у 1С».</summary>
public static class HrEventSourceStatuses
{
    /// <summary>Справа адаптації <c>preboarding</c>, <c>probation</c>, <c>extended</c>; справа звільнення <c>in_progress</c>, <c>separated</c>.</summary>
    public const string Active = "active";

    /// <summary>Справа адаптації <c>completed</c>, <c>terminated</c>; справа звільнення <c>closed</c>. Подію не змінює: наказ лишається потрібним.</summary>
    public const string Finished = "finished";

    public const string Cancelled = "cancelled";

    /// <summary>Справу не знайдено (видалено, знеособлено ретенцією): подія отримує позначку й вхідну дію, без скасування.</summary>
    public const string Missing = "missing";

    public static readonly IReadOnlyList<string> All = [Active, Finished, Cancelled, Missing];
}

/// <summary>Посилання на джерело події: <c>onboard.onboarding_case:{id}</c> (прийом) і <c>onboard.exit_case:{id}</c> (звільнення).</summary>
public static class HrEventSourceRefs
{
    public const string OnboardingCasePrefix = "onboard.onboarding_case:";
    public const string ExitCasePrefix = "onboard.exit_case:";

    public static string OnboardingCase(Guid caseId) => OnboardingCasePrefix + caseId;
    public static string ExitCase(Guid caseId) => ExitCasePrefix + caseId;

    /// <summary>Id справи адаптації з посилання або null.</summary>
    public static Guid? OnboardingCaseId(string? sourceRef) => Parse(sourceRef, OnboardingCasePrefix);

    /// <summary>Id справи звільнення з посилання або null.</summary>
    public static Guid? ExitCaseId(string? sourceRef) => Parse(sourceRef, ExitCasePrefix);

    /// <summary>Посилання веде на справу Onboarding (будь-якого виду).</summary>
    public static bool IsOnboarding(string? sourceRef) => OnboardingCaseId(sourceRef) is not null || ExitCaseId(sourceRef) is not null;

    /// <summary>Службовий ключ запиту HR (<c>hradmin.hr_request:{id}</c>).</summary>
    public static bool IsRequest(string? sourceRef) => sourceRef is not null && sourceRef.StartsWith("hradmin.hr_request:", StringComparison.Ordinal);

    private static Guid? Parse(string? sourceRef, string prefix) =>
        sourceRef is not null && sourceRef.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParse(sourceRef.AsSpan(prefix.Length), out var id) ? id : null;
}

/// <summary>
/// Стан справи Onboarding для кадрової події: без ПІБ, причин і оцінок. <see cref="EffectiveDate"/> — дата виходу чи останній день; <see cref="OrderAckAt"/> —
/// «наказ оформлено» (справа звільнення; для справи з ВТ — оформлення наказу за рішенням «завершити достроково»; справа адаптації — найпізніше закриття пунктів
/// кроку 4, якщо всі закрито); <see cref="OrgEndDate"/> — знімок дати закінчення відносин з Org (лише звільнення; запасний варіант звірки, коли Org не дає
/// відносин); <see cref="SignPending"/> — у справі адаптації є відкриті пункти кроку 5 («Підписання в DocNet»).
/// </summary>
public sealed record HrEventSourceState(
    string SourceRef, string Kind, string Status, Guid? PersonId, Guid? EmploymentId, Guid DepartmentId, Guid? StaffingUnitId, Guid? PositionId,
    DateOnly? EffectiveDate, Guid? RequestId, DateTimeOffset CreatedAt, DateTimeOffset? OrderAckAt, DateOnly? OrgEndDate, bool SignPending = false);

/// <summary>Сторінка активних справ; <see cref="NextAfterCaseId"/> — курсор наступної сторінки (null — кінець).</summary>
public sealed record HrEventSourcePage(IReadOnlyList<HrEventSourceState> Items, Guid? NextAfterCaseId);

/// <summary>
/// Стрічка справ прийому й звільнення для кадрових подій (pull, ADR-0025). Реалізує Onboarding; HR Admin про Onboarding не знає й бере реалізацію з DI
/// (немає реалізації — фаза <c>feed</c> нічого не робить і пише це в <c>check_run</c>).
/// </summary>
public interface IHrEventSourceFeed
{
    /// <summary>Чи стрічка зараз працює (тогли Onboarding). Ні — фаза <c>feed</c> пропускається з кодом у <c>check_run</c>.</summary>
    Task<bool> Enabled(CancellationToken ct = default);

    /// <summary>
    /// Активні справи виду <paramref name="kind"/> (<c>hire</c> чи <c>dismissal</c>) з датою не раніше за <c>сьогодні − hr-events.sync-lookback-days</c>,
    /// keyset за id справи.
    /// </summary>
    Task<HrEventSourcePage> ListActive(string kind, Guid? afterCaseId, int take, CancellationToken ct = default);

    /// <summary>Стан справ за посиланнями; ненайдена — <see cref="HrEventSourceStatuses.Missing"/>.</summary>
    Task<IReadOnlyList<HrEventSourceState>> Get(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);

    /// <summary>ПІБ лише для показу в списку й картці (прийом без особи в Org), без збереження в HR Admin.</summary>
    Task<IReadOnlyDictionary<string, string>> GetDisplayNames(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default);
}

/// <summary>Налаштування стрічки, які читає й Onboarding (межа давності справ).</summary>
public static class HrEventFeedSettings
{
    /// <summary>Справи з датою, старшою за стільки днів, стрічка не віддає як нові.</summary>
    public const string SyncLookbackDays = "hr-events.sync-lookback-days";
    public const int DefaultSyncLookbackDays = 90;
}

/// <summary>Номер і стан кадрової події для картки справи Onboarding (без ПІБ і сум).</summary>
public sealed record HrEventLink(Guid EventId, string Number, string Status);

/// <summary>Короткі дані кадрових подій для Onboarding (картка справи, «наказ оформлено з HE-…»). Без перевірки прав: викликач уже перевірив справу.</summary>
public interface IHrEventLinks
{
    Task<IReadOnlyDictionary<Guid, HrEventLink>> Get(IReadOnlyCollection<Guid> eventIds, CancellationToken ct = default);
}

public static class HrEventNumber
{
    public static string Format(long number) => $"HE-{number:D6}";
}
