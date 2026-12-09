using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Endpoints;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Recruiting;

public static class RecruitingPermissions
{
    public const string RequisitionRead = "recruiting.requisition.read";
    public const string RequisitionCreate = "recruiting.requisition.create";
    public const string RequisitionSubmit = "recruiting.requisition.submit";
    public const string RequisitionApprove = "recruiting.requisition.approve";
    public const string VacancyRead = "recruiting.vacancy.read";
    public const string CandidateRead = "recruiting.candidate.read";
    public const string CandidateWrite = "recruiting.candidate.write";
    public const string CandidateMerge = "recruiting.candidate.merge";
    public const string ApplicationMove = "recruiting.application.move";
    public const string ScorecardWrite = "recruiting.scorecard.write";
    public const string DecisionWrite = "recruiting.decision.write";
    public const string PublicationWrite = "recruiting.publication.write";
    public const string SecurityCheckWrite = "recruiting.security-check.write";
}

/// <summary>Еталонний модуль: нові модулі копіюють його структуру.</summary>
public sealed class RecruitingModule : ModuleBase
{
    public static readonly FeatureDefinition RequisitionsFeature = new(
        "recruiting.requisitions", "—", "Заявки на підбір",
        "Вмикає заявки на підбір і вакансії (створення зі штатної одиниці, подання, погодження). Вимкнено — ендпоінти повертають 404.");

    public static readonly FeatureDefinition CandidatesFeature = new(
        "recruiting.candidates", "—", "Кандидати й воронка",
        "Вмикає кандидатів, заявки на вакансії, воронку з SLA, карту найму, публікації та денні джоби recruiting-sla і vacancy-age. Вимкнено — ендпоінти повертають 404, джоби нічого не роблять.");

    public static readonly FeatureDefinition LettersFeature = new(
        "recruiting.letters", "—", "Листи кандидатам",
        "Вмикає автоматичні листи кандидату на переході етапу воронки й перегляд листа. Вимкнено — листи не ставляться в чергу.");

    public override string Name => "Recruiting";
    public override string Schema => "recruit";
    public override Type DbContextType => typeof(RecruitingDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [RequisitionsFeature, CandidatesFeature, LettersFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(RecruitingPermissions.RequisitionRead, "Перегляд заявок на підбір"),
        new(RecruitingPermissions.RequisitionCreate, "Створення заявок на підбір"),
        new(RecruitingPermissions.RequisitionSubmit, "Подання заявок на підбір"),
        new(RecruitingPermissions.RequisitionApprove, "Погодження й відхилення заявок на підбір"),
        new(RecruitingPermissions.VacancyRead, "Перегляд вакансій"),
        new(RecruitingPermissions.CandidateRead, "Перегляд кандидатів, дошки вакансії й карти найму"),
        new(RecruitingPermissions.CandidateWrite, "Додавання кандидатів, їхніх файлів і заявок на вакансії"),
        new(RecruitingPermissions.CandidateMerge, "Об'єднання дублікатів кандидатів"),
        new(RecruitingPermissions.ApplicationMove, "Переміщення кандидатів між етапами воронки"),
        new(RecruitingPermissions.ScorecardWrite, "Оцінки інтерв'юера й коментарі в карті найму"),
        new(RecruitingPermissions.DecisionWrite, "Рішення керівника за кандидатом"),
        new(RecruitingPermissions.PublicationWrite, "Фіксація публікацій вакансії на сайтах"),
        new(RecruitingPermissions.SecurityCheckWrite, "Висновок служби безпеки за заявкою кандидата")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<RecruitingDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(Contracts.RequisitionSubmitted).Assembly);
        services.AddScoped<Application.Visibility>();
        services.AddScoped<Application.CandidateViews>();
        services.AddScoped<Application.ApplicationStarter>();
        services.AddScoped<IFileAccessPolicy, CandidateFileAccessPolicy>();
        services.AddScoped<ICandidateContactDirectory, CandidateContactDirectory>();
        services.AddScoped<IApplicationDirectory, ApplicationDirectory>();
        services.AddScoped<IRecruitingJobs, Application.RecruitingJobs>();
        services.AddHandlersFrom(typeof(RecruitingModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => RecruitingEndpoints.Map(endpoints);
}
