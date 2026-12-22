using Hrm.Platform.Messaging;

namespace Hrm.Modules.HrAdmin.Contracts;

/// <summary>Види запитів керівника до HR (<c>hradmin.request_type.code</c>); довідник сідиться міграцією.</summary>
public static class HrRequestTypes
{
    public const string Transfer = "transfer";
    public const string SalaryChange = "salary_change";
    public const string Allowance = "allowance";
    public const string Training = "training";
    public const string Reserve = "reserve";
    public const string Mentor = "mentor";
    public const string Dismissal = "dismissal";
    public const string HrQuestion = "hr_question";

    public static readonly IReadOnlyList<string> All = [Transfer, SalaryChange, Allowance, Training, Reserve, Mentor, Dismissal, HrQuestion];
}

public static class HrRequestStatuses
{
    public const string Draft = "draft";
    public const string Submitted = "submitted";
    public const string InApproval = "in_approval";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    /// <summary>Запит ще не закрито: можна уточнювати й скасовувати.</summary>
    public static readonly IReadOnlyList<string> Open = [Submitted, InApproval, Approved];

    public static readonly IReadOnlyList<string> Closed = [Rejected, Done, Cancelled];
}

public static class HrRequestOutcomes
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

public static class HrAdminFeatureKeys
{
    public const string Module = "hr-requests";
    public const string Pay = "hr-requests.pay";
    public const string Dismissal = "hr-requests.dismissal";

    /// <summary>Переведення з новим окладом погоджують лише після перевірки окладу C&amp;B (БВ-2).</summary>
    public const string PayReview = "hr-requests.pay-review";

    /// <summary>Перевірка запиту на зміну окладу за діапазоном посади й бюджетом ФОП (БВ-3): попередження для HR і C&amp;B, нічого не блокує.</summary>
    public const string SalaryCheck = "hr-requests.salary-check";
}

public static class HrAdminPermissionCodes
{
    public const string RequestCreate = "hradmin.request.create";
    public const string RequestRead = "hradmin.request.read";
    public const string RequestHandle = "hradmin.request.handle";
    public const string RequestDecide = "hradmin.request.decide";
    public const string RequestDecidePay = "hradmin.request.decide-pay";
    public const string RequestDecideDevelopment = "hradmin.request.decide-development";
}

/// <summary>Модуль-власник запуску процесу в <c>IProcessEngine</c> (<c>ProcessStart.SourceModule</c>).</summary>
public static class HrAdminProcess
{
    public const string SourceModule = "HrAdmin";

    public static string KeyOf(string typeCode) => $"hr-requests.{typeCode}";
}

// ---- Події (лише id, коди й дати: без сум, ПІБ суб'єкта, причин і коментарів) ----

/// <summary>Запит надіслано й запуск процесу прийнято. Ручний рушій: Notifications повідомляє кандидатів; BPMS повідомляє сам.</summary>
[IntegrationEvent("hr-requests.submitted")]
public sealed record HrRequestSubmitted(Guid RequestId, string TypeCode, Guid DepartmentId, string DecidePermission, string Engine) : IIntegrationEvent;

[IntegrationEvent("hr-requests.claimed")]
public sealed record HrRequestClaimed(Guid RequestId, Guid HandlerUserId) : IIntegrationEvent;

[IntegrationEvent("hr-requests.decided")]
public sealed record HrRequestDecided(Guid RequestId, string TypeCode, string Outcome) : IIntegrationEvent;

[IntegrationEvent("hr-requests.comment-added")]
public sealed record HrRequestCommentAdded(Guid RequestId, bool ToInitiator) : IIntegrationEvent;

[IntegrationEvent("hr-requests.done")]
public sealed record HrRequestDone(Guid RequestId) : IIntegrationEvent;

/// <summary><see cref="ByInitiator"/>: скасував ініціатор (повідомляється виконавець); інакше скасував кадровик (повідомляється ініціатор).</summary>
[IntegrationEvent("hr-requests.cancelled")]
public sealed record HrRequestCancelled(Guid RequestId, bool ByInitiator) : IIntegrationEvent;

