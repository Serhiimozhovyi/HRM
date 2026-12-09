using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Messaging;

namespace Hrm.IntegrationTests;

[IntegrationEvent("tests.ping")]
public sealed record TestPing(Guid Marker) : IIntegrationEvent;

/// <summary>Перший обробник пише в БД (inbox іде в ту саму транзакцію) й рахує виклики.</summary>
public sealed class TestPingFirstHandler(NotificationsDbContext db) : IIntegrationEventHandler<TestPing>
{
    public static readonly Dictionary<Guid, int> Calls = [];

    public async Task Handle(TestPing evt, CancellationToken ct)
    {
        lock (Calls) Calls[evt.Marker] = Calls.GetValueOrDefault(evt.Marker) + 1;
        db.InboxItems.Add(new InboxItem(Guid.NewGuid(), "ping", evt.Marker.ToString(), null, $"ping:{evt.Marker}"));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Другий обробник падає, поки маркер у FailFor.</summary>
public sealed class TestPingSecondHandler : IIntegrationEventHandler<TestPing>
{
    public static readonly HashSet<Guid> FailFor = [];
    public static readonly Dictionary<Guid, int> Calls = [];

    public Task Handle(TestPing evt, CancellationToken ct)
    {
        lock (Calls) Calls[evt.Marker] = Calls.GetValueOrDefault(evt.Marker) + 1;
        if (FailFor.Contains(evt.Marker)) throw new InvalidOperationException("Збій другого обробника (тест).");
        return Task.CompletedTask;
    }
}
