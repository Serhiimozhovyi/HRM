namespace Hrm.Modules.Compensation.Contracts;

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;

public static class CompensationFeatureKeys
{
    /// <summary>Модуль Compensation: ендпоінти <c>/api/v1/compensation</c>, джоба <c>comp-salary-snapshot</c>.</summary>
    public const string Module = "comp";

    /// <summary>Зарплатні діапазони, знімок і статистика окладів, список «нижче діапазону», сигнали для алертів Reports.</summary>
    public const string Salary = "comp.salary";

    /// <summary>Контроль ФОП: бюджет, зведені нарахування, місячний звіт, сигнал «ФОП вище бюджету».</summary>
    public const string Payroll = "comp.payroll";

    /// <summary>AI-аналіз місячного звіту ФОП (тип задачі <c>compensation.payroll-analysis</c>).</summary>
    public const string PayrollAi = "comp.payroll-ai";

    /// <summary>«Ваша загальна винагорода» (БВ-10): перегляд і надсилання C&amp;B, сторінка працівника. Потребує <c>comp.salary</c>.</summary>
    public const string Rewards = "comp.rewards";
}

public static class CompensationPermissionCodes
{
    /// <summary>Імпорт зарплатних діапазонів (повна заміна діапазонів джерела) і журнал імпортів: область «все» або «підприємство».</summary>
    public const string Import = "comp.import";

    /// <summary>Статистика окладів посада × підприємство з приховуванням малих груп: область «все» або «підприємство».</summary>
    public const string SalaryStats = "comp.salary.stats";

    /// <summary>Поіменні оклади нижче мінімуму діапазону й самі діапазони: область підрозділу, кожен перегляд — у журнал доступу.</summary>
    public const string SalaryRead = "comp.salary.read";

    /// <summary>Завантаження бюджету ФОП і зведених нарахувань та їх журнал: область «все» або «підприємство».</summary>
    public const string PayrollImport = "comp.payroll.import";

    /// <summary>Контроль ФОП (бюджет, факт, чинники) і опубліковані звіти: область «все» або «підприємство».</summary>
    public const string PayrollRead = "comp.payroll.read";

    /// <summary>Місячний звіт ФОП: чернетки, запуск AI-аналізу, висновок і публікація (область «все» або «підприємство»).</summary>
    public const string PayrollReview = "comp.payroll.review";
}

/// <summary>Кількість окладів нижче мінімуму діапазону в підрозділі за місяць: лише id і лічильник, без сум і осіб.</summary>
public sealed record BelowRangeCount(Guid DepartmentId, Guid EnterpriseId, int Count);

/// <summary>
/// Підрозділ, де нарахування місяця перевищили бюджет: <see cref="OverPermille"/> — перевищення в десятих відсотка бюджету (52 = 5,2 %). Сум немає, підрозділи з
/// малою групою отримувачів не потрапляють.
/// </summary>
public sealed record PayrollOverBudget(Guid DepartmentId, Guid EnterpriseId, int OverPermille);

/// <summary>Перевищення останнього місяця з бюджетом і нарахуваннями; null-місяць — таких даних ще немає.</summary>
public sealed record PayrollOverBudgetResult(DateOnly? Month, IReadOnlyList<PayrollOverBudget> Items);

/// <summary>
/// Сигнали Compensation для інших модулів (ADR-0021: назовні лише агрегати). Прав не перевіряє: викликач — нічна джоба алертів Reports. Тогли
/// <c>comp</c> і <c>comp.salary</c> вимкнено — null.
/// </summary>
public interface ICompensationSignals
{
    /// <summary>
    /// Підрозділи з окладами нижче мінімуму діапазону в знімку місяця <paramref name="month"/> (перше число): лише ненульові. null — даних немає (місяць ще
    /// не побудовано чи тогли вимкнено): це не «умова зникла», викликач не закриває алертів.
    /// </summary>
    Task<IReadOnlyList<BelowRangeCount>?> BelowRangeCounts(DateOnly month, CancellationToken ct = default);

    /// <summary>
    /// Підрозділи рівня <paramref name="depth"/> (1 — верхній рівень підприємства), де ФОП останнього завершеного місяця з бюджетом і нарахуваннями вищий за
    /// бюджет. null — тогли <c>comp</c> чи <c>comp.payroll</c> вимкнено.
    /// </summary>
    Task<PayrollOverBudgetResult?> PayrollOverBudget(int depth, CancellationToken ct = default);
}

/// <summary>Нічні джоби Compensation (Worker). Тогли перевіряються на кожному тіку; ретенція працює завжди.</summary>
public interface ICompensationJobs
{
    /// <summary>
    /// Знімок окладів (<c>comp-salary-snapshot</c>): відкриті місяці з поточного Org, закриття в день <c>platform.analytics-month-close-day</c>, перерахунок
    /// <c>range_min</c> і <c>below_range</c> (місяця — у транзакції побудови, усіх збережених — набором після неї). Повертає кількість записаних місяців.
    /// </summary>
    Task<int> RunSalarySnapshot(CancellationToken ct = default);

    /// <summary>Ретенція: місяці старші за <c>comp.salary-retention-months</c>, замінені діапазони старші за той самий строк, журнал імпортів старший за 365 днів.</summary>
    Task<int> RunRetention(CancellationToken ct = default);

    /// <summary>
    /// Завантажує діапазони з адаптера-заглушки (<c>Compensation:Adapter=stub</c>, лише Local, CI, Testing): той самий шлях заміни, що й файл C&amp;B. Без
    /// заглушки — 0.
    /// </summary>
    Task<int> LoadStubRanges(CancellationToken ct = default);

    /// <summary>
    /// Завантажує вигадані бюджет і нарахування із заглушки за останні завершені місяці, якщо рядків ФОП ще немає. Без заглушки — 0. Повертає кількість рядків.
    /// </summary>
    Task<int> LoadStubPayroll(CancellationToken ct = default);

    /// <summary>
    /// Чернетки місячного звіту ФОП (<c>comp-payroll-report</c>) за останній місяць з бюджетом і нарахуваннями: для підприємств без звіту за цими даними; якщо
    /// AI-аналіз увімкнено — ставить задачу. Повертає кількість побудованих чернеток.
    /// </summary>
    Task<int> RunPayrollReports(CancellationToken ct = default);
}
