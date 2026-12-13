using System.Text.Json;

namespace Hrm.Platform.Messaging;

public static class OutboxStatus
{
    public const string Pending = "pending";
    public const string Processed = "processed";
    public const string Processing = "processing";
    public const string Dead = "dead";
}

public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Type { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public string Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public string? CorrelationId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Для pending — час наступної спроби; для processing — кінець оренди (lease), після якого повідомлення береться знову.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    public static OutboxMessage From(IIntegrationEvent evt, DateTimeOffset now, string? correlationId) =>
        From(evt, now, correlationId, IntegrationEventRegistry.NameOf(evt.GetType()));

    public static OutboxMessage From(IIntegrationEvent evt, DateTimeOffset now, string? correlationId, string typeName) => new()
    {
        Type = typeName,
        Payload = JsonSerializer.Serialize(evt, evt.GetType()),
        CreatedAt = now,
        NextAttemptAt = evt is IDeferredIntegrationEvent { DeliverAfter: var delay } && delay > TimeSpan.Zero ? now + delay : now,
        CorrelationId = correlationId
    };
}

public sealed class InboxMessage
{
    public Guid MessageId { get; set; }
    public string Handler { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; }
}
