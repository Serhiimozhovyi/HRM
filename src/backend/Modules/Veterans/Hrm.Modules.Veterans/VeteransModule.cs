using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Veterans.Application;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Endpoints;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;

namespace Hrm.Modules.Veterans;

/// <summary>
/// Ветеранський напрям (схема <c>veterans</c>), зріз 1 (PR 1 «Супровід»): картка супроводу з кодом без ПІБ, запити з наступною дією (хто, до коли), історія, передача,
/// закриття, нотатки, нагадування, вхідні, журнал доступу fail-closed. Ім'я особи відкривається окремою дією із записом у журнал (SDR-0001).
/// PR 2: підказки з військового обліку зі стрічки HR Admin (ADR-0020). PR 3: AI-моніторинг офіційних джерел (задача veterans.monitoring через AI Tasks і MCP,
/// без персональних даних у вході), дописи з обов'язковим погодженням людиною, публікація в Telegram (manual/stub) і розсилка через Notifications.
/// </summary>
public sealed class VeteransModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        VeteransFeatureKeys.Module, "—", "Ветеранський напрям",
        "Вмикає модуль: ендпоінти /api/v1/veterans, вхідні дії, джоби veterans-*. Вимкнено — ендпоінти повертають 404, вхідних немає, джоби нічого не роблять.");

    public static readonly FeatureDefinition SupportFeature = new(
        VeteransFeatureKeys.Support, "—", "Персональний супровід ветеранів",
        "Вмикає реєстр карток, запити з наступною дією, історію й передачу (персональні дані). Поза Local, CI і Testing вмикається лише з висновком юриста: " +
        "Veterans:PersonalSupport:Approval у перевіреній конфігурації (інакше 409 veterans_support_not_approved). Потребує тоглу veterans. Вимкнено — ендпоінти реєстру 404.");

    public static readonly FeatureDefinition RemindersFeature = new(
        VeteransFeatureKeys.Reminders, "—", "Нагадування супроводу",
        "Вмикає джобу нагадувань: у день строку наступної дії й наступного дня, а також за veterans.meeting-reminder-days до зустрічі (повідомлення в застосунку й лист; лише код і номер). " +
        "Потребує veterans і veterans.support. Вимкнено — нагадувань немає.");

    public static readonly FeatureDefinition MilitaryLinkFeature = new(
        VeteransFeatureKeys.MilitaryLink, "—", "Підказки з військового обліку",
        "Вмикає джобу veterans-military-link і ендпоінти /veterans/suggestions: координатор бачить підказку «запропонувати супровід» чи «оновити категорію», коли HR Admin фіксує " +
        "мобілізацію чи демобілізацію (ADR-0020). Потребує veterans, veterans.support і hr-military. Поза Local, CI і Testing вмикається лише з висновком юриста: " +
        "Veterans:MilitaryLink:Approval у перевіреній конфігурації (інакше 409 veterans_military_link_not_approved). Вимкнено — ендпоінти підказок 404, джоба нічого не робить.");

    public static readonly FeatureDefinition MonitoringFeature = new(
        VeteransFeatureKeys.Monitoring, "—", "AI-моніторинг офіційних джерел",
        "Вмикає джобу veterans-monitoring (щодня після veterans.monitoring-time за Києвом) і ручний запуск: AI-задача veterans.monitoring через AI Tasks і MCP " +
        "переглядає активні джерела й готує чернетки дописів. Потребує veterans і ai.tasks. Персональних даних у вході задачі немає. Вимкнено — ендпоінти джерел і запусків 404, джоба нічого не робить.");

    public static readonly FeatureDefinition DistributionFeature = new(
        VeteransFeatureKeys.Distribution, "—", "Розсилка дописів ветеранам",
        "Вмикає канали email і в застосунку для погоджених дописів: адресати — активні картки з підпискою на дописи й категорією аудиторії допису, " +
        "визначаються лише під час доставки. Потребує veterans і veterans.support (з висновком юриста). Вимкнено — доступний лише Telegram.");

    public static readonly FeatureDefinition TelegramBotFeature = new(
        VeteransFeatureKeys.TelegramBot, "—", "Telegram-бот (заглушка)",
        "Бот ще не погоджено: реальних викликів Telegram API немає. У Local і Testing з Veterans:Telegram:Adapter = stub публікація в Telegram позначається виконаною одразу. " +
        "Поза Local і Testing увімкнути не можна (409 veterans_telegram_bot_unavailable). Вимкнено — Telegram публікується вручну (manual).");

    public override string Name => "Veterans";
    public override string Schema => "veterans";
    public override Type DbContextType => typeof(VeteransDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, SupportFeature, RemindersFeature, MilitaryLinkFeature, MonitoringFeature, DistributionFeature, TelegramBotFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(VeteransPermissionCodes.CaseRead, "Ветерани: список і картка за кодами (без ПІБ), історія справи (кожен перегляд пишеться в журнал доступу)"),
        new(VeteransPermissionCodes.CaseWrite, "Ветерани: створення й зміна карток, запитів, наступних дій і нотаток; передача своєї картки, закриття, повторне відкриття"),
        new(VeteransPermissionCodes.CaseReveal, "Ветерани: відкрити ПІБ, підрозділ, посаду й контакти картки (кожне відкриття пишеться в журнал доступу)"),
        new(VeteransPermissionCodes.CaseAssign, "Ветерани: передача будь-якої картки в області й призначення координатора при створенні"),
        new(VeteransPermissionCodes.SuggestionHandle, "Ветерани: підказки з військового обліку в області (мобілізація, демобілізація) — перегляд, прийняття за згодою людини, відхилення"),
        new(VeteransPermissionCodes.PostReview, "Ветерани: дописи — перегляд чернеток і знахідок AI, редагування, погодження, відхилення, публікація й повтор розсилки"),
        new(VeteransPermissionCodes.MonitoringManage, "Ветерани: джерела AI-моніторингу (додати, змінити, вимкнути) і ручний запуск моніторингу")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<VeteransDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(VeteranNextActionDue).Assembly);
        services.AddSingleton<VeteransApproval>();
        services.AddScoped<VeteransGate>();
        services.AddScoped<IFeatureGuard, VeteransFeatureGuard>();
        services.AddScoped<VeteranCrypto>();
        services.AddScoped<VeteransAccess>();
        services.AddScoped<VeteranCursor>();
        services.AddScoped<VeteranAccessJournal>();
        services.AddScoped<VeteranViews>();
        services.AddScoped<VeteranHistory>();
        services.AddScoped<VeteranCaseService>();
        services.AddScoped<VeteranRequestService>();
        services.AddScoped<VeteranSuggestionService>();
        services.AddScoped<VeteranMilitaryLink>();
        services.AddScoped<VeteransWorker>();
        services.AddScoped<IVeteransJobs, VeteransJobs>();
        services.AddScoped<IVeteranNoticeDirectory, VeteranNoticeDirectory>();
        services.AddScoped<IPendingActionSource, VeteransActionSource>();
        services.AddSingleton<VeteransTelegramOptions>();
        services.AddScoped<IFeatureGuard, VeteransTelegramGuard>();
        services.AddHostedService<VeteransConfigurationCheck>();
        services.AddScoped<VeteranMonitoringTaskType>();
        services.AddScoped<IAiTaskType>(sp => sp.GetRequiredService<VeteranMonitoringTaskType>());
        services.AddScoped<VeteranMonitoringStarter>();
        services.AddScoped<VeteranSourceService>();
        services.AddScoped<VeteranRunService>();
        services.AddScoped<VeteranRecipients>();
        services.AddScoped<VeteranPostService>();
        services.AddScoped<IVeteranPostDelivery, VeteranPostDeliveryService>();
        services.AddHandlersFrom(typeof(VeteransModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => VeteransEndpoints.Map(endpoints);
}
