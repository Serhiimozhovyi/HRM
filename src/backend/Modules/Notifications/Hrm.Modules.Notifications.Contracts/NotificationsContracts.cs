namespace Hrm.Modules.Notifications.Contracts;

public interface IEmailQueueProcessor
{
    /// <summary>Надсилає листи з черги; повертає кількість надісланих.</summary>
    Task<int> SendPending(CancellationToken ct = default);
}

/// <summary>Дані для підстановки в лист кандидату (змінні Scriban: candidate_name, vacancy, department, stage, comment).</summary>
public sealed record LetterModel(string CandidateName, string Vacancy, string Department, string Stage, string? Comment);

public sealed record RenderedLetter(string Subject, string Body);

public interface ILetterRenderer
{
    /// <summary>Відтворює email-шаблон; null, якщо шаблону з таким кодом немає.</summary>
    Task<RenderedLetter?> Render(string templateCode, LetterModel model, CancellationToken ct = default);

    /// <summary>Те саме для шаблонів зі своїм набором змінних.</summary>
    Task<RenderedLetter?> Render(string templateCode, IReadOnlyDictionary<string, string> model, CancellationToken ct = default);
}

/// <summary>Шаблони листів, якими користується Candidate Portal (сідяться міграцією Notifications).</summary>
public static class PortalTemplateCodes
{
    public const string QuestionnaireLink = "portal.questionnaire-link";
    public const string Otp = "portal.otp";
}

/// <summary>
/// Ставить лист зовнішньому одержувачу (кандидат без облікового запису) в чергу email за шаблоном Scriban.
/// Дедуплікація за (адреса, <c>dedupeKey</c>): повторний виклик нічого не додає. Поля черги позначені [Sensitive] і не
/// потрапляють у журнали.
/// </summary>
public interface IExternalEmailQueue
{
    /// <summary>
    /// true, якщо лист поставлено; false — дубль або немає шаблону. <paramref name="containsSecret"/> — тіло містить секрет
    /// (посилання з токеном, код): у черзі воно зашифроване й стирається після відправлення.
    /// </summary>
    Task<bool> Enqueue(
        string templateCode, string toEmail, IReadOnlyDictionary<string, string> model, string dedupeKey, bool containsSecret = false,
        CancellationToken ct = default);

    /// <summary>Стан листа зовнішньому одержувачу за ключем: <c>queued</c>, <c>sent</c>, <c>failed</c>; <c>null</c> — у черзі такого немає.</summary>
    Task<string?> Status(string dedupeKey, CancellationToken ct = default);

    /// <summary>Видаляє з черги листи зовнішнім одержувачам за ключами дедуплікації (ретенція модуля-джерела). Повертає кількість.</summary>
    Task<int> Forget(IReadOnlyCollection<string> dedupeKeys, CancellationToken ct = default);
}

/// <summary>Коди шаблонів «турботи» (<c>care.*</c>): тексти без змісту; змінні лише <see cref="AllowedModelKeys"/>.</summary>
public static class CareTemplateCodes
{
    public const string Prefix = "care.";
    public const string BookingConfirmed = "care.booking-confirmed";
    public const string BookingCancelled = "care.booking-cancelled";
    public const string BookingRescheduled = "care.booking-rescheduled";
    public const string Reminder = "care.reminder";
    public const string StaffNewBooking = "care.staff-new-booking";
    public const string StaffBookingCancelled = "care.staff-booking-cancelled";

    /// <summary>Ранкове нагадування психологу про консультації дня: дата, кількість і час першої.</summary>
    public const string StaffDay = "care.staff-day";

    /// <summary>Запрошення в анонімне опитування після заходу психслужби: лише дата заходу, без виду й назви.</summary>
    public const string GroupFeedback = "care.group-feedback";

    /// <summary>Звільнене місце з листа очікування (психслужба, групові заходи): дата, час, формат і строк підтвердження.</summary>
    public const string SeatOffered = "care.seat-offered";

    /// <summary>Єдині змінні шаблонів <c>care.*</c>: дата, час, формат, строк підтвердження (<c>until</c>) і кількість (<c>count</c>) — ні імен, ні тематики, ні опису.</summary>
    public static readonly IReadOnlyList<string> AllowedModelKeys = ["date", "time", "format", "until", "count"];
}

/// <summary>
/// Шаблони військового обліку (<c>hr-military.*</c>): тексти без ПІБ, статусу, ТЦК і реквізитів; змінні лише <see cref="AllowedModelKeys"/>
/// (інакше <see cref="ArgumentException"/>), як у <see cref="CareTemplateCodes"/>.
/// </summary>
public static class MilitaryTemplateCodes
{
    public const string Prefix = "hr-military.";
    public const string Task = "hr-military.task";
    public const string Repeat = "hr-military.repeat";
    public const string Manager = "hr-military.manager";
    public const string Lead = "hr-military.lead";
    public const string Expired = "hr-military.expired";
    public const string Event = "hr-military.event";

