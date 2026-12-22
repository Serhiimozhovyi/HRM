using Hrm.Platform.Messaging;

namespace Hrm.Modules.Reports.Contracts;

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;

public static class ReportsFeatureKeys
{
    /// <summary>Модуль Reports: ендпоінти <c>/api/v1/reports</c>, джоби <c>reports-*</c>.</summary>
    public const string Module = "reports";

    /// <summary>Знімки й API HR-метрик.</summary>
    public const string HrMetrics = "reports.hr-metrics";

    /// <summary>Військові лічильники за підприємствами (лише разом з <c>hr-military</c>).</summary>
    public const string Military = "reports.military";

    /// <summary>Алерти HR-метрик (PR 2): нічна оцінка правил, вхідні й повідомлення в застосунку.</summary>
    public const string Alerts = "reports.alerts";
}

public static class ReportsPermissionCodes
{
    /// <summary>Нечутливі метрики (чисельність, FTE, укомплектованість, вакансії, загальна плинність) в області підрозділу.</summary>
    public const string MetricsRead = "reports.metrics.read";

    /// <summary>Види плинності, причини звільнення й рання плинність.</summary>
    public const string MetricsExits = "reports.metrics.exits";

    /// <summary>Відсутності: загальний рівень і довгі відсутності.</summary>
    public const string MetricsAbsence = "reports.metrics.absence";

    /// <summary>Військові лічильники рівня підприємства (лише область «все» або «підприємство»).</summary>
    public const string MetricsMilitary = "reports.metrics.military";

    /// <summary>Журнал знімків і ручна перебудова місяця (лише область «все»).</summary>
    public const string SnapshotManage = "reports.snapshot.manage";

    /// <summary>Алерти метрик (крім окладів): підрозділу — в області підрозділу, підприємства — лише з областю «все» чи «підприємство».</summary>
    public const string AlertRead = "reports.alert.read";

    /// <summary>«Узято до відома» для алертів, які користувач бачить за <see cref="AlertRead"/>.</summary>
    public const string AlertHandle = "reports.alert.handle";

    /// <summary>Алерти оплати <c>below-salary-range</c> і <c>payroll-over-budget</c>: перегляд і «узято до відома» (лише кількість чи відсоток, без сум і осіб).</summary>
    public const string AlertPay = "reports.alert.pay";
}

/// <summary>Коди правил алертів HR-метрик.</summary>
public static class HrMetricAlertCodes
{
    /// <summary>Укомплектованість критичної функції на підприємстві нижче порогу.</summary>
    public const string StaffingCritical = "staffing-critical";

    /// <summary>Рання плинність підприємства за 12 місяців вище порогу.</summary>
    public const string EarlyTurnover = "early-turnover";

    /// <summary>Плинність підрозділу за 12 місяців вища за середню підприємства.</summary>
    public const string TurnoverAboveAverage = "turnover-above-avg";

    /// <summary>У підрозділі є оклади нижче мінімуму діапазону (кількість, без сум).</summary>
    public const string BelowSalaryRange = "below-salary-range";

    /// <summary>Нарахування підрозділу за останній місяць з даними ФОП вищі за бюджет (відсоток, без сум).</summary>
    public const string PayrollOverBudget = "payroll-over-budget";

    public static readonly IReadOnlyList<string> All = [StaffingCritical, EarlyTurnover, TurnoverAboveAverage, BelowSalaryRange, PayrollOverBudget];

    /// <summary>Алерт про оплату: дозвіл <see cref="ReportsPermissionCodes.AlertPay"/> разом із дозволом Compensation на самі дані.</summary>
    public static bool IsPay(string code) => code is BelowSalaryRange or PayrollOverBudget;

    /// <summary>Алерт рівня підприємства (адресати — область «все» чи «підприємство»), інакше — рівня підрозділу.</summary>
    public static bool IsEnterpriseLevel(string code) => code is StaffingCritical or EarlyTurnover;

    /// <summary>Дозвіл перегляду алерту.</summary>
    public static string ReadPermission(string code) => IsPay(code) ? ReportsPermissionCodes.AlertPay : ReportsPermissionCodes.AlertRead;

    /// <summary>Дозвіл «узято до відома».</summary>
    public static string HandlePermission(string code) => IsPay(code) ? ReportsPermissionCodes.AlertPay : ReportsPermissionCodes.AlertHandle;
}

/// <summary>Алерт відкрито вперше (умова з'явилась). Лише id і коди: тексти й адресатів дає <see cref="IMetricAlertDirectory"/>.</summary>
[IntegrationEvent("reports.alert-opened")]
public sealed record HrMetricAlertOpened(Guid AlertId, string Code, Guid EnterpriseId, Guid? DepartmentId) : IIntegrationEvent;

/// <summary>Алерт закрито (умова зникла чи правило вимкнено): Notifications прибирає непрочитані повідомлення.</summary>
[IntegrationEvent("reports.alert-closed")]
public sealed record HrMetricAlertClosed(Guid AlertId) : IIntegrationEvent;

