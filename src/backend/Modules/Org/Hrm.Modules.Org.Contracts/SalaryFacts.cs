using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Contracts.Salary;

// ---- Оклади для знімків Compensation (ADR-0021, TDD hr-metrics-payroll, «Оклади»). Цей контракт дозволено лише модулю Compensation (архітектурний тест):
// ---- поіменні суми не мають потрапити в інші модулі. Прав не перевіряє: викликач — нічна джоба знімка окладів.

/// <summary>
/// Трудові відносини, активні на дату, з окладом за повну ставку: <see cref="SalaryFullRate"/> = оклад відносин, а якщо його немає — оклад штатної одиниці
/// (Q-155); null — оклад невідомий. Підрозділ, посада й підприємство — за поточною прив'язкою штатної одиниці. Без ПІБ.
/// </summary>
public sealed record SalaryFact(
    Guid EmploymentId, Guid PersonId, Guid DepartmentId, Guid EnterpriseId, Guid PositionId, decimal Fte, [property: Sensitive] decimal? SalaryFullRate)
{
    // Автоматичний ToString запису надрукував би оклад.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("EmploymentId = ").Append(EmploymentId);
        return true;
    }
}

public interface ISalaryFacts
{
    /// <summary>
    /// Відносини, активні на <paramref name="asOf"/> (початок не пізніше, кінця немає або не раніше), сторінками до <paramref name="take"/> записів за id відносин
    /// після <paramref name="afterEmploymentId"/>.
    /// </summary>
    Task<IReadOnlyList<SalaryFact>> List(DateOnly asOf, Guid? afterEmploymentId, int take, CancellationToken ct = default);
}
