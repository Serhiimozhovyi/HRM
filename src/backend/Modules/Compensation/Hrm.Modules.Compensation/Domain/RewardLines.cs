using System.Globalization;
using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Domain;

/// <summary>Статті винагороди, які приходять файлом C&amp;B по людині (Q-365).</summary>
public static class RewardArticles
{
    public const string Bonus = "bonus";
    public const string Insurance = "insurance";
    public const string Benefit = "benefit";

    /// <summary>Порядок показу в повідомленні.</summary>
    public static readonly IReadOnlyList<string> All = [Bonus, Insurance, Benefit];
}

/// <summary>Складова повідомлення: стаття, назва з файлу й сума за рік, грн до вирахування податків.</summary>
public sealed record RewardPart(string Article, [property: Sensitive] string Name, [property: Sensitive] decimal Amount)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Article = ").Append(Article);
        return true;
    }
}

/// <summary>
/// Премія, страхування чи пільга особи за рік з файлу C&amp;B. Пишеться пакетом (<c>CompBulkWriter</c>) без журналу змін: факт заміни — у <see cref="RewardImport"/>.
/// Підприємство — те, де людина працювала цього року: за ним замінюються частини файлу й перевіряється область.
/// </summary>
public sealed class RewardLine
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public int Year { get; init; }
    public Guid EnterpriseId { get; init; }
    public Guid PersonId { get; init; }
    public string Article { get; init; } = "";
    [Sensitive] public string Name { get; init; } = "";
    [Sensitive] public decimal Amount { get; init; }
    public Guid ImportId { get; init; }
}

/// <summary>Журнал завантажень премій і пільг: роки, лічильники й помилки рядків (номер, код) без сум, назв і людей.</summary>
public sealed class RewardImport : Entity
{
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }

    /// <summary>false — пробний запуск або файл з помилками: нічого не змінено.</summary>
    public bool Applied { get; private set; }

    public int[] Years { get; private set; } = [];
    public Guid[] EnterpriseIds { get; private set; } = [];

    /// <summary>Завантажував користувач з областю «підприємство».</summary>
    public bool Limited { get; private set; }

    public int Rows { get; private set; }
    public int People { get; private set; }
    public int Replaced { get; private set; }
    public int Rejected { get; private set; }

    /// <summary>jsonb: масив <c>{row, extRef, code}</c>.</summary>
    public string Errors { get; private set; } = "[]";

    private RewardImport() { }

    public RewardImport(Guid id, string source, DateTimeOffset startedAt, Guid? byUserId, bool dryRun, bool applied, int[] years, Guid[] enterpriseIds, bool limited,
        int rows, int people, int replaced, int rejected, string errors)
    {
        (Id, Source, StartedAt, ByUserId, DryRun, Applied) = (id, source, startedAt, byUserId, dryRun, applied);
        (Years, EnterpriseIds, Limited) = (years, enterpriseIds, limited);
        (Rows, People, Replaced, Rejected, Errors) = (rows, people, replaced, rejected, errors);
    }
}

public static class RewardErrorCodes
{
    public const string MissingPerson = "missing_person";
    public const string PersonNotFound = "person_not_found";
    public const string BadYear = "bad_year";
    public const string UnknownArticle = "unknown_article";
    public const string BadName = "bad_name";
    public const string BadAmount = "bad_amount";
    public const string Duplicate = "duplicate";
    public const string TooLong = "too_long";
}

/// <summary>Рядок файлу після розбору: код особи в 1С, рік, стаття, назва, сума за рік.</summary>
public sealed record RewardRow(int Row, string PersonExtRef, int Year, string Article, [property: Sensitive] string Name, [property: Sensitive] decimal Amount)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Row = ").Append(Row);
        return true;
    }
}

public static class RewardRowRules
{
    public const int MaxNameLength = 100;

    public static (RewardRow? Row, string? Error) Parse(int row, string person, string year, string article, string name, string amount, int currentYear)
    {
        var p = person.Trim();
        if (p.Length == 0) return (null, RewardErrorCodes.MissingPerson);
        if (p.Length > SalaryRangeRules.MaxKeyLength) return (null, RewardErrorCodes.TooLong);
        if (!int.TryParse(year.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) || y < 2000 || y > currentYear) return (null, RewardErrorCodes.BadYear);
        var a = article.Trim().ToLowerInvariant();
        if (!RewardArticles.All.Contains(a)) return (null, RewardErrorCodes.UnknownArticle);
        var n = name.Trim();
        if (n.Length is 0 or > MaxNameLength) return (null, RewardErrorCodes.BadName);
        if (!SalaryRangeRules.TryAmount(amount, out var sum) || sum is not { } value || value <= 0 || value >= SalaryRangeRules.Ceiling) return (null, RewardErrorCodes.BadAmount);
        return (new RewardRow(row, p, y, a, n, Math.Round(value, 2, MidpointRounding.AwayFromZero)), null);
    }
}
