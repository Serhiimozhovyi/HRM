using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Вид рядка ФОП: бюджет (план місяця) або нарахування (факт місяця).</summary>
public static class PayrollKinds
{
    public const string Budget = "budget";
    public const string Accrual = "accrual";
}

/// <summary>Статті ФОП («припущення — підтвердити», Q-157): коди видів нарахувань 1С зводить до них адаптер або C&amp;B у файлі.</summary>
public static class PayrollArticles
{
    public const string Salary = "salary";
    public const string Bonus = "bonus";
    public const string Allowance = "allowance";
    public const string Overtime = "overtime";
    public const string Vacation = "vacation";
    public const string Sick = "sick";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Salary, Bonus, Allowance, Overtime, Vacation, Sick, Other];
}

/// <summary>
/// Рядок бюджету чи зведених нарахувань (ADR-0021): місяць × підрозділ × посада × стаття. Поіменних нарахувань немає: <see cref="People"/> — лише кількість
/// отримувачів, для приховування малих груп. Пишеться пакетом (<c>CompBulkWriter</c>), у журнал змін не потрапляє; факт заміни — в <see cref="PayrollImport"/>.
/// </summary>
public sealed class PayrollLine
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string Kind { get; init; } = "";
    public DateOnly Month { get; init; }
    public Guid EnterpriseId { get; init; }
    public Guid DepartmentId { get; init; }

    /// <summary>Посада; null — рядок на підрозділ загалом.</summary>
    public Guid? PositionId { get; init; }

    public string Article { get; init; } = "";
    [Sensitive] public decimal Amount { get; init; }

    /// <summary>Планова кількість ставок: лише бюджет, стаття <c>salary</c>.</summary>
    public decimal? Rate { get; init; }

    /// <summary>Кількість різних отримувачів: лише нарахування.</summary>
    public int? People { get; init; }

    public Guid ImportId { get; init; }
}

/// <summary>Журнал завантажень бюджету й нарахувань: місяці, підприємства, лічильники, коди помилок — без сум.</summary>
public sealed class PayrollImport : Entity
{
    public string Adapter { get; private set; } = "";
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }

    /// <summary>false — пробний запуск або файл з помилками: рядки не змінено.</summary>
    public bool Applied { get; private set; }

    public DateOnly[] Months { get; private set; } = [];
    public Guid[] EnterpriseIds { get; private set; } = [];

    /// <summary>Завантажував користувач з областю «підприємство» (його імпорт видно й іншим з тією самою областю); інакше — область «все» чи система.</summary>
    public bool Limited { get; private set; }

    public int BudgetRows { get; private set; }
    public int AccrualRows { get; private set; }
    public int Replaced { get; private set; }
    public int Rejected { get; private set; }

    /// <summary>jsonb: масив <c>{sheet, row, extRef, code}</c>.</summary>
    public string Errors { get; private set; } = "[]";

    private PayrollImport() { }

    public PayrollImport(
        Guid id, string adapter, string source, DateTimeOffset startedAt, Guid? byUserId, bool dryRun, bool applied, DateOnly[] months, Guid[] enterpriseIds, bool limited,
        int budgetRows, int accrualRows, int replaced, int rejected, string errors)
    {
        Id = id;
        Adapter = adapter;
        Source = source;
        StartedAt = startedAt;
        ByUserId = byUserId;
        DryRun = dryRun;
        Applied = applied;
        Months = months;
        EnterpriseIds = enterpriseIds;
        Limited = limited;
        BudgetRows = budgetRows;
        AccrualRows = accrualRows;
        Replaced = replaced;
        Rejected = rejected;
        Errors = errors;
    }
}

public static class PayrollReportStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
}

public static class PayrollAnalysisStatuses
{
    /// <summary>Аналізу не просили (AI вимкнено): C&amp;B пише висновок сам.</summary>
    public const string None = "none";
    public const string Queued = "queued";
    public const string Completed = "completed";
    public const string Failed = "failed";
}

/// <summary>
/// Місячний звіт контролю ФОП підприємства (БВ-9): заморожені цифри з уже прихованими малими групами, AI-аналіз і висновок C&amp;B. Чернетку бачить лише C&amp;B;
/// після публікації звіт не змінюється, нові дані місяця — нова чернетка. Активна чернетка на (місяць, підприємство) — одна.
/// </summary>
public sealed class PayrollReport : Entity
{
    public const int SummaryMax = 4000;

    public DateOnly Month { get; private set; }
    public Guid EnterpriseId { get; private set; }
    public string Status { get; private set; } = PayrollReportStatuses.Draft;

    /// <summary>jsonb: <c>PayrollFigures</c> — те саме, що отримує AI (суми груп від порогу, решта прихована).</summary>
    [Sensitive] public string Figures { get; private set; } = "{}";

    /// <summary>Відбиток завантажень, з яких пораховано цифри: інший — дані місяця змінилися після побудови.</summary>
    public string DataStamp { get; private set; } = "";

    public DateTimeOffset BuiltAt { get; private set; }
    public string AnalysisStatus { get; private set; } = PayrollAnalysisStatuses.None;
    public Guid? AiTaskId { get; private set; }

    /// <summary>jsonb: результат AI (<c>PayrollAnalysisResult</c>) — тексти без чисел.</summary>
    [Sensitive] public string? Analysis { get; private set; }

    public string? Model { get; private set; }

    /// <summary>Висновок звіту: спершу текст AI, далі — редакція C&amp;B.</summary>
    [Sensitive] public string Summary { get; private set; } = "";

    /// <summary>Висновок змінила людина: повторний аналіз його не перезаписує.</summary>
    public bool SummaryEdited { get; private set; }

    public Guid? PublishedBy { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }

    private PayrollReport() { }

    public PayrollReport(DateOnly month, Guid enterpriseId)
    {
        Month = month;
        EnterpriseId = enterpriseId;
    }

    public bool IsDraft => Status == PayrollReportStatuses.Draft;

    /// <summary>Нові цифри чернетки: попередній аналіз стосувався інших чисел, тож скидається; висновок людини лишається.</summary>
    public void Build(string figures, string dataStamp, DateTimeOffset at)
    {
        EnsureDraft();
        Figures = figures;
        DataStamp = dataStamp;
        BuiltAt = at;
        AnalysisStatus = PayrollAnalysisStatuses.None;
        AiTaskId = null;
        Analysis = null;
        Model = null;
        if (!SummaryEdited) Summary = "";
    }

    public void AnalysisQueued(Guid taskId)
    {
        EnsureDraft();
        AiTaskId = taskId;
        AnalysisStatus = PayrollAnalysisStatuses.Queued;
    }

    public void AnalysisDone(string analysis, string summary, string? model)
    {
        EnsureDraft();
        AnalysisStatus = PayrollAnalysisStatuses.Completed;
        Analysis = analysis;
        Model = model;
        if (!SummaryEdited) Summary = summary;
    }

    public void AnalysisFailed()
    {
        EnsureDraft();
        AnalysisStatus = PayrollAnalysisStatuses.Failed;
    }

    public void Edit(string summary)
    {
        EnsureDraft();
        if (summary == Summary) return;
        Summary = summary;
        SummaryEdited = true;
    }

    public void Publish(Guid? by, DateTimeOffset at)
    {
        EnsureDraft();
        Status = PayrollReportStatuses.Published;
        PublishedBy = by;
        PublishedAt = at;
    }

    private void EnsureDraft()
    {
        if (!IsDraft) throw new InvalidOperationException("Опублікований звіт ФОП не змінюється.");
    }
}
