using System.Globalization;
using System.Text;
using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Application;

public static class PayrollMonths
{
    public static string Format(DateOnly month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

/// <summary>Помилка рядка файлу ФОП: аркуш (<c>budget</c>, <c>accruals</c>), номер рядка (у JSON — номер запису), код підрозділу й код помилки. Без сум.</summary>
public sealed record PayrollRowErrorDto(string Sheet, int Row, string ExtRef, string Code);

/// <summary>
/// Звіт завантаження ФОП. <c>applied: false</c> — нічого не змінено (пробний запуск або є помилки: <c>rejected</c>). <c>existing</c> — скільки рядків цих
/// місяців і підприємств уже було, <c>lost</c> — скільки з них у файлі немає.
/// </summary>
public sealed record PayrollImportReportDto(
    Guid ImportId, string Source, string Adapter, bool DryRun, bool Applied, IReadOnlyList<string> Months, int BudgetRows, int AccrualRows, int Existing, int Lost, int Rejected,
    IReadOnlyList<PayrollRowErrorDto> Errors);

public sealed record PayrollImportRunDto(
    Guid Id, string Adapter, string Source, DateTimeOffset StartedAt, Guid? ByUserId, bool DryRun, bool Applied, IReadOnlyList<string> Months, int BudgetRows, int AccrualRows,
    int Replaced, int Rejected, IReadOnlyList<PayrollRowErrorDto> Errors);

public sealed record PayrollImportRunPage(IReadOnlyList<PayrollImportRunDto> Items, string? NextCursor);

/// <summary>Місяць з даними ФОП в області користувача. <c>testData</c> — вигадані дані заглушки.</summary>
public sealed record PayrollMonthDto(string Month, bool HasBudget, bool HasAccruals, bool TestData);

public sealed record PayrollEnterpriseDto(Guid Id, string Name, string? Segment);

/// <summary>Місяці (нові першими) й підприємства області; <c>wholeCompany</c> — область «все».</summary>
public sealed record PayrollMonthsDto(IReadOnlyList<PayrollMonthDto> Months, IReadOnlyList<PayrollEnterpriseDto> Enterprises, bool WholeCompany);

/// <summary>Чинник відхилення: <c>headcount</c>, <c>long_absence</c>, <c>salary_level</c> або стаття. Сума (грн) додатна — збільшує ФОП; null — мала група.</summary>
public sealed record PayrollDriverDto(string Code, [property: Sensitive] decimal? Amount, bool Suppressed)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Code = ").Append(Code);
        return true;
    }
}

/// <summary>
/// Рядок контролю ФОП. <c>kind</c>: <c>company</c>, <c>segment</c>, <c>enterprise</c>, <c>department</c>, <c>own</c> (дані самого підрозділу без дочірніх),
/// <c>position</c>. <c>suppressed</c> — група менша за поріг або її дає віднімання: числа null. Суми — гривні; <c>people</c> — отримувачі нарахувань.
/// <c>raises</c>, <c>rateChanges</c>, <c>longAbsent</c> — кількість осіб: 0 — нікого, null — приховано чи немає даних.
/// </summary>
public sealed record PayrollRowDto(
    string Key, string Kind, Guid? Id, string Label, bool HasChildren, bool Suppressed, [property: Sensitive] decimal? Budget, [property: Sensitive] decimal? Fact,
    [property: Sensitive] decimal? Deviation, decimal? DeviationPercent, decimal? PlannedRate, decimal? FactFte, decimal? VacantRate, int? People, int? Raises,
    [property: Sensitive] decimal? RaisesAmount, int? RateChanges, int? LongAbsent, IReadOnlyList<PayrollDriverDto> Drivers)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Key = ").Append(Key);
        return true;
    }
}

/// <summary>Крок навігації від компанії до обраного вузла.</summary>
public sealed record PayrollPathDto(string Kind, Guid? Id, string Label);

/// <summary>
/// Контроль ФОП місяця: обраний вузол (<c>total</c>; null — користувач бачить кілька підприємств, але не всю компанію) і його рядки. <c>hasStaffing</c> —
/// є знімок зайнятості місяця, <c>hasPrevious</c> — і попереднього (без них чинників штату чи підвищень немає).
/// </summary>
public sealed record PayrollControlDto(
    string Month, string Cut, IReadOnlyList<PayrollPathDto> Path, PayrollRowDto? Total, IReadOnlyList<PayrollRowDto> Rows, int MinGroup, bool HasBudget, bool HasAccruals,
    bool HasStaffing, bool HasPrevious, bool TestData);

public sealed record PayrollReportCreateRequest(string Month, Guid EnterpriseId);
public sealed record PayrollReportSummaryRequest(string Summary, uint Version);
public sealed record PayrollReportVersionRequest(uint Version);

/// <summary>Рядок звіту з псевдонімом <c>ref</c> (<c>t</c> — підприємство, <c>d01…</c> — підрозділи, <c>p01…</c> — посади), на який посилається AI-аналіз.</summary>
public sealed record PayrollFigureDto(string Ref, PayrollRowDto Row);

/// <summary>Заморожені цифри звіту: найбільші відхилення підрозділів і посад; <c>hidden…</c> — скільки рядків приховано як малі групи.</summary>
public sealed record PayrollFiguresDto(
    string Month, string EnterpriseName, int MinGroup, bool HasStaffing, bool HasPrevious, bool TestData, PayrollFigureDto Total, IReadOnlyList<PayrollFigureDto> Departments,
    IReadOnlyList<PayrollFigureDto> Positions, int HiddenDepartments, int HiddenPositions);

/// <summary>Знахідка AI-аналізу: рядок звіту, чинник, важливість (<c>high</c>, <c>medium</c>, <c>low</c>) і пояснення без чисел — суму беріть з рядка.</summary>
public sealed record PayrollFindingDto(string Ref, string Driver, string Severity, string Explanation, string? Recommendation);

public sealed record PayrollAnalysisDto(string Summary, IReadOnlyList<PayrollFindingDto> Findings, IReadOnlyList<string> Questions);

/// <summary>Звіт у списку. <c>stale</c> — дані місяця змінилися після побудови.</summary>
public sealed record PayrollReportListItemDto(
    Guid Id, string Month, Guid EnterpriseId, string EnterpriseName, string Status, DateTimeOffset BuiltAt, bool Stale, string AnalysisStatus, DateTimeOffset? PublishedAt);

public sealed record PayrollReportListDto(IReadOnlyList<PayrollReportListItemDto> Items);

/// <summary>Місячний звіт ФОП. <c>analysis</c> (AI) — лише для тих, хто веде звіт; читачі бачать цифри й висновок C&amp;B.</summary>
public sealed record PayrollReportDto(
    Guid Id, string Month, Guid EnterpriseId, string EnterpriseName, string Status, DateTimeOffset BuiltAt, bool Stale, PayrollFiguresDto Figures, string AnalysisStatus,
    PayrollAnalysisDto? Analysis, string Summary, bool SummaryEdited, DateTimeOffset? PublishedAt, bool CanEdit, uint Version);
