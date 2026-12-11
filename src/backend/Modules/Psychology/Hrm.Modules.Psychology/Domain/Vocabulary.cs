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
}
