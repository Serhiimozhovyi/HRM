namespace Hrm.Platform.Modules;

/// <param name="Isolated">
/// Ізольований дозвіл (напр. <c>psych.*</c>): Access не дає додати його до жодної ролі, крім тієї, що задана міграцією модуля-власника;
/// роль із таким дозволом призначає лише модуль-власник.
/// </param>
public sealed record Permission(string Code, string Description, bool Isolated = false);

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
    /// <summary>Сервіси лише веб-хоста (схеми автентифікації, ліміти запитів, MCP); Worker і Migrator їх не отримують.</summary>
    void AddWebServices(IServiceCollection services, IConfiguration configuration);

    void MapEndpoints(IEndpointRouteBuilder endpoints);

    /// <summary>Ендпоінти поза <c>/api/v1</c> (напр. <c>/agent/v1</c> і <c>/mcp</c> модуля AI Tasks); за замовчуванням їх немає.</summary>
    void MapRootEndpoints(IEndpointRouteBuilder root);
}

public abstract class ModuleBase : IModule
{
    public abstract string Name { get; }
    public abstract string Schema { get; }
    public virtual Type? DbContextType => null;
    public virtual IReadOnlyList<Permission> Permissions => [];
    public virtual IReadOnlyList<FeatureDefinition> Features => [];
    public abstract void AddServices(IServiceCollection services, IConfiguration configuration);
    public virtual void AddWebServices(IServiceCollection services, IConfiguration configuration) { }
    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints) { }
    public virtual void MapRootEndpoints(IEndpointRouteBuilder root) { }
}

/// <summary>Усі дозволи й тогли, оголошені модулями; заповнюється хостом із ModuleCatalog.</summary>
public sealed record PermissionCatalog(IReadOnlyList<Permission> All);
public sealed record FeatureCatalog(IReadOnlyList<FeatureDefinition> All);

/// <summary>
/// Межа розміру тіла запиту для ендпоінта (метадані): платформний middleware Hrm.Web відповідає 413 на більший
/// <c>Content-Length</c> і обриває довше тіло без нього (chunked).
/// </summary>
public sealed record RequestBodyLimit(long? MaxRequestBodySize) : Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata;
