using Hrm.Modules.Audit.Endpoints;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Audit;

public static class AuditPermissions
{
    public const string Read = "audit.read";
}

public sealed class AuditModule : ModuleBase
{
    public override string Name => "Audit";
    public override string Schema => "audit";
    public override Type DbContextType => typeof(AuditDbContext);

    public override IReadOnlyList<Permission> Permissions => [new(AuditPermissions.Read, "Перегляд журналу змін")];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<AuditDbContext>(configuration, Schema);
        services.AddHandlersFrom(typeof(AuditModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => AuditEndpoints.Map(endpoints);
}
