using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Endpoints;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Org;

public static class OrgPermissions
{
    public const string DepartmentRead = "org.department.read";
    public const string StaffingUnitRead = "org.staffing-unit.read";
    public const string Import = "org.import";
    public const string SalaryRead = "org.salary.read";
}

public sealed class OrgModule : ModuleBase
{
    public static readonly FeatureDefinition ImportFeature = new(
        "org.import", "—", "Імпорт оргструктури з Excel",
        "Дозволяє завантажувати файл оргструктури й штатного розкладу (до підключення 1С). Вимкнено — ендпоінт повертає 404.");

    public override string Name => "Org";
    public override string Schema => "org";
    public override Type DbContextType => typeof(OrgDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [ImportFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(OrgPermissions.DepartmentRead, "Перегляд оргструктури"),
        new(OrgPermissions.StaffingUnitRead, "Перегляд штатного розкладу"),
        new(OrgPermissions.SalaryRead, "Перегляд окладів у штатному розкладі"),
        new(OrgPermissions.Import, "Імпорт оргструктури й штатного розкладу з Excel")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<OrgDbContext>(configuration, Schema);
        services.AddScoped<IOrgDirectory, OrgDirectory>();
        services.AddScoped<IEmployeeDirectory, EmployeeDirectory>();
        services.AddScoped<IOrgOverview, OrgOverview>();
        services.AddIntegrationEvents(typeof(OrgImported).Assembly);
        services.AddHandlersFrom(typeof(OrgModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => OrgEndpoints.Map(endpoints);
}
