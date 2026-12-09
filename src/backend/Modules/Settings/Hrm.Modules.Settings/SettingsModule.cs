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
}

public sealed class SettingsModule : ModuleBase
{
    public override string Name => "Settings";
    public override string Schema => "settings";
    public override Type DbContextType => typeof(SettingsDbContext);

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(SettingsPermissions.ToggleRead, "Перегляд тоглів функцій"),
        new(SettingsPermissions.ToggleWrite, "Вмикання й вимикання тоглів функцій")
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
