using Hrm.Platform.Messaging;

namespace Hrm.Modules.Veterans.Contracts;

/// <summary>Маркер збірки контрактів: реєстрація подій (<c>AddIntegrationEvents</c>) і архітектурні тести.</summary>
public sealed class AssemblyMarker;

public static class VeteransFeatureKeys
{
    /// <summary>Модуль: <c>/api/v1/veterans</c>, вхідні, джоби.</summary>
    public const string Module = "veterans";

    /// <summary>Реєстр, запити, історія. Поза Local, CI і Testing працює лише з <c>Veterans:PersonalSupport:Approval</c> (юридичний замок).</summary>
    public const string Support = "veterans.support";

    /// <summary>Джоба нагадувань.</summary>
    public const string Reminders = "veterans.reminders";

    /// <summary>
    /// Підказки з військового обліку (ADR-0020): стрічка HR Admin, джоба <c>veterans-military-link</c>, ендпоінти підказок. Потребує <c>veterans.support</c> і
    /// <c>hr-military</c>; поза Local, CI і Testing — лише з <c>Veterans:MilitaryLink:Approval</c>.
    /// </summary>
    public const string MilitaryLink = "veterans.military-link";
}

public static class VeteransPermissionCodes
{
    public const string CaseRead = "veterans.case.read";
    public const string CaseWrite = "veterans.case.write";
    public const string CaseReveal = "veterans.case.reveal";
    public const string CaseAssign = "veterans.case.assign";
    public const string SuggestionHandle = "veterans.suggestion.handle";
}

/// <summary>Код картки в повідомленнях: <c>В-017</c> (кирилична «В»). Єдине місце формату для Veterans і Notifications.</summary>
public static class VeteranCaseCode
{
    public static string Format(long code) => $"В-{code:000}";
}

public static class VeteransRoleCodes
{
    public const string Coordinator = "veteran_coordinator";
    public const string Lead = "veteran_lead";
}

// ---- Події (лише id, коди й дати: без категорії, теми, назв і ПІБ, ADR-0020 п. 3) ----

/// <summary>Строк наступної дії: <c>Overdue = false</c> — у день строку, <c>true</c> — наступного дня після нього.</summary>
[IntegrationEvent("veterans.next-action-due")]
public sealed record VeteranNextActionDue(Guid RequestId, Guid CaseId, Guid RecipientUserId, DateOnly DueOn, bool Overdue) : IIntegrationEvent;

[IntegrationEvent("veterans.meeting-soon")]
public sealed record VeteranMeetingSoon(Guid CaseId, Guid RecipientUserId, DateOnly MeetingOn) : IIntegrationEvent;

/// <summary>Передача картки. <c>Version</c> — версія картки після передачі: ключ дедуплікації сповіщення (повтор події не дублює, нова передача — нове).</summary>
[IntegrationEvent("veterans.case-handed-over")]
public sealed record VeteranCaseHandedOver(Guid CaseId, Guid ToUserId, Guid FromUserId, int Version) : IIntegrationEvent;

/// <summary>Картку стерто за ретенцією: Notifications видаляє свої повідомлення картки й її запитів (ключі <c>veterans:{id}:…</c>).</summary>
[IntegrationEvent("veterans.case-purged")]
public sealed record VeteranCasePurged(Guid CaseId, IReadOnlyList<Guid> RequestIds) : IIntegrationEvent;

// ---- Порти для Notifications і Worker ----

/// <summary>
/// Дані повідомлення: лише код картки й номер запиту (без ПІБ, теми, назви й категорії). Прапорці дають змогу не надсилати застаріле
/// нагадування: картку закрито, запит завершено чи строк дії змінено до доставки події.
/// </summary>
public sealed record VeteranNotice(
    Guid CaseId, long CaseCode, bool CaseActive, int CaseVersion, Guid? RequestId, long? RequestNumber, bool RequestOpen, DateOnly? ActionDueOn, DateOnly? MeetingOn,
    Guid CoordinatorUserId);

public interface IVeteranNoticeDirectory
{
    /// <summary>
    /// Юридичний замок персонального супроводу (<c>Veterans:PersonalSupport:Approval</c> поза Local, CI і Testing): без нього обробники сповіщень нічого не
    /// надсилають, навіть якщо тогли ввімкнено.
    /// </summary>
    bool IsSupportApproved { get; }

    /// <summary>Код картки й (за потреби) номер запиту; null, якщо картки вже немає (ретенція).</summary>
    Task<VeteranNotice?> GetNotice(Guid caseId, Guid? requestId, CancellationToken ct = default);
}

/// <summary>Службові операції Veterans для Worker.</summary>
public interface IVeteransJobs
{
    /// <summary><c>veterans-reminders</c> (08:00): нагадування про наступні дії й зустрічі. Повертає кількість поставлених подій.</summary>
    Task<int> RunReminders(CancellationToken ct = default);

    /// <summary><c>veterans-sync</c> (05:30): підрозділ і кінець трудових відносин з Org.</summary>
    Task<int> RunSync(CancellationToken ct = default);

    /// <summary><c>veterans-retention</c> (03:45): стирання закритих карток за строком (з подією <see cref="VeteranCasePurged"/>) і оброблених підказок.</summary>
    Task<int> RunRetention(CancellationToken ct = default);

    /// <summary><c>veterans-military-link</c> (06:30): підказки зі стрічки статусу служби HR Admin (ADR-0020). Повертає кількість нових підказок.</summary>
    Task<int> RunMilitaryLink(CancellationToken ct = default);
}
