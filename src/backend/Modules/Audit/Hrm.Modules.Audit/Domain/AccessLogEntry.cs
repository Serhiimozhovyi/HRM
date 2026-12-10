namespace Hrm.Modules.Audit.Domain;

/// <summary>
/// Рядок audit.access_log: хто, який об'єкт і яку дію (view/download/export/ai_read), коли й з якої адреси. Лише вставка.
/// Для агента <see cref="UserId"/> = <c>agent:&lt;clientId&gt;</c>, <see cref="ActorKind"/> = agent, <see cref="AiTaskId"/> — задача.
/// </summary>
public sealed class AccessLogEntry
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string UserId { get; init; } = "system";
    public string ActorKind { get; init; } = "user";
    public Guid? AiTaskId { get; init; }
    public string EntityType { get; init; } = "";
    public Guid EntityId { get; init; }
    public string Action { get; init; } = "";
    public DateTimeOffset OccurredAt { get; init; }
    public string? Ip { get; init; }

    /// <summary>Короткий опис запиту списку (коди фільтрів, кількість); без персональних даних.</summary>
    public string? Details { get; init; }
}
