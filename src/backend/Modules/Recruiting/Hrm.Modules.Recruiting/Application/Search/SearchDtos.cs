using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Application;

public enum SortField { CreatedAt, FullName, NextDueAt, Number }

public enum SortDirection { Asc, Desc }

/// <summary>
/// Сортування списку: повний порядок завжди <c>(поле, id)</c>; <c>null</c> у <c>nextDueAt</c> — наприкінці при <c>asc</c>.
/// Без <c>dir</c> діє напрям поля за замовчуванням: <c>createdAt</c> і <c>number</c> — <c>desc</c> (нові спершу), <c>fullName</c> і
/// <c>nextDueAt</c> — <c>asc</c>.
/// </summary>
public sealed record CandidateSort(SortField Field, SortDirection? Dir = null)
{
    public static SortDirection DefaultDir(SortField field) =>
        field is SortField.CreatedAt or SortField.Number ? SortDirection.Desc : SortDirection.Asc;

    /// <summary>Те саме сортування з явним напрямом (у видах, курсорі й відповіді напрям завжди заданий).</summary>
    public CandidateSort Resolved() => Dir is null ? this with { Dir = DefaultDir(Field) } : this;
}

/// <summary>Період за календарними днями Києва: або межі <c>from</c>/<c>to</c> (включні), або відносний період, але не обидва.</summary>
public sealed record DateRangeFilter(DateOnly? From, DateOnly? To, string? Relative);

/// <summary>
/// Типізований фільтр списку кандидатів. Фільтри рівня найму (<c>vacancyIds</c>, <c>stages</c>, <c>applicationStatuses</c>,
/// <c>recruiterIds</c>, <c>overdue</c>, <c>shortlisted</c>) діють разом на один видимий найм кандидата. Усередині поля — «або»,
/// між полями — «і».
/// </summary>
public sealed record CandidateFilter(
    IReadOnlyList<Guid>? VacancyIds = null, IReadOnlyList<string>? Stages = null, IReadOnlyList<string>? ApplicationStatuses = null,
    IReadOnlyList<string>? Sources = null, IReadOnlyList<string>? RecruiterIds = null, bool? Overdue = null,
    bool? HasActiveApplication = null, bool? Shortlisted = null, IReadOnlyList<string>? Cities = null, DateRangeFilter? Created = null,
    bool? InReserve = null);

/// <summary>
/// Запит пошуку кандидатів. Рядок пошуку <c>q</c> — це ПІБ, email чи телефон: він ходить лише в тілі POST, не пишеться в журнали,
/// у <c>bulk_operation</c> і у збережені види.
/// </summary>
public sealed record CandidateSearchRequest(
    Guid? ViewId, [property: Sensitive] string? Q, CandidateFilter? Filter, CandidateSort? Sort, string? Cursor, int? Limit,
    IReadOnlyList<string>? Include)
{
    // Автоматичний ToString запису надрукував би q; журнали його не бачать.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ViewId = ").Append(ViewId);
        return true;
    }
}

public sealed record PrimaryApplicationDto(
    Guid Id, long Number, Guid VacancyId, string VacancyTitle, string Stage, string StageName, DateTimeOffset StageEnteredAt,
    DateTimeOffset? SlaDueAt, bool IsOverdue, int Version, int? AiScore = null);

public sealed record CandidateRowDto(
    Guid Id, long Number, string FullName, string? Email, IReadOnlyList<string> Phones, string? City, string Source,
    DateTimeOffset CreatedAt, int ActiveApplications, DateTimeOffset? NextDueAt, PrimaryApplicationDto? PrimaryApplication,
    DateTimeOffset? ReserveSince = null, int? ReserveDays = null);

public sealed record FacetOptionDto(string Value, string Label, int Count, bool Selected);

/// <summary>
/// Лічильники варіантів поля (<c>stage</c>, <c>vacancy</c>, <c>source</c>, <c>recruiter</c>, <c>overdue</c>) без фільтра самого поля.
/// Одиниця — кандидат: сума по етапах може бути більшою за <c>total</c>, бо кандидат буває на кількох етапах різних вакансій.
/// </summary>
public sealed record FacetDto(string Field, IReadOnlyList<FacetOptionDto> Options);

/// <summary>
/// Сторінка пошуку. <c>total</c> і <c>facets</c> рахуються в межах бюджету часу (<see cref="SearchBudgets"/>): якщо не вклались,
/// поле — <c>null</c>, а <c>totalTimedOut</c> чи <c>facetsTimedOut</c> — <c>true</c> (інтерфейс показує «—» і сторінки без кількості).
/// </summary>
public sealed record CandidateSearchResult(
    IReadOnlyList<CandidateRowDto> Items, string? NextCursor, string? PrevCursor, int? Total, IReadOnlyList<FacetDto>? Facets,
    bool TotalTimedOut = false, bool FacetsTimedOut = false);

/// <summary>
/// Бюджети часу необов'язкових частин відповіді (<c>SET LOCAL statement_timeout</c> у власній транзакції): сторінка рядків завжди
/// повертається, а кількість, фасети й лічильники видів, що не вклались, стають <c>null</c> з прапорцем <c>…TimedOut</c>.
/// Реєструється одним екземпляром; тести підміняють його.
/// </summary>
public sealed record SearchBudgets
{
    /// <summary><c>total</c> пошуку.</summary>
    public TimeSpan Total { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>Усі фасети разом (кожен оператор обмежено залишком).</summary>
    public TimeSpan Facets { get; init; } = TimeSpan.FromMilliseconds(2000);

    /// <summary>Один лічильник виду (TDD: 300 мс).</summary>
    public TimeSpan ViewCount { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Усі лічильники видів разом: коли вичерпано, решта видів отримує <c>countTimedOut</c> без запиту.</summary>
    public TimeSpan ViewCounts { get; init; } = TimeSpan.FromMilliseconds(2000);
}

public sealed record CandidateViewDto(
    Guid Id, string Name, bool IsSystem, CandidateFilter Filter, CandidateSort Sort, IReadOnlyList<string> Columns, bool IsDefault,
    int SortOrder, uint? Version, int? Count, bool CountTimedOut);

public sealed record CandidateViewRequest(
    string Name, CandidateFilter? Filter, CandidateSort? Sort, IReadOnlyList<string>? Columns, bool? IsDefault, uint? Version);
