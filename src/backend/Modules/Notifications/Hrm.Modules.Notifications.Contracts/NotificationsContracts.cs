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

    /// <summary>Єдині змінні шаблонів <c>care.*</c>: дата, час, формат — ні імен, ні тематики, ні опису.</summary>
    public static readonly IReadOnlyList<string> AllowedModelKeys = ["date", "time", "format"];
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
}

/// <summary>Службові операції Notifications для джоб Worker.</summary>
public interface INotificationJobs
{
    /// <summary>Видаляє повідомлення й листи <c>care.*</c> старші за Settings <c>notify.care-retention-days</c> (30). Повертає кількість.</summary>
    Task<int> PurgeCareMessages(CancellationToken ct = default);
}