[IntegrationEvent("hr-requests.overdue")]
public sealed record HrRequestOverdue(Guid RequestId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Звільнення погоджено: Onboarding створює справу звільнення (<c>exit_case.source = hradmin</c>).</summary>
[IntegrationEvent("hr-requests.dismissal-approved")]
public sealed record HrDismissalApproved(Guid RequestId, Guid EmploymentId, Guid DepartmentId, DateOnly LastDay, Guid InitiatorUserId) : IIntegrationEvent;

/// <summary>Ретенція стерла зміст запиту: Notifications видаляє inbox і outbox запиту.</summary>
[IntegrationEvent("hr-requests.purged")]
public sealed record HrRequestPurged(Guid RequestId) : IIntegrationEvent;

/// <summary>
/// Дані для повідомлень: номер, вид, підрозділ, ініціатор. Без ПІБ суб'єкта, сум, причин і коментарів. <see cref="SubjectUserId"/> і
/// <see cref="SubjectPersonId"/> — лише щоб виключити суб'єкта з будь-якого списку адресатів (запит про себе бачить тільки ініціатор).
/// </summary>
public sealed record HrRequestNotice(
    Guid RequestId, string Number, string TypeCode, string TypeName, string Status, string DecidePermission, Guid DepartmentId, string DepartmentName,
    Guid InitiatorUserId, Guid? HandlerUserId, bool Restricted, Guid? SubjectUserId = null, Guid? SubjectPersonId = null);

public interface IHrRequestNoticeDirectory
{
    Task<HrRequestNotice?> Get(Guid requestId, CancellationToken ct = default);
}

/// <summary>
/// Порт для модуля, що виконує звільнення (Onboarding): чи має запит HR уже справу звільнення (створену за запитом чи пов'язану з наявною).
/// HR Admin про Onboarding не знає: реалізацію знаходить DI. <c>hr-requests-sync</c> за ним довершує передачу погодженого звільнення
/// (повторює <c>hr-requests.dismissal-approved</c>, якщо справи немає, і позначає передачу, коли вона є).
/// </summary>
public interface IDismissalCaseLookup
{
    /// <summary>Ті з <paramref name="requestIds"/>, для яких справа звільнення вже є.</summary>
    Task<IReadOnlyCollection<Guid>> WithCase(IReadOnlyCollection<Guid> requestIds, CancellationToken ct = default);
}

/// <summary>Погоджений запит на навчання передано в Development (лише id: зміст форми читається через <see cref="IHrTrainingRequests"/>).</summary>
[IntegrationEvent("hr-requests.training-approved")]
public sealed record HrTrainingApproved(Guid RequestId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>
/// Запит на навчання для Development: номер, особа, підрозділ, ініціатор і назва, провайдер, формат та дати програми; без мети й вартості.
/// <c>HandedToDevelopment</c> — запит погоджено й зараз передано в розвиток (не повернуто кадровику): лише такий Development обробляє.
/// </summary>
public sealed record HrTrainingRequestInfo(
    Guid RequestId, string Number, Guid? PersonId, Guid? EmploymentId, Guid DepartmentId, Guid InitiatorUserId,
    string Program, string? Provider, string Format, DateOnly? DateFrom, DateOnly? DateTo, string Status, bool HandedToDevelopment = false);

/// <summary>
/// Порт для Development (реалізує HR Admin). <c>Complete</c>: погоджений запит стає виконаним з позначкою «передано в розвиток»;
/// <c>Release</c>: повертає запит кадровику. Обидва ідемпотентні й не змінюють закритий запит.
/// </summary>
public interface IHrTrainingRequests
{
    Task<HrTrainingRequestInfo?> Get(Guid requestId, CancellationToken ct = default);

    Task Complete(Guid requestId, Guid assignmentId, Guid byUserId, CancellationToken ct = default);

    Task Release(Guid requestId, Guid byUserId, CancellationToken ct = default);
}

/// <summary>Стан запису Development за запитом HR на навчання (<see cref="ITrainingIntakeLookup"/>).</summary>
public static class TrainingIntakeStatuses
{
    /// <summary>Запис є, адміністратор навчання ще не обробив: запит можна безпечно повернути кадровику.</summary>
    public const string New = "new";

    /// <summary>Курс призначено: запит закриває Development (<c>Complete</c>), кадровику не повертаємо.</summary>
    public const string Assigned = "assigned";

    /// <summary>Повернуто кадровику (адміністратор чи звірка).</summary>
    public const string Returned = "returned";
}

/// <summary>
/// Порт, який реалізує Development: стан запису за запитом HR на навчання. <c>hr-requests-sync</c> повторює втрачену подію (запису немає) і з вимкненим тоглом
/// повертає кадровику лише ті запити, які Development ще не обробив (запису немає, він <c>new</c> чи <c>returned</c>).
/// </summary>
public interface ITrainingIntakeLookup
{
    /// <summary>Запит HR → стан запису Development; запитів без запису в результаті немає.</summary>
    Task<IReadOnlyDictionary<Guid, string>> Intakes(IReadOnlyCollection<Guid> requestIds, CancellationToken ct = default);
}

/// <summary>Службові операції HR Admin для Worker.</summary>
public interface IHrRequestJobs
{
    /// <summary><c>hr-requests-sync</c>: довершує збої між Processes і HR Admin (Start, Cancel, втрачений результат). Ідемпотентно.</summary>
    Task<int> Sync(CancellationToken ct = default);

    /// <summary><c>hr-requests-daily</c>: прострочені (подія раз на запит), видалення старих чернеток, ретенція закритих запитів.</summary>
    Task<int> RunDaily(CancellationToken ct = default);
}

public static class HrRequestNumber
{
    public static string Format(long number) => $"HR-{number:D6}";
}

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;
