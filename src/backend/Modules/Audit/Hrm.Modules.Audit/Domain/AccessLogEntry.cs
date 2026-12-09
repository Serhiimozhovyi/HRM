namespace Hrm.Modules.Audit.Domain;

/// <summary>Рядок audit.access_log: хто, який об'єкт і яку дію (view/download/export), коли й з якої адреси. Лише вставка.</summary>
public sealed class AccessLogEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string UserId { get; init; } = "system";
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public string Action { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public string? Ip { get; init; }
}
