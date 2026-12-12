namespace Hrm.Modules.Psychology.Domain;

public static class StaffKinds
{
    public const string Psychologist = "psychologist";
    public const string Lead = "lead";
}

public static class Formats
{
    public const string InPerson = "in_person";
    public const string Online = "online";
    public const string Phone = "phone";

    public static readonly IReadOnlyList<string> All = [InPerson, Online, Phone];

    public static bool IsValid(string? format) => format is not null && All.Contains(format);

    /// <summary>Підпис формату в повідомленнях (без змісту): «очно», «онлайн», «телефоном».</summary>
    public static string Label(string format) => format switch
    {
        InPerson => "очно",
        Online => "онлайн",
        Phone => "телефоном",
        _ => format
    };
}

public static class SlotStatuses
{
    public const string Open = "open";
    public const string Blocked = "blocked";
}

public static class BookingStatuses
{
    public const string Booked = "booked";
    public const string CancelledByClient = "cancelled_by_client";
    public const string CancelledByStaff = "cancelled_by_staff";
    public const string Held = "held";
    public const string NoShow = "no_show";
}

public static class VisitTypes
{
    public const string Primary = "primary";
    public const string Repeat = "repeat";
}

public static class ConsultationStatuses
{
    public const string Draft = "draft";
    public const string Final = "final";
}

public static class ClientCategories
{
    public const string Employee = "employee";
    public const string Veteran = "veteran";
}

public static class VeteranStages
{
    public static readonly IReadOnlyList<string> All = ["demobilization", "new_employment", "adaptation", "consultation"];
}

public static class ConsentSources
{
    public const string SelfService = "self";
    public const string Psychologist = "psychologist";
}

/// <summary>Дії журналу доступу <c>psych.access_log</c>.</summary>
public static class AccessActions
{
    public const string View = "view";
    public const string ViewNotes = "view_notes";

    /// <summary>Окреме читання імені клієнта (<c>psych.names-on-demand</c>): журнал зберігається до розшифрування.</summary>
    public const string ViewName = "view_name";
    public const string List = "list";
    public const string SearchOrg = "search_org";
    public const string Create = "create";
    public const string Update = "update";
    public const string Cancel = "cancel";
    public const string Purge = "purge";

    // Картки психодіагностики кандидатів (зріз 2).
    public const string Finalize = "finalize";
    public const string Amend = "amend";
    public const string Delete = "delete";

    /// <summary>Показ висновку в карті найму рекрутеру чи керівнику (порт Recruiting, PR 2).</summary>
    public const string ViewStatus = "view_status";

    /// <summary>Перевірка переходу заявки на офер чи найм, що залежить від висновку (порт Recruiting, PR 2).</summary>
    public const string TransitionCheck = "transition_check";

    /// <summary>Прийняття відповідальності керівника за «умовно рекомендовано» (порт Recruiting, PR 2). 21 символ: <c>action varchar(32)</c>.</summary>
    public const string AcceptResponsibility = "accept_responsibility";

    // Групові заняття (зріз 3).
    public const string Publish = "publish";
    public const string Register = "register";
    public const string Attendance = "attendance";
    public const string ViewFeedback = "view_feedback";
    public const string Promote = "promote";
}

/// <summary>Типи сутностей журналу доступу <c>psych.access_log.entity_type</c>.</summary>
public static class AccessEntityTypes
{
    public const string Consultation = "consultation";
    public const string Client = "client";
    public const string Staff = "staff";
    public const string Org = "org";
    public const string Booking = "booking";
    public const string Slot = "slot";

    /// <summary>Картка психодіагностики чи співбесіди кандидата.</summary>
    public const string Assessment = "assessment";

    /// <summary>Черга кандидатів на етапі <c>psych_check</c>: <c>entity_ids</c> — лише id карток, показаних у черзі (id заявок не пишуться).</summary>
    public const string AssessmentQueue = "assessment_queue";

    /// <summary>Групове заняття (сеанс БСТ, тренінг, вебінар, групова зустріч, лекція), зріз 3.</summary>
    public const string GroupSession = "group_session";

    /// <summary>Реєстрація учасника на групове заняття: <c>entity_ids</c> — id реєстрацій (і клієнтів у списку учасників).</summary>
    public const string GroupRegistration = "group_registration";
}

/// <summary>Стан картки кандидата: чернетка або передана (висновок видно назовні).</summary>
public static class AssessmentStatuses
{
    public const string Draft = "draft";
    public const string Final = "final";
}

/// <summary>Висновок психолога про кандидата (БВ-4).</summary>
public static class AssessmentConclusions
{
    public const string Recommended = "recommended";
    public const string Conditional = "conditional";
    public const string NotRecommended = "not_recommended";

    public static readonly IReadOnlyList<string> All = [Recommended, Conditional, NotRecommended];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);

    /// <summary>Для «умовно» й «не рекомендовано» коментар психолога обов'язковий до передачі.</summary>
    public static bool RequiresComment(string value) => value is Conditional or NotRecommended;
}

/// <summary>Вид активності картки кандидата.</summary>
public static class ActivityTypes
{
    public const string Diagnostics = "diagnostics";
    public const string Interview = "interview";

    public static readonly IReadOnlyList<string> All = [Diagnostics, Interview];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

/// <summary>Як зафіксовано згоду кандидата (Q-197): письмово чи усно, фіксує психолог.</summary>
public static class CandidateConsentSources
{
    public const string Written = "psychologist_written";
    public const string Oral = "psychologist_oral";

    public static readonly IReadOnlyList<string> All = [Written, Oral];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

/// <summary>Вид групового заняття (зріз 3). Від виду залежать назва за замовчуванням і ввімкнена анкета; звітам зрізу 4 вид потрібен.</summary>
public static class GroupKinds
{
    public const string Bst = "bst";
    public const string Training = "training";
    public const string Webinar = "webinar";
    public const string GroupMeeting = "group_meeting";
    public const string Lecture = "lecture";

    public static readonly IReadOnlyList<string> All = [Bst, Training, Webinar, GroupMeeting, Lecture];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

/// <summary>Формат групового заняття: підмножина <see cref="Formats"/> без телефону.</summary>
public static class GroupFormats
{
    public static readonly IReadOnlyList<string> All = [Formats.InPerson, Formats.Online];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);
}

public static class GroupSessionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Cancelled = "cancelled";
    public const string Held = "held";

    public static readonly IReadOnlyList<string> All = [Draft, Published, Cancelled, Held];
}

public static class GroupRegistrationStatuses
{
    public const string Registered = "registered";
    public const string Waitlisted = "waitlisted";
    public const string CancelledByClient = "cancelled_by_client";
    public const string CancelledByStaff = "cancelled_by_staff";
    public const string SessionCancelled = "session_cancelled";
    public const string Attended = "attended";
    public const string NoShow = "no_show";
    public const string Unmarked = "unmarked";
}

/// <summary>Хто створив реєстрацію: працівник сам (<c>self</c>) чи психолог (<c>staff</c>).</summary>
public static class GroupRegistrationSources
{
    public const string Self = "self";
    public const string Staff = "staff";
}

/// <summary>Доступність заняття в каталозі працівника (зріз 3, PR 3): без місткості й кількості записаних.</summary>
public static class GroupAvailability
{
    public const string Available = "available";
    public const string Few = "few";
    public const string Waitlist = "waitlist";
    public const string Full = "full";
    public const string Closed = "closed";
}
