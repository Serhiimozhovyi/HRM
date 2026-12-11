using Hrm.Modules.Settings.Endpoints;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Settings;

public static class SettingsPermissions
{
    public const string ToggleRead = "settings.toggle.read";
    public const string ToggleWrite = "settings.toggle.write";

    /// <summary>Налаштування кадрової політики (<see cref="SettingDefinition.HrPolicyPermission"/>): кадровик, а не ІТ-адміністратор.</summary>
    public const string SettingWrite = SettingDefinition.HrPolicyPermission;
}

public static class SettingsFeatureKeys
{
    public const string Batch = "settings.batch";
}

public sealed class SettingsModule : ModuleBase
{
    public static readonly FeatureDefinition BatchFeature = new(
        SettingsFeatureKeys.Batch, "—", "Атомарне збереження налаштувань",
        "Вмикає POST /settings/batch: кілька тоглів і налаштувань одним запитом, усе або нічого, з версіями. Увімкнено за замовчуванням. Вимкнено — ендпоінт повертає 404, а окремі тогли, як і раніше, змінює PUT /settings/toggles/{key}.");

    public override string Name => "Settings";
    public override string Schema => "settings";
    public override Type DbContextType => typeof(SettingsDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [BatchFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(SettingsPermissions.ToggleRead, "Перегляд тоглів функцій"),
        new(SettingsPermissions.ToggleWrite, "Вмикання й вимикання тоглів функцій і зміна технічних налаштувань"),
        new(SettingsPermissions.SettingWrite, "Зміна налаштувань кадрової політики (пороги, строки нагадувань, обов'язковість коментаря) через пакетне збереження")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<SettingsDbContext>(configuration, Schema);
        services.AddScoped<IFeatureToggles, FeatureTogglesService>();
        services.AddScoped<ISettings, SettingsService>();
        services.AddHandlersFrom(typeof(SettingsModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => SettingsEndpoints.Map(endpoints);
}
