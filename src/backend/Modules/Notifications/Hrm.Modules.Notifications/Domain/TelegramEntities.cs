using Hrm.Platform.Domain;

namespace Hrm.Modules.Notifications.Domain;

// Канал Telegram (ADR-0042): прив'язка чату, одноразові коди, черга й повідомлення заглушки.

/// <summary>
/// Прив'язаний чат: користувача HRM (підключив сам) або особи Org без облікового запису (код з папірця). Рядок є, поки людина згодна; відв'язування його видаляє.
/// </summary>
public sealed class TelegramLink : Entity
{
    public Guid? UserId { get; private set; }
    public Guid? PersonId { get; private set; }
    [Sensitive] public string ChatId { get; private set; } = "";
    public DateTimeOffset ConsentAt { get; private set; }
    public string ConsentVersion { get; private set; } = "";

    private TelegramLink() { }

    public TelegramLink(Guid? userId, Guid? personId, string chatId, DateTimeOffset consentAt)
    {
        UserId = userId;
        PersonId = personId;
        Connect(chatId, consentAt);
    }

    /// <summary>Новий код тієї самої людини з іншого чату (змінила телефон): повідомлення йдуть у новий.</summary>
    public void Connect(string chatId, DateTimeOffset consentAt)
    {
        ChatId = chatId;
        ConsentAt = consentAt;
        ConsentVersion = TelegramRules.ConsentVersion;
    }
}

/// <summary>Одноразовий код прив'язки. Відкритий код бачить лише той, хто його видав, один раз; у БД — HMAC.</summary>
public sealed class TelegramCode : Entity
{
    public Guid? UserId { get; private set; }
    public Guid? PersonId { get; private set; }
    [Sensitive] public string CodeHash { get; private set; } = "";
    public DateTimeOffset ExpiresAt { get; private set; }

    private TelegramCode() { }

    public TelegramCode(Guid? userId, Guid? personId, string codeHash, DateTimeOffset expiresAt)
    {
        UserId = userId;
        PersonId = personId;
        CodeHash = codeHash;
        ExpiresAt = expiresAt;
    }
}

public static class TelegramStatuses
{
    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string Sent = "sent";
    public const string Failed = "failed";

    /// <summary>Не надіслано й не буде: нагадування застаріло, чат відв'язано або допис уже опублікували вручну.</summary>
    public const string Skipped = "skipped";
}

/// <summary>
/// Черга Telegram. Чат тут не зберігається: <see cref="Target"/> — id прив'язки або канал дописів, тож відв'язаний чат нічого вже не отримає. Допис у канал
/// (<see cref="PublicationId"/>) надсилається однією спробою: після невідомого результату повтор вирішує людина, інакше допис вийшов би двічі.
/// </summary>
public sealed class TelegramOutboxItem : Entity
{
    public const string VeteransChannel = "veterans-channel";
    public const int MaxAttempts = 5;

    public string Target { get; private set; } = "";
    public string TemplateCode { get; private set; } = "";
    [Sensitive] public string Text { get; private set; } = "";
    public string DedupeKey { get; private set; } = "";
    public string Status { get; private set; } = TelegramStatuses.Pending;
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>Після цього часу нагадування вже не має сенсу; null — без строку.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }
    public int Attempts { get; private set; }

    /// <summary>Код причини, без тексту й адрес.</summary>
    public string? LastError { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public Guid? PublicationId { get; private set; }
    public string? ExternalUrl { get; private set; }

    /// <summary>Результат публікації передано в Veterans.</summary>
    public DateTimeOffset? ReportedAt { get; private set; }

    private TelegramOutboxItem() { }

    public static TelegramOutboxItem ToChat(Guid linkId, string templateCode, string text, string dedupeKey, DateTimeOffset expiresAt) =>
        new() { Target = linkId.ToString("N"), TemplateCode = templateCode, Text = text, DedupeKey = dedupeKey, ExpiresAt = expiresAt };

    public static TelegramOutboxItem ToVeteransChannel(Guid publicationId, string text, string dedupeKey) =>
        new() { Target = VeteransChannel, TemplateCode = Contracts.VeteranTemplateCodes.Post, Text = text, DedupeKey = dedupeKey, PublicationId = publicationId };

    public bool IsPost => PublicationId is not null;
    public bool IsOpen => Status is TelegramStatuses.Pending or TelegramStatuses.Sending;

    public void Lease(DateTimeOffset until)
    {
        Status = TelegramStatuses.Sending;
        NextAttemptAt = until;
    }

    public void MarkSent(DateTimeOffset now, string? url) => Close(TelegramStatuses.Sent, null, now, url);

    public void Skip(string reason) => Close(TelegramStatuses.Skipped, reason, null, null);

    /// <summary>Тимчасовий збій нагадування — пауза 30 с · 2^спроба (не більше години) або та, яку просить Telegram; остаточний збій чи допис у канал — <c>failed</c>.</summary>
    public void MarkFailed(string reason, bool permanent, TimeSpan? retryAfter, DateTimeOffset now)
    {
        Attempts++;
        if (permanent || IsPost || Attempts >= MaxAttempts)
        {
            Close(TelegramStatuses.Failed, reason, null, null);
            return;
        }
        Status = TelegramStatuses.Pending;
        LastError = reason;
        NextAttemptAt = now + (retryAfter ?? TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, Attempts - 1), 3600)));
    }

    /// <summary>Повтор допису за рішенням людини (текст міг змінитися лише з новим погодженням, тож лишається той самий).</summary>
    public void Requeue()
    {
        Status = TelegramStatuses.Pending;
        LastError = null;
        NextAttemptAt = null;
        ReportedAt = null;
    }

    public void MarkReported(DateTimeOffset now) => ReportedAt = now;

    private void Close(string status, string? reason, DateTimeOffset? sentAt, string? url)
    {
        Status = status;
        LastError = reason;
        SentAt = sentAt;
        ExternalUrl = url;
        NextAttemptAt = null;
    }
}

