using System.Globalization;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Domain;

/// <summary>
/// Години понад норму працівника за місяць з файлу табеля (Q-325). Пишеться пакетом без журналу змін: факт заміни — у <see cref="OvertimeImport"/>.
/// Поіменно ніде не показується: лише агрегати з порогом малої групи.
/// </summary>
public sealed class OvertimeMonth
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public string Source { get; init; } = "";
    public Guid EmploymentId { get; init; }
    public Guid PersonId { get; init; }
    public DateOnly Month { get; init; }
    [Sensitive] public decimal Hours { get; set; }
    public Guid ImportId { get; set; }
}

/// <summary>Журнал завантажень табеля: місяці, лічильники й помилки рядків (номер, код) без годин і людей.</summary>
public sealed class OvertimeImport : Entity
{
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }

    /// <summary>Хто завантажив; null — джоба через порт.</summary>
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }

    /// <summary>false — пробний запуск або файл з помилками: нічого не змінено.</summary>
    public bool Applied { get; private set; }
    public DateOnly[] Months { get; private set; } = [];
    public int Rows { get; private set; }
    public int People { get; private set; }
    public int Rejected { get; private set; }

    /// <summary>jsonb: масив <c>{row, extRef, code}</c>.</summary>
    public string Errors { get; private set; } = "[]";

    private OvertimeImport() { }

    public OvertimeImport(Guid id, string source, DateTimeOffset startedAt, Guid? byUserId, bool dryRun, bool applied, DateOnly[] months, int rows, int people, int rejected, string errors)
    {
        (Id, Source, StartedAt, ByUserId, DryRun, Applied) = (id, source, startedAt, byUserId, dryRun, applied);
        (Months, Rows, People, Rejected, Errors) = (months, rows, people, rejected, errors);
    }
}

public static class OvertimeErrorCodes
{
    public const string MissingPerson = "missing_person";
    public const string PersonNotFound = "person_not_found";
    public const string BadMonth = "bad_month";
    public const string BadHours = "bad_hours";
    public const string NotEmployed = "not_employed";
    public const string Duplicate = "duplicate";
}

/// <summary>Рядок табеля: код працівника в 1С, місяць (перше число), години понад норму (0 — працював у межах норми).</summary>
public sealed record OvertimeRow(int Row, string ExtRef, DateOnly Month, [property: Sensitive] decimal Hours)
{
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Row = ").Append(Row);
        return true;
    }
}

public sealed record OvertimeError(int Row, string ExtRef, string Code);

public static class OvertimeRules
{
    public const int MaxExtRef = 100;

    /// <summary>Більше годин понад норму, ніж є в місяці поза нормою, бути не може: 744 − 160.</summary>
    public const decimal MaxHours = 584m;

    public static (OvertimeRow? Row, string? Error) Parse(int row, string extRef, string month, string hours, DateOnly currentMonth)
    {
        var p = extRef.Trim();
        if (p.Length is 0 or > MaxExtRef) return (null, OvertimeErrorCodes.MissingPerson);
        if (ParseMonth(month.Trim()) is not { } m || m.Year < 2000 || m > currentMonth) return (null, OvertimeErrorCodes.BadMonth);
        if (!decimal.TryParse(hours.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var h) || h > MaxHours) return (null, OvertimeErrorCodes.BadHours);
        return (new OvertimeRow(row, p, m, Math.Round(h, 2, MidpointRounding.AwayFromZero)), null);
    }

    /// <summary><c>РРРР-ММ</c>, <c>ММ.РРРР</c> або дата в цьому місяці (Excel сам перетворює місяць на дату).</summary>
    private static DateOnly? ParseMonth(string text)
    {
        string[] formats = ["yyyy-MM", "MM.yyyy", "yyyy-MM-dd", "dd.MM.yyyy"];
        return DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? new DateOnly(d.Year, d.Month, 1) : null;
    }
}
