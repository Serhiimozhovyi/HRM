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

    /// <summary>AI-моніторинг джерел (PR 3): тип AI-задачі <c>veterans.monitoring</c>, джоба <c>veterans-monitoring</c>, джерела й «Перевірити зараз». ПД немає.</summary>
    public const string Monitoring = "veterans.monitoring";

    /// <summary>Розсилка погоджених дописів email і в застосунку учасникам реєстру (через Notifications). Потребує й <c>veterans.support</c>.</summary>
    public const string Distribution = "veterans.distribution";

    /// <summary>Публікація погоджених дописів ботом у канал (ADR-0040). Без підключеного адаптера й каналу тогл не вмикається (Q-126); вимкнено — публікують вручну.</summary>
    public const string TelegramBot = "veterans.telegram-bot";
}

public static class VeteransPermissionCodes
{
    public const string CaseRead = "veterans.case.read";
    public const string CaseWrite = "veterans.case.write";
    public const string CaseReveal = "veterans.case.reveal";
    public const string CaseAssign = "veterans.case.assign";
    public const string SuggestionHandle = "veterans.suggestion.handle";

    /// <summary>Черга дописів: редагування, погодження з каналами, відхилення, позначка «Опубліковано» (PR 3).</summary>
    public const string PostReview = "veterans.post.review";

    /// <summary>Джерела, «Перевірити зараз», журнал запусків моніторингу (PR 3).</summary>
    public const string MonitoringManage = "veterans.monitoring.manage";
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

/// <summary>
/// Картку стерто за ретенцією: Notifications видаляє свої повідомлення картки й її запитів (ключі <c>veterans:{id}:…</c>) і листи й повідомлення розсилки
/// дописів цій картці (ключі <c>veterans.post:{publicationId}:{caseId}</c>).
/// </summary>
[IntegrationEvent("veterans.case-purged")]
public sealed record VeteranCasePurged(Guid CaseId, IReadOnlyList<Guid> RequestIds) : IIntegrationEvent;

/// <summary>Моніторинг завершився з новими чернетками (PR 3): повідомлення в застосунку тим, хто має <c>veterans.post.review</c>.</summary>
[IntegrationEvent("veterans.drafts-ready")]
public sealed record VeteranDraftsReady(Guid RunId, int DraftCount) : IIntegrationEvent;

/// <summary>AI-задачу моніторингу не виконано (PR 3): повідомлення тим, хто має <c>veterans.monitoring.manage</c>.</summary>
[IntegrationEvent("veterans.monitoring-failed")]
public sealed record VeteranMonitoringFailed(Guid RunId) : IIntegrationEvent;

/// <summary>Погоджений допис поставлено на розсилку (<c>email</c>, <c>inapp</c>) чи публікацію ботом у канал (<c>telegram</c>): Notifications бере зміст і одержувачів через <see cref="IVeteranPostDelivery"/>.</summary>
[IntegrationEvent("veterans.publication-queued")]
public sealed record VeteranPublicationQueued(Guid PublicationId, string Channel) : IIntegrationEvent;

/// <summary>
/// Дописи стерто за ретенцією (PR 3): Notifications видаляє листи й повідомлення розсилки цих публікацій (ключі <c>veterans.post:{publicationId}:…</c>).
/// Лише id публікацій каналів email і застосунку.
/// </summary>
[IntegrationEvent("veterans.post-purged")]
public sealed record VeteranPostPurged(IReadOnlyList<Guid> PublicationIds) : IIntegrationEvent;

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

/// <summary>
/// Одержувач розсилки: картка (для ключа дедуплікації <c>veterans.post:{publicationId}:{caseId}</c>, за яким повідомлення стираються разом з карткою) і
/// адреса чи користувач (без ПІБ і категорії); визначається в момент доставки.
/// </summary>
public sealed record VeteranDeliveryRecipient(Guid CaseId, string? Email, Guid? UserId);

/// <summary>
/// Розсилка погодженого допису: тема й текст (без ПД), посилання на офіційне джерело й одержувачі каналу. <see cref="Allowed"/> = false — розсилку зараз
/// не можна виконати (<see cref="Reason"/>: тогли, юридичний замок, публікацію вже виконано чи скасовано); тоді одержувачів немає.
/// </summary>
public sealed record VeteranPostDelivery(
    Guid PublicationId, string Channel, bool Allowed, string? Reason, string Title, string Text, string SourceUrl, IReadOnlyList<VeteranDeliveryRecipient> Recipients);

/// <summary>
/// Порт розсилки дописів для Notifications (TDD veterans-support, «Розсилка email і в застосунку»). Одержувачі — активні картки з <c>subscribe_posts</c>, датою згоди
/// й категорією аудиторії допису; email — <c>delivery_email</c> або робочий з Org, у застосунку — користувач особи.
/// </summary>
public interface IVeteranPostDelivery
{
    /// <summary>null — публікації немає (стерто ретенцією).</summary>
    Task<VeteranPostDelivery?> GetDelivery(Guid publicationId, CancellationToken ct = default);

    /// <summary>Розсилку поставлено в чергу Notifications: публікація <c>done</c> з кількістю одержувачів (допис <c>published</c>, коли все виконано). Ідемпотентно.</summary>
    Task MarkQueued(Guid publicationId, int recipientsCount, CancellationToken ct = default);

    /// <summary>Бот опублікував допис у каналі: публікація <c>done</c> з посиланням, якщо воно є. Ідемпотентно; позначену вручну не змінює.</summary>
    Task MarkPublished(Guid publicationId, string? externalUrl, CancellationToken ct = default);

    /// <summary>Розсилку не виконано (<paramref name="reason"/> — код без ПД): публікація <c>failed</c>, допис лишається <c>approved</c>. Ідемпотентно.</summary>
    Task MarkFailed(Guid publicationId, string reason, CancellationToken ct = default);
}

/// <summary>Службові операції Veterans для Worker.</summary>
public interface IVeteransJobs
{
    /// <summary><c>veterans-reminders</c> (08:00): нагадування про наступні дії й зустрічі. Повертає кількість поставлених подій.</summary>
    Task<int> RunReminders(CancellationToken ct = default);

    /// <summary><c>veterans-sync</c> (05:30): підрозділ і кінець трудових відносин з Org.</summary>
    Task<int> RunSync(CancellationToken ct = default);

    /// <summary>
    /// <c>veterans-retention</c> (03:45): стирання закритих карток за строком (з подією <see cref="VeteranCasePurged"/>), оброблених підказок, відхилених і
    /// опублікованих дописів і знахідок без допису.
    /// </summary>
    Task<int> RunRetention(CancellationToken ct = default);

    /// <summary><c>veterans-military-link</c> (06:30): підказки зі стрічки статусу служби HR Admin (ADR-0020). Повертає кількість нових підказок.</summary>
    Task<int> RunMilitaryLink(CancellationToken ct = default);

    /// <summary>
    /// <c>veterans-monitoring</c> (кожні 15 хв): після <c>veterans.monitoring-time</c> за Києвом, якщо запуску за розкладом за сьогодні немає, ставить AI-задачу
    /// <c>veterans.monitoring</c> без автора. Повертає 1, якщо задачу поставлено.
    /// </summary>
    Task<int> RunMonitoring(CancellationToken ct = default);
}
