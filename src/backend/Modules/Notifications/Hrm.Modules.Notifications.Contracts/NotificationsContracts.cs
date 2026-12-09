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
