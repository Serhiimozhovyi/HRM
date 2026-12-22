using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>Розібраний і перевірений запит: фільтр, пошуковий рядок, видимі кандидати й найми користувача, «зараз».</summary>
internal sealed class SearchPlan
{
    public required IQueryable<Candidate> Visible { get; init; }
    public required IQueryable<JobApplication> VisibleApps { get; init; }
    public required DateTimeOffset Now { get; init; }
    public required CandidateFilter Filter { get; init; }
    public SearchTerm? Term { get; init; }

    /// <summary><c>vacancyIds</c> задано: порожній список видимих (усі чужі) дає порожній результат, а не помилку.</summary>
    public bool VacancyActive { get; init; }
    public List<Guid> VacancyIds { get; init; } = [];
    public List<string> Stages { get; init; } = [];
    public List<ApplicationStatus> Statuses { get; init; } = [];
    public List<Guid>? SourceIds { get; init; }
    public bool RecruiterActive { get; init; }
    public List<Guid?> RecruiterIds { get; init; } = [];
    public List<string> Cities { get; init; } = [];
    public DateTimeOffset? CreatedFrom { get; init; }
    public DateTimeOffset? CreatedToExclusive { get; init; }
}

/// <summary>
/// Побудова запитів пошуку кандидатів. Усе рахується в SQL в області видимості користувача (<see cref="Visibility"/>): список,
/// кількість, лічильники фасетів і лічильники видів ходять тими самими предикатами, тож розбіжності між ними неможливі.
/// </summary>
internal sealed class CandidateSearchEngine(
    RecruitingDbContext db, Visibility visibility, ICurrentUser user, TimeProvider time, IAccessDirectory access)
{
    // Область користувача однакова для всіх запитів цього HTTP-запиту (лічильники видів рахують десятки планів).
    private IQueryable<Candidate>? _visible;
    private IQueryable<JobApplication>? _visibleApps;

    public async Task<SearchPlan> Plan(CandidateFilter? input, SearchTerm? term, CancellationToken ct)
    {
        var filter = CandidateFilterRules.Normalize(input);
        var errors = new List<ValidationFailure>();

        var stages = filter.Stages?.ToList() ?? [];
        if (stages.Count > 0)
        {
            var known = await db.Stages.AsNoTracking().Where(s => stages.Contains(s.Code)).Select(s => s.Code).ToListAsync(ct);
            if (stages.Except(known).Any()) errors.Add(new ValidationFailure("filter.stages", "Невідомий код етапу."));
        }
        List<Guid>? sourceIds = null;
        if (filter.Sources is { Count: > 0 } codes)
        {
            var known = await db.Sources.AsNoTracking().Where(s => codes.Contains(s.Code)).Select(s => s.Id).ToListAsync(ct);
            if (known.Count != codes.Count) errors.Add(new ValidationFailure("filter.sources", "Невідоме джерело кандидата."));
            sourceIds = known;
        }
        if (errors.Count > 0) throw new ValidationException(errors);

        var vacancyIds = new List<Guid>();
        if (filter.VacancyIds is { Count: > 0 } requested)
        {
            // Вакансії поза областю тихо відкидаються: фільтром не можна перевірити, чи існує чужа вакансія.
            var visible = await visibility.Vacancies(RecruitingPermissions.CandidateRead, ct);
            vacancyIds = await visible.Where(v => requested.Contains(v.Id)).Select(v => v.Id).ToListAsync(ct);
        }

        var recruiters = new List<Guid?>();
        foreach (var value in filter.RecruiterIds ?? [])
        {
            if (value == CandidateFilterRules.Me) { if (user.UserId is { } me) recruiters.Add(me); }
            else recruiters.Add(Guid.Parse(value));
        }

        var now = time.GetUtcNow();
        var (from, to) = CreatedRange.Resolve(filter.Created, now);
        return new SearchPlan
        {
            Visible = _visible ??= (await visibility.Candidates(RecruitingPermissions.CandidateRead, ct)).AsNoTracking().Where(c => c.MergedIntoId == null),
            VisibleApps = _visibleApps ??= await visibility.Applications(RecruitingPermissions.CandidateRead, ct),
            Now = now,
            Filter = filter,
            Term = term,
            VacancyActive = filter.VacancyIds is { Count: > 0 },
            VacancyIds = vacancyIds,
            Stages = stages,
            Statuses = (filter.ApplicationStatuses ?? []).Select(s => Enum.Parse<ApplicationStatus>(s, ignoreCase: true)).ToList(),
            SourceIds = sourceIds,
            RecruiterActive = filter.RecruiterIds is { Count: > 0 },
            RecruiterIds = recruiters,
            Cities = filter.Cities?.ToList() ?? [],
            CreatedFrom = from,
            CreatedToExclusive = to
        };
    }

    // ---- Предикати ----

    private static bool Has(string field, string? except) => except != field;

    /// <summary>Чи задано хоч один фільтр рівня найму (крім виключеного поля).</summary>
    private static bool HasAppFilter(SearchPlan p, string? except) =>
        (Has("vacancy", except) && p.VacancyActive) || (Has("stage", except) && p.Stages.Count > 0) || p.Statuses.Count > 0
        || (Has("recruiter", except) && p.RecruiterActive) || (Has("overdue", except) && p.Filter.Overdue is not null)
        || p.Filter.Shortlisted is not null;

    /// <summary>
    /// Видимі найми, що задовольняють фільтри рівня найму разом (один і той самий найм), крім фільтра поля <paramref name="except"/>.
    /// </summary>
    public IQueryable<JobApplication> Apps(SearchPlan p, string? except = null)
    {
        var q = p.VisibleApps;
        if (Has("vacancy", except) && p.VacancyActive)
        {
            var ids = p.VacancyIds;
            q = q.Where(a => ids.Contains(a.VacancyId));
        }
        if (Has("stage", except) && p.Stages.Count > 0)
        {
            var stages = p.Stages;
            q = q.Where(a => stages.Contains(a.StageCode));
        }
        if (p.Statuses.Count > 0)
        {
            var statuses = p.Statuses;
            q = q.Where(a => statuses.Contains(a.Status));
        }
        if (Has("recruiter", except) && p.RecruiterActive)
        {
            var recruiters = p.RecruiterIds;
            q = q.Where(a => recruiters.Contains(a.RecruiterId));
        }
        if (Has("overdue", except) && p.Filter.Overdue is { } overdue)
        {
            var now = p.Now;
            q = overdue
                ? q.Where(a => a.Status == ApplicationStatus.Active && a.SlaDueAt != null && a.SlaDueAt < now)
                : q.Where(a => a.Status == ApplicationStatus.Active && (a.SlaDueAt == null || a.SlaDueAt >= now));
        }
        if (p.Filter.Shortlisted is { } shortlisted)
            q = shortlisted ? q.Where(a => a.ShortlistedAt != null) : q.Where(a => a.ShortlistedAt == null);
        return q;
    }

    /// <summary>Ідентифікатори кандидатів за рядком пошуку (видимість накладає зовнішній запит).</summary>
    private IQueryable<Guid> SearchIds(SearchPlan p, SearchTerm term)
    {
        IQueryable<Guid>? result = null;
        void Add(IQueryable<Guid> q) => result = result is null ? q : result.Union(q);

        if (term.Id is { } id)
        {
            Add(db.Candidates.Where(c => c.Id == id).Select(c => c.Id));
            Add(p.VisibleApps.Where(a => a.Id == id).Select(a => a.CandidateId));
        }
        if (term.CandidateNumber is { } number) Add(db.Candidates.Where(c => c.Number == number).Select(c => c.Id));
        if (term.ApplicationNumber is { } appNumber) Add(p.VisibleApps.Where(a => a.Number == appNumber).Select(a => a.CandidateId));
        if (term.PhoneDigits is { } digits)
        {
            var pattern = $"%{digits}%";
            Add(db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Phone && EF.Functions.Like(i.Value, pattern)).Select(i => i.CandidateId));
        }
        if (term.Email is { } email)
        {
            var pattern = $"%{EscapeLike(email)}%";
            Add(db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Email && EF.Functions.Like(i.Value, pattern, "\\")).Select(i => i.CandidateId));
        }
        if (term.Name is { } name)
        {
            var pattern = $"%{EscapeLike(name)}%";
            Add(db.CandidateIdentities.Where(i => i.Kind == IdentityKind.Name && EF.Functions.Like(i.Value, pattern, "\\")).Select(i => i.CandidateId));
        }
        return result ?? db.Candidates.Where(_ => false).Select(c => c.Id);
    }

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>Кандидати, що задовольняють умови рівня кандидата (пошук, джерело, місто, дата, «є активний найм»), без умов найму.</summary>
    public IQueryable<Candidate> CandidateLevel(SearchPlan p, string? except = null)
    {
        var q = p.Visible;
        if (p.Term is { } term)
        {
            var ids = SearchIds(p, term);
            q = q.Where(c => ids.Contains(c.Id));
        }
        if (Has("source", except) && p.SourceIds is { } sources) q = q.Where(c => sources.Contains(c.SourceId));
        if (p.Cities.Count > 0)
        {
            var cities = p.Cities;
            q = q.Where(c => c.City != null && cities.Contains(c.City));
        }
        if (p.CreatedFrom is { } from) q = q.Where(c => c.CreatedAt >= from);
        if (p.CreatedToExclusive is { } to) q = q.Where(c => c.CreatedAt < to);
        if (p.Filter.InReserve is { } reserve) q = reserve ? q.Where(c => c.ReserveSince != null) : q.Where(c => c.ReserveSince == null);
        if (p.Filter.HasActiveApplication is { } hasActive)
        {
            var apps = p.VisibleApps;
            q = hasActive
                ? q.Where(c => apps.Any(a => a.CandidateId == c.Id && a.Status == ApplicationStatus.Active))
                : q.Where(c => !apps.Any(a => a.CandidateId == c.Id && a.Status == ApplicationStatus.Active));
        }
        return q;
    }

    /// <summary>Кандидати результату: умови рівня кандидата й наявність видимого найму, що проходить усі фільтри найму.</summary>
    public IQueryable<Candidate> Candidates(SearchPlan p, string? except = null)
    {
        var q = CandidateLevel(p, except);
        if (HasAppFilter(p, except))
        {
            var apps = Apps(p, except);
            q = q.Where(c => apps.Any(a => a.CandidateId == c.Id));
        }
        return q;
    }

    public Task<int> Count(SearchPlan p, CancellationToken ct) => Candidates(p).CountAsync(ct);

    // ---- Сторінка ----

    /// <summary>Рядок сторінки: ключі сортування й поля списку; найми підвантажуються окремо для рядків сторінки.</summary>
    internal sealed class Row
    {
        public Guid Id { get; set; }
        public long Number { get; set; }
        public string FullName { get; set; } = "";
        public string? Email { get; set; }
        public List<string> Phones { get; set; } = [];
        public string? City { get; set; }
        public Guid SourceId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? NextDue { get; set; }
        public DateTimeOffset? ReserveSince { get; set; }
    }

    /// <summary>Колація ICU для ПІБ (міграція CandidateSearch гарантує її наявність у кластері).</summary>
    public const string NameCollation = "uk-UA-x-icu";

    public IQueryable<Row> Rows(SearchPlan p)
    {
        var apps = p.VisibleApps;
        return Candidates(p).Select(c => new Row
        {
            Id = c.Id, Number = c.Number, FullName = c.FullName, Email = c.Email, Phones = c.Phones, City = c.City,
            SourceId = c.SourceId, CreatedAt = c.CreatedAt, ReserveSince = c.ReserveSince,
            // Найближчий строк серед видимих активних наймів: денормалізація розкрила б чужі найми.
            NextDue = apps.Where(a => a.CandidateId == c.Id && a.Status == ApplicationStatus.Active && a.SlaDueAt != null).Min(a => a.SlaDueAt)
        });
    }

    /// <summary>
    /// Рядки після точки курсора в напрямі <paramref name="asc"/> з повним порядком <c>(поле, id)</c>. Умова курсора — порівняння
    /// рядкових значень <c>(поле, id) &gt; (v, id)</c>: його PostgreSQL бере як межу індексу (<c>ix_candidate_live_name</c>,
    /// <c>ix_candidate_live_number</c>). <c>null</c> у <c>nextDueAt</c> стоїть наприкінці при <c>asc</c> і на початку при <c>desc</c>
    /// (так само сортує PostgreSQL); це обчислене поле без індексу, тож для нього умова розписана явно.
    /// </summary>
    public IQueryable<Row> Page(IQueryable<Row> rows, SortField field, bool asc, CandidateCursor? cursor)
    {
        var id = cursor?.Id ?? Guid.Empty;
        var has = cursor is not null;
        switch (field)
        {
            case SortField.CreatedAt:
                if (has) rows = asc ? rows.Where(r => r.Id.CompareTo(id) > 0) : rows.Where(r => r.Id.CompareTo(id) < 0);
                return asc ? rows.OrderBy(r => r.Id) : rows.OrderByDescending(r => r.Id);
            case SortField.Number:
            {
                if (has)
                {
                    var n = cursor!.NumberValue();
                    rows = asc
                        ? rows.Where(r => EF.Functions.GreaterThan(ValueTuple.Create(r.Number, r.Id), ValueTuple.Create(n, id)))
                        : rows.Where(r => EF.Functions.LessThan(ValueTuple.Create(r.Number, r.Id), ValueTuple.Create(n, id)));
                }
                return asc ? rows.OrderBy(r => r.Number).ThenBy(r => r.Id) : rows.OrderByDescending(r => r.Number).ThenByDescending(r => r.Id);
            }
            case SortField.FullName:
            {
                if (has)
                {
                    var name = cursor!.NameValue();
                    rows = asc
                        ? rows.Where(r => EF.Functions.GreaterThan(
                            ValueTuple.Create(EF.Functions.Collate(r.FullName, NameCollation), r.Id), ValueTuple.Create(name, id)))
                        : rows.Where(r => EF.Functions.LessThan(
                            ValueTuple.Create(EF.Functions.Collate(r.FullName, NameCollation), r.Id), ValueTuple.Create(name, id)));
                }
                return asc
                    ? rows.OrderBy(r => EF.Functions.Collate(r.FullName, NameCollation)).ThenBy(r => r.Id)
                    : rows.OrderByDescending(r => EF.Functions.Collate(r.FullName, NameCollation)).ThenByDescending(r => r.Id);
            }
            default:
            {
                if (has)
                {
                    var due = cursor!.DueValue();
                    if (asc)
                        rows = due is { } d
                            ? rows.Where(r => r.NextDue == null || r.NextDue > d || (r.NextDue == d && r.Id.CompareTo(id) > 0))
                            : rows.Where(r => r.NextDue == null && r.Id.CompareTo(id) > 0);
                    else
                        rows = due is { } d2
                            ? rows.Where(r => r.NextDue != null && (r.NextDue < d2 || (r.NextDue == d2 && r.Id.CompareTo(id) < 0)))
                            : rows.Where(r => r.NextDue != null || r.Id.CompareTo(id) < 0);
                }
                return asc ? rows.OrderBy(r => r.NextDue).ThenBy(r => r.Id) : rows.OrderByDescending(r => r.NextDue).ThenByDescending(r => r.Id);
            }
        }
    }

    // ---- Фасети ----

    /// <summary>
    /// Лічильники фасетів. <paramref name="arm"/> викликається перед кожним запитом до БД (бюджет часу, <see cref="QueryBudget"/>).
    /// </summary>
    public async Task<List<FacetDto>> Facets(SearchPlan p, int maxOptions, Func<Task> arm, CancellationToken ct)
    {
        var facets = new List<FacetDto>();
        await arm();
        var stageNames = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Name, ct);

        // Кандидати без умов найму: умови найму накладає Apps(…, поле) на самі найми, тож найм і кандидат рахуються разом.
        var candidateIds = CandidateLevel(p).Select(c => c.Id);

        await arm();
        var byStage = await Apps(p, "stage").Where(a => candidateIds.Contains(a.CandidateId))
            .GroupBy(a => a.StageCode).Select(g => new { Key = g.Key, Count = g.Select(a => a.CandidateId).Distinct().Count() }).ToListAsync(ct);
        facets.Add(new FacetDto("stage", Options(
            byStage.Select(x => (x.Key, stageNames.GetValueOrDefault(x.Key, x.Key), x.Count)),
            p.Stages, v => v, v => stageNames.GetValueOrDefault(v, v), maxOptions)));

        await arm();
        var byVacancy = await Apps(p, "vacancy").Where(a => candidateIds.Contains(a.CandidateId))
            .GroupBy(a => a.VacancyId).Select(g => new { Key = g.Key, Count = g.Select(a => a.CandidateId).Distinct().Count() }).ToListAsync(ct);
        var vacancyIds = byVacancy.Select(x => x.Key).Concat(p.VacancyIds).Distinct().ToList();
        var visibleVacancies = await visibility.Vacancies(RecruitingPermissions.CandidateRead, ct);
        await arm();
        var titles = await visibleVacancies
            .Where(v => vacancyIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Title, ct);
        facets.Add(new FacetDto("vacancy", Options(
            byVacancy.Where(x => titles.ContainsKey(x.Key)).Select(x => (x.Key.ToString(), titles[x.Key], x.Count)),
            p.VacancyIds.Select(v => v.ToString()).ToList(), v => v, v => titles.GetValueOrDefault(Guid.Parse(v), ""), maxOptions, skipUnknownSelected: true)));

        await arm();
        var sources = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => (s.Code, s.Name), ct);
        await arm();
        var bySource = await Candidates(p, "source").GroupBy(c => c.SourceId).Select(g => new { Key = g.Key, Count = g.Count() }).ToListAsync(ct);
        var sourceNames = sources.Values.ToDictionary(s => s.Code, s => s.Name);
        facets.Add(new FacetDto("source", Options(
            bySource.Where(x => sources.ContainsKey(x.Key)).Select(x => (sources[x.Key].Code, sources[x.Key].Name, x.Count)),
            p.Filter.Sources ?? [], v => v, v => sourceNames.GetValueOrDefault(v, v), maxOptions)));

        await arm();
        var byRecruiter = await Apps(p, "recruiter").Where(a => a.RecruiterId != null && candidateIds.Contains(a.CandidateId))
            .GroupBy(a => a.RecruiterId!.Value).Select(g => new { Key = g.Key, Count = g.Select(a => a.CandidateId).Distinct().Count() }).ToListAsync(ct);
        var selectedRecruiters = p.RecruiterIds.Where(r => r is not null).Select(r => r!.Value).ToList();
        // Підпис отримують лише рекрутери з видимих наймів (і сам користувач): ім'я довільного id з фільтра не розкриваємо,
        // так само як назву чужої вакансії. Вибраний невідомий рекрутер у фасет не потрапляє.
        var labelled = byRecruiter.Select(x => x.Key).ToHashSet();
        if (user.UserId is { } self) labelled.Add(self);
        var unlabelled = selectedRecruiters.Where(r => !labelled.Contains(r)).ToList();
        if (unlabelled.Count > 0)
        {
            await arm();
            labelled.UnionWith(await p.VisibleApps.Where(a => a.RecruiterId != null && unlabelled.Contains(a.RecruiterId.Value))
                .Select(a => a.RecruiterId!.Value).Distinct().ToListAsync(ct));
        }
        var userIds = byRecruiter.Select(x => x.Key).Concat(selectedRecruiters.Where(labelled.Contains)).Distinct().ToList();
        var names = userIds.Count == 0 ? [] : (await access.GetUsers(userIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        facets.Add(new FacetDto("recruiter", Options(
            byRecruiter.Select(x => (x.Key.ToString(), names.GetValueOrDefault(x.Key, "—"), x.Count)),
            selectedRecruiters.Select(r => r.ToString()).ToList(), v => v,
            v => labelled.Contains(Guid.Parse(v)) ? names.GetValueOrDefault(Guid.Parse(v), "—") : "", maxOptions, skipUnknownSelected: true)));

        var now = p.Now;
        var overdueApps = Apps(p, "overdue").Where(a => candidateIds.Contains(a.CandidateId));
        await arm();
        var overdueCount = await overdueApps.Where(a => a.Status == ApplicationStatus.Active && a.SlaDueAt != null && a.SlaDueAt < now)
            .Select(a => a.CandidateId).Distinct().CountAsync(ct);
        await arm();
        var onTimeCount = await overdueApps.Where(a => a.Status == ApplicationStatus.Active && (a.SlaDueAt == null || a.SlaDueAt >= now))
            .Select(a => a.CandidateId).Distinct().CountAsync(ct);
        facets.Add(new FacetDto("overdue",
        [
            new("true", "Прострочені", overdueCount, p.Filter.Overdue == true),
            new("false", "Не прострочені", onTimeCount, p.Filter.Overdue == false)
        ]));
        return facets;
    }

    /// <summary>За спаданням лічильника, до <paramref name="max"/> варіантів; вибрані варіанти завжди повертаються, навіть з нулем.</summary>
    private static List<FacetOptionDto> Options(
        IEnumerable<(string Value, string Label, int Count)> counted, IReadOnlyList<string> selected, Func<string, string> key,
        Func<string, string> label, int max, bool skipUnknownSelected = false)
    {
        var selectedSet = selected.ToHashSet();
        var options = counted.Where(c => c.Count > 0).OrderByDescending(c => c.Count).ThenBy(c => c.Label, StringComparer.CurrentCulture)
            .Take(max).Select(c => new FacetOptionDto(c.Value, c.Label, c.Count, selectedSet.Contains(c.Value))).ToList();
        foreach (var value in selected)
        {
            if (options.Any(o => o.Value == value)) continue;
            var text = label(key(value));
            if (skipUnknownSelected && text.Length == 0) continue;
            options.Add(new FacetOptionDto(value, text, 0, true));
        }
        return options;
    }
}