    public static readonly IReadOnlyList<string> AllowedModelKeys = ["department", "date", "days", "kind", "link"];

    /// <summary>Кидає <see cref="ArgumentException"/>, якщо шаблон військового обліку отримав змінну поза білим списком.</summary>
    public static void EnsureModel(string templateCode, IEnumerable<string> keys)
    {
        if (templateCode.StartsWith(Prefix, StringComparison.Ordinal) && keys.Any(k => !AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Шаблон {templateCode} приймає лише змінні {string.Join(", ", AllowedModelKeys)}.", nameof(keys));
    }
}

/// <summary>Шаблони розвитку персоналу (<c>development.*</c>): лише назва курсу, дата, кількості й посилання, без ПІБ (SDR-0001).</summary>
public static class DevelopmentTemplateCodes
{
    public const string Prefix = "development.";
    public const string Assigned = "development.assigned";
    public const string DueSoon = "development.due-soon";
    public const string Overdue = "development.overdue";
    public const string TeamDigest = "development.team-digest";
    public const string Request = "development.request";

    /// <summary>Запис на програму (зріз 2): один лист на програму замість листа на кожен курс. Назва програми — без ПІБ і зв'язку з резервом.</summary>
    public const string ProgramAssigned = "development.program-assigned";

    /// <summary>ІПР активовано (працівнику: email і в застосунку). Лише кінець періоду й посилання — без назви плану, цілей, дій і зв'язку з резервом.</summary>
    public const string IdpActivated = "development.idp-activated";

    /// <summary>Зміст ІПР змінився, потрібне повторне ознайомлення: лише повідомлення в застосунку (шаблону email немає); кінець періоду й посилання, без назви плану.</summary>
    public const string IdpUpdated = "development.idp-updated";

    /// <summary>Наближається перегляд ІПР (власнику плану: email і в застосунку). Лише підрозділ і дата — без назви плану й ПІБ.</summary>
    public const string IdpReviewDue = "development.idp-review-due";

    /// <summary>Просять оцінити людей (email і в застосунку): кількість анкет, дата, посилання — без ПІБ і назви сесії.</summary>
    public const string AssessmentRequested = "development.assessment-requested";

    /// <summary>Збір відповідей скоро завершиться (email і в застосунку): кількість анкет, дата, посилання.</summary>
    public const string AssessmentDue = "development.assessment-due";

    /// <summary>Результат оцінювання відкрито (працівнику: email і в застосунку). Лише посилання.</summary>
    public const string AssessmentReleased = "development.assessment-released";

    /// <summary>Нагадування про захід учаснику (зріз 3, ТЗ 8): вид навчання, дата, час, місце, текст посилання.</summary>
    public const string EventReminder = "development.event-reminder";

    /// <summary>Те саме відповідальному: ще кількість учасників і скільки з них без облікового запису (список — лише в HRM, Q-296).</summary>
    public const string EventReminderLead = "development.event-reminder-lead";

    /// <summary>Захід перенесено: нові дата, час і місце (учасникам і відповідальному).</summary>
    public const string EventRescheduled = "development.event-rescheduled";

    /// <summary>Захід скасовано (учасникам і відповідальному); причини в повідомленні немає.</summary>
    public const string EventCancelled = "development.event-cancelled";

    /// <summary>Прохання оцінити проведене навчання (учаснику: email і в застосунку): вид навчання, дата, посилання.</summary>
    public const string RatingRequested = "development.rating-requested";

    /// <summary>Місячний звіт сформовано (тим, хто має право на звіт в області «все»): місяць, версія, посилання.</summary>
    public const string MonthlyReport = "development.monthly-report";

    /// <summary>Виправлена версія місячного звіту: дані змінилися після попередньої (Q-295).</summary>
    public const string MonthlyReportCorrected = "development.monthly-report-corrected";

    public static readonly IReadOnlyList<string> AllowedModelKeys =
        ["month", "version", "course", "date", "days", "count", "department", "link", "no_account", "program", "time", "place", "link_text"];

    /// <summary>Кидає <see cref="ArgumentException"/>, якщо шаблон розвитку отримав змінну поза білим списком.</summary>
    public static void EnsureModel(string templateCode, IEnumerable<string> keys)
    {
        if (templateCode.StartsWith(Prefix, StringComparison.Ordinal) && keys.Any(k => !AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Шаблон {templateCode} приймає лише змінні {string.Join(", ", AllowedModelKeys)}.", nameof(keys));
    }
}

/// <summary>
/// Шаблони ветеранського напряму (<c>veterans.*</c>): лише код картки (<c>В-017</c>), номер запиту, дати й посилання. Назв запитів, тем, категорій і ПІБ у повідомленнях
/// немає (SDR-0001, ADR-0020, п. 3): лист — канал витоку статусу.
/// </summary>
/// <summary>Налаштування Notifications для розсилки дописів ветеранам (PR 3).</summary>
public static class VeteranMailSettings
{
    /// <summary>Через скільки днів після надсилання в листі розсилки стираються адреса, тема й тіло (ключ дедуплікації лишається).</summary>
    public const string PostMailRetentionDays = "veterans.post-mail-retention-days";

    public const int DefaultPostMailRetentionDays = 30;
}

public static class VeteranTemplateCodes
{
    public const string Prefix = "veterans.";
    public const string NextActionDue = "veterans.next-action-due";
    public const string NextActionOverdue = "veterans.next-action-overdue";
    public const string MeetingSoon = "veterans.meeting-soon";
    public const string CaseHandedOver = "veterans.case-handed-over";

    /// <summary>Нові чернетки дописів після моніторингу (PR 3, лише в застосунку): кількість і посилання.</summary>
    public const string DraftsReady = "veterans.drafts-ready";

    /// <summary>Моніторинг не виконано (PR 3, лише в застосунку).</summary>
    public const string MonitoringFailed = "veterans.monitoring-failed";

    /// <summary>Погоджений допис (PR 3, email і в застосунку): публічний зміст без ПД.</summary>
    public const string Post = "veterans.post";

    public static readonly IReadOnlyList<string> AllowedModelKeys =
        ["caseCode", "requestNumber", "dueOn", "meetingOn", "count", "link", "postTitle", "postText", "sourceUrl"];

    /// <summary>Кидає <see cref="ArgumentException"/>, якщо шаблон ветеранського напряму отримав змінну поза білим списком.</summary>
    public static void EnsureModel(string templateCode, IEnumerable<string> keys)
    {
        if (templateCode.StartsWith(Prefix, StringComparison.Ordinal) && keys.Any(k => !AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Шаблон {templateCode} приймає лише змінні {string.Join(", ", AllowedModelKeys)}.", nameof(keys));
    }
}

/// <summary>
/// Шаблони алертів HR-метрик (Reports, PR 2; лише в застосунку): по одному на правило. Модель — білий список без ПІБ і сум: назви підприємства й підрозділу,
/// код функції, числа (відсотки чи кількість), місяць, посилання.
/// </summary>
public static class CompensationTemplateCodes
{
    /// <summary>Надіслано «Вашу загальну винагороду» (лише в застосунку): рік і посилання, без сум.</summary>
    public const string RewardSent = "compensation.reward-sent";
}

/// <summary>eNPS, особистий календар і намір звільнитися (лише в застосунку, ADR-0040 і ADR-0041): без назв подій, імен і тексту звернень.</summary>
public static class EngagementTemplateCodes
{
    public const string EnpsOpened = "engagement.enps-opened";
    public const string EnpsReminder = "engagement.enps-reminder";
    public const string AgendaReminder = "engagement.agenda-reminder";
    public const string LeaveIntent = "offboarding.intent-submitted";

    /// <summary>Повідомлення поза <c>audit.change_log</c>: його читають ті, хто не має знати про звернення, особистий календар чи участь в опитуванні (ADR-0040, ADR-0041).</summary>
    public static readonly IReadOnlySet<string> Private = new HashSet<string>(StringComparer.Ordinal) { EnpsOpened, EnpsReminder, AgendaReminder, LeaveIntent };
}

public static class ReportsTemplateCodes
{
    public const string Prefix = "reports.";
    public const string StaffingCritical = "reports.alert-staffing-critical";
    public const string EarlyTurnover = "reports.alert-early-turnover";
    public const string TurnoverAboveAverage = "reports.alert-turnover-above-avg";
    public const string BelowSalaryRange = "reports.alert-below-salary-range";
    public const string PayrollOverBudget = "reports.alert-payroll-over-budget";

    public static readonly IReadOnlyList<string> All = [StaffingCritical, EarlyTurnover, TurnoverAboveAverage, BelowSalaryRange, PayrollOverBudget];

    public static readonly IReadOnlyList<string> AllowedModelKeys =
        ["title", "department", "enterprise", "function", "value", "threshold", "month", "count", "link"];

    /// <summary>Шаблон за кодом правила алерту (<c>staffing-critical</c> → <c>reports.alert-staffing-critical</c>).</summary>
    public static string ForAlert(string alertCode) => $"{Prefix}alert-{alertCode}";

    /// <summary>Кидає <see cref="ArgumentException"/>, якщо шаблон алертів отримав змінну поза білим списком.</summary>
    public static void EnsureModel(string templateCode, IEnumerable<string> keys)
    {
        if (templateCode.StartsWith(Prefix, StringComparison.Ordinal) && keys.Any(k => !AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Шаблон {templateCode} приймає лише змінні {string.Join(", ", AllowedModelKeys)}.", nameof(keys));
    }
}

/// <summary>
/// Сповіщення користувачів за кодом шаблону (в застосунку й email): «сигнал без змісту» для модулів, які не можуть передавати
/// зміст (Psychology). Модель — прості рядки; для шаблонів <c>care.*</c> дозволені лише <see cref="CareTemplateCodes.AllowedModelKeys"/>
/// (інакше <see cref="ArgumentException"/>). Дедуплікація за (користувач, <c>dedupeKey</c>): повторний виклик нічого не додає, тож
/// виклик ідемпотентний без inbox обробника. Зберігає власний DbContext Notifications (inbox обробника події його не забирає).
/// </summary>
public interface IUserNotifications
{
    /// <summary>Повертає кількість нових повідомлень (в застосунку + листів).</summary>
    Task<int> Send(
        IReadOnlyCollection<Guid> userIds, string templateCode, IReadOnlyDictionary<string, string> model, string dedupeKey,
        CancellationToken ct = default);

    /// <summary>
    /// Те саме всім, хто має <paramref name="permission"/> в області підрозділу: модуль-джерело не знає ролей. Посилання — зі змінної <c>link</c> моделі.
    /// </summary>
    Task<int> SendToHolders(
        string permission, Guid departmentId, string templateCode, IReadOnlyDictionary<string, string> model, string dedupeKey,
        CancellationToken ct = default);
}

/// <summary>Сповіщення про анкету кандидата (лише в застосунку): назва вакансії й посилання, без ПІБ і змісту анкети.</summary>
public static class QuestionnaireNoticeCodes
{
    public const string Submitted = "portal.questionnaire-submitted";
    public const string SecurityQueue = "portal.questionnaire-security";
    public const string Verified = "portal.questionnaire-verified";
}

/// <summary>
/// Білий список Telegram (ADR-0042): лише ці шаблони навчання й адаптації йдуть у чат, лише з цими змінними. Психологія, військовий облік, оклади, звільнення,
/// ветеранський супровід, оцінювання й результати не надсилаються ніколи. Новий шаблон — лише зміною цього списку й ADR.
/// </summary>
public static class TelegramTemplateCodes
{
    /// <summary>Нагадування новачку про його план (текст без назви пункту).</summary>
    public const string PlanReminder = "onboarding.task-due-soon";

    public static readonly IReadOnlyList<string> All =
        [DevelopmentTemplateCodes.Assigned, DevelopmentTemplateCodes.DueSoon, DevelopmentTemplateCodes.EventReminder, PlanReminder];

    public static readonly IReadOnlyList<string> AllowedModelKeys = ["course", "date", "time"];

    /// <summary>Кидає <see cref="ArgumentException"/>, якщо шаблон чи змінна не з білого списку.</summary>
    public static void EnsureAllowed(string templateCode, IEnumerable<string> keys)
    {
        if (!All.Contains(templateCode)) throw new ArgumentException($"Шаблон {templateCode} не дозволено надсилати в Telegram.", nameof(templateCode));
        if (keys.Any(k => !AllowedModelKeys.Contains(k)))
            throw new ArgumentException($"Telegram приймає лише змінні {string.Join(", ", AllowedModelKeys)}.", nameof(keys));
    }
}

/// <summary>Канал Telegram для джоб Worker (ADR-0042). Тогл і підключення перевіряє сама реалізація.</summary>
public interface ITelegramJobs
{
    /// <summary>Забирає вхідні повідомлення боту: код прив'язки, відключення. Повертає кількість оброблених.</summary>
    Task<int> Receive(CancellationToken ct = default);

    /// <summary>Надсилає чергу. З вимкненим каналом лише повертає дописи ветеранам на ручну публікацію. Повертає кількість надісланих.</summary>
    Task<int> SendPending(CancellationToken ct = default);

    /// <summary>Стирає старі повідомлення й коди, відв'язує звільнених. Працює й з вимкненим каналом. Повертає кількість прибраних рядків.</summary>
    Task<int> Purge(CancellationToken ct = default);
}

/// <summary>Службові операції Notifications для джоб Worker.</summary>
public interface INotificationJobs
{
    /// <summary>Видаляє повідомлення й листи <c>care.*</c> старші за Settings <c>notify.care-retention-days</c> (30). Повертає кількість.</summary>
    Task<int> PurgeCareMessages(CancellationToken ct = default);

    /// <summary>
    /// Листи розсилки дописів ветеранам (ключі <c>veterans.post:…</c>), надіслані чи остаточно не надіслані понад Settings
    /// <c>veterans.post-mail-retention-days</c> (30) тому: адреса, тема й тіло стираються, ключ лишається. Повертає кількість.
    /// </summary>
    Task<int> RedactVeteranPostMail(CancellationToken ct = default);
}
