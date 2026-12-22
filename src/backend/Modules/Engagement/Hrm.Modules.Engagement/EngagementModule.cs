using Hrm.Modules.Engagement.Application;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Engagement.Endpoints;
using Hrm.Modules.Engagement.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Engagement;

/// <summary>
/// Залученість і результати команди (схема <c>engage</c>, ADR-0040, БВ-5 кабінету керівника): анонімне опитування eNPS з планом заходів, річні КРІ посад, особистий
/// календар зустрічей і задач. Дані вводяться в HRM; сторінки — вкладки кабінету керівника. Сповіщення — лише через події.
/// </summary>
public sealed class EngagementModule : ModuleBase
{
    public static readonly FeatureDefinition EnpsFeature = new(
        EngagementFeatureKeys.Enps, "БВ-5", "eNPS і план заходів",
        "Вмикає анонімне опитування eNPS, його результати за підрозділами з приховуванням малих груп і план заходів зі світлофором. Вимкнено — сторінок немає, нові опитування не запускаються, а розпочате завершиться у свій строк.");

    public static readonly FeatureDefinition KpiFeature = new(
        EngagementFeatureKeys.Kpi, "БВ-5", "Річні КРІ посад",
        "Вмикає вкладку «КРІ» в кабінеті керівника: цілі, ваги й факт за посадами підрозділу. Вимкнено — вкладки немає, введені дані зберігаються.");

    public static readonly FeatureDefinition AgendaFeature = new(
        EngagementFeatureKeys.Agenda, "БВ-5", "Календар задач керівника",
        "Вмикає вкладку «Календар» в кабінеті керівника: власні зустрічі з нотатками, задачі й строки вхідних дій. Вимкнено — вкладки й нагадувань немає, записи зберігаються.");

    public override string Name => "Engagement";
    public override string Schema => "engage";
    public override Type DbContextType => typeof(EngagementDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [EnpsFeature, KpiFeature, AgendaFeature];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(EngagementSettings.KpiYellowFrom, "КРІ: від якого відсотка виконання показник жовтий, а не червоний", SettingValueType.Int,
            EngagementSettings.DefaultKpiYellowFrom.ToString(System.Globalization.CultureInfo.InvariantCulture), 1, 99, Permission: SettingDefinition.HrPolicyPermission),
        new(EngagementSettings.EnpsRemindDays, "eNPS: за скільки днів до завершення нагадати про опитування", SettingValueType.Int,
            EngagementSettings.DefaultEnpsRemindDays.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 14, Permission: SettingDefinition.HrPolicyPermission)
    ];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(EngagementPermissionCodes.SurveyManage, "eNPS: створення, запуск і завершення опитувань, коментарі без авторів"),
        new(EngagementPermissionCodes.ResultRead, "eNPS: результати й план заходів підрозділів області, малі групи приховано"),
        new(EngagementPermissionCodes.PlanManage, "eNPS: ведення плану заходів підрозділів області"),
        new(EngagementPermissionCodes.KpiManage, "КРІ: цілі й факт за посадами підрозділів області, крім власної посади"),
        new(EngagementPermissionCodes.AgendaOwn, "Календар керівника: власні зустрічі, задачі й нотатки (інші їх не бачать)")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<EngagementDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(EnpsOpened).Assembly);
        services.AddScoped<EngagementAccess>();
        services.AddScoped<EngagementCrypto>();
        services.AddScoped<EnpsSurveys>();
        services.AddScoped<ISurveyAudience>(sp => sp.GetRequiredService<EnpsSurveys>());
        services.AddScoped<EnpsAnswers>();
        services.AddScoped<EnpsResults>();
        services.AddScoped<PlanActions>();
        services.AddScoped<KpiGoals>();
        services.AddScoped<Agenda>();
        services.AddScoped<IEngagementJobs, EngagementJobs>();
        services.AddHandlersFrom(typeof(EngagementModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => EngagementEndpoints.Map(endpoints);
}
