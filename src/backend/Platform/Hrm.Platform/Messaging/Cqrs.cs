using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Platform.Messaging;

public interface ICommand<TResult>;
public interface IQuery<TResult>;

public interface ICommandHandler<in TCommand, TResult> where TCommand : ICommand<TResult>
{
    Task<TResult> Handle(TCommand command, CancellationToken ct);
}

public interface IQueryHandler<in TQuery, TResult> where TQuery : IQuery<TResult>
{
    Task<TResult> Handle(TQuery query, CancellationToken ct);
}

public interface IDispatcher
{
    Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default);
    Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default);
}

internal sealed class Dispatcher(IServiceProvider services) : IDispatcher
{
    public Task<TResult> Send<TResult>(ICommand<TResult> command, CancellationToken ct = default) =>
        Invoke<TResult>(command, typeof(ICommandHandler<,>), command.GetType(), ct);

    public Task<TResult> Query<TResult>(IQuery<TResult> query, CancellationToken ct = default) =>
        Invoke<TResult>(query, typeof(IQueryHandler<,>), query.GetType(), ct);

    private async Task<TResult> Invoke<TResult>(object message, Type handlerOpenType, Type messageType, CancellationToken ct)
    {
        var validatorType = typeof(IEnumerable<>).MakeGenericType(typeof(IValidator<>).MakeGenericType(messageType));
        foreach (IValidator validator in (IEnumerable<object>)services.GetRequiredService(validatorType))
        {
            var result = await validator.ValidateAsync(new ValidationContext<object>(message), ct);
            if (!result.IsValid) throw new ValidationException(result.Errors);
        }

        var handlerType = handlerOpenType.MakeGenericType(messageType, typeof(TResult));
        var handler = services.GetService(handlerType)
            ?? throw new InvalidOperationException($"Немає обробника для {messageType.Name}.");
        var method = handlerType.GetMethod("Handle")!;
        return await (Task<TResult>)method.Invoke(handler, [message, ct])!;
    }
}

public static class HandlerRegistration
{
    public static IServiceCollection AddDispatcher(this IServiceCollection services)
    {
        services.TryAddScoped<IDispatcher, Dispatcher>();
        return services;
    }

    /// <summary>Реєструє події Contracts модуля-джерела (потрібно для запису в outbox).</summary>
    public static IServiceCollection AddIntegrationEvents(this IServiceCollection services, Assembly contracts)
    {
        IntegrationEventRegistry.Register(contracts);
        return services;
    }

    /// <summary>Реєструє всі обробники команд/запитів/подій і валідатори збірки модуля.</summary>
    public static IServiceCollection AddHandlersFrom(this IServiceCollection services, Assembly assembly)
    {
        services.AddDispatcher();
        foreach (var type in assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false }))
        {
            foreach (var itf in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var def = itf.GetGenericTypeDefinition();
                if (def == typeof(IIntegrationEventHandler<>) && !typeof(ILocalIntegrationEvent).IsAssignableFrom(itf.GetGenericArguments()[0]))
                    IntegrationEventRegistry.Register(itf.GetGenericArguments()[0]);
                if (def == typeof(ICommandHandler<,>) || def == typeof(IQueryHandler<,>)
                    || def == typeof(IIntegrationEventHandler<>) || def == typeof(IValidator<>))
                    services.AddScoped(itf, type);
            }
        }
        return services;
    }
}
