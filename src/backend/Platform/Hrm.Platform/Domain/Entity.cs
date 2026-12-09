using System.ComponentModel.DataAnnotations.Schema;
using Hrm.Platform.Messaging;

namespace Hrm.Platform.Domain;

public interface IDomainEvent;

public abstract class Entity
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<IIntegrationEvent> _integrationEvents = [];

    public Guid Id { get; protected set; } = Guid.CreateVersion7();
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    [NotMapped] public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;
    [NotMapped] public IReadOnlyList<IIntegrationEvent> IntegrationEvents => _integrationEvents;

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    /// <summary>Потрапляє в outbox у тій самій транзакції, що й зміна сутності.</summary>
    protected void Raise(IIntegrationEvent integrationEvent) => _integrationEvents.Add(integrationEvent);

    public void ClearEvents()
    {
        _domainEvents.Clear();
        _integrationEvents.Clear();
    }
}
