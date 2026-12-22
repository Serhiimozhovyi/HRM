using Hrm.Platform.Domain;

namespace Hrm.Modules.Notifications.Domain;

/// <summary>Вид одержувача листа: користувач системи або зовнішня адреса (кандидат).</summary>
public static class RecipientKinds
{
    public const string User = "user";
    public const string ExternalEmail = "external_email";
}

public static class Channels
{
    public const string InApp = "inapp";
    public const string Email = "email";
    public const string Telegram = "telegram";
}

public sealed class Template : Entity
{
    public string Code { get; private set; } = "";
    public string Channel { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string Body { get; private set; } = "";

    private Template() { }
}

public sealed class InboxItem : Entity
{
    public Guid UserId { get; private set; }
    [Sensitive] public string Title { get; private set; } = "";
    [Sensitive] public string Body { get; private set; } = "";
    public string? Link { get; private set; }
    public DateTimeOffset? ReadAt { get; private set; }

    /// <summary>Захист від дублів: одна подія — одне повідомлення користувачу.</summary>
    public string DedupeKey { get; private set; } = "";

    /// <summary>Код шаблону (для ретенції за префіксом <c>care.</c>); null — повідомлення без шаблону.</summary>
    public string? TemplateCode { get; private set; }

    private InboxItem() { }

    public InboxItem(Guid userId, string title, string body, string? link, string dedupeKey, string? templateCode = null)
    {
        TemplateCode = templateCode;
        UserId = userId;
        Title = title;
        Body = body;
        Link = link;
        DedupeKey = dedupeKey;
    }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;
}

public sealed class EmailOutboxItem : Entity
{
    public Guid? UserId { get; private set; }
    [Sensitive] public string ToEmail { get; private set; } = "";
    [Sensitive] public string Subject { get; private set; } = "";
    [Sensitive] public string Body { get; private set; } = "";
    /// <summary>pending → sending (оренда) → sent | failed. Для pending це час наступної спроби, для sending — кінець оренди.</summary>
    public string Status { get; private set; } = "pending";
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public int Attempts { get; private set; }
    /// <summary>Знеособлена причина збою (тип помилки й код SMTP), без адрес.</summary>
    [Sensitive] public string? LastError { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public string DedupeKey { get; private set; } = "";

    /// <summary>Код шаблону (для ретенції за префіксом <c>care.</c>); null — лист без шаблону.</summary>
    public string? TemplateCode { get; private set; }

    /// <summary><see cref="RecipientKinds.User"/> або <see cref="RecipientKinds.ExternalEmail"/> (кандидат без облікового запису).</summary>
    public string RecipientKind { get; private set; } = RecipientKinds.User;

    /// <summary>
    /// Тіло листа містить секрет (посилання з токеном, код підтвердження): у БД воно зашифроване (IFieldProtector, контекст —
    /// <see cref="BodyContext"/>) і стирається, щойно лист надіслано або остаточно не надіслано.
    /// </summary>
    public bool BodyProtected { get; private set; }

    private EmailOutboxItem() { }

    /// <summary>Лист із секретом: <paramref name="protect"/> шифрує тіло з контекстом цього запису.</summary>
    public static EmailOutboxItem WithSecret(string toEmail, string subject, string body, string dedupeKey, Func<string, string, string> protect)
    {
        var item = new EmailOutboxItem(null, toEmail, subject, "", dedupeKey, RecipientKinds.ExternalEmail) { BodyProtected = true };
        item.Body = protect(body, item.BodyContext);
        return item;
    }

    /// <summary>Додаткові дані AEAD тіла: шифротекст не переноситься в інший лист.</summary>
    public string BodyContext => $"notify.email_outbox:{Id:N}:body";

    public EmailOutboxItem(Guid? userId, string toEmail, string subject, string body, string dedupeKey, string recipientKind = RecipientKinds.User, string? templateCode = null)
    {
        TemplateCode = templateCode;
        RecipientKind = recipientKind;
        UserId = userId;
        ToEmail = toEmail;
        Subject = subject;
        Body = body;
        DedupeKey = dedupeKey;
    }

    public void Lease(DateTimeOffset until)
    {
        Status = "sending";
        NextAttemptAt = until;
    }

    public void MarkSent(DateTimeOffset now)
    {
        Status = "sent";
        SentAt = now;
        NextAttemptAt = null;
        LastError = null;
        WipeSecret();
    }

    /// <summary>Секрет у тілі листа після відправлення не потрібен: тіло стирається (лишаються тема й службові поля).</summary>
    private void WipeSecret()
    {
        if (BodyProtected) Body = "";
    }

    /// <summary>
    /// Ретенція надісланого листа розсилки (дописи ветеранам): адреса, тема й тіло стираються, рядок і ключ дедуплікації лишаються (повтор події не надсилає
    /// листа вдруге). Адреса замінюється унікальною заглушкою: унікальний індекс «адреса, ключ».
    /// </summary>
    public void Redact()
    {
        ToEmail = $"redacted:{Id:N}";
        Subject = "";
        Body = "";
        LastError = null;
    }

    public bool IsRedacted => ToEmail.StartsWith("redacted:", StringComparison.Ordinal);

    /// <summary>Експоненційна затримка 30 с · 2^спроба (не більше години); після maxAttempts — failed.</summary>
    public void MarkFailed(string error, int maxAttempts, DateTimeOffset now)
    {
        Attempts++;
        LastError = error.Length > 1000 ? error[..1000] : error;
        if (Attempts >= maxAttempts)
        {
            Status = "failed";
            NextAttemptAt = null;
            WipeSecret();
            return;
        }
        Status = "pending";
        NextAttemptAt = now + TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, Attempts - 1), 3600));
    }
}
