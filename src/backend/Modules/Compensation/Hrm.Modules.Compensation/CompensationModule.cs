using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Endpoints;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;

namespace Hrm.Modules.Compensation;

/// <summary>
/// Компенсації (схема <c>comp</c>, ADR-0021), зріз 2 HR Admin, PR 2 «Оклади й алерти»: зарплатні діапазони через порт <c>ISalaryRangeSource</c> (адаптер
/// <c>file</c> — завантаження C&amp;B, <c>stub</c> — лише Local, CI, Testing), щомісячний знімок окладів з Org (<c>ISalaryFacts</c> дозволено лише тут),
/// статистика окладів посада × підприємство для C&amp;B, поіменний список «нижче діапазону» з журналом доступу, лічильники для алертів Reports.
/// Контроль ФОП (БВ-9, TDD payroll-control): порт <c>IPayrollSource</c>, відхилення бюджет/факт, місячний звіт з AI-аналізом (AiTasks).
/// Назовні — лише агрегати й коди без сум (перевірка нового окладу для HR Admin — ADR-0033).
/// </summary>
public sealed class CompensationModule : ModuleBase
{
    public static readonly FeatureDefinition ModuleFeature = new(
        CompensationFeatureKeys.Module, "—", "Компенсації",
        "Вмикає модуль: ендпоінти /api/v1/compensation, джобу comp-salary-snapshot. Вимкнено — ендпоінти 404, знімок окладів не будується (ретенція працює завжди).");

    public static readonly FeatureDefinition SalaryFeature = new(
        CompensationFeatureKeys.Salary, "—", "Зарплатні діапазони й оклади",
        "Вмикає імпорт діапазонів C&B, знімок окладів, статистику окладів, список «нижче діапазону» й сигнали для алерту below-salary-range. Потребує comp. " +
        "Вимкнено — ендпоінти 404, сигналів немає.");

    public static readonly FeatureDefinition PayrollFeature = new(
        CompensationFeatureKeys.Payroll, "БВ-9", "Контроль ФОП",
        "Вмикає завантаження бюджету ФОП і зведених нарахувань, сторінку «Контроль ФОП», місячний звіт, джобу comp-payroll-report і сигнал для алерту " +
        "payroll-over-budget. Потребує comp; чинники штату й підвищень — ще й comp.salary (знімок окладів). Вимкнено — ендпоінти 404, звіти не будуються.");

    public static readonly FeatureDefinition PayrollAiFeature = new(
        CompensationFeatureKeys.PayrollAi, "БВ-9", "AI-аналіз ФОП",
        "Вмикає AI-задачу compensation.payroll-analysis: агент отримує лише агреговані суми груп від порогу, без ПІБ і окладів. Потребує comp.payroll і ai.tasks. " +
        "Вимкнено — висновок звіту пише C&B.");

    public static readonly FeatureDefinition RewardsFeature = new(
        CompensationFeatureKeys.Rewards, "БВ-10", "Ваша загальна винагорода",
        "Щорічне повідомлення працівнику: C&B переглядає й надсилає, працівник бачить своє на сторінці «Моя винагорода». Потребує comp і comp.salary. " +
        "Вимкнено, поки дані про оклади тестові, а тексти не погодив HR (Q-365).");

    public override string Name => "Compensation";
    public override string Schema => "comp";
    public override Type DbContextType => typeof(CompensationDbContext);

    public override IReadOnlyList<FeatureDefinition> Features => [ModuleFeature, SalaryFeature, PayrollFeature, PayrollAiFeature, RewardsFeature];

    public override IReadOnlyList<Permission> Permissions =>
    [
        new(CompensationPermissionCodes.Import, "Компенсації: імпорт зарплатних діапазонів (повна заміна) і журнал імпортів (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.SalaryStats, "Компенсації: статистика окладів посада × підприємство з приховуванням малих груп (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.SalaryRead, "Компенсації: діапазони й поіменний список окладів нижче мінімуму (кожен перегляд — у журнал доступу)"),
        new(CompensationPermissionCodes.PayrollImport, "Компенсації: завантаження бюджету ФОП і зведених нарахувань, журнал завантажень (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.PayrollRead, "Компенсації: контроль ФОП і опубліковані місячні звіти з приховуванням малих груп (область «все» або «підприємство»)"),
        new(CompensationPermissionCodes.PayrollReview, "Компенсації: місячний звіт ФОП — чернетки, AI-аналіз, висновок і публікація (область «все» або «підприємство»)")
    ];

    public override IReadOnlyList<SettingDefinition> Settings =>
    [
        new(CompSettingKeys.DeleteMaxPercent, "Компенсації: найбільша частка чинних діапазонів (%), яку імпорт прибирає без підтвердження", SettingValueType.Int,
            CompSettingKeys.DefaultDeleteMaxPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, 100)
    ];

    public override void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddHrmDbContext<CompensationDbContext>(configuration, Schema);
        services.AddScoped<CompSettings>();
        services.AddScoped<CompAccess>();
        services.AddScoped<CompBulkWriter>();
        services.AddScoped<SalaryRangeImporter>();
        services.AddScoped<CompensationQueries>();
        services.AddScoped<ICompensationJobs, CompensationJobs>();
        services.AddScoped<ICompensationSignals, CompensationSignals>();
        // Заглушка реєструється лише за конфігурацією stub, а CompensationAdapterStartupCheck не дає запуститися з нею поза Local/CI/Testing.
        if (CompSourceSettings.Adapter(configuration) == CompAdapters.Stub) {
            services.AddScoped<ISalaryRangeSource, StubSalaryRangeSource>();
            services.AddScoped<IPayrollSource, StubPayrollSource>();
        }
        services.AddScoped<PayrollImporter>();
        services.AddScoped<PayrollReader>();
        services.AddScoped<PayrollControlQueries>();
        services.AddScoped<ISalaryCheck, SalaryCheck>();
        services.AddScoped<Rewards>();
        services.AddScoped<RewardImports>();
        services.AddScoped<PayrollReportBuilder>();
        services.AddScoped<PayrollReportService>();
        services.AddScoped<IAiTaskType, PayrollAnalysisTaskType>();
        services.AddHandlersFrom(typeof(CompensationModule).Assembly);
        services.AddHostedService<CompensationAdapterStartupCheck>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints) => CompensationEndpoints.Map(endpoints);
}
