using Hrm.Modules.Notifications.Application;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Endpoints;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Modules.Notifications;

public static class NotificationsPermissions
{
    public const string Read = "notifications.read";

    /// <summary>Коди прив'язки Telegram для людей без облікового запису, у своїй області.</summary>
    public const string TelegramManage = "notifications.telegram.manage";

    /// <summary>Сторінка «Тестовий Telegram»: працює лише із заглушкою.</summary>
    public const string TelegramTest = "notifications.telegram.test";
}

public sealed class NotificationsModule : ModuleBase
{
    public static readonly FeatureDefinition EmailFeature = new(
        "notifications.email", "—", "Надсилання email",
        "Вмикає джобу, яка надсилає листи з черги notify.email_outbox через SMTP. Вимкнено — листи накопичуються в черзі.");

    public static readonly FeatureDefinition TelegramFeature = new(
        "notifications.telegram", "—", "Нагадування в Telegram",
        "Нагадування про навчання й адаптацію в Telegram тим, хто сам прив'язав чат, і людям без облікового запису за кодом. Потребує підключеного адаптера " +
        "(Notifications:Telegram:Adapter) й погодження ІТ і СБ (Q-13). Вимкнено — email і застосунок, а людей без облікового запису попереджає відповідальний.");

    public override string Name => "Notifications";
    public override string Schema => "notify";
    public override Type DbContextType => typeof(NotificationsDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [EmailFeature, TelegramFeature];
    public override IReadOnlyList<Permission> Permissions =>
    [
        new(NotificationsPermissions.Read, "Перегляд власних повідомлень"),
        new(NotificationsPermissions.TelegramManage, "Коди Telegram для людей без облікового запису"),
        new(NotificationsPermissions.TelegramTest, "Тестовий Telegram (лише із заглушкою)")
    ];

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
        // Telegram (ADR-0042): один адаптер з конфігурації; TelegramStartupCheck не дає хосту стартувати із забороненим чи нереалізованим.
        if (TelegramAdapters.Configured(configuration) == TelegramAdapters.Stub) services.AddScoped<ITelegramBot, StubTelegramBot>();
        else services.AddScoped<ITelegramBot, ManualTelegramBot>();
        services.AddScoped<TelegramChannel>();
        services.AddScoped<TelegramNotifier>();
        services.AddScoped<TelegramProcessor>();
        services.AddScoped<ITelegramJobs>(sp => sp.GetRequiredService<TelegramProcessor>());
        services.AddScoped<TelegramLinks>();
        services.AddScoped<IMessengerReach, TelegramReach>();
        services.AddScoped<IFeatureGuard, TelegramGuard>();
        services.AddHostedService<TelegramStartupCheck>();
        services.AddScoped<OnboardingNotifier>();
        services.AddScoped<OffboardingNotifier>();
        services.AddScoped<HrRequestNotifier>();
        services.AddScoped<OfferNotifier>();
        services.AddScoped<ApplicationNotifier>();
        services.AddScoped<HrControlNotifier>();
        services.AddScoped<HrEventNotifier>();
        services.AddScoped<DevelopmentNotifier>();
        services.AddScoped<VeteransNotifier>();
        services.AddHandlersFrom(typeof(NotificationsModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => NotificationEndpoints.Map(endpoints);
}
