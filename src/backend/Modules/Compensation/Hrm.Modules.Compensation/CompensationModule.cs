using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Endpoints;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Compensation;

/// <summary>
/// Компенсації (схема <c>comp</c>, ADR-0021), зріз 2 HR Admin, PR 2 «Оклади й алерти»: зарплатні діапазони через порт <c>ISalaryRangeSource</c> (адаптер
/// <c>file</c> — завантаження C&amp;B, <c>stub</c> — лише Local, CI, Testing), щомісячний знімок окладів з Org (<c>ISalaryFacts</c> дозволено лише тут),
/// статистика окладів посада × підприємство для C&amp;B, поіменний список «нижче діапазону» з журналом доступу, лічильники для алертів Reports.
/// Назовні — лише агрегати без сум.
/// </summary>
public sealed class CompensationModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        CompensationFeatureKeys.Module, "—", "Компенсації",
        "Вмикає модуль: ендпоінти /api/v1/compensation, джобу comp-salary-snapshot. Вимкнено — ендпоінти 404, знімок окладів не будується (ретенція працює завжди).");

    public static readonly FeatureDefinition SalaryFeature = new(
        CompensationFeatureKeys.Salary, "—", "Зарплатні діапазони й оклади",
        "Вмикає імпорт діапазонів C&B, знімок окладів, статистику окладів, список «нижче діапазону» й сигнали для алерту below-salary-range. Потребує comp. " +
        "Вимкнено — ендпоінти 404, сигналів немає.");

    public override string Name => "Compensation";
    public override string Schema => "comp";
    public override Type DbContextType => typeof(CompensationDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, SalaryFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(CompensationPermissionCodes.Import, "Компенсації: імпорт зарплатних діапазонів (повна заміна) і журнал імпортів (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.SalaryStats, "Компенсації: статистика окладів посада × підприємство з приховуванням малих груп (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.SalaryRead, "Компенсації: діапазони й поіменний список окладів нижче мінімуму (кожен перегляд — у журнал доступу)")
    ];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(CompSettingKeys.DeleteMaxPercent, "Компенсації: найбільша частка чинних діапазонів (%), яку імпорт прибирає без підтвердження", SettingValueType.Int,
            CompSettingKeys.DefaultDeleteMaxPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 100)
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<CompensationDbContext>(configuration, Schema);
        services.AddScoped<CompSettings>();
        services.AddScoped<CompAccess>();
        services.AddScoped<CompBulkWriter>();
        services.AddScoped<SalaryRangeImporter>();
        services.AddScoped<CompensationQueries>();
        services.AddScoped<ICompensationJobs, CompensationJobs>();
        services.AddScoped<ICompensationSignals, CompensationSignals>();
        // Заглушка реєструється лише за конфігурацією stub, а CompensationAdapterStartupCheck не дає запуститися з нею поза Local/CI/Testing.
        if (CompSourceSettings.Adapter(configuration) == CompAdapters.Stub) services.AddScoped<ISalaryRangeSource, StubSalaryRangeSource>();
        services.AddHostedService<CompensationAdapterStartupCheck>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => CompensationEndpoints.Map(endpoints);
}
