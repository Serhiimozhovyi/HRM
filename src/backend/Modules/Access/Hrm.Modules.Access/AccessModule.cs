using Hrm.Modules.Access.Application;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Access.Endpoints;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;

namespace Hrm.Modules.Access;

public static class AccessPermissions
{
    public const string MeRead = "access.me.read";
    public const string RoleRead = "access.role.read";
    public const string AssignmentWrite = "access.assignment.write";
    public const string RoleWrite = "access.role.write";
}

public static class AccessFeatureKeys
{
    /// <summary>Екран «Користувачі й ролі»: пошук користувачів, призначення й зняття ролей.</summary>
    public const string UserAdmin = "access.user-admin";
}

public sealed class AccessModule : ModuleBase
{
    public override string Name => "Access";
    public override string Schema => "access";
    public override Type DbContextType => typeof(AccessDbContext);

    public static readonly FeatureDefinition UserAdminFeature = new(
        AccessFeatureKeys.UserAdmin, "БВ-22", "Користувачі й ролі",
        "Адміністратор шукає користувачів, призначає й знімає ролі у межах своєї області.");

    public override IReadOnlyList<FeatureDefinition> Features => [UserAdminFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(AccessPermissions.MeRead, "Перегляд власного профілю й прав"),
        new(AccessPermissions.RoleRead, "Перегляд ролей і матриці дозволів"),
        new(AccessPermissions.AssignmentWrite, "Призначення ролей користувачам"),
        new(AccessPermissions.RoleWrite, "Додавання дозволів до ролей (не ізольованих і не керованих модулем)")
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<AccessDbContext>(configuration, Schema);
        services.AddScoped<IAccessResolver, AccessResolver>();
        services.AddScoped<EmployeeRoleGrant>();
        services.AddScoped<IDataScope, DataScope>();
        services.AddScoped<IAccessDirectory, AccessDirectory>();
        services.AddScoped<IModuleRoleAssignments, ModuleRoleAssignments>();
        services.AddScoped<IUserAccountLifecycle, UserAccountLifecycle>();
        services.AddScoped<RoleGranting>();
        services.AddScoped<UserVisibility>();
        services.AddHandlersFrom(typeof(AccessModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => AccessEndpoints.Map(endpoints);
}
