namespace Hrm.Platform.Messaging;

/// <summary>Подія між модулями; оголошується в Contracts модуля-джерела.</summary>
public interface IIntegrationEvent;

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task Handle(TEvent integrationEvent, CancellationToken ct);
}
