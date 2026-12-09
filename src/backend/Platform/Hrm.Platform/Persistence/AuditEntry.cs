namespace Hrm.Platform.Persistence;

/// <summary>Рядок audit.change_log. Таблиця лише на вставку.</summary>
public sealed class AuditEntry
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Module { get; set; } = "";
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public string Action { get; set; } = "";
    /// <summary>jsonb: { "поле": { "old": ..., "new": ... } }; для [Sensitive] — { "masked": true }.</summary>
    public string Changes { get; set; } = "{}";
    public string UserId { get; set; } = "system";
    public DateTimeOffset OccurredAt { get; set; }
    public string? CorrelationId { get; set; }
}
