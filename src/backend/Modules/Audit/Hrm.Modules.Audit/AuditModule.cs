using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Audit.Endpoints;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Audit;

public static class AuditPermissions
{
    public const string ReadAll = "audit.read.all";
}

public sealed class AuditModule : ModuleBase
{
    public override string Name => "Audit";
    public override string Schema => "audit";
    public override Type DbContextType => typeof(AuditDbContext);

    public override IReadOnlyList<Permission> Permissions => [new(AuditPermissions.ReadAll, "Перегляд журналу змін усіх модулів")];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<AuditDbContext>(configuration, Schema);
        services.AddHttpContextAccessor();
        services.AddScoped<IAccessLog, Application.AccessLog>();
        services.AddHandlersFrom(typeof(AuditModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => AuditEndpoints.Map(endpoints);
}
