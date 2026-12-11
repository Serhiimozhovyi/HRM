namespace Hrm.Platform.Idempotency;

public static class IdempotencyStatus
{
    public const string InProgress = "in_progress";
    public const string Completed = "completed";
}

/// <summary>
/// Ключ ідемпотентності POST-запиту (ADR-0019): унікальний за (виконавець, ключ). Технічна таблиця, не <c>Entity</c>:
/// в <c>audit.change_log</c> не потрапляє. Тіло відповіді зберігається лише зашифрованим (<see cref="ResponseProtected"/>).
/// </summary>
public sealed class IdempotencyKey
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary><c>user:&lt;uuid&gt;</c> або <c>agent:&lt;clientId&gt;</c>.</summary>
    public string Actor { get; set; } = "";
    public string Key { get; set; } = "";

    /// <summary>Ім'я ендпоінта (<c>createCandidate</c>).</summary>
    public string Operation { get; set; } = "";

    /// <summary>HMAC-SHA256 методу, шаблону маршруту, значень маршруту, запиту й тіла (<c>BlindIndexPurposes.Idempotency</c>).</summary>
    public string RequestHash { get; set; } = "";
    public string Status { get; set; } = IdempotencyStatus.InProgress;
    public DateTimeOffset? LockedUntil { get; set; }
    public int? ResponseStatus { get; set; }

    /// <summary>Тіло відповіді, зашифроване <c>IFieldProtector</c> з контекстом <c>platform.idempotency_key:{id}:response</c>.</summary>
    public string? ResponseProtected { get; set; }
    public string? Location { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public static class IdempotencySettings
{
    public const string TtlHours = "platform.idempotency-ttl-hours";
    public const int DefaultTtlHours = 24;
}
