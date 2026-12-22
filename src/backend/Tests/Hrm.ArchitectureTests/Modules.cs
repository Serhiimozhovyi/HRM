using System.Reflection;
using Hrm.Modules.Access;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.AiTasks;
using Hrm.Modules.Audit;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Compensation;
using Hrm.Modules.Development;
using Hrm.Modules.Engagement;
using Hrm.Modules.Files;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin;
using Hrm.Modules.ManagerCabinet;
using Hrm.Modules.Notifications;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Onboarding;
using Hrm.Modules.Org;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Processes;
using Hrm.Modules.Psychology;
using Hrm.Modules.Recruiting;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Reports;
using Hrm.Modules.Settings;
using Hrm.Modules.Settings.Contracts;
using Hrm.Modules.Veterans;
using Hrm.Platform.Modules;
using Hrm.Platform.Web;

namespace Hrm.ArchitectureTests;

internal sealed record ModuleAssemblies(string Name, Assembly Implementation, Assembly Contracts);

internal static class Modules
{
    public static readonly IReadOnlyList<ModuleAssemblies> All =
    [
        new("Access", typeof(AccessModule).Assembly, typeof(IAccessDirectory).Assembly),
        new("AiTasks", typeof(AiTasksModule).Assembly, typeof(Hrm.Modules.AiTasks.Contracts.AssemblyMarker).Assembly),
        new("Audit", typeof(AuditModule).Assembly, typeof(Hrm.Modules.Audit.Contracts.AssemblyMarker).Assembly),
        new("Settings", typeof(SettingsModule).Assembly, typeof(Hrm.Modules.Settings.Contracts.AssemblyMarker).Assembly),
        new("Org", typeof(OrgModule).Assembly, typeof(IOrgDirectory).Assembly),
        new("Files", typeof(FilesModule).Assembly, typeof(IFileStore).Assembly),
        new("Notifications", typeof(NotificationsModule).Assembly, typeof(IEmailQueueProcessor).Assembly),
        new("Recruiting", typeof(RecruitingModule).Assembly, typeof(RequisitionSubmitted).Assembly),
        new("CandidatePortal", typeof(CandidatePortalModule).Assembly, typeof(QuestionnaireSubmitted).Assembly),
        new("Psychology", typeof(PsychologyModule).Assembly, typeof(Hrm.Modules.Psychology.Contracts.AssemblyMarker).Assembly),
        new("Onboarding", typeof(OnboardingModule).Assembly, typeof(Hrm.Modules.Onboarding.Contracts.AssemblyMarker).Assembly),
        new("ManagerCabinet", typeof(ManagerCabinetModule).Assembly, typeof(Hrm.Modules.ManagerCabinet.Contracts.AssemblyMarker).Assembly),
        new("Processes", typeof(ProcessesModule).Assembly, typeof(Hrm.Modules.Processes.Contracts.AssemblyMarker).Assembly),
        new("Development", typeof(DevelopmentModule).Assembly, typeof(Hrm.Modules.Development.Contracts.AssemblyMarker).Assembly),
        new("Veterans", typeof(VeteransModule).Assembly, typeof(Hrm.Modules.Veterans.Contracts.AssemblyMarker).Assembly),
        new("HrAdmin", typeof(HrAdminModule).Assembly, typeof(Hrm.Modules.HrAdmin.Contracts.AssemblyMarker).Assembly),
        new("Compensation", typeof(CompensationModule).Assembly, typeof(Hrm.Modules.Compensation.Contracts.AssemblyMarker).Assembly),
        new("Engagement", typeof(EngagementModule).Assembly, typeof(Hrm.Modules.Engagement.Contracts.AssemblyMarker).Assembly),
        new("Reports", typeof(ReportsModule).Assembly, typeof(Hrm.Modules.Reports.Contracts.AssemblyMarker).Assembly)
    ];

    public static Assembly[] Implementations => All.Select(m => m.Implementation).ToArray();

    public static IEnumerable<IModule> Registered => ModuleCatalog.All;
}
