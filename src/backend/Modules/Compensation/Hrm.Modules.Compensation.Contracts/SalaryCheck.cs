namespace Hrm.Modules.Compensation.Contracts;

/// <summary>Де новий оклад щодо зарплатного діапазону посади.</summary>
public static class SalaryRangePlaces
{
    public const string Within = "within";
    public const string Below = "below";
    public const string Above = "above";

    /// <summary>Діапазону для посади немає (не завантажено чи тогли вимкнено).</summary>
    public const string Unknown = "unknown";
}

/// <summary>Чи вміститься підвищення в бюджет ФОП підрозділу.</summary>
public static class SalaryBudgetPlaces
{
    public const string Within = "within";
    public const string Over = "over";

    /// <summary>Немає бюджету чи нарахувань, невідомий поточний оклад або підрозділ замалий, щоб показувати його ФОП.</summary>
    public const string Unknown = "unknown";
}

/// <summary>
/// Результат перевірки нового окладу (ADR-0033): лише коди, без меж діапазону, сум бюджету й поточного окладу. <see cref="BudgetMonth"/> — місяць, за яким
/// перевірено бюджет; <see cref="BudgetTestData"/> — цифри цього місяця вигадані (заглушка), рішення на них не спирається.
/// </summary>
public sealed record SalaryCheckResult(string Range, string Budget, DateOnly? BudgetMonth, bool BudgetTestData);

/// <summary>
/// Перевірка нового окладу для запиту на зміну окладу (єдиний споживач — HR Admin, ADR-0033). Прав не перевіряє: показувати результат можна лише тому, хто
/// бачить сам новий оклад, і ніколи — ініціатору запиту, бо серією запитів він міг би вгадати межі діапазону.
/// </summary>
public interface ISalaryCheck
{
    /// <summary><paramref name="newSalary"/> — оклад за повну ставку; <paramref name="effectiveOn"/> — дата зміни (діапазон беремо чинний на неї).</summary>
    Task<SalaryCheckResult> Check(Guid employmentId, decimal newSalary, DateOnly effectiveOn, CancellationToken ct = default);
}
