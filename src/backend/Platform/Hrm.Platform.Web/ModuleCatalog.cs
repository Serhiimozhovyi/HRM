using Hrm.Modules.Access;
using Hrm.Modules.AiTasks;
using Hrm.Modules.Audit;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.Files;
using Hrm.Modules.Notifications;
using Hrm.Modules.Onboarding;
using Hrm.Modules.Org;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Settings;
using Hrm.Platform.Modules;

namespace Hrm.Platform.Web;

/// <summary>
/// Єдиний список модулів: один рядок на модуль. Порядок = порядок застосування міграцій.
/// </summary>
public static class ModuleCatalog
{
    public static IReadOnlyList<IModule> All { get; } =
    [
        new PlatformModule(),
        new AuditModule(),
        new SettingsModule(),
        new AccessModule(),
        new OrgModule(),
        new FilesModule(),
        new NotificationsModule(),
        new AiTasksModule(),
        new RecruitingModule(),
        new CandidatePortalModule(),
        new OnboardingModule()
    ];

    public static IServiceCollection AddHrmModules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new PermissionCatalog(All.SelectMany(m => m.Permissions).ToList()));
        services.AddSingleton(new FeatureCatalog(All.SelectMany(m => m.Features).ToList()));
        foreach (var module in All) module.AddServices(services, configuration);
        return services;
    }

    public static void MapHrmEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/v1");
        foreach (var module in All) module.MapEndpoints(api);
        foreach (var module in All) module.MapRootEndpoints(endpoints);
    }
}
