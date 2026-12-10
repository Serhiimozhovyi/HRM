using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Endpoints;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Work;

namespace Hrm.Modules.HrAdmin;

/// <summary>
/// HR Admin (schema <c>hradmin</c>): запити керівника до HR (переведення, зміна окладу, надбавка, навчання, резерв, наставник, звільнення,
/// питання до HR). Погодження — через <c>IProcessEngine</c> (модуль Processes, ADR-0016); звільнення віддає справу в Onboarding подією.
/// </summary>
public sealed class HrAdminModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        HrAdminFeatureKeys.Module, "—", "Запити керівника до HR",
        "Вмикає модуль запитів: чернетки, надсилання, погодження, виконання, коментарі й файли, вхідні дії, повідомлення й джоби hr-requests-sync та hr-requests-daily. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.");

    public static readonly FeatureDefinition PayFeature = new(
        HrAdminFeatureKeys.Pay, "—", "Запити про оклад, надбавку й переведення",
        "Вмикає види запитів з грошовими умовами: переведення, зміна окладу, надбавка. Вимкнено — ці види не пропонуються й не створюються.");

    public static readonly FeatureDefinition DismissalFeature = new(
        HrAdminFeatureKeys.Dismissal, "—", "Запит на звільнення",
        "Вмикає вид «Звільнення»: після погодження запит створює справу звільнення в Onboarding. Потребує тоглів onboarding і offboarding. Вимкнено — вид не пропонується.");

    public override string Name => "HrAdmin";
    public override string Schema => "hradmin";
    public override Type DbContextType => typeof(HrAdminDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, PayFeature, DismissalFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(HrAdminPermissionCodes.RequestCreate, "Створення й надсилання запитів до HR щодо працівників своєї області"),
        new(HrAdminPermissionCodes.RequestRead, "Перегляд запитів до HR: власних і видимих за областю (запити з обмеженою видимістю — лише тим, хто їх вирішує чи виконує)"),
        new(HrAdminPermissionCodes.RequestHandle, "Виконання запитів до HR: взяти в роботу, позначити виконаним, внутрішні нотатки, скасування погодженого запиту"),
        new(HrAdminPermissionCodes.RequestDecide, "Рішення по запитах до HR загального виду (звільнення, питання до HR)"),
        new(HrAdminPermissionCodes.RequestDecidePay, "Рішення по запитах про оклад, надбавку й переведення"),
        new(HrAdminPermissionCodes.RequestDecideDevelopment, "Рішення по запитах про навчання, кадровий резерв і наставника")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<HrAdminDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(HrRequestSubmitted).Assembly);
        services.AddScoped<RequestCrypto>();
        services.AddScoped<RequestAccess>();
        services.AddScoped<RequestAvailability>();
        services.AddScoped<SubjectResolver>();
        services.AddScoped<FormChecks>();
        services.AddScoped<RequestWorkflow>();
        services.AddScoped<RequestViews>();
        services.AddScoped<RequestJobWorker>();
        services.AddScoped<IFileAccessPolicy, HrRequestFileAccessPolicy>();
        // Вкладення: лише pdf/doc/docx/xlsx/jpg/png й обов'язкова антивірусна перевірка (поза Local і тестами).
        services.AddSingleton(new FileUploadRules(HrAdminFileOwner.Module, new HashSet<string> { "pdf", "doc", "docx", "xlsx", "jpg", "png" }, RequireScan: true));
        services.AddScoped<IHrRequestNoticeDirectory, HrRequestNoticeDirectory>();
        services.AddScoped<IHrRequestJobs, HrRequestJobs>();
        services.AddScoped<IPendingActionSource, HrAdminActionSource>();
        services.AddHandlersFrom(typeof(HrAdminModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => HrRequestEndpoints.Map(endpoints);
}
