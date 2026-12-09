namespace Hrm.Platform.Messaging;

public sealed record InboxKey(Guid MessageId, string Handler);

/// <summary>
/// Контекст доставки в області DI обробника: диспетчер задає ключ і DbContext-и, які обробник отримує в конструкторі
/// (власна БД модуля), а інтерцептор першого SaveChanges саме такого DbContext додає рядок inbox у ту саму транзакцію,
/// що й наслідки обробника. SaveChanges інших модулів, викликаних через Contracts (команда Org, черга Notifications),
/// inbox не забирають: інакше збій власного збереження обробника після них загубив би подію.
/// </summary>
public sealed class IdempotencyScope
{
    private IReadOnlySet<Type> _owners = new HashSet<Type>();

    public InboxKey? Key { get; private set; }
    public bool Consumed { get; set; }

    public void Begin(InboxKey key, IReadOnlySet<Type>? ownerContexts = null)
    {
        Key = key;
        Consumed = false;
        _owners = ownerContexts ?? new HashSet<Type>();
    }

    /// <summary>true, якщо збереження цього DbContext має забрати inbox (обробник отримує його в конструкторі).</summary>
    public bool Owns(Type dbContextType) => _owners.Contains(dbContextType);
}
