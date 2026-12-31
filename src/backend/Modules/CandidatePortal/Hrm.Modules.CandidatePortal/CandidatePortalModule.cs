using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Endpoints;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Modules.Files.Contracts;

namespace Hrm.Modules.CandidatePortal;

public static class PortalPermissions
{
    public const string QuestionnaireSend = "portal.questionnaire.send";
    public const string QuestionnaireStatus = "portal.questionnaire.status";
    public const string QuestionnaireRead = "portal.questionnaire.read";
    public const string QuestionnaireVerify = "portal.questionnaire.verify";
    public const string QuestionnaireExport = "portal.questionnaire.export";
    public const string QuestionnaireSecurity = "portal.questionnaire.security";
}

/// <summary>
/// Candidate Portal (schema <c>portal</c>): форми, які кандидат заповнює за посиланням без облікового запису. Кандидатський
/// API живе в <c>Hrm.Public</c> (<see cref="MapPublicEndpoints"/>), API працівників — у <c>Hrm.Web</c> (<see cref="MapEndpoints"/>).
/// </summary>
public sealed class CandidatePortalModule : ModuleBase
{
    public static readonly FeatureDefinition QuestionnairesFeature = new(
        "portal.questionnaires", "—", "Анкета кандидата за посиланням",
        "Вмикає анкету кандидата: публічні ендпоінти Hrm.Public (/public/v1/questionnaire) і API працівників /api/v1/portal. Вимкнено — вони повертають 404.");

    public static readonly FeatureDefinition AutoSendFeature = new(
        "portal.auto-send", "—", "Автоматичне надсилання анкети",
        "Вмикає автоматичне створення анкети й лист із посиланням, коли заявку кандидата переведено на етап «Перевірка СБ». Вимкнено — анкету надсилає рекрутер вручну.");

    public static readonly FeatureDefinition RetentionFeature = new(
        "portal.retention", "—", "Ретенція анкет",
        "Вмикає щоденну джобу portal-retention: знеособлює анкети заявок, закритих без найму, і видаляє їхні документи через строк Settings portal.retention-days від закриття заявки. Вимкнено — джоба нічого не робить.");

    public override string Name => "CandidatePortal";
    public override string Schema => "portal";
    public override Type DbContextType => typeof(PortalDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [QuestionnairesFeature, AutoSendFeature, RetentionFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(PortalPermissions.QuestionnaireSend, "Надсилання кандидату посилання на анкету"),
        new(PortalPermissions.QuestionnaireStatus, "Перегляд статусу анкети кандидата (без змісту)"),
        new(PortalPermissions.QuestionnaireRead, "Перегляд заповненої анкети кандидата"),
        new(PortalPermissions.QuestionnaireVerify, "Виправлення й перевірка анкети кандидата"),
        new(PortalPermissions.QuestionnaireExport, "Вивантаження пакета для 1С і позначка «внесено в 1С»"),
        new(PortalPermissions.QuestionnaireSecurity, "Розділ анкети для служби безпеки й документи кандидата")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<PortalDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(QuestionnaireSubmitted).Assembly);
        services.AddScoped<Application.LinkResolver>();
        services.AddScoped<Application.PublicSessions>();
        services.AddScoped<Application.QuestionnaireAccess>();
        services.AddScoped<Application.QuestionnaireIssuer>();
        services.AddScoped<Application.FutureEmployeeRegistrar>();
        services.AddScoped<Application.QuestionnaireCloser>();
        services.AddSingleton(PublicRoleGrants.Script);
        services.AddHostedService<Application.PortalConfigurationCheck>();
        services.AddScoped<IFileAccessPolicy, QuestionnaireFileAccessPolicy>();
        // Анонімні завантаження кандидата: лише PDF/JPG/PNG і обов'язкова антивірусна перевірка (поза Local і тестами).
        services.AddSingleton(new FileUploadRules(Application.PortalFileOwner.Module, new HashSet<string> { "pdf", "jpg", "png" }, RequireScan: true));
        services.AddScoped<IQuestionnaireStatusSource, QuestionnaireStatusSource>();
        services.AddScoped<IFutureEmployeeLookup, FutureEmployeeLookup>();
        services.AddScoped<Hrm.Platform.Work.IPendingActionSource, PortalActionSource>();
        services.AddScoped<IPortalJobs, Application.PortalJobs>();
        services.AddHandlersFrom(typeof(CandidatePortalModule).Assembly);
    }

    /// <summary>API працівників: <c>/api/v1/portal</c> (Hrm.Web).</summary>
    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => StaffEndpoints.Map(endpoints);

    /// <summary>Кандидатський API: <c>/public/v1/questionnaire</c> (лише Hrm.Public).</summary>
    public static void MapPublicEndpoints(IEndpointRouteBuilder app) => PublicEndpoints.Map(app);
}
