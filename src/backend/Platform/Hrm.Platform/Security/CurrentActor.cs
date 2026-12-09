namespace Hrm.Platform.Security;

public enum ActorKind { System, User, Agent }

/// <summary>
/// Хто виконує дію: працівник, зовнішній агент (токен задачі AI Tasks) чи система (джоби). Аудит і журнал доступу
/// читають його, а не лише <see cref="ICurrentUser"/>.
/// </summary>
public interface ICurrentActor
{
    ActorKind Kind { get; }
    Guid? UserId { get; }
    Guid? AgentClientId { get; }
    Guid? AiTaskId { get; }
}

public sealed class CurrentActor(ICurrentUser user) : ICurrentActor
{
    private Guid? _agentClientId;
    private Guid? _aiTaskId;

    public ActorKind Kind => _agentClientId is not null ? ActorKind.Agent : user.UserId is not null ? ActorKind.User : ActorKind.System;
    public Guid? UserId => _agentClientId is null ? user.UserId : null;
    public Guid? AgentClientId => _agentClientId;
    public Guid? AiTaskId => _aiTaskId;

    /// <summary>Викликає схема автентифікації агента після перевірки токена задачі.</summary>
    public void SetAgent(Guid clientId, Guid taskId)
    {
        _agentClientId = clientId;
        _aiTaskId = taskId;
    }
}
