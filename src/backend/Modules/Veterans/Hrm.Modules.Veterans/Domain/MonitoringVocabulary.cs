namespace Hrm.Modules.Veterans.Domain;

// ---- AI-моніторинг і дописи (PR 3): лише публічний вміст джерел, жодних ПД. ----

public static class SourceKinds
{
    public const string Site = "site";

    /// <summary>Сторінка Facebook: агент без входу часто отримує <c>blocked</c>; тоді допис додається вручну (Q-131).</summary>
    public const string Facebook = "facebook";

    public static readonly IReadOnlyList<string> All = [Site, Facebook];
}

public static class SourceStatuses
{
    public const string Ok = "ok";
    public const string NoNew = "no_new";
    public const string Blocked = "blocked";
    public const string Error = "error";

    public static readonly IReadOnlyList<string> All = [Ok, NoNew, Blocked, Error];
}

public static class MonitoringTriggers
{
    public const string Schedule = "schedule";
    public const string Manual = "manual";
}

public static class MonitoringRunStatuses
{
    public const string Queued = "queued";

    /// <summary>Не зберігається: агент захопив задачу (стан AI-задачі <c>claimed</c>), показується в списку запусків.</summary>
    public const string Running = "running";

    public const string Completed = "completed";
    public const string Failed = "failed";

    public static bool IsActive(string status) => status is Queued or Running;
}

/// <summary>Аудиторії дописів (БВ-2): ті, хто служить, і ветерани.</summary>
public static class PostAudiences
{
    public const string Serving = "serving";
    public const string Veterans = "veterans";
    public const string Both = "both";

    public static readonly IReadOnlyList<string> All = [Serving, Veterans, Both];

    /// <summary>Категорії карток-одержувачів розсилки: <c>serving</c> → служать; <c>veterans</c> → демобілізовані й зі статусом ветерана; <c>both</c> → усі.</summary>
    public static IReadOnlyList<string> CaseCategories(string audience) => audience switch
    {
        Serving => [VeteranCategories.Serving],
        Veterans => [VeteranCategories.Demobilized, VeteranCategories.Veteran],
        Both => VeteranCategories.All,
        _ => []
    };
}

/// <summary>Категорії практичної цінності (БВ-3), припущення — Q-128.</summary>
public static class PostCategories
{
    public static readonly IReadOnlyList<string> All =
        ["legislation", "state_services", "benefits", "legal_aid", "rehabilitation", "psych_support", "education", "employment", "grants", "events"];

    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        ["legislation"] = "Законодавство", ["state_services"] = "Державні послуги", ["benefits"] = "Пільги й виплати", ["legal_aid"] = "Юридична допомога",
        ["rehabilitation"] = "Лікування й реабілітація", ["psych_support"] = "Психологічна підтримка", ["education"] = "Навчання", ["employment"] = "Працевлаштування",
        ["grants"] = "Гранти", ["events"] = "Заходи"
    };
}

public static class FindingValues
{
    public const string High = "high";
    public const string Medium = "medium";
    public const string Low = "low";

    public static readonly IReadOnlyList<string> All = [High, Medium, Low];

    /// <summary><c>high</c> і <c>medium</c> стають чернетками допису; <c>low</c> лишається лише знахідкою.</summary>
    public static bool Drafted(string value) => value is High or Medium;
}

public static class PostStatuses
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Published = "published";
    public const string Rejected = "rejected";

    public static readonly IReadOnlyList<string> All = [Draft, Approved, Published, Rejected];
}

public static class PostOrigins
{
    public const string Ai = "ai";

    /// <summary>AI-чернетку змінила людина до погодження.</summary>
    public const string AiEdited = "ai_edited";

    public const string Manual = "manual";
}

public static class PostEventKinds
{
    public const string Drafted = "drafted";
    public const string Edited = "edited";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string PublicationDone = "publication_done";
    public const string PublicationFailed = "publication_failed";
}

/// <summary>Канали публікації (БВ-6, ADR-0009): Viber, WhatsApp і SMS немає.</summary>
public static class PostChannels
{
    public const string Telegram = "telegram";
    public const string Email = "email";
    public const string InApp = "inapp";

    public static readonly IReadOnlyList<string> All = [Telegram, Email, InApp];

    /// <summary>Розсилка учасникам реєстру через Notifications (тогли <c>veterans.distribution</c> і <c>veterans.support</c>).</summary>
    public static bool IsDistribution(string channel) => channel is Email or InApp;
}

public static class PublicationAdapters
{
    /// <summary>Telegram вручну (ADR-0011): HRM готує текст, координатор публікує й позначає «Опубліковано».</summary>
    public const string Manual = "manual";

    /// <summary>Заглушка бота (Local, CI, Testing): той самий шлях, що й у справжнього, повідомлення видно на «Тестовому Telegram».</summary>
    public const string Stub = "stub";

    /// <summary>Адаптера бота немає, поки ІТ/СБ його не погодять (Q-126).</summary>
    public const string Bot = "bot";

    public const string Notifications = "notifications";
}

public static class PublicationStatuses
{
    public const string Pending = "pending";
    public const string Queued = "queued";
    public const string Done = "done";
    public const string Failed = "failed";
}
