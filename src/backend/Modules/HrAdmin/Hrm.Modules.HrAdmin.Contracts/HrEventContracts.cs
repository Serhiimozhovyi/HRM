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

public static class HrEventNumber
{
    public static string Format(long number) => $"HE-{number:D6}";
}
