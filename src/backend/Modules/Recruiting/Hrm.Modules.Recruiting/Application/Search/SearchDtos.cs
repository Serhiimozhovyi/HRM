using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Application;

public enum SortField { CreatedAt, FullName, NextDueAt, Number }

public enum SortDirection { Asc, Desc }

/// <summary>Сортування списку: повний порядок завжди <c>(поле, id)</c>; <c>null</c> у <c>nextDueAt</c> — наприкінці при <c>asc</c>.</summary>
public sealed record CandidateSort(SortField Field, SortDirection Dir);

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
    bool? HasActiveApplication = null, bool? Shortlisted = null, IReadOnlyList<string>? Cities = null, DateRangeFilter? Created = null);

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
    DateTimeOffset? SlaDueAt, bool IsOverdue, uint Version);

public sealed record CandidateRowDto(
    Guid Id, long Number, string FullName, string? Email, IReadOnlyList<string> Phones, string? City, string Source,
    DateTimeOffset CreatedAt, int ActiveApplications, DateTimeOffset? NextDueAt, PrimaryApplicationDto? PrimaryApplication);

public sealed record FacetOptionDto(string Value, string Label, int Count, bool Selected);

/// <summary>
/// Лічильники варіантів поля (<c>stage</c>, <c>vacancy</c>, <c>source</c>, <c>recruiter</c>, <c>overdue</c>) без фільтра самого поля.
/// Одиниця — кандидат: сума по етапах може бути більшою за <c>total</c>, бо кандидат буває на кількох етапах різних вакансій.
/// </summary>
public sealed record FacetDto(string Field, IReadOnlyList<FacetOptionDto> Options);

public sealed record CandidateSearchResult(
    IReadOnlyList<CandidateRowDto> Items, string? NextCursor, string? PrevCursor, int? Total, IReadOnlyList<FacetDto>? Facets);

public sealed record CandidateViewDto(
    Guid Id, string Name, bool IsSystem, CandidateFilter Filter, CandidateSort Sort, IReadOnlyList<string> Columns, bool IsDefault,
    int SortOrder, uint? Version, int? Count, bool CountTimedOut);

public sealed record CandidateViewRequest(
    string Name, CandidateFilter? Filter, CandidateSort? Sort, IReadOnlyList<string>? Columns, bool? IsDefault, uint? Version);
