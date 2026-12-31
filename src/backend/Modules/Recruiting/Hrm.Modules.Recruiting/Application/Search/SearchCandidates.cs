using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

public static class SearchSettings
{
    public const string MaxLimit = "recruiting.search-max-limit";
    public const int DefaultMaxLimit = 100;
    public const string FacetOptionsMax = "recruiting.facet-options-max";
    public const int DefaultFacetOptionsMax = 50;
    public const int DefaultLimit = 50;
}

public sealed record SearchCandidatesQuery(CandidateSearchRequest Request) : IQuery<CandidateSearchResult>;

internal sealed class SearchCandidatesValidator : AbstractValidator<SearchCandidatesQuery>
{
    public static readonly IReadOnlyList<string> IncludeValues = ["total", "facets"];

    public SearchCandidatesValidator() =>
        RuleFor(x => x.Request).Custom((request, context) =>
        {
            if (request.Limit is < 1) context.AddFailure("limit", "Розмір сторінки — від 1.");
            if (request.Include?.Any(i => !IncludeValues.Contains(i)) == true)
                context.AddFailure("include", $"Допустимі значення: {string.Join(", ", IncludeValues)}.");
            foreach (var error in CandidateFilterRules.Validate(request.Filter)) context.AddFailure(error);
        });
}

internal sealed class SearchCandidatesHandler(
    CandidateSearchEngine engine, SavedViewStore views, RecruitingDbContext db, ISettings settings, SearchBudgets budgets)
    : IQueryHandler<SearchCandidatesQuery, CandidateSearchResult>
{
    private static string FieldName(SortField f) => f switch
    {
        SortField.CreatedAt => "createdAt", SortField.FullName => "fullName", SortField.NextDueAt => "nextDueAt", _ => "number"
    };

    public async Task<CandidateSearchResult> Handle(SearchCandidatesQuery query, CancellationToken ct)
    {
        var request = query.Request;
        var max = await settings.Get(SearchSettings.MaxLimit, SearchSettings.DefaultMaxLimit, ct);
        var limit = request.Limit ?? SearchSettings.DefaultLimit;
        if (limit > max) throw new ValidationException([new FluentValidation.Results.ValidationFailure("limit", $"Розмір сторінки — до {max}.")]);

        var term = SearchTermParser.Parse(request.Q);
        // Вид — база: фільтр і сортування з тіла перекривають його цілком.
        var view = request.ViewId is { } viewId ? await views.Resolve(viewId, ct) : null;
        var plan = await engine.Plan(request.Filter ?? view?.Filter, term, ct);
        var sort = (request.Sort ?? view?.Sort ?? SystemViews.DefaultSort).Resolved();
        var include = request.Include ?? [];

        var hash = CandidateCursor.HashOf(JsonSerializer.Serialize(new
        {
            filter = ViewJson.Write(plan.Filter), sort = new { sort.Field, sort.Dir }, q = term?.Canonical
        }, ViewJson.Options));
        var field = FieldName(sort.Field);
        var forward = sort.Dir == SortDirection.Asc;
        var dirName = forward ? "asc" : "desc";

        CandidateCursor? cursor = null;
        var backward = false;
        if (!string.IsNullOrEmpty(request.Cursor))
        {
            cursor = CandidateCursor.Decode(request.Cursor, hash);
            if (cursor.Field != field) throw CandidateCursor.Invalid();
            backward = cursor.Direction != dirName;
        }

        var asc = forward ^ backward;
        var rows = await engine.Page(engine.Rows(plan), sort.Field, asc, cursor).Take(limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > limit;
        if (hasMore) rows.RemoveAt(limit);
        if (backward) rows.Reverse();

        string? Next() => rows.Count > 0 && (backward || hasMore) ? Cursor(rows[^1], dirName) : null;
        string? Prev() => rows.Count > 0 && (backward ? hasMore : cursor is not null) ? Cursor(rows[0], forward ? "desc" : "asc") : null;
        string Cursor(CandidateSearchEngine.Row row, string direction) => new CandidateCursor(field, direction, KeyOf(row, sort.Field), row.Id, hash).Encode();

        var items = await ToItems(plan, rows, ct);

        // Кількість і фасети — у межах бюджету: сторінка рядків повертається завжди, а те, що не вклалось, стає null з прапорцем.
        int? total = null;
        var totalTimedOut = false;
        if (include.Contains("total"))
        {
            var (count, timedOut) = await QueryBudget.Run(db, new Deadline(budgets.Total), null,
                async _ => (int?)await engine.Count(plan, ct), ct);
            (total, totalTimedOut) = (count, timedOut);
        }
        List<FacetDto>? facets = null;
        var facetsTimedOut = false;
        if (include.Contains("facets"))
        {
            var maxOptions = await settings.Get(SearchSettings.FacetOptionsMax, SearchSettings.DefaultFacetOptionsMax, ct);
            (facets, facetsTimedOut) = await QueryBudget.Run(db, new Deadline(budgets.Facets), null,
                arm => engine.Facets(plan, maxOptions, arm, ct), ct);
        }
        return new CandidateSearchResult(items, Next(), Prev(), total, facets, totalTimedOut, facetsTimedOut);
    }

    private static string? KeyOf(CandidateSearchEngine.Row row, SortField field) => field switch
    {
        SortField.Number => row.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        SortField.FullName => row.FullName,
        SortField.NextDueAt => row.NextDue?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>Рядки списку: активні видимі найми кандидатів сторінки, основний найм — той, що відповідає фільтру, далі найближчий строк, а без строку — найновіший.</summary>
    private async Task<List<CandidateRowDto>> ToItems(SearchPlan plan, List<CandidateSearchEngine.Row> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Name, ct);
        var applications = await (from a in plan.VisibleApps.Where(a => ids.Contains(a.CandidateId) && a.Status == ApplicationStatus.Active)
                                  join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                                  select new
                                  {
                                      a.Id, a.Number, a.CandidateId, a.VacancyId, VacancyTitle = v.Title, a.StageCode, a.StageEnteredAt, a.SlaDueAt, a.AiScore,
                                      Version = a.StageVersion
                                  }).ToListAsync(ct);
        var byCandidate = applications.ToLookup(a => a.CandidateId);

        return rows.Select(r =>
        {
            var active = byCandidate[r.Id].ToList();
            // За фільтром вакансії чи етапу показуємо саме той найм, через який кандидат потрапив у список.
            var primary = active.OrderByDescending(a => (!plan.VacancyActive || plan.VacancyIds.Contains(a.VacancyId)) && (plan.Stages.Count == 0 || plan.Stages.Contains(a.StageCode)))
                .ThenBy(a => a.SlaDueAt is null).ThenBy(a => a.SlaDueAt).ThenByDescending(a => a.Id).FirstOrDefault();
            return new CandidateRowDto(r.Id, r.Number, r.FullName, r.Email, r.Phones, r.City, sources.GetValueOrDefault(r.SourceId, ""),
                r.CreatedAt, active.Count, r.NextDue,
                primary is null ? null : new PrimaryApplicationDto(primary.Id, primary.Number, primary.VacancyId, primary.VacancyTitle, primary.StageCode,
                    stages.GetValueOrDefault(primary.StageCode, primary.StageCode), primary.StageEnteredAt, primary.SlaDueAt,
                    SlaCalculator.IsOverdue(primary.SlaDueAt, plan.Now), primary.Version, primary.AiScore),
                r.ReserveSince, ReserveRules.Days(r.ReserveSince, plan.Now));
        }).ToList();
    }
}
