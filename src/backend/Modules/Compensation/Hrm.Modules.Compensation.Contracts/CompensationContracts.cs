namespace Hrm.Modules.Compensation.Contracts;

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;

public static class CompensationFeatureKeys
{
    /// <summary>Модуль Compensation: ендпоінти <c>/api/v1/compensation</c>, джоба <c>comp-salary-snapshot</c>.</summary>
    public const string Module = "comp";

    /// <summary>Зарплатні діапазони, знімок і статистика окладів, список «нижче діапазону», сигнали для алертів Reports.</summary>
    public const string Salary = "comp.salary";
}

public static class CompensationPermissionCodes
{
    /// <summary>Імпорт зарплатних діапазонів (повна заміна діапазонів джерела) і журнал імпортів: область «все» або «підприємство».</summary>
    public const string Import = "comp.import";

    /// <summary>Статистика окладів посада × підприємство з приховуванням малих груп: область «все» або «підприємство».</summary>
    public const string SalaryStats = "comp.salary.stats";

    /// <summary>Поіменні оклади нижче мінімуму діапазону й самі діапазони: область підрозділу, кожен перегляд — у журнал доступу.</summary>
    public const string SalaryRead = "comp.salary.read";
}

/// <summary>Кількість окладів нижче мінімуму діапазону в підрозділі за місяць: лише id і лічильник, без сум і осіб.</summary>
public sealed record BelowRangeCount(Guid DepartmentId, Guid EnterpriseId, int Count);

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
}
