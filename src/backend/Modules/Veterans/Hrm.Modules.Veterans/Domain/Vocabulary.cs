namespace Hrm.Modules.Veterans.Domain;

/// <summary>Категорія учасника реєстру (припущення — підтвердити, Q-128).</summary>
public static class VeteranCategories
{
    public const string Serving = "serving";
    public const string Demobilized = "demobilized";
    public const string Veteran = "veteran";

    public static readonly IReadOnlyList<string> All = [Serving, Demobilized, Veteran];
}

public static class VeteranStages
{
    public const string Intake = "intake";
    public const string Active = "active";
    public const string Adaptation = "adaptation";
    public const string Closed = "closed";

    public static readonly IReadOnlyList<string> All = [Intake, Active, Adaptation, Closed];

    /// <summary>Етапи, які можна задати зміною картки (закриття — лише окремою дією).</summary>
    public static readonly IReadOnlyList<string> Open = [Intake, Active, Adaptation];
}

public static class VeteranCloseReasons
{
    public const string GoalsMet = "goals_met";
    public const string Declined = "declined";
    public const string LeftCompany = "left_company";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [GoalsMet, Declined, LeftCompany, Other];
}

public static class VeteranContactChannels
{
    public const string InPerson = "in_person";
    public const string Phone = "phone";
    public const string Email = "email";
    public const string Telegram = "telegram";
    public const string InApp = "inapp";

    public static readonly IReadOnlyList<string> All = [InPerson, Phone, Email, Telegram, InApp];
}

public static class VeteranCaseSources
{
    public const string Manual = "manual";
    public const string MilitarySuggestion = "military_suggestion";
}

/// <summary>Теми запиту (БВ-3 і прототип, припущення — Q-128): коди в коді, назви — у довіднику API.</summary>
public static class RequestTopics
{
    public static readonly IReadOnlyList<string> All =
        ["workplace", "schedule", "legal", "benefits", "rehabilitation", "psych_referral", "education", "employment", "documents", "other"];
}

public static class RequestStatuses
{
    public const string New = "new";
    public const string InProgress = "in_progress";
    public const string Waiting = "waiting";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [New, InProgress, Waiting, Done, Cancelled];
    public static readonly IReadOnlyList<string> Open = [New, InProgress, Waiting];
}

public static class RequestOutcomes
{
    public const string Resolved = "resolved";
    public const string NotResolved = "not_resolved";
    public const string Withdrawn = "withdrawn";

    public static readonly IReadOnlyList<string> All = [Resolved, NotResolved, Withdrawn];
}

public static class CaseEventKinds
{
    public const string Opened = "opened";
    public const string Updated = "updated";
    public const string StageChanged = "stage_changed";
    public const string MeetingSet = "meeting_set";
    public const string HandedOver = "handed_over";
    public const string Note = "note";
    public const string RequestOpened = "request_opened";
    public const string RequestUpdated = "request_updated";
    public const string RequestStatusChanged = "request_status_changed";
    public const string NextActionSet = "next_action_set";
    public const string NextActionCleared = "next_action_cleared";
    public const string Closed = "closed";
    public const string Reopened = "reopened";
    public const string EmploymentEnded = "employment_ended";

    /// <summary>Людина знову працює (повторний прийом): позначку кінця трудових відносин знято джобою синхронізації.</summary>
    public const string EmploymentResumed = "employment_resumed";

    /// <summary>Джоба синхронізації змінила підрозділ картки (область): було/стало — id підрозділів.</summary>
    public const string DepartmentChanged = "department_changed";

    /// <summary>Координатор не має прав у підрозділі картки: картку бачить він сам і керівник супроводу, який має її передати.</summary>
    public const string CoordinatorOutOfScope = "coordinator_out_of_scope";

    /// <summary>Координатор прийняв підказку <c>update_category</c>, а категорія картки вже була такою: картка не змінюється (версія та сама), лише подія.</summary>
    public const string CategoryConfirmed = "category_confirmed";
}

public static class ReminderKinds
{
    public const string Due = "due";
    public const string Overdue = "overdue";
    public const string Meeting = "meeting";
}

/// <summary>Ключі суб'єктів кроків нагадувань: <c>request:{id}</c> і <c>meeting:{caseId}</c>.</summary>
public static class ReminderSubjects
{
    public static string Request(Guid requestId) => $"request:{requestId}";

    public static string Meeting(Guid caseId) => $"meeting:{caseId}";
}

/// <summary>Вид підказки з військового обліку (ADR-0020).</summary>
public static class SuggestionKinds
{
    /// <summary>Демобілізація без активної картки: запропонувати супровід.</summary>
    public const string OfferSupport = "offer_support";

    /// <summary>Мобілізація без активної картки: людина може отримувати дописи для тих, хто служить (за згодою).</summary>
    public const string Serving = "serving";

    /// <summary>Є активна картка: оновити категорію.</summary>
    public const string UpdateCategory = "update_category";

    public static readonly IReadOnlyList<string> All = [OfferSupport, Serving, UpdateCategory];
}

public static class SuggestionChanges
{
    public const string Mobilized = "mobilized";
    public const string Demobilized = "demobilized";

    public static readonly IReadOnlyList<string> All = [Mobilized, Demobilized];

    /// <summary>Категорія картки за зміною статусу служби: мобілізація — <c>serving</c>, демобілізація — <c>demobilized</c>.</summary>
    public static string CategoryFor(string change) => change == Mobilized ? VeteranCategories.Serving : VeteranCategories.Demobilized;
}

public static class SuggestionStatuses
{
    public const string Open = "open";
    public const string Accepted = "accepted";
    public const string Dismissed = "dismissed";

    public static readonly IReadOnlyList<string> All = [Open, Accepted, Dismissed];
}

public static class SuggestionDismissReasons
{
    public const string NotNeeded = "not_needed";
    public const string Declined = "declined";
    public const string Duplicate = "duplicate";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [NotNeeded, Declined, Duplicate, Other];
}
