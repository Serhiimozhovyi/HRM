namespace Hrm.Platform.Modules;

/// <param name="Isolated">
/// Ізольований дозвіл (напр. <c>psych.*</c>): Access не дає додати його до жодної ролі, крім тієї, що задана міграцією модуля-власника;
/// роль із таким дозволом призначає лише модуль-власник.
/// </param>
/// <param name="GrantedWithRole">
/// Лише для ізольованого дозволу, який міграція власника вже поклала в роль, що її видає адміністратор доступу (єдиний випадок —
/// <c>recruiting.psych-conclusion.read</c> у <c>recruiter</c> і <c>hiring_manager</c>, ADR-0024): під час призначення такої ролі
/// цей дозвіл не входить у перевірку «підмножини прав виконавця». Решта ізольованих дозволів (<c>psych.*</c>) перевіряються як звичайно.
/// </param>
public sealed record Permission(string Code, string Description, bool Isolated = false, bool GrantedWithRole = false);

public sealed record FeatureDefinition(string Key, string Ticket, string Title, string Purpose);

/// <summary>Тип значення налаштування (<c>settings.setting.value</c> зберігається рядком).</summary>
public enum SettingValueType
{
    Int,
    Decimal,
    Bool,

    /// <summary>Час доби <c>HH:mm</c>.</summary>
    Time,
    Text,

    /// <summary>Список цілих через кому: <c>30,14,7</c>; <see cref="SettingDefinition.Min"/> і <see cref="SettingDefinition.Max"/> — для кожного елемента.</summary>
    IntList
}

/// <summary>
/// Налаштування, яке можна змінювати через API Settings (<c>POST /settings/batch</c>). Модуль оголошує лише ті ключі, які має редагувати
/// адміністратор; решта лишається в <c>settings.setting</c> міграцією. <see cref="Min"/> і <see cref="Max"/> — жорсткі межі (нижня межа
/// захисту, напр. поріг малих груп не нижче 5), а не підказка.
/// <para>
/// <see cref="Permission"/> — дозвіл, потрібний для зміни значення (за замовчуванням <c>settings.toggle.write</c>, ІТ-адміністратор).
/// Налаштування кадрової політики (<see cref="HrPolicyPermission"/>) змінює кадровик, а не ІТ. Налаштування з необоротними наслідками
/// (строки стирання даних) не оголошуємо взагалі: їх змінює лише міграція.
/// </para>
/// </summary>
public sealed record SettingDefinition(
    string Key, string Title, SettingValueType Type, string Default, decimal? Min = null, decimal? Max = null, int MaxLength = 500,
    string? Permission = null)
{
    /// <summary>Дозвіл на зміну налаштувань кадрової політики (<c>hr_admin</c>); реєструє його модуль Settings.</summary>
    public const string HrPolicyPermission = "settings.setting.write";

    /// <summary>Дозвіл за замовчуванням: той самий, що для тоглів.</summary>
    public const string DefaultPermission = "settings.toggle.write";

    public string RequiredPermission => Permission ?? DefaultPermission;
}

public interface IModule
{
    string Name { get; }
    string Schema { get; }

    /// <summary>Контекст EF модуля; Migrator застосовує міграції в порядку каталогу.</summary>
    Type? DbContextType { get; }

    IReadOnlyList<Permission> Permissions { get; }
    IReadOnlyList<FeatureDefinition> Features { get; }

    /// <summary>Налаштування, доступні для зміни через API Settings (за замовчуванням немає).</summary>
    IReadOnlyList<SettingDefinition> Settings { get; }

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
    public virtual IReadOnlyList<SettingDefinition> Settings => [];
    public abstract void AddServices(IServiceCollection services, IConfiguration configuration);
    public virtual void AddWebServices(IServiceCollection services, IConfiguration configuration) { }
    public virtual void MapEndpoints(IEndpointRouteBuilder endpoints) { }
    public virtual void MapRootEndpoints(IEndpointRouteBuilder root) { }
}

/// <summary>Усі дозволи й тогли, оголошені модулями; заповнюється хостом із ModuleCatalog.</summary>
public sealed record PermissionCatalog(IReadOnlyList<Permission> All);
public sealed record FeatureCatalog(IReadOnlyList<FeatureDefinition> All);
public sealed record SettingCatalog(IReadOnlyList<SettingDefinition> All, IReadOnlyDictionary<string, string> ModuleByKey);

/// <summary>
/// Межа розміру тіла запиту для ендпоінта (метадані): платформний middleware Hrm.Web відповідає 413 на більший
/// <c>Content-Length</c> і обриває довше тіло без нього (chunked).
/// </summary>
public sealed record RequestBodyLimit(long? MaxRequestBodySize) : Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata;
