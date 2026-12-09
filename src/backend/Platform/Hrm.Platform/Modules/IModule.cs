namespace Hrm.Platform.Modules;

public sealed record Permission(string Code, string Description);

public sealed record FeatureDefinition(string Key, string Ticket, string Title, string Purpose);

public interface IModule
{
    string Name { get; }
    string Schema { get; }

    /// <summary>Контекст EF модуля; Migrator застосовує міграції в порядку каталогу.</summary>
    Type? DbContextType { get; }

    IReadOnlyList<Permission> Permissions { get; }
    IReadOnlyList<FeatureDefinition> Features { get; }

    void AddServices(IServiceCollection services, IConfiguration configuration);
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}

public abstract class ModuleBase : IModule
{
    public abstract string Name { get; }
    public abstract string Schema { get; }
    public virtual Type? DbContextType => null;
    public virtual IReadOnlyList<Permission> Permissions => [];
    public virtual IReadOnlyList<FeatureDefinition> Features => [];
    public abstract void AddServices(IServiceCollection services, IConfiguration configuration);
    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints) { }
}

/// <summary>Усі дозволи й тогли, оголошені модулями; заповнюється хостом із ModuleCatalog.</summary>
public sealed record PermissionCatalog(IReadOnlyList<Permission> All);
public sealed record FeatureCatalog(IReadOnlyList<FeatureDefinition> All);