/// <summary>
/// Дані алерту для повідомлення: назви підприємства й підрозділу, код функції, числа (відсотки чи кількість), місяць, посилання. Без ПІБ і сум.
/// <see cref="Permission"/> — дозвіл адресатів: для алерту підприємства — область «все» чи «підприємство» (<c>FindUsersByPermissionForEnterprise</c>),
/// для алерту підрозділу — область, що охоплює <see cref="DepartmentId"/>.
/// </summary>
public sealed record HrMetricAlertNotice(
    Guid Id, string Code, string Status, string Permission, Guid EnterpriseId, string EnterpriseName, Guid? DepartmentId, string? DepartmentName,
    string? Function, decimal Value, decimal Threshold, DateOnly Month, string Link)
{
    /// <summary>
    /// Додаткові дозволи адресата з тією самою областю, що й <see cref="Permission"/> (усі обов'язкові): алерт окладів отримує лише той, хто бачить і
    /// поіменні оклади підрозділу (<c>comp.salary.read</c>).
    /// </summary>
    public IReadOnlyList<string> AlsoRequired { get; init; } = [];

    /// <summary>Додаткові дозволи з областю «все» чи «підприємство» цього підприємства: алерт ФОП отримує лише той, хто бачить контроль ФОП (<c>comp.payroll.read</c>).</summary>
    public IReadOnlyList<string> AlsoRequiredForEnterprise { get; init; } = [];
}

/// <summary>Довідник алертів для Notifications. Прав не перевіряє (викликач — обробник події).</summary>
public interface IMetricAlertDirectory
{
    Task<HrMetricAlertNotice?> Get(Guid alertId, CancellationToken ct = default);
}

/// <summary>
/// Динаміка одного підрозділу за його власними ставками й працівниками (без підпорядкованих). <see cref="StaffingMonths"/> — місяців, де є план;
/// <see cref="MonthsBelow"/> — з них з укомплектованістю нижче порога; <see cref="Streak"/> — поспіль на кінець вікна.
/// <see cref="ExitsRecent"/> — звільнення останніх місяців вікна.
/// </summary>
public sealed record DepartmentTrend(
    Guid DepartmentId, int StaffingMonths, int MonthsBelow, int Streak, int Exits, int ExitsRecent, decimal AverageHeadcount);

/// <summary>
/// <see cref="Months"/> — скільки місяців вікна (до 12) мають знімок; <see cref="ApproximateMonths"/> — з них побудовані за поточним штатним розписом;
/// <see cref="LastMonth"/> — останній місяць зі знімком (null — знімків немає).
/// </summary>
public sealed record DepartmentTrends(
    DateOnly? LastMonth, int Months, int ApproximateMonths, int StaffingMinPct, IReadOnlyList<DepartmentTrend> Items);

/// <summary>
/// Динаміка підрозділів за знімками для кабінету керівника. Прав не перевіряє: викликач передає підрозділи області <c>reports.metrics.read</c>.
/// Лише нечутливі метрики (укомплектованість, загальна плинність), без видів і причин звільнення. Малі групи приховує викликач.
/// </summary>
public interface IDepartmentTrendReader
{
    /// <summary>null — модуль чи знімки вимкнено.</summary>
    Task<DepartmentTrends?> Read(IReadOnlyCollection<Guid> departmentIds, int recentMonths, CancellationToken ct = default);
}

/// <summary>Знімки місяців перебудовано (перші числа місяців, записаних цим проходом). Слухає Reports (алерти, PR 2).</summary>
[IntegrationEvent("reports.snapshot-built")]
public sealed record HrSnapshotBuilt(IReadOnlyList<DateOnly> Months) : IIntegrationEvent;

/// <summary>Ручну перебудову місяця поставлено в чергу (рядок <c>snapshot_run</c> зі статусом <c>building</c>); обробляє сам Reports.</summary>
[IntegrationEvent("reports.snapshot-rebuild-requested")]
public sealed record HrSnapshotRebuildRequested(Guid RunId) : IIntegrationEvent;

/// <summary>Нічні джоби Reports (Worker). Тогли перевіряються на кожному тіку.</summary>
public interface IReportsJobs
{
    /// <summary>
    /// Нічний прохід <c>reports-snapshot</c>: відкриті місяці повністю, закриття, перерахунок датованих фактів закритих місяців, бекфіл. Повертає кількість
    /// записаних місяців; −1 — триває інша побудова (пропуск).
    /// </summary>
    Task<int> RunSnapshot(CancellationToken ct = default);

    /// <summary>Ретенція: місяці старші за <c>reports.snapshot-retention-months</c>, журнал побудов старший за 365 днів (крім останнього рядка місяця).</summary>
    Task<int> RunRetention(CancellationToken ct = default);

    /// <summary>
    /// Оцінка правил алертів над поточним місяцем (після нічного знімка; також на <c>reports.snapshot-built</c>). Тогли <c>reports</c>,
    /// <c>reports.hr-metrics</c>, <c>reports.alerts</c>. Повертає кількість змін (відкрито, оновлено, закрито).
    /// </summary>
    Task<int> RunAlerts(CancellationToken ct = default);
}