/// <summary>Повідомлення заглушки (лише Local, CI, Testing): <see cref="Id"/> — номер оновлення, як <c>update_id</c> у Telegram.</summary>
public sealed class TelegramStubMessage
{
    public long Id { get; private set; }
    public bool Inbound { get; private set; }
    [Sensitive] public string ChatId { get; private set; } = "";
    [Sensitive] public string Text { get; private set; } = "";
    public DateTimeOffset At { get; private set; }
    public DateTimeOffset? HandledAt { get; private set; }

    private TelegramStubMessage() { }

    public TelegramStubMessage(bool inbound, string chatId, string text, DateTimeOffset at)
    {
        Inbound = inbound;
        ChatId = chatId;
        Text = text;
        At = at;
    }

    public void Handled(DateTimeOffset now) => HandledAt ??= now;
}

/// <summary>Правила каналу без доступу до даних.</summary>
public static class TelegramRules
{
    public const string ConsentVersion = "2026-12-22";
    public const int MaxText = 4096;

    /// <summary>Код для себе: набирається одразу. Папірець: людина дійде до телефону після зміни.</summary>
    public static readonly TimeSpan SelfCodeLife = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan PaperCodeLife = TimeSpan.FromHours(72);
    public const int CodeLength = 8;

    /// <summary>Без 0/O, 1/I/L, U: код читають з папірця. 30 символів ^ 8 ≈ 6,6·10^11 варіантів.</summary>
    public const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string NewCode() => System.Security.Cryptography.RandomNumberGenerator.GetString(Alphabet, CodeLength);

    /// <summary>Вигляд для людини: <c>ABCD-2345</c>.</summary>
    public static string Pretty(string code) => $"{code[..4]}-{code[4..]}";

    /// <summary>Код з повідомлення боту (<c>/start КОД</c>, з дефісом, пробілами, малими літерами); null — це не код.</summary>
    public static string? ParseCode(string text)
    {
        var value = text.Trim();
        if (value.StartsWith("/start", StringComparison.OrdinalIgnoreCase)) value = value[6..];
        value = value.Replace("-", "").Replace(" ", "").ToUpperInvariant();
        return value.Length == CodeLength && value.All(Alphabet.Contains) ? value : null;
    }

    public static bool IsStop(string text) => text.Trim().TrimStart('/').ToLowerInvariant() is "stop" or "стоп";

    /// <summary>Корені слів, після яких назва курсу сама розкриває чутливе (здоров'я, психологія, військовий облік, оплата, звільнення).</summary>
    private static readonly string[] SensitiveRoots =
    [
        "псих", "psych", "птср", "суїцид", "ментальн", "mental", "стрес", "вигоран", "травм", "залежн", "здоров", "медич", "медогляд", "інвалід", "вагітн", "віл", "снід", "військов", "мобіліз", "демобіл", "бронюван", "ветеран", "тцк",
        "звільн", "скорочен", "оклад", "зарплат", "премі", "штраф", "догана", "дисциплін"
    ];

    public const string HiddenCourse = "подробиці в HRM або у відповідального за навчання";

    /// <summary>Назва курсу для чату: у лапках, а якщо сама назва чутлива чи задовга — нейтральна заміна. Корінь шукається будь-де в слові (зайве приховування безпечніше за розкриття).</summary>
    public static string Course(string title)
    {
        var t = title.Trim();
        var words = new string(t.ToLowerInvariant().Select(c => char.IsLetter(c) ? c : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return t.Length is 0 or > 200 || words.Any(w => SensitiveRoots.Any(r => r.Length <= 3 ? w == r : w.Contains(r, StringComparison.Ordinal))) ? HiddenCourse : $"«{t}»";
    }
}
