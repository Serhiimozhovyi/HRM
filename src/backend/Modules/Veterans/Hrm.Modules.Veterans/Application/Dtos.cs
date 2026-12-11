using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Veterans.Application;

// ---- Імена схем OpenAPI з префіксом Veteran (TDD «Ендпоінти й назви OpenAPI»). Дати — YYYY-MM-DD (Київ); code і number — цілі числа (формат «В-017» робить інтерфейс). ----

public sealed record VeteranCodeNameDto(string Code, string Name);

public sealed record VeteranReferenceDto(
    IReadOnlyList<VeteranCodeNameDto> Categories, IReadOnlyList<VeteranCodeNameDto> Stages, IReadOnlyList<VeteranCodeNameDto> Topics,
    IReadOnlyList<VeteranCodeNameDto> RequestStatuses, IReadOnlyList<VeteranCodeNameDto> Outcomes, IReadOnlyList<VeteranCodeNameDto> CloseReasons,
    IReadOnlyList<VeteranCodeNameDto> ContactChannels, IReadOnlyList<VeteranCodeNameDto> PostAudiences, IReadOnlyList<VeteranCodeNameDto> PostCategories,
    IReadOnlyList<VeteranCodeNameDto> PostStatuses, IReadOnlyList<VeteranCodeNameDto> PostChannels);

/// <summary>Пошук особи: рядок <c>q</c> (ПІБ) ходить лише в тілі POST і не пишеться в журнали.</summary>
public sealed record VeteranPeopleSearchRequest([property: Sensitive] string? Q)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Особа для нової картки. <c>HasActiveCase</c> = true лише для активної картки, яку користувач бачить з <c>case.reveal</c> (або веде); інакше false.</summary>
public sealed record VeteranPersonOptionDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, bool HasActiveCase);

public sealed record VeteranUserRefDto(Guid UserId, string Name);

public sealed record VeteranCoordinatorDto(Guid UserId, string Name, int ActiveCases);

/// <summary>
/// Наступна дія запиту: що зробити, хто (користувач <c>Assignee</c> або текстова роль <c>AssigneeLabel</c>) і до коли. У рядку списку
/// <c>RequestId</c> і <c>RequestNumber</c> вказують, до якого запиту належить найближча дія.
/// </summary>
public sealed record VeteranNextActionDto(
    string Text, VeteranUserRefDto? Assignee, string? AssigneeLabel, DateOnly DueOn, bool IsOverdue, Guid? RequestId = null, long? RequestNumber = null);

public sealed record VeteranRequestDto(
    Guid Id, long Number, string Topic, string Title, string Status, DateOnly OpenedOn, DateOnly? ClosedOn, string? Outcome, VeteranNextActionDto? NextAction,
    bool NextActionMissing, bool IsOverdue, int Version);

/// <summary>Рядок списку: код, підрозділ, етап, зустріч, відкриті запити й найближча дія; ПІБ немає.</summary>
public sealed record VeteranCaseRowDto(
    Guid Id, long Code, string? DepartmentName, string Category, string Stage, DateOnly OpenedOn, DateOnly? NextMeetingOn, int OpenRequests, int OverdueActions,
    VeteranNextActionDto? NextAction, VeteranUserRefDto Coordinator, bool EmploymentEnded, int Version);

public sealed record VeteranCaseListResult(IReadOnlyList<VeteranCaseRowDto> Items, string? NextCursor, int Total);

public sealed record VeteranCaseDto(
    Guid Id, long Code, string? DepartmentName, string Category, string Stage, DateOnly OpenedOn, DateOnly? NextMeetingOn, int OpenRequests, int OverdueActions,
    VeteranNextActionDto? NextAction, VeteranUserRefDto Coordinator, bool EmploymentEnded, int Version, DateOnly? ClosedOn, string? CloseReason, string PreferredContact,
    DateOnly ConsentGivenOn, bool SubscribePosts, bool HasDeliveryEmail, string Source, IReadOnlyList<VeteranRequestDto> Requests);

/// <summary>ПІБ, підрозділ, посада й контакти картки: лише після <c>readVeteranCasePerson</c> і запису в журнал доступу.</summary>
public sealed record VeteranCasePersonDto(string FullName, string? DepartmentName, string? PositionName, string? WorkEmail, string? DeliveryEmail);

/// <summary>Створення картки: дата згоди обов'язкова (Q-127). Координатор за замовчуванням автор; інший — лише з <c>veterans.case.assign</c>.</summary>
public sealed record VeteranCaseCreateRequest(
    Guid PersonId, DateOnly ConsentGivenOn, string? Category, string? PreferredContact, Guid? CoordinatorUserId, DateOnly? NextMeetingOn, bool? SubscribePosts,
    [property: Sensitive] string? DeliveryEmail, string? Stage)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>
