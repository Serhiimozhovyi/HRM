using System.Text.Json;

namespace Hrm.Platform.Messaging;

public static class OutboxStatus
{
    public const string Pending = "pending";
    public const string Processed = "processed";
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
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }

    public static string TypeName(Type type) => $"{type.FullName}, {type.Assembly.GetName().Name}";

    public static OutboxMessage From(IIntegrationEvent evt, DateTimeOffset now, string? correlationId) => new()
    {
        Type = TypeName(evt.GetType()),
        Payload = JsonSerializer.Serialize(evt, evt.GetType()),
        CreatedAt = now,
        NextAttemptAt = now,
        CorrelationId = correlationId
    };
}

public sealed class InboxMessage
{
    public Guid MessageId { get; set; }
    public string Handler { get; set; } = "";
    public DateTimeOffset ProcessedAt { get; set; }
}
