using System.Globalization;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Коди помилок рядка імпорту діапазонів (у звіт і журнал імпорту — лише код, номер рядка й ext_ref, без сум).</summary>
public static class SalaryRangeErrorCodes
{
    public const string MissingKey = "missing_key";
    public const string BothKeys = "position_and_grade";
    public const string BadDate = "bad_date";
    public const string BadAmount = "bad_amount";
    public const string RangeOrder = "range_order";
    public const string PositionNotFound = "position_not_found";
    public const string EnterpriseNotFound = "enterprise_not_found";
    public const string EnterpriseOutOfScope = "enterprise_out_of_scope";
    public const string Duplicate = "duplicate";
    public const string TooLong = "too_long";
}

/// <summary>Рядок файлу діапазонів після розбору: ключ — посада (ext_ref) або грейд; підприємство (ext_ref) необов'язкове.</summary>
public sealed record SalaryRangeRow(
    int Row, string? PositionExtRef, string? Grade, string? EnterpriseExtRef, DateOnly ValidFrom, [property: Sensitive] decimal Min, [property: Sensitive] decimal? Mid,
    [property: Sensitive] decimal Max)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Row = ").Append(Row);
        return true;
    }

    /// <summary>Ключ рядка для звіту помилок: ext_ref посади або грейд (не сума).</summary>
    public string Key => PositionExtRef ?? Grade ?? "";
}

/// <summary>Помилка рядка: номер рядка, ключ (ext_ref посади чи грейд) і код.</summary>
public sealed record SalaryRangeError(int Row, string ExtRef, string Code);

/// <summary>Розбір і перевірка рядка діапазону (TDD «Оклади»): <c>0 &lt; min ≤ mid ≤ max &lt; 10⁹</c>, дата початку дії, посада або грейд.</summary>
public static partial class SalaryRangeRules
{
    public const decimal Ceiling = 1_000_000_000m;
    public const int MaxKeyLength = 100;

    public static (SalaryRangeRow? Row, string? Error) Parse(
        int row, string positionExtRef, string grade, string enterpriseExtRef, string validFrom, string min, string mid, string max)
    {
        var position = Blank(positionExtRef);
        var g = Blank(grade);
        var enterprise = Blank(enterpriseExtRef);
        if (position is null && g is null) return (null, SalaryRangeErrorCodes.MissingKey);
        if (position is not null && g is not null) return (null, SalaryRangeErrorCodes.BothKeys);
        if ((position?.Length ?? 0) > MaxKeyLength || (g?.Length ?? 0) > MaxKeyLength || (enterprise?.Length ?? 0) > MaxKeyLength)
            return (null, SalaryRangeErrorCodes.TooLong);
        if (!TryDate(validFrom, out var from)) return (null, SalaryRangeErrorCodes.BadDate);
        if (!TryAmount(min, out var lo) || lo is null || !TryAmount(max, out var hi) || hi is null || !TryAmount(mid, out var middle))
            return (null, SalaryRangeErrorCodes.BadAmount);
        if (!InOrder(lo.Value, middle, hi.Value)) return (null, SalaryRangeErrorCodes.RangeOrder);
        return (new SalaryRangeRow(row, position, g, enterprise, from, lo.Value, middle, hi.Value), null);
    }

    /// <summary><c>0 &lt; min ≤ mid ≤ max &lt; 10⁹</c> (без mid — <c>min ≤ max</c>).</summary>
    public static bool InOrder(decimal min, decimal? mid, decimal max) =>
        min > 0 && max < Ceiling && min <= max && (mid is not { } m || (min <= m && m <= max));

    private static string? Blank(string value)
    {
        var v = (value ?? "").Trim();
        return v.Length == 0 ? null : v;
    }

