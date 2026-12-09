namespace Hrm.Platform.Messaging;

public sealed record InboxKey(Guid MessageId, string Handler);

/// <summary>
/// Контекст доставки в області DI обробника: диспетчер задає ключ, а інтерцептор першого SaveChanges обробника
/// додає рядок inbox у ту саму транзакцію, що й наслідки обробника.
/// </summary>
public sealed class IdempotencyScope
{
    public InboxKey? Key { get; private set; }
    public bool Consumed { get; set; }

    public void Begin(InboxKey key)
    {
        Key = key;
        Consumed = false;
    }
}
