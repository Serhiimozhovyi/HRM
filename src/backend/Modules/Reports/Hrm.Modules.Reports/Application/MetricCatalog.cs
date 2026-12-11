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
    public static readonly IReadOnlyList<string> MilitaryComponents = ["liable", "reserved", "reserved_ending_60", "mobilized", "demobilized_active"];

    public static readonly IReadOnlyList<MetricDef> All =
    [
        new("headcount", "Чисельність", "Різні особи з активними відносинами в клітинці на кінець періоду (поточний місяць — на сьогодні).",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("fte", "FTE", "Сума ставок (FTE) активних на кінець періоду відносин клітинки.",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("headcount_avg", "Середня чисельність", "Сума днів активності осіб (дні особи об'єднуються) / днів періоду до кінця періоду. Не статистична ССЧ.",
            ReportsPermissionCodes.MetricsRead, ["value"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("staffing_rate", "Укомплектованість, %", "Σ зайнятих ставок / Σ ставок штатного розпису × 100 на кінець періоду; план 0 — null; для типу зайнятості — null.",
            ReportsPermissionCodes.MetricsRead, ["value", "planned", "filled"], AllCuts, AllFilters, false, MetricBase.Staffing),
        new("vacancies", "Вакансії", "Відкриті на кінець періоду: кількість, ставок до закриття, середній вік (дні), з віком ≥ 60 і ≥ 90 днів.",
            ReportsPermissionCodes.MetricsRead, ["open", "openings", "avg_age_days", "over_60", "over_90"], ["none", "segment", "enterprise", "department"],
            ["departmentId", "enterpriseId", "segment"], false, MetricBase.Vacancy),
        new("turnover", "Плинність, %", "Звільнення періоду (різні пари особа × день, без переведень) / середня чисельність × 100. Види — з дозволом reports.metrics.exits " +
                                         "і лише в межах обмежень чутливих метрик.",
            ReportsPermissionCodes.MetricsRead, ["total", "voluntary", "involuntary", "unknown"], AllCuts, AllFilters, false, MetricBase.Employment),
        new("early_turnover", "Рання плинність, %", "Частка осіб зі справжнім прийомом у [A − E − 12 міс, A − E], що вибули не пізніше E днів від прийому (клітинка — відносин прийому).",
            ReportsPermissionCodes.MetricsExits, ["rate"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("exit_reasons", "Причини звільнення", "Звільнення періоду за кодом причини справи Onboarding (невідома причина не показується) і частка звільнень з відомою причиною, %.",
            ReportsPermissionCodes.MetricsExits, ["known_share"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("absence", "Відсутності", "rate — Σ днів відсутності / Σ днів активності × 100; long — особи з довгою відсутністю (≥ порогу днів) або декретом на кінець періоду.",
            ReportsPermissionCodes.MetricsAbsence, ["rate", "long"], SensitiveCuts, ["departmentId"], true, MetricBase.Employment),
        new("military", "Військовий облік", "Лічильники підприємства на кінець періоду: військовозобов'язані, заброньовані, бронь закінчується ≤ 60 днів, мобілізовані, " +
                                             "демобілізовані й працюють. Лише рівень підприємства; 1…(поріг − 1) не показується.",
            ReportsPermissionCodes.MetricsMilitary, MilitaryComponents, ["none", "segment", "enterprise"], ["enterpriseId", "segment"], true, MetricBase.Employment)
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
