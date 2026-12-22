using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Application;

/// <summary>Помилка рядка імпорту: номер рядка (у JSON — номер запису), ключ (ext_ref посади чи грейд) і код. Без сум.</summary>
public sealed record SalaryRangeRowErrorDto(int Row, string ExtRef, string Code);

/// <summary>
/// Звіт імпорту діапазонів: <c>inserted</c> — нових чинних діапазонів, <c>replaced</c> — замінених (попередніх чинних у межах заміни), <c>rejected</c> — рядків
/// з помилками, <c>lost</c> — ключів, яких у новому файлі немає. <c>applied: false</c> — нічого не змінено: пробний запуск (<c>dryRun</c>) або є помилки рядків.
/// </summary>
public sealed record SalaryRangeImportReportDto(
    Guid ImportId, string Source, string Adapter, bool DryRun, bool Applied, int Inserted, int Replaced, int Rejected, int Lost, IReadOnlyList<SalaryRangeRowErrorDto> Errors);

public sealed record SalaryRangeImportRunDto(
    Guid Id, string Adapter, string Source, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, Guid? ByUserId, bool DryRun, bool Applied, int Inserted, int Replaced, int Rejected,
    IReadOnlyList<SalaryRangeRowErrorDto> Errors);

public sealed record SalaryRangeImportRunPage(IReadOnlyList<SalaryRangeImportRunDto> Items, string? NextCursor);

/// <summary>Чинний діапазон (гривні за повну ставку). Видно з <c>comp.salary.read</c>.</summary>
public sealed record SalaryRangeDto(
    Guid Id, string Source, Guid? PositionId, string? PositionName, string? Grade, Guid? EnterpriseId, string? EnterpriseName, DateOnly ValidFrom,
    [property: Sensitive] decimal Min, [property: Sensitive] decimal? Mid, [property: Sensitive] decimal Max)
{
    // Автоматичний ToString запису надрукував би суми; журнали їх не бачать.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        return true;
    }
}

public sealed record SalaryRangePage(IReadOnlyList<SalaryRangeDto> Items, string? NextCursor);

/// <summary>
/// Клітинка статистики окладів (посада × підприємство): <c>n</c> — різні особи; суми — оклад за повну ставку, гривні, округлені до 100; <c>belowRange</c> —
/// особи нижче мінімуму діапазону. Мала група (<c>n</c> менше порогу) — <c>suppressed: true</c>, усі значення null.
/// </summary>
public sealed record SalaryStatsCellDto(
    string Key, string Label, bool Suppressed, int? N, [property: Sensitive] decimal? Mean, [property: Sensitive] decimal? Median, [property: Sensitive] decimal? Min,
    [property: Sensitive] decimal? Max, int? BelowRange)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Key = ").Append(Key);
        return true;
    }
}

/// <summary>Статистика окладів місяця <c>month</c> (<c>YYYY-MM</c>) розрізом <c>cut</c> (<c>position</c> чи <c>enterprise</c>); рядка «разом» немає.</summary>
public sealed record SalaryStatsResult(string Month, string Cut, Guid? EnterpriseId, Guid? PositionId, int MinGroup, IReadOnlyList<SalaryStatsCellDto> Cells);

/// <summary>Працівник з окладом нижче мінімуму діапазону: ПІБ, посада, підрозділ, оклад за повну ставку, мінімум діапазону й різниця (гривні).</summary>
public sealed record BelowSalaryRangeRowDto(
    Guid EmploymentId, Guid PersonId, [property: Sensitive] string FullName, Guid PositionId, string PositionName, Guid DepartmentId, string DepartmentName,
    [property: Sensitive] decimal Salary, [property: Sensitive] decimal RangeMin, [property: Sensitive] decimal Difference)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("EmploymentId = ").Append(EmploymentId);
        return true;
    }
}

public sealed record BelowSalaryRangePage(string? Month, IReadOnlyList<BelowSalaryRangeRowDto> Items, string? NextCursor);
