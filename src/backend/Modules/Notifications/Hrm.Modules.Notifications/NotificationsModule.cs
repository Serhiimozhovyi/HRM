using Hrm.Modules.Notifications.Application;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Endpoints;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Modules.Notifications;

public static class NotificationsPermissions
{
    public const string Read = "notifications.read";
}

public sealed class NotificationsModule : ModuleBase
{
    public static readonly FeatureDefinition EmailFeature = new(
        "notifications.email", "—", "Надсилання email",
        "Вмикає джобу, яка надсилає листи з черги notify.email_outbox через SMTP. Вимкнено — листи накопичуються в черзі.");

    public override string Name => "Notifications";
    public override string Schema => "notify";
    public override Type DbContextType => typeof(NotificationsDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [EmailFeature];
    public override IReadOnlyList<Permission> Permissions => [new(NotificationsPermissions.Read, "Перегляд власних повідомлень")];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<NotificationsDbContext>(configuration, Schema);
        services.Configure<SmtpOptions>(configuration.GetSection("Smtp"));
        services.TryAddScoped<IEmailTransport, SmtpEmailTransport>();
        services.AddScoped<IEmailQueueProcessor, EmailQueueProcessor>();
        services.AddScoped<ILetterRenderer, LetterRenderer>();
        services.AddScoped<ExternalEmailQueue>();
        services.AddScoped<IExternalEmailQueue>(sp => sp.GetRequiredService<ExternalEmailQueue>());
        services.AddScoped<IUserNotifications, UserNotifications>();
        services.AddScoped<INotificationJobs, NotificationJobs>();
        services.AddScoped<OnboardingNotifier>();
        services.AddScoped<OffboardingNotifier>();
        services.AddScoped<HrRequestNotifier>();
        services.AddScoped<OfferNotifier>();
        services.AddScoped<HrControlNotifier>();
        services.AddScoped<HrEventNotifier>();
        services.AddScoped<DevelopmentNotifier>();
        services.AddScoped<VeteransNotifier>();
        services.AddHandlersFrom(typeof(NotificationsModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => NotificationEndpoints.Map(endpoints);
}
