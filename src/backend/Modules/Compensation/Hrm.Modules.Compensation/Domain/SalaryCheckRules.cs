using Hrm.Modules.Compensation.Contracts;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Правила перевірки нового окладу (БВ-3): межі діапазону включно; бюджет — факт місяця плюс різниця окладів на ставку.</summary>
public static class SalaryCheckRules
{
    public static string Range(decimal salary, decimal min, decimal max) =>
        salary < min ? SalaryRangePlaces.Below : salary > max ? SalaryRangePlaces.Above : SalaryRangePlaces.Within;

    /// <summary>Без бюджету (або нульового), факту чи поточного окладу відповіді немає: краще «невідомо», ніж хибне «вміщується».</summary>
    public static string Budget(decimal? budget, decimal? fact, decimal? current, decimal salary, decimal fte)
    {
        if (budget is not > 0 || fact is null || current is null || fte <= 0) return SalaryBudgetPlaces.Unknown;
        return fact.Value + (salary - current.Value) * fte > budget.Value ? SalaryBudgetPlaces.Over : SalaryBudgetPlaces.Within;
    }
}
