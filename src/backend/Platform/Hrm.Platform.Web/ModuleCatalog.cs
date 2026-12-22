using Hrm.Modules.Access;
using Hrm.Modules.AiTasks;
using Hrm.Modules.Audit;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.Engagement;
using Hrm.Modules.Files;
using Hrm.Modules.Development;
using Hrm.Modules.HrAdmin;
using Hrm.Modules.ManagerCabinet;
using Hrm.Modules.Notifications;
using Hrm.Modules.Onboarding;
using Hrm.Modules.Org;
using Hrm.Modules.Processes;
using Hrm.Modules.Psychology;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Compensation;
using Hrm.Modules.Reports;
using Hrm.Modules.Settings;
using Hrm.Modules.Veterans;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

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
        new ProcessesModule(),
        new RecruitingModule(),
        new CandidatePortalModule(),
        new PsychologyModule(),
        // HR Admin перед Onboarding: Onboarding підписується на hr-requests.dismissal-approved.
        new HrAdminModule(),
        new OnboardingModule(),
        // Останній: лише читає дані модулів вище, власних міграцій немає.
        new DevelopmentModule(),
        // Veterans після Development: лише читає Org/Access/Audit; сповіщення йдуть подіями (Notifications → Veterans.Contracts).
        new VeteransModule(),
        new ManagerCabinetModule(),
        // Engagement (ADR-0040): eNPS, КРІ й календар для вкладок кабінету; читає лише Org і Access.
        new EngagementModule(),
        // Compensation після Org: оклади читає через ISalaryFacts; Reports бачить його лише через Contracts (сигнали для алертів).
        new CompensationModule(),
        // Reports після джерел фактів (Org, Onboarding, Recruiting, HR Admin): лише читає їх через Contracts і слухає org.imported.
        new ReportsModule()
    ];

    public static IServiceCollection AddHrmModules(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(new PermissionCatalog(All.SelectMany(m => m.Permissions).ToList()));
        services.AddSingleton(new FeatureCatalog(All.SelectMany(m => m.Features).ToList()));
        services.AddSingleton(new SettingCatalog(All.SelectMany(m => m.Settings).ToList(),
            All.SelectMany(m => m.Settings.Select(d => (d.Key, m.Name))).ToDictionary(x => x.Key, x => x.Name)));
        foreach (var module in All) module.AddServices(services, configuration);
        // Гранти hrm_app — allow-list схем каталогу й платформи (без ізольованих): новий модуль отримує їх реєстрацією тут.
        services.AddSingleton(sp => AppRoleGrants.Create(All.Select(m => m.Schema).Concat(MigrationRunner.ExtraSchemas), sp.GetServices<IsolatedSchemaRole>()));
        return services;
    }

    public static void MapHrmEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var api = endpoints.MapGroup("/api/v1");
        foreach (var module in All) module.MapEndpoints(api);
        foreach (var module in All) module.MapRootEndpoints(endpoints);
    }
}