/// Зміна картки (PUT, часткове тіло): відсутнє чи <c>null</c> поле — без змін. Дату зустрічі стирає лише <c>ClearMeeting = true</c> (разом з
/// <c>NextMeetingOn</c> — 422). <c>DeliveryEmail</c>: null — не змінювати, порожній рядок — стерти.
/// </summary>
public sealed record VeteranCaseUpdateRequest(
    int Version, string? Category, string? Stage, string? PreferredContact, DateOnly? NextMeetingOn, bool? SubscribePosts, [property: Sensitive] string? DeliveryEmail,
    DateOnly? ConsentGivenOn, bool? ClearMeeting = null)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record VeteranCaseHandOverRequest(Guid ToUserId, int Version, [property: Sensitive] string? Note)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record VeteranCaseCloseRequest(int Version, string? Reason);

public sealed record VeteranCaseVersionRequest(int Version);

public sealed record VeteranCaseNoteRequest([property: Sensitive] string? Text, Guid? RequestId)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record VeteranRequestCreateRequest(
    string? Topic, [property: Sensitive] string? Title, [property: Sensitive] string? NextActionText, Guid? AssigneeUserId, [property: Sensitive] string? AssigneeLabel,
    DateOnly? DueOn)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record VeteranRequestUpdateRequest(int Version, string? Topic, [property: Sensitive] string? Title)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Наступна дія: <c>Text</c> порожній чи <c>null</c> очищає дію; інакше потрібні виконавець (<c>AssigneeUserId</c> або <c>AssigneeLabel</c>) і <c>DueOn</c>.</summary>
public sealed record VeteranNextActionRequest(
    int Version, [property: Sensitive] string? Text, Guid? AssigneeUserId, [property: Sensitive] string? AssigneeLabel, DateOnly? DueOn)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

public sealed record VeteranRequestStatusRequest(int Version, string? Status, string? Outcome);

/// <summary>Зміна поля в історії: лише коди, дати й id (назв і текстів запитів тут немає).</summary>
public sealed record VeteranChangeDto(string Field, string? Was, string? Became);

public sealed record VeteranCaseEventDto(Guid Id, DateTimeOffset At, string Kind, VeteranUserRefDto? Actor, Guid? RequestId, IReadOnlyList<VeteranChangeDto> Changes, string? Note);

public sealed record VeteranCaseHistoryPage(IReadOnlyList<VeteranCaseEventDto> Items, string? NextCursor);

// ---- Підказки з військового обліку (PR 2, ADR-0020): лише вид, зміна (mobilized/demobilized), дата й підрозділ — без ТЦК, бронювання, реквізитів і ПІБ. ----

/// <summary>
/// Підказка. <c>CaseId</c>/<c>CaseCode</c> — активна картка (<c>update_category</c>) чи картка, створена прийняттям; лише якщо користувач бачить цю картку.
/// <c>DismissReason</c> і <c>HandledAt</c> — для оброблених.
/// </summary>
public sealed record VeteranSuggestionDto(
    Guid Id, string Kind, string Change, DateOnly ChangedOn, string? DepartmentName, Guid? CaseId, long? CaseCode, string Status, DateTimeOffset CreatedAt,
    string? DismissReason, DateTimeOffset? HandledAt);

public sealed record VeteranSuggestionListResult(IReadOnlyList<VeteranSuggestionDto> Items, string? NextCursor, int Total);

/// <summary>
/// Прийняття підказки. Для <c>offer_support</c> і <c>serving</c> — поля <c>createVeteranCase</c> (дата згоди обов'язкова, інакше 400; категорія за замовчуванням —
/// <c>demobilized</c> чи <c>serving</c> за зміною). Для <c>update_category</c> — <c>Version</c> картки (обов'язкова) і за потреби <c>Category</c> (за замовчуванням за зміною).
/// </summary>
public sealed record VeteranSuggestionAcceptRequest(
    DateOnly? ConsentGivenOn, string? Category, string? PreferredContact, Guid? CoordinatorUserId, DateOnly? NextMeetingOn, bool? SubscribePosts,
    [property: Sensitive] string? DeliveryEmail, string? Stage, int? Version)
{
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>Результат прийняття: оброблена підказка й картка (нова чи з оновленою категорією).</summary>
public sealed record VeteranSuggestionAcceptResult(VeteranSuggestionDto Suggestion, VeteranCaseDto Case);

/// <summary>Причина відхилення: <c>not_needed</c>, <c>declined</c>, <c>duplicate</c>, <c>other</c>.</summary>
public sealed record VeteranSuggestionDismissRequest(string? Reason);

/// <summary>ПІБ, підрозділ, посада й робочий email особи підказки: лише після <c>readVeteranSuggestionPerson</c> і запису в журнал доступу.</summary>
public sealed record VeteranSuggestionPersonDto(string FullName, string? DepartmentName, string? PositionName, string? WorkEmail);
