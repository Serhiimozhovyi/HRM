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
}

/// <summary>Еталонний модуль: нові модулі копіюють його структуру.</summary>
public sealed class RecruitingModule : ModuleBase
{
    public static readonly FeatureDefinition RequisitionsFeature = new(
        "recruiting.requisitions", "—", "Заявки на підбір",
        "Вмикає заявки на підбір і вакансії (створення зі штатної одиниці, подання, погодження). Вимкнено — ендпоінти повертають 404.");

    public override string Name => "Recruiting";
    public override string Schema => "recruit";
    public override Type DbContextType => typeof(RecruitingDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [RequisitionsFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(RecruitingPermissions.RequisitionRead, "Перегляд заявок на підбір"),
        new(RecruitingPermissions.RequisitionCreate, "Створення заявок на підбір"),
        new(RecruitingPermissions.RequisitionSubmit, "Подання заявок на підбір"),
        new(RecruitingPermissions.RequisitionApprove, "Погодження й відхилення заявок на підбір"),
        new(RecruitingPermissions.VacancyRead, "Перегляд вакансій")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<RecruitingDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(Contracts.RequisitionSubmitted).Assembly);
        services.AddHandlersFrom(typeof(RecruitingModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => RecruitingEndpoints.Map(endpoints);
}
