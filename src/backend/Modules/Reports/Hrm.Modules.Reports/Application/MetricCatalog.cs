using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Infrastructure;

namespace Hrm.Modules.Reports.Application;

/// <summary>Опис метрики: дозвіл, складові, дозволені розрізи й фільтри, база рядків знімка.</summary>
internal sealed record MetricDef(
    string Code, string Title, string Formula, string Permission, IReadOnlyList<string> Components, IReadOnlyList<string> Cuts, IReadOnlyList<string> Filters,
    bool Sensitive, MetricBase Base);

public static class HrMetricErrors
{
    public const string Unknown = "hr_metric_unknown";
    public const string CutInvalid = "hr_metric_cut_invalid";
    public const string FilterNotAllowed = "hr_metric_filter_not_allowed";
    public const string PeriodInvalid = "hr_metric_period_invalid";
    public const string Forbidden = "hr_metric_forbidden";
    public const string TooManyCells = "hr_metric_too_many_cells";
    public const string DepartmentNotFound = "hr_metric_department_not_found";
    public const string EnterpriseNotFound = "hr_metric_enterprise_not_found";
    public const string QuotaInvalid = "hr_military_quota_invalid";
    public const string SnapshotMonthInvalid = "hr_snapshot_month_invalid";
    public const string SnapshotRunning = "hr_snapshot_running";
    public const string SnapshotReasonRequired = "hr_snapshot_reason_required";
}

/// <summary>Каталог метрик PR 1 (TDD «Визначення метрик»). Порядок — порядок плиток прототипу.</summary>
internal static class MetricCatalog
{
    public static readonly IReadOnlyList<string> Periods = ["month", "quarter", "year"];
    public static readonly IReadOnlyList<string> AllCuts = ["none", "segment", "enterprise", "function", "department", "position", "category", "employment_type"];
    public static readonly IReadOnlyList<string> SensitiveCuts = ["none", "enterprise", "department"];
    public static readonly IReadOnlyList<string> AllFilters = ["departmentId", "enterpriseId", "segment", "function", "positionId", "category", "employmentType"];
    public static readonly IReadOnlyList<string> TurnoverKinds = ["voluntary", "involuntary", "unknown"];
    public static readonly IReadOnlyList<string> MilitaryComponents = ["liable", "reserved", "reserved_ending_60", "mobilized", "demobilized_active", "deferred"];

    /// <summary>Похідні від лічильників: приховані, якщо приховано військовозобов'язаних або заброньованих (інакше обчислюються одне з одного).</summary>
    public static readonly IReadOnlyList<string> MilitaryQuotaComponents = ["quota_used", "quota_left", "quota_pct"];