    /// <summary>
    /// Ключ рядка для звіту й журналу імпорту: лише схожий на код — літери, цифри, <c>-_./</c>, до 64 символів — і не число. Інакше порожньо: у зсунутому
    /// рядку на місці ext_ref може опинитись сума (<c>25000</c>), а сум у звіті й журналі бути не повинно.
    /// </summary>
    public static string SafeExtRef(string? key)
    {
        var k = (key ?? "").Trim();
        if (!CodeLike().IsMatch(k)) return "";
        return decimal.TryParse(k.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? "" : k;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[\p{L}\p{N}\-_./]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex CodeLike();

    public static bool TryDate(string text, out DateOnly value)
    {
        value = default;
        var t = (text ?? "").Trim();
        if (t.Length == 0) return false;
        string[] formats = ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ss"];
        if (!DateTime.TryParseExact(t, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        value = DateOnly.FromDateTime(parsed);
        return true;
    }

    /// <summary>
    /// Сума: порожньо — null; пробіли (розряди) ігноруються, кома чи крапка — десятковий роздільник; експоненційний запис (<c>1.5e4</c>, як буває в JSON)
    /// приймається. Знак дозволено розібрати, а від'ємні відкидає <see cref="InOrder"/>.
    /// </summary>
    public static bool TryAmount(string text, out decimal? value)
    {
        value = null;
        var t = (text ?? "").Trim().Replace(" ", "").Replace(" ", "").Replace(',', '.');
        if (t.Length == 0) return true;
        if (!decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return false;
        value = v;
        return true;
    }
}

/// <summary>Значення клітинки статистики окладів після округлення й приховування.</summary>
public sealed record SalaryStatsValues(
    bool Suppressed, int? N, [property: Sensitive] decimal? Mean, [property: Sensitive] decimal? Median, [property: Sensitive] decimal? Min,
    [property: Sensitive] decimal? Max, int? BelowRange)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Suppressed = ").Append(Suppressed).Append(", N = ").Append(N);
        return true;
    }
}

/// <summary>
/// Статистика окладів (TDD «Оклади → Статистика»): суми — гривні, округлені до 100 (<c>round(x / 100) * 100</c>, половина — від нуля, як <c>round</c> PostgreSQL
/// для numeric); клітинка з <c>n</c> менше порогу малих груп ховається повністю (і <c>n</c>, і всі суми). Окремого порога для min і max немає.
/// </summary>
public static class SalaryStatsRules
{
    public static decimal Round100(decimal value) => Math.Round(value / 100m, 0, MidpointRounding.AwayFromZero) * 100m;

    public static SalaryStatsValues Cell(int n, decimal? mean, decimal? median, decimal? min, decimal? max, int belowRange, int minGroup) =>
        n < minGroup
            ? new SalaryStatsValues(true, null, null, null, null, null, null)
            : new SalaryStatsValues(false, n, R(mean), R(median), R(min), R(max), belowRange);

    private static decimal? R(decimal? v) => v is { } x ? Round100(x) : null;
}

/// <summary>
/// Детермінована заглушка діапазонів (лише Local, CI, Testing): загальний діапазон для кожної посади джерела з вигаданими сумами від FNV-1a ext_ref посади.
/// Мінімум — 8 000…27 500 грн кроком 500, середина — ×1,25, максимум — ×1,5 (округлено до 100), дія з 2020-01-01. Справжніх сум немає.
/// </summary>
public static class StubSalaryRanges
{
    public static readonly DateOnly ValidFrom = new(2020, 1, 1);

    public static IReadOnlyList<SalaryRangeRow> Generate(IEnumerable<string> positionExtRefs)
    {
        var rows = new List<SalaryRangeRow>();
        var n = 0;
        foreach (var extRef in positionExtRefs.Where(r => r.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var min = 8000m + Fnv(extRef) % 40 * 500m;
            rows.Add(new SalaryRangeRow(++n, extRef, null, null, ValidFrom, min, SalaryStatsRules.Round100(min * 1.25m), SalaryStatsRules.Round100(min * 1.5m)));
        }
        return rows;
    }

    private static uint Fnv(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 16777619u;
        }
        return hash;
    }
}
