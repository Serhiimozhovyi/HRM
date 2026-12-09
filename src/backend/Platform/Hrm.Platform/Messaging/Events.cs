using System.Collections.Concurrent;
using System.Reflection;

namespace Hrm.Platform.Messaging;

/// <summary>Подія між модулями; оголошується в Contracts модуля-джерела.</summary>
public interface IIntegrationEvent;

/// <summary>
/// Обробник має бути ідемпотентним. Якщо він пише в БД модуля, запис inbox потрапляє в ту саму транзакцію
/// (перший SaveChanges обробника), тож повторна доставка не дублює наслідки. Обробник, який не пише в БД
/// (лише зовнішній ввід-вивід), сам відповідає за ідемпотентність.
/// </summary>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task Handle(TEvent integrationEvent, CancellationToken ct);
}

/// <summary>Стабільне ім'я події в outbox. Без атрибута береться Type.Name.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class IntegrationEventAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Відповідність «ім'я в outbox ↔ тип події»; модулі реєструють свої Contracts при старті.</summary>
public static class IntegrationEventRegistry
{
    private static readonly ConcurrentDictionary<string, Type> ByName = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Type, string> ByType = new();
    private static readonly Lock Gate = new();

    public static void Register(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes()
                     .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IIntegrationEvent).IsAssignableFrom(t)))
            Register(type);
    }

    public static void Register(Type type)
    {
        lock (Gate)
        {
            if (ByType.ContainsKey(type)) return;
            var name = type.GetCustomAttribute<IntegrationEventAttribute>()?.Name ?? type.Name;
            if (ByName.TryGetValue(name, out var existing))
                throw new InvalidOperationException($"Ім'я події «{name}» вже зайняте типом {existing.FullName}.");
            ByName[name] = type;
            ByType[type] = name;
        }
    }

    public static string NameOf(Type type) =>
        ByType.TryGetValue(type, out var name)
            ? name
            : throw new InvalidOperationException($"Подію {type.FullName} не зареєстровано (AddIntegrationEvents у модулі).");

    public static Type? Resolve(string name) => ByName.GetValueOrDefault(name);
}
