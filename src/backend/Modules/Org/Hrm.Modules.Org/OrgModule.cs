using Hrm.Modules.Org.Application;
using Hrm.Modules.Org.Application.Absences;
using Hrm.Modules.Org.Application.Overtime;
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
    public const string SalaryRead = OrgPermissionCodes.SalaryRead;
}

public sealed class OrgModule : ModuleBase
{
    public static readonly FeatureDefinition ImportFeature = new(
        "org.import", "—", "Імпорт оргструктури з Excel",
        "Дозволяє завантажувати файл оргструктури й штатного розкладу (до підключення 1С). Вимкнено — ендпоінт повертає 404.");

    public static readonly FeatureDefinition AbsenceImportFeature = new(
        "org.absence-import", "—", "Імпорт відсутностей з Excel",
        "Дозволяє кадровику завантажувати файл відсутностей, графіка відпусток і залишків (ручний адаптер порту IAbsenceSource; є на всіх середовищах до підключення 1С). Вимкнено — ендпоінт повертає 404. Local увімкнено, на інших середовищах вмикає адміністратор перед першим файлом.");

    public static readonly FeatureDefinition AbsenceSyncFeature = new(
        "org.absence-sync", "—", "Синхронізація відсутностей джобою",
        "Вмикає джобу AbsenceSyncJob (кожні 2 години за Києвом), що забирає відсутності через порт IAbsenceSource. У Local і CI працює заглушка з вигаданими даними; на PredProd і Prod вимкнено до реального адаптера 1С (Q-11, Q-57).");

    public static readonly FeatureDefinition OvertimeFeature = new(
        OrgFeatureKeys.Overtime, "—", "Понаднормові з табеля",
        "Дозволяє завантажувати файл табеля з годинами понад норму й показує їх лише узагальнено: у HR-метриках і як ознаку вигорання в ризиках керівника. Вимкнено — показників немає (Q-325).");

    public override string Name => "Org";
    public override string Schema => "org";
    public override Type DbContextType => typeof(OrgDbContext);
    public override IReadOnlyList<FeatureDefinition> Features => [ImportFeature, AbsenceImportFeature, AbsenceSyncFeature, OvertimeFeature];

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
        services.AddScoped<OrgDimensions>();
        services.AddScoped<IAbsenceOverview, AbsenceOverview>();
        services.AddScoped<IEmploymentFacts, EmploymentFacts>();
        // Факти для знімків HR-метрик (Reports, ADR-0022): без окладів, ПІБ і видів відсутностей.
        services.AddScoped<MetricFacts>();
        services.AddScoped<IMetricFacts>(sp => sp.GetRequiredService<MetricFacts>());
        services.AddScoped<IAbsenceFacts>(sp => sp.GetRequiredService<MetricFacts>());
        // Оклади для знімка Compensation (ADR-0021): контракт дозволено лише Compensation (архітектурний тест).
        services.AddScoped<Contracts.Salary.ISalaryFacts, SalaryFacts>();
        services.AddScoped<IOvertimeFacts, OvertimeFacts>();
        services.AddScoped<OvertimeImports>();
        services.AddScoped<IOvertimeJobs>(sp => sp.GetRequiredService<OvertimeImports>());
        if (string.Equals(configuration["Org:Overtime:Adapter"]?.Trim(), OvertimeAdapters.Stub, StringComparison.OrdinalIgnoreCase))
            services.AddScoped<IOvertimeSource>(sp => new StubOvertimeSource(sp.GetRequiredService<OrgDbContext>(), configuration["Org:Overtime:Source"] is { Length: > 0 } source
                ? source : throw new InvalidOperationException("Не задано Org:Overtime:Source (джерело трудових відносин для заглушки).")));
        services.AddHostedService<OvertimeAdapterStartupCheck>();
        services.AddScoped<AbsenceBatchApplier>();
        services.AddScoped<IAbsenceJobs, AbsenceJobs>();
        // Заглушка реєструється лише за конфігурацією stub, а AbsenceAdapterStartupCheck не дає запуститися з нею поза Local/CI/Testing.
        // Адаптер onec поки не реалізовано (у каталозі джерел його немає).
        if (string.Equals(configuration["Org:Absences:Adapter"]?.Trim(), AbsenceAdapters.Stub, StringComparison.OrdinalIgnoreCase))
            services.AddScoped<IAbsenceSource>(sp => new StubAbsenceSource(
                sp.GetRequiredService<OrgDbContext>(), sp.GetRequiredService<TimeProvider>(),
                configuration["Org:Absences:Source"] is { Length: > 0 } source ? source
                    : throw new InvalidOperationException("Не задано Org:Absences:Source (джерело трудових відносин для заглушки).")));
        services.AddHostedService<AbsenceAdapterStartupCheck>();
        services.AddIntegrationEvents(typeof(OrgImported).Assembly);
        services.AddHandlersFrom(typeof(OrgModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => OrgEndpoints.Map(endpoints);
}