    public static readonly IReadOnlyList<MetricDef> All =
    [
        new("headcount", "Чисельність", "Різні особи з активними відносинами в клітинці на кінець періоду (поточний місяць — на сьогодні).",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("fte", "FTE", "Сума ставок (FTE) активних на кінець періоду відносин клітинки.",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("headcount_avg", "Середня чисельність", "Сума днів активності осіб (дні особи об'єднуються) / днів періоду до кінця періоду. Не статистична ССЧ.",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("staffing_rate", "Укомплектованість, %", "Σ зайнятих ставок / Σ ставок штатного розпису × 100 на кінець періоду; план 0 — null; для типу зайнятості — null. " +
                                                        "vacant — незаповнені ставки, over_plan — FTE понад ставку разом із заміщеннями.",
            ReportsPermissionCodes.MetricsRead, ["value", "planned", "filled", "vacant", "vacant_share", "over_plan"], AllCuts, AllFilters, false, MetricBase.Staffing),
        new("staffing_deficit", "Постійне недоукомплектування",
            "Місяців з укомплектованістю нижче порога (reports.alert.staffing-min-pct) за 12 місяців до кінця періоду; streak — поспіль на кінець періоду.",
            ReportsPermissionCodes.MetricsRead, ["months_below", "streak"], ["none", "segment", "enterprise", "function", "department", "position", "category"],
            ["departmentId", "enterpriseId", "segment", "function", "positionId", "category"], false, MetricBase.Staffing),
        new("vacancies", "Вакансії", "Відкриті на кінець періоду: кількість, ставок до закриття, середній вік (дні), з віком ≥ 60 і ≥ 90 днів.",
            ReportsPermissionCodes.MetricsRead, ["open", "openings", "avg_age_days", "over_60", "over_90"], ["none", "segment", "enterprise", "department"],
            ["departmentId", "enterpriseId", "segment"], false, MetricBase.Vacancy),
        new("turnover", "Плинність, %", "Звільнення періоду (різні пари особа × день, без переведень) / середня чисельність × 100. Види — з дозволом reports.metrics.exits " +
                                         "і лише в межах обмежень чутливих метрик.",
            ReportsPermissionCodes.MetricsRead, ["total", "exits", "avg_headcount", "voluntary", "involuntary", "unknown"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("early_turnover", "Рання плинність, %", "Частка осіб зі справжнім прийомом у [A − E − 12 міс, A − E], що вибули не пізніше E днів від прийому (клітинка — відносин прийому). " +
                                                      "rate_long — те саме з довшим вікном (reports.early-leave-days-long).",
            ReportsPermissionCodes.MetricsExits, ["rate", "rate_long"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("exit_reasons", "Причини звільнення", "Звільнення періоду за кодом причини справи Onboarding (невідома причина не показується) і частка звільнень з відомою причиною, %.",
            ReportsPermissionCodes.MetricsExits, ["known_share", "exits"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("tenure", "Стаж звільнених, років", "Середній час від найранішого прийому особи до дня звільнення, за звільненими періоду.",
            ReportsPermissionCodes.MetricsExits, ["leavers_years"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("absence", "Відсутності", "rate — Σ днів відсутності / Σ днів активності × 100; long — особи з довгою відсутністю (≥ порогу днів) або декретом на кінець періоду.",
            ReportsPermissionCodes.MetricsAbsence, ["rate", "long"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("absent_rates", "Ставки у тривалій відсутності", "FTE людей у тривалій відсутності чи декреті на кінець періоду.",
            ReportsPermissionCodes.MetricsAbsence, ["held"], SensitiveCuts, ["departmentId"], true, MetricBase.Staffing),
        new("overtime", "Понаднормові", "sum — сума годин понад норму з табеля; avg — ця сума / кількість пар «особа × місяць» у табелі. Приховано, якщо в табелі чи з понаднормовими менше людей за поріг.",
            ReportsPermissionCodes.MetricsAbsence, ["avg", "sum"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("military", "Військовий облік", "Лічильники підприємства на кінець періоду: військовозобов'язані, заброньовані, бронь закінчується ≤ 60 днів, мобілізовані, " +
                                             "демобілізовані й працюють, з чинною відстрочкою (без підстави). Лише рівень підприємства; 1…(поріг − 1) не показується. quota_used — заброньовані / військовозобов'язані × 100; " +
                                             "quota_left — вільні місця за квотою: своєю в підприємства або спільною (reports.military-quota-pct); quota_pct — цей відсоток, якщо він один на всю клітинку.",
            ReportsPermissionCodes.MetricsMilitary, [.. MilitaryComponents, .. MilitaryQuotaComponents], ["none", "segment", "enterprise"], ["enterpriseId", "segment"], true, MetricBase.Employment)
    ];

    public static MetricDef? Find(string? code) => All.FirstOrDefault(m => m.Code == code);

    public static readonly IReadOnlyDictionary<string, string> EmploymentTypeLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["main"] = "Основне місце роботи",
        ["internal_part_time"] = "Внутрішнє сумісництво",
        ["external_part_time"] = "Зовнішнє сумісництво",
        ["seasonal"] = "Сезонна робота",
        ["other"] = "Інше",
        ["unknown"] = "Не вказано"
    };
}
