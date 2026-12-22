using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation.Results;
using Hrm.Modules.Recruiting.Domain;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>Перевірка форми <see cref="CandidateFilter"/> без звернень до БД (коди етапів і джерел перевіряє обробник).</summary>
public static class CandidateFilterRules
{
    public const int MaxValues = 50;
    public const string Me = "me";

    public static readonly IReadOnlyList<string> StatusCodes = ["active", "hired", "rejected", "withdrawn"];

    public static IReadOnlyList<ValidationFailure> Validate(CandidateFilter? filter, string property = "filter")
    {
        var errors = new List<ValidationFailure>();
        if (filter is null) return errors;
        void Fail(string field, string message) => errors.Add(new ValidationFailure($"{property}.{field}", message));
        void Max(string field, int? count)
        {
            if (count > MaxValues) Fail(field, $"Не більше {MaxValues} значень.");
        }

        Max("vacancyIds", filter.VacancyIds?.Count);
        Max("stages", filter.Stages?.Count);
        Max("applicationStatuses", filter.ApplicationStatuses?.Count);
        Max("sources", filter.Sources?.Count);
        Max("recruiterIds", filter.RecruiterIds?.Count);
        Max("cities", filter.Cities?.Count);
        if (filter.ApplicationStatuses?.Any(s => !StatusCodes.Contains(s)) == true)
            Fail("applicationStatuses", $"Допустимі статуси: {string.Join(", ", StatusCodes)}.");
        if (filter.RecruiterIds?.Any(r => r != Me && !Guid.TryParse(r, out _)) == true)
            Fail("recruiterIds", "Рекрутер — це «me» або id користувача.");
        if (filter.Stages?.Any(string.IsNullOrWhiteSpace) == true) Fail("stages", "Порожній код етапу.");
        if (filter.Sources?.Any(string.IsNullOrWhiteSpace) == true) Fail("sources", "Порожній код джерела.");
        if (filter.Cities?.Any(c => string.IsNullOrWhiteSpace(c) || c.Length > 100) == true) Fail("cities", "Місто: від 1 до 100 символів.");

        if (filter.Created is { } created)
        {
            if (created.Relative is not null && (created.From is not null || created.To is not null))
                Fail("created", "Вкажіть або відносний період, або межі from/to.");
            else if (created.Relative is not null && !CreatedRange.Relative.Contains(created.Relative))
                Fail("created.relative", $"Допустимі періоди: {string.Join(", ", CreatedRange.Relative)}.");
            else if (created.From is { } from && created.To is { } to && from > to)
                Fail("created", "Початок періоду пізніший за кінець.");
        }
        return errors;
    }

    /// <summary>Однаковий фільтр у різному записі (порядок значень, порожні масиви) дає однаковий канонічний вигляд.</summary>
    public static CandidateFilter Normalize(CandidateFilter? f) => new(
        Set(f?.VacancyIds, x => x.ToString()), Set(f?.Stages, x => x), Set(f?.ApplicationStatuses, x => x), Set(f?.Sources, x => x),
        Set(f?.RecruiterIds, x => x), f?.Overdue, f?.HasActiveApplication, f?.Shortlisted, Set(f?.Cities, x => x),
        f?.Created is { From: null, To: null, Relative: null } ? null : f?.Created, f?.InReserve);

    private static List<T>? Set<T>(IReadOnlyList<T>? values, Func<T, string> key) =>
        values is { Count: > 0 } ? values.DistinctBy(key).OrderBy(key, StringComparer.Ordinal).ToList() : null;
}

/// <summary>Колонки виду зі списку кандидатів (білий список); обов'язкова ідентифікаційна колонка — <c>fullName</c> або <c>number</c>.</summary>
public static class ViewColumns
{
    public static readonly IReadOnlyList<string> Allowed =
        ["number", "fullName", "contacts", "city", "source", "stage", "vacancy", "nextDueAt", "createdAt", "recruiter", "reserve"];

    public static readonly IReadOnlyList<string> Default = ["number", "fullName", "contacts", "stage", "vacancy", "nextDueAt", "createdAt"];

    public static IReadOnlyList<ValidationFailure> Validate(IReadOnlyList<string>? columns)
    {
        var errors = new List<ValidationFailure>();
        if (columns is null) return errors;
        if (columns.Any(c => !Allowed.Contains(c)))
            errors.Add(new ValidationFailure("columns", $"Допустимі колонки: {string.Join(", ", Allowed)}."));
        else if (columns.Distinct().Count() != columns.Count)
            errors.Add(new ValidationFailure("columns", "Колонки не повинні повторюватися."));
        else if (!columns.Contains("fullName") && !columns.Contains("number"))
            errors.Add(new ValidationFailure("columns", "Вид мусить мати колонку fullName або number: без неї рядок не впізнати."));
        return errors;
    }
}

/// <summary>JSON виду в БД: ті самі імена, що й в API (camelCase, enum рядками), без порожніх полів.</summary>
public static class ViewJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json, T fallback) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? fallback;
}
