using System.Text.Json;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Розрахунок за рік: оклад останнього місяця, сума окладів за місяці, враховані місяці, навчання. Null — даних немає.</summary>
public sealed record RewardFigures([property: Sensitive] decimal? MonthlySalary, [property: Sensitive] decimal? SalaryTotal, int Months, int? Courses, int? LearningMinutes)
{
    /// <summary>Премії, страхування й пільги за рік (файл C&amp;B, Q-365); порожньо — даних немає.</summary>
    [Sensitive] public IReadOnlyList<RewardPart> Parts { get; init; } = [];

    // Автоматичний ToString запису надрукував би суми.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Months = ").Append(Months);
        return true;
    }
}

public static class RewardRules
{
    /// <summary>
    /// Оклад × ставка за кожен місяць року зі знімка. Місяці довгої відсутності й місяці без окладу не рахуються. Це не виплачена сума: відпусток, лікарняних,
    /// премій і неповних місяців знімок не знає.
    /// </summary>
    public static RewardFigures Year(IEnumerable<SalaryMonth> months, int? courses, int? learningMinutes)
    {
        var paid = months.Where(m => !m.LongAbsent && m.SalaryFullRate is not null).OrderBy(m => m.Month).Select(m => Math.Round(m.SalaryFullRate!.Value * m.Fte, 2)).ToList();
        return new RewardFigures(paid.Count == 0 ? null : paid[^1], paid.Count == 0 ? null : paid.Sum(), paid.Count, courses, learningMinutes);
    }
}

/// <summary>
/// Надіслана працівнику «Ваша загальна винагорода» (БВ-10): знімок цифр на момент надсилання, по одному на трудові відносини й рік. Повторне надсилання
/// замінює цифри й знову робить повідомлення непереглянутим.
/// </summary>
public sealed class RewardStatement : Entity
{
    public Guid EmploymentId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public int Year { get; private set; }
    [Sensitive] public decimal? MonthlySalary { get; private set; }
    [Sensitive] public decimal? SalaryTotal { get; private set; }
    public int Months { get; private set; }
    public int? Courses { get; private set; }
    public int? LearningMinutes { get; private set; }
    /// <summary>jsonb: масив <c>{article, name, amount}</c> на момент надсилання.</summary>
    [Sensitive] public string Parts { get; private set; } = "[]";

    public int Version { get; private set; }
    public DateTimeOffset SentAt { get; private set; }
    public Guid SentBy { get; private set; }
    public DateTimeOffset? OpenedAt { get; private set; }

    private RewardStatement() { }

    public RewardStatement(Guid employmentId, Guid personId, int year)
    {
        EmploymentId = employmentId;
        PersonId = personId;
        Year = year;
    }

    public RewardFigures Figures => new(MonthlySalary, SalaryTotal, Months, Courses, LearningMinutes)
    {
        Parts = JsonSerializer.Deserialize<List<RewardPart>>(Parts, JsonSerializerOptions.Web) ?? []
    };

    public void Send(RewardFigures figures, Guid departmentId, Guid by, DateTimeOffset now)
    {
        if (figures.Months == 0) throw new AppException("reward_no_salary", "За цей рік немає окладу, тому надсилати нічого.", 422);
        (MonthlySalary, SalaryTotal, Months, Courses, LearningMinutes) = (figures.MonthlySalary, figures.SalaryTotal, figures.Months, figures.Courses, figures.LearningMinutes);
        Parts = JsonSerializer.Serialize(figures.Parts, JsonSerializerOptions.Web);
        DepartmentId = departmentId;
        Version++;
        SentAt = now;
        SentBy = by;
        OpenedAt = null;
        Raise(new RewardStatementSent(Id, PersonId, Year, Version));
    }

    public void Open(DateTimeOffset now) => OpenedAt ??= now;
}
