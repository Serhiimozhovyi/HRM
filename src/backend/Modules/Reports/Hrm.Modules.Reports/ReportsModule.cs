using Hrm.Modules.Reports.Application;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Endpoints;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Reports;

/// <summary>
/// Звіти й HR-метрики (схема <c>reports</c>, ADR-0022), зріз 2 HR Admin, PR 1 «Знімки й метрики»: щомісячні знімки фактів (рядки без імен і сум), нічний
/// перерахунок датованих фактів, закриття місяця, бекфіл, ручна перебудова з причиною, перебудова відкритих місяців після імпорту Org; API метрик з
/// приховуванням малих груп у SQL. Факти — лише через Contracts (Org, Onboarding, Recruiting, HR Admin), чужих таблиць немає.
/// </summary>
public sealed class ReportsModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        ReportsFeatureKeys.Module, "—", "Звіти й HR-метрики",
        "Вмикає модуль: ендпоінти /api/v1/reports, обробник org.imported, джобу reports-snapshot. Вимкнено — ендпоінти повертають 404, знімки не будуються " +
        "(ретенція працює завжди).");

    public static readonly FeatureDefinition HrMetricsFeature = new(
        ReportsFeatureKeys.HrMetrics, "—", "Знімки й API HR-метрик",
        "Вмикає щомісячні знімки (нічний перерахунок, закриття місяця, бекфіл), ручну перебудову й API /reports/hr-metrics. Потребує reports. " +
        "Вимкнено — ендпоінти 404, джоба й обробник імпорту нічого не роблять.");

    public static readonly FeatureDefinition MilitaryFeature = new(
        ReportsFeatureKeys.Military, "—", "Військові лічильники в HR-метриках",
        "Вмикає лічильники військового обліку рівня підприємства (ADR-0017: лише агрегати): у знімку — через HR Admin (потрібен і тогл hr-military), в API — " +
        "metric=military і секція military огляду. Вимкнено — metric=military 404, секція null, у знімок лічильники не пишуться.");

    public static readonly FeatureDefinition AlertsFeature = new(
        ReportsFeatureKeys.Alerts, "—", "Алерти HR-метрик",
        "Вмикає нічну оцінку правил алертів (staffing-critical, early-turnover, turnover-above-avg, below-salary-range, payroll-over-budget), API /reports/hr-metrics/alerts, " +
        "вхідні reports.alert і повідомлення в застосунку. Потребує reports і reports.hr-metrics. Вимкнено — ендпоінти алертів 404, оцінки й вхідних немає " +
        "(наявні алерти не закриваються).");

    public override string Name => "Reports";
    public override string Schema => "reports";
    public override Type DbContextType => typeof(ReportsDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, HrMetricsFeature, MilitaryFeature, AlertsFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(ReportsPermissionCodes.MetricsRead, "HR-метрики: чисельність, FTE, середня чисельність, укомплектованість, вакансії, загальна плинність в області"),
        new(ReportsPermissionCodes.MetricsExits, "HR-метрики: види плинності, причини звільнення й рання плинність (чутливі, з обмеженням розрізів)"),
        new(ReportsPermissionCodes.MetricsAbsence, "HR-метрики: рівень відсутностей і довгі відсутності (чутливі, з обмеженням розрізів)"),
        new(ReportsPermissionCodes.MetricsMilitary, "HR-метрики: військові лічильники рівня підприємства (лише область «все» або «підприємство»; кожен перегляд — у журнал доступу)"),
        new(ReportsPermissionCodes.SnapshotManage, "HR-метрики: журнал знімків і ручна перебудова місяця (закритого — з причиною, у журнал змін)"),
        new(ReportsPermissionCodes.AlertRead, "HR-метрики: алерти (крім окладів) — підрозділу в області, підприємства лише з областю «все» чи «підприємство»"),
        new(ReportsPermissionCodes.AlertHandle, "HR-метрики: «узято до відома» для видимих алертів (крім окладів)"),
        new(ReportsPermissionCodes.AlertPay, "HR-метрики: алерт «оклади нижче мінімуму діапазону» (кількість без сум і осіб) — перегляд і «узято до відома» в області")
    ];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(ReportsSettingKeys.BackfillMonths, "HR-метрики: скільки місяців історії будувати першим проходом", SettingValueType.Int, "24", 0, 60),
        new(ReportsSettingKeys.EarlyLeaveDays, "HR-метрики: рання плинність — вибуття не пізніше скількох днів від прийому", SettingValueType.Int, "90", 1, 365,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.EarlyLeaveDaysLong, "HR-метрики: рання плинність, довше вікно — вибуття не пізніше скількох днів від прийому", SettingValueType.Int, "183", 1, 365,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.MilitaryQuotaPct, "HR-метрики: квота бронювання, % військовозобов'язаних (для підприємств без своєї квоти)", SettingValueType.Int, "50", 1, 100,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.LongAbsenceDays, "HR-метрики: довга відсутність — від скількох днів", SettingValueType.Int, "30", 1, 365,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.ExitCategoryMap, "HR-метрики: вид звільнення за категорією справи (код:voluntary|involuntary|unknown через кому)", SettingValueType.Text,
            Domain.ExitKindMaps.DefaultCategoryMap, MaxLength: 1000, Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.ExitBasisMap, "HR-метрики: вид звільнення за підставою (код або префікс*:вид через кому)", SettingValueType.Text,
            Domain.ExitKindMaps.DefaultBasisMap, MaxLength: 1000, Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.SensitiveDepths, "HR-метрики: глибини підрозділів для чутливих метрик (від кореня підприємства)", SettingValueType.IntList, "1,2", 1, 20,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.MaxCells, "HR-метрики: найбільша кількість клітинок розрізу", SettingValueType.Int, "300", 1, 5000),
        new(ReportsSettingKeys.CriticalFunctions, "Алерти: критичні функції (коди функцій посад через кому; порожньо — правило staffing-critical вимкнено)",
            SettingValueType.Text, "", MaxLength: 1000, Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.AlertStaffingMinPct, "Алерти: мінімальна укомплектованість критичної функції, %", SettingValueType.Int, "85", 1, 100),
        new(ReportsSettingKeys.AlertStaffingMinRate, "Алерти: найменша Σ ставок функції на підприємстві для staffing-critical", SettingValueType.Int, "5", 0, 100000),
        new(ReportsSettingKeys.AlertEarlyTurnoverPct, "Алерти: поріг ранньої плинності підприємства за 12 місяців, %", SettingValueType.Int, "5", 0, 100),
        new(ReportsSettingKeys.AlertTurnoverDeltaPp, "Алерти: на скільки п. п. плинність підрозділу вища за середню підприємства", SettingValueType.Int, "5", 0, 1000),
        new(ReportsSettingKeys.AlertTurnoverMinHeadcount, "Алерти: найменша середня чисельність підрозділу для turnover-above-avg", SettingValueType.Int, "10", 1, 100000),
        new(ReportsSettingKeys.AlertPayrollOverPct, "Алерти: на скільки % ФОП підрозділу за місяць вищий за бюджет, щоб сповістити (0 — будь-яке перевищення)", SettingValueType.Int, "0", 0, 1000,
            Permission: SettingDefinition.HrPolicyPermission),
        new(ReportsSettingKeys.AlertDepartmentDepth, "Алерти: скільки рівнів підрозділів перевіряти на високу плинність і перевищення ФОП (від кореня підприємства)", SettingValueType.Int, "2", 1, 20),
        new(ReportsSettingKeys.AlertDisabled, "Алерти: вимкнені правила (коди через кому)", SettingValueType.Text, "", MaxLength: 200),
        new(ReportsSettingKeys.AlertFixDays, "Алерти: строк реакції у вхідних, днів від першої появи", SettingValueType.Int, "14", 1, 365)
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<ReportsDbContext>(configuration, Schema);
        services.AddIntegrationEvents(typeof(HrSnapshotBuilt).Assembly);
        services.AddScoped<ReportsSettings>();
        services.AddScoped<SnapshotWriter>();
        services.AddScoped<SnapshotBuilder>();
        services.AddScoped<MetricSql>();
        services.AddScoped<MetricService>();
        services.AddScoped<MilitaryQuotaService>();
        services.AddScoped<IDepartmentTrendReader, DepartmentTrendReader>();
        services.AddScoped<IReportsJobs, ReportsJobs>();
        services.AddScoped<AlertEvaluator>();
        services.AddScoped<AlertAccess>();
        services.AddScoped<AlertLabels>();
        services.AddScoped<AlertService>();
        services.AddScoped<IMetricAlertDirectory, MetricAlertDirectory>();
        services.AddScoped<Hrm.Platform.Work.IPendingActionSource, ReportsAlertActionSource>();
        services.AddHandlersFrom(typeof(ReportsModule).Assembly);
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => ReportsEndpoints.Map(endpoints);
}
