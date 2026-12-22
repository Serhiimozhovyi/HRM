using System.Globalization;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Коди помилок рядка файлу ФОП (у звіт і журнал — код, аркуш, номер рядка й код підрозділу; без сум).</summary>
public static class PayrollErrorCodes
{
    public const string BadMonth = "bad_month";
    public const string FutureMonth = "future_month";
    public const string MissingDepartment = "missing_department";
    public const string DepartmentNotFound = "department_not_found";
    public const string PositionNotFound = "position_not_found";
    public const string UnknownArticle = "unknown_article";
    public const string BadAmount = "bad_amount";
    public const string BadRate = "bad_rate";
    public const string BadPeople = "bad_people";
    public const string Duplicate = "duplicate";
    public const string TooLong = "too_long";
}

/// <summary>Рядок файлу ФОП після розбору. Підрозділ і посада — коди 1С (ext_ref) або, у заглушки, одразу id.</summary>
public sealed record PayrollRow(
    string Kind, int Row, DateOnly Month, string DepartmentExtRef, string? PositionExtRef, string Article, [property: Sensitive] decimal Amount, decimal? Rate, int? People)
{
    public Guid? DepartmentId { get; init; }
    public Guid? PositionId { get; init; }

    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Kind = ").Append(Kind).Append(", Row = ").Append(Row);
        return true;
    }
}

public sealed record PayrollRowError(string Sheet, int Row, string ExtRef, string Code);

/// <summary>Розбір рядка файлу ФОП. Бюджет — не від'ємний; нарахування можуть бути від'ємні (сторно). Нарахування без кількості отримувачів не приймається:
/// без неї не можна сховати суму однієї людини.</summary>
public static class PayrollRowRules
{
    public const decimal Ceiling = 10_000_000_000m;

    public static (PayrollRow? Row, string? Error) Parse(
        string kind, int row, string month, string department, string position, string article, string amount, string rate, string people, DateOnly current)
    {
        if (!TryMonth(month, out var m)) return (null, PayrollErrorCodes.BadMonth);
        // Бюджет можна завантажити на рік наперед; нарахувань майбутнього місяця не буває.
        if (kind == PayrollKinds.Accrual ? m > current : m > current.AddMonths(18)) return (null, PayrollErrorCodes.FutureMonth);
        var d = department.Trim();
        var p = position.Trim();
        if (d.Length == 0) return (null, PayrollErrorCodes.MissingDepartment);
        if (d.Length > SalaryRangeRules.MaxKeyLength || p.Length > SalaryRangeRules.MaxKeyLength) return (null, PayrollErrorCodes.TooLong);
        var a = article.Trim().ToLowerInvariant();
        if (!PayrollArticles.All.Contains(a)) return (null, PayrollErrorCodes.UnknownArticle);
        if (!SalaryRangeRules.TryAmount(amount, out var sum) || sum is not { } value || Math.Abs(value) >= Ceiling || (kind == PayrollKinds.Budget && value < 0))
            return (null, PayrollErrorCodes.BadAmount);
        decimal? r = null;
        int? n = null;
        if (kind == PayrollKinds.Budget)
        {
            if (!SalaryRangeRules.TryAmount(rate, out r) || r is < 0 or > 100_000) return (null, PayrollErrorCodes.BadRate);
            // Планові ставки мають сенс лише для окладу: інакше вони рахувались би по разу на кожну статтю.
            if (r is not null && a != PayrollArticles.Salary) return (null, PayrollErrorCodes.BadRate);
        }
        else
        {
            if (!int.TryParse(people.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 1 or > 1_000_000)
                return (null, PayrollErrorCodes.BadPeople);
            n = count;
        }
        return (new PayrollRow(kind, row, m, d, p.Length == 0 ? null : p, a, Math.Round(value, 2, MidpointRounding.AwayFromZero), r, n), null);
    }

    public static bool TryMonth(string text, out DateOnly month)
    {
        month = default;
        var t = (text ?? "").Trim();
        if (DateOnly.TryParseExact(t + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out month)) return true;
        if (DateOnly.TryParseExact("01." + t, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out month)) return true;
        if (!SalaryRangeRules.TryDate(t, out var day)) return false;
        month = new DateOnly(day.Year, day.Month, 1);
        return true;
    }
}
