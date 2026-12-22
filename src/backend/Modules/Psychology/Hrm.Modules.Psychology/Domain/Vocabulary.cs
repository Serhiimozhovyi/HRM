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

    /// <summary>Вивантаження звіту у файл: у причині — формат, фільтри й хеш файлу.</summary>
    public const string Export = "export";
    public const string SearchOrg = "search_org";
    public const string Create = "create";
    public const string Update = "update";
    public const string Cancel = "cancel";
    public const string Purge = "purge";

    // Картки психодіагностики кандидатів (зріз 2).
    public const string Finalize = "finalize";
    public const string Amend = "amend";
    public const string Delete = "delete";

    // Бібліотека матеріалів (БВ-16): лише дії психологів.
    public const string Publish = "publish";
    public const string Archive = "archive";

    /// <summary>Показ висновку в карті найму рекрутеру чи керівнику (порт Recruiting, PR 2).</summary>
    public const string ViewStatus = "view_status";

    /// <summary>Перевірка переходу заявки на офер чи найм, що залежить від висновку (порт Recruiting, PR 2).</summary>
    public const string TransitionCheck = "transition_check";

    /// <summary>Прийняття відповідальності керівника за «умовно рекомендовано» (порт Recruiting, PR 2). 21 символ: <c>action varchar(32)</c>.</summary>
    public const string AcceptResponsibility = "accept_responsibility";

    /// <summary>Дії над процедурою картки кандидата: <c>entity_ids</c> — перший id процедури, далі id картки.</summary>
    public static readonly IReadOnlyList<string> OfProcedure = [ViewNotes, Create, Update, Finalize, Amend, Delete];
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

    /// <summary>Груповий захід (картка): анонс не чутливий, журнал — на зміни.</summary>
    public const string GroupEvent = "group_event";

    /// <summary>Учасник заходу: <c>entity_ids</c> — id рядків <c>group_participant</c>.</summary>
    public const string GroupParticipant = "group_participant";

    /// <summary>Результати опитування заходу: <c>entity_ids</c> — лише id заходу (без id відповідей).</summary>
    public const string GroupFeedback = "group_feedback";

    /// <summary>Матеріал бібліотеки (БВ-16): лише зміни психологів; читання працівником не журналюється навмисно.</summary>
    public const string Material = "material";

    /// <summary>Перегляд звіту (БВ-19): <c>entity_ids</c> порожній, <c>reason</c> — код звіту, профіль і період.</summary>
    public const string Report = "report";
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

    /// <summary>Суворість для висновку картки з кількома процедурами (Q-313): «не рекомендовано» &gt; «умовно» &gt; «рекомендовано».</summary>
    public static int Severity(string? value) => value switch { NotRecommended => 3, Conditional => 2, Recommended => 1, _ => 0 };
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
