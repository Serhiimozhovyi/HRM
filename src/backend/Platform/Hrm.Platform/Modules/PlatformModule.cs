using Hrm.Platform.Messaging;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;

namespace Hrm.Platform.Modules;

public sealed class PlatformModule : ModuleBase
{
    public static readonly FeatureDefinition OutboxDispatch = new(
        "platform.outbox-dispatch", "—", "Доставка подій outbox",
        "Вмикає джобу, яка доставляє інтеграційні події підписникам. Вимкнено — події накопичуються в outbox.");

    public override string Name => "Platform";
    public override string Schema => "platform";
    public override Type DbContextType => typeof(PlatformDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [OutboxDispatch];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<ICorrelation, Correlation>();
        services.AddScoped<CurrentActor>();
        services.AddScoped<ICurrentActor>(sp => sp.GetRequiredService<CurrentActor>());
        services.AddSingleton<Realtime.IRealtimePublisher, Realtime.RealtimePublisher>();
        services.AddDispatcher();
        services.AddFieldProtection(configuration);
        services.AddHrmDbContext<PlatformDbContext>(configuration, Schema);
        services.AddSingleton<IOutboxEventRegistry<PlatformDbContext>, GlobalEventRegistry<PlatformDbContext>>();
        services.AddScoped<OutboxDispatcher>();
        services.AddSingleton<Idempotency.IIdempotencyStore, Idempotency.IdempotencyStore>();
        services.AddScoped<Idempotency.IIdempotencyJobs, Idempotency.IdempotencyJobs>();
    }
}
