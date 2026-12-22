using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>
/// Аналітика підбору (БВ-19) і звіт керівнику (БВ-20) за період, дати за Києвом включно. Рахує лише видимі користувачу найми й вакансії,
/// тож керівник бачить свій підрозділ, а HR — усе підприємство. ПІБ кандидатів, причини відмов і зарплати не віддає.
/// </summary>
public sealed record RecruitingAnalyticsQuery(DateOnly? From, DateOnly? To, Guid? DepartmentId, Guid? VacancyId, Guid? RecruiterId) : IQuery<RecruitingAnalyticsDto>;

/// <summary>Підсумок. <c>AvgDaysToHire</c> — від отримання резюме до найму для найнятих у періоді; <c>AvgDaysToClose</c> — від відкриття до закриття вакансій, закритих у періоді.</summary>
public sealed record AnalyticsSummaryDto(
    int Candidates, int Applications, int Relevant, int Hired, int Rejected, int ActiveNow, int OverdueNow, int VacanciesOpen, int VacanciesClosed,
    double? AvgDaysToHire, double? AvgDaysToClose);

/// <summary>
/// Етап воронки. <c>Reached</c> — скільки заявок періоду дійшли до етапу або далі; <c>FromPrevious</c> і <c>FromFirst</c> — конверсія у відсотках.
/// <c>AvgDays</c> і <c>OverdueShare</c> — за перебуваннями на етапі, що завершилися в періоді.
/// </summary>
public sealed record AnalyticsStageDto(
    string Code, string Name, int Reached, double? FromPrevious, double? FromFirst, double? AvgDays, int Finished, double? OverdueShare, int Now, int? SlaDays);

public sealed record AnalyticsSourceDto(string Code, string Name, int Applications, int Relevant, int Hired, double? RelevantShare, double? HiredShare);

public sealed record AnalyticsRecruiterDto(Guid UserId, string Name, int Applications, int Moves, int Interviews, int Hired, int ActiveNow, int OverdueNow);

/// <summary>Вакансія у звіті керівника. <c>AwaitingDecision</c> — активні на співбесіді з керівником чи далі без рішення керівника.</summary>
public sealed record AnalyticsVacancyDto(
    Guid Id, string Title, string DepartmentName, string Status, DateTimeOffset OpenedAt, DateTimeOffset? ClosedAt, int AgeDays, int Openings, int Hired,
    int Applications, int ActiveNow, int OverdueNow, int Approved, int Declined, int AwaitingDecision);

public sealed record AnalyticsRefDto(Guid Id, string Name);

public sealed record RecruitingAnalyticsDto(
    DateOnly From, DateOnly To, AnalyticsSummaryDto Summary, IReadOnlyList<AnalyticsStageDto> Stages, IReadOnlyList<AnalyticsSourceDto> Sources,
    IReadOnlyList<AnalyticsRecruiterDto> Recruiters, IReadOnlyList<AnalyticsVacancyDto> Vacancies, IReadOnlyList<AnalyticsRefDto> Departments,
    IReadOnlyList<AnalyticsRefDto> VacancyOptions, IReadOnlyList<AnalyticsRefDto> RecruiterOptions);

/// <summary>Перебування заявки на етапі; <c>Left</c> — null, доки заявка на ньому.</summary>
public readonly record struct StageVisit(Guid ApplicationId, string Stage, DateTimeOffset Entered, DateTimeOffset? Left);

/// <summary>Чисті розрахунки аналітики, без БД.</summary>
public static class AnalyticsMath
{
    /// <summary>Перебування з історії однієї заявки. Службове «знято» етапом не є, але завершує перебування на попередньому.</summary>
    public static IEnumerable<StageVisit> Visits(Guid applicationId, IEnumerable<(string To, DateTimeOffset At)> history)
    {
        (string To, DateTimeOffset At)? open = null;
        foreach (var step in history.OrderBy(h => h.At))
        {
            if (open is { } o) yield return new StageVisit(applicationId, o.To, o.At, step.At);
            open = step.To == StageCodes.Withdrawn ? null : step;
        }
        if (open is { } last) yield return new StageVisit(applicationId, last.To, last.At, null);
    }

    /// <summary>
    /// Найдальший етап, до якого дійшла заявка, як індекс у воронці (етапи без «відмови», за порядком). Пропущені етапи зараховуються:
    /// хто дійшов до оферу, той пройшов і скринінг. Повернення назад досягнутого не скасовує.
    /// </summary>
    public static int Furthest(IEnumerable<string> visited, IReadOnlyDictionary<string, int> order) =>
        visited.Select(v => order.GetValueOrDefault(v, -1)).DefaultIfEmpty(-1).Max();

    public static double? Percent(int part, int whole) => whole == 0 ? null : Math.Round(100.0 * part / whole, 1, MidpointRounding.AwayFromZero);

    public static double? Average(IReadOnlyCollection<double> values) =>
        values.Count == 0 ? null : Math.Round(values.Average(), 1, MidpointRounding.AwayFromZero);
}

/// <summary>Період звітів підбору за Києвом, включно; без дат — останні 90 днів, не довший за два роки.</summary>
internal static class AnalyticsPeriod
{
    private const int MaxDays = 366 * 2;

    public static (DateOnly From, DateOnly To) Resolve(DateOnly? fromInput, DateOnly? toInput, TimeProvider time)
    {
        var to = toInput ?? KyivCalendar.DateOf(time.GetUtcNow());
        var from = fromInput ?? to.AddDays(-89);
        if (from > to) throw new AppException("validation", "Початок періоду пізніше за кінець.");
        if (to.DayNumber - from.DayNumber > MaxDays) throw new AppException("validation", "Період не довший за два роки.");
        return (from, to);
    }
}

internal sealed class RecruitingAnalyticsHandler(RecruitingDbContext db, Visibility visibility, IAccessDirectory access, TimeProvider time)
    : IQueryHandler<RecruitingAnalyticsQuery, RecruitingAnalyticsDto>
{
    /// <summary>Від цього етапу кандидат вважається релевантним: пройшов скринінг. Short list теж робить релевантним.</summary>
    private const string RelevantFrom = StageCodes.HrInterview;

    public async Task<RecruitingAnalyticsDto> Handle(RecruitingAnalyticsQuery query, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (from, to) = AnalyticsPeriod.Resolve(query.From, query.To, time);
        var start = KyivCalendar.StartOf(from);
        var end = KyivCalendar.StartOf(to.AddDays(1));

        var visibleApps = await visibility.Applications(RecruitingPermissions.CandidateRead, ct);
        var visibleVacancies = await visibility.Vacancies(RecruitingPermissions.CandidateRead, ct);

        // Вибір фільтрів — з усього видимого за період, незалежно від самих фільтрів.
        var periodVacancies = await visibleVacancies.Where(v => v.OpenedAt < end && (v.ClosedAt == null || v.ClosedAt >= start))
            .Select(v => new { v.Id, v.Title, v.DepartmentId, v.DepartmentName, v.Status, v.OpenedAt, v.ClosedAt, v.Openings, v.HiredCount })
            .ToListAsync(ct);
        var recruiterIds = await visibleApps.Where(a => a.RecruiterId != null).Select(a => a.RecruiterId!.Value).Distinct().ToListAsync(ct);

        var filtered = visibleApps;
        if (query.DepartmentId is { } d) filtered = filtered.Where(a => a.DepartmentId == d);
        if (query.VacancyId is { } v0) filtered = filtered.Where(a => a.VacancyId == v0);
        if (query.RecruiterId is { } r) filtered = filtered.Where(a => a.RecruiterId == r);

        var apps = await filtered
            .Where(a => a.Status == ApplicationStatus.Active || db.Transitions.Any(t => t.ApplicationId == a.Id && t.ChangedAt >= start && t.ChangedAt < end))
            .Join(db.Candidates, a => a.CandidateId, c => c.Id, (a, c) => new
            {
                a.Id, a.CandidateId, a.VacancyId, a.StageCode, a.Status, a.RecruiterId, a.SlaDueAt, a.ShortlistedAt, c.SourceId
            })
            .ToListAsync(ct);
        var appIds = apps.Select(a => a.Id).ToList();
        var history = (await db.Transitions.AsNoTracking().Where(t => appIds.Contains(t.ApplicationId))
                .Select(t => new { t.ApplicationId, t.ToStage, t.ChangedAt, t.ChangedBy }).ToListAsync(ct))
            .ToLookup(t => t.ApplicationId);
        var decisions = (await db.Decisions.AsNoTracking().Where(x => appIds.Contains(x.ApplicationId))
                .Select(x => new { x.ApplicationId, x.Decision, x.CreatedAt }).ToListAsync(ct))
            .ToLookup(x => x.ApplicationId);
        var interviews = await db.Interviews.AsNoTracking()
            .Where(i => appIds.Contains(i.ApplicationId) && i.Status == InterviewStatuses.Done && i.StartsAt >= start && i.StartsAt < end)
            .Select(i => new { i.ApplicationId }).ToListAsync(ct);

        var allStages = await db.Stages.AsNoTracking().Where(s => s.Code != StageCodes.Rejected).OrderBy(s => s.SortOrder).ToListAsync(ct);
        var stages = allStages.Where(s => s.IsActive).ToList();
        var order = StageRules.FunnelIndex(allStages);
        // Співбесіду з HR вимкнено — релевантний той, хто дійшов до наступного після неї етапу.
        var relevantFrom = order.GetValueOrDefault(RelevantFrom, 1) + (stages.Any(s => s.Code == RelevantFrom) ? 0 : 1);
        var decisionFrom = order.GetValueOrDefault(RecruitingOverview.FinalistFromStage, int.MaxValue);

        bool InPeriod(DateTimeOffset at) => at >= start && at < end;
        var facts = apps.Select(a =>
        {
            var steps = history[a.Id].OrderBy(t => t.ChangedAt).ToList();
            var received = steps.Count > 0 ? steps[0].ChangedAt : (DateTimeOffset?)null;
            var furthest = AnalyticsMath.Furthest(steps.Select(t => t.ToStage), order);
            // Найм і відмова діють, лише якщо заявка й досі в цьому стані: скасований найм не рахуємо.
            var hiredAt = a.Status == ApplicationStatus.Hired ? steps.LastOrDefault(t => t.ToStage == StageCodes.Hired)?.ChangedAt : null;
            var rejectedAt = a.Status == ApplicationStatus.Rejected ? steps.LastOrDefault(t => t.ToStage == StageCodes.Rejected)?.ChangedAt : null;
            return new
            {
                a.Id, a.CandidateId, a.VacancyId, a.StageCode, a.RecruiterId, a.SourceId, Received = received, Furthest = furthest, HiredAt = hiredAt, RejectedAt = rejectedAt,
                InCohort = received is { } at && InPeriod(at),
                Relevant = a.ShortlistedAt is not null || furthest >= relevantFrom,
                Active = a.Status == ApplicationStatus.Active,
                Overdue = a.Status == ApplicationStatus.Active && SlaCalculator.IsOverdue(a.SlaDueAt, now),
                Visits = AnalyticsMath.Visits(a.Id, steps.Select(t => (t.ToStage, t.ChangedAt))).ToList(),
                Moves = steps.Skip(1).Where(t => InPeriod(t.ChangedAt) && t.ChangedBy != null).Select(t => t.ChangedBy!.Value).ToList()
            };
        }).ToList();
        var cohort = facts.Where(f => f.InCohort).ToList();
        var hired = facts.Where(f => f.HiredAt is { } at && InPeriod(at)).ToList();

        var vacancies = periodVacancies
            .Where(v => (query.DepartmentId is null || v.DepartmentId == query.DepartmentId) && (query.VacancyId is null || v.Id == query.VacancyId))
            .Where(v => query.RecruiterId is null || facts.Any(f => f.VacancyId == v.Id)).ToList();
        var closed = vacancies.Where(v => v.ClosedAt is { } at && InPeriod(at)).ToList();
        static double Days(DateTimeOffset a, DateTimeOffset b) => KyivCalendar.DateOf(b).DayNumber - KyivCalendar.DateOf(a).DayNumber;

        var summary = new AnalyticsSummaryDto(
            cohort.Select(f => f.CandidateId).Distinct().Count(), cohort.Count, cohort.Count(f => f.Relevant), hired.Count,
            facts.Count(f => f.RejectedAt is { } at && InPeriod(at)), facts.Count(f => f.Active), facts.Count(f => f.Overdue),
            vacancies.Count(v => v.Status == VacancyStatus.Open), closed.Count,
            AnalyticsMath.Average(hired.Where(f => f.Received is not null).Select(f => Days(f.Received!.Value, f.HiredAt!.Value)).ToList()),
            AnalyticsMath.Average(closed.Select(v => Days(v.OpenedAt, v.ClosedAt!.Value)).ToList()));

        var finished = facts.SelectMany(f => f.Visits).Where(v => v.Left is { } left && InPeriod(left)).ToLookup(v => v.Stage);
        var reached = stages.Select((_, i) => cohort.Count(f => f.Furthest >= i)).ToList();
        var stageRows = stages.Select((s, i) =>
        {
            var visits = s.IsTerminal ? [] : finished[s.Code].ToList();
            return new AnalyticsStageDto(s.Code, s.Name, reached[i],
                i == 0 ? null : AnalyticsMath.Percent(reached[i], reached[i - 1]), i == 0 ? null : AnalyticsMath.Percent(reached[i], reached[0]),
                AnalyticsMath.Average(visits.Select(v => (v.Left!.Value - v.Entered).TotalDays).ToList()), visits.Count,
                s.SlaDays is null ? null : AnalyticsMath.Percent(visits.Count(v => SlaCalculator.IsOverdue(SlaCalculator.DueAt(v.Entered, s.SlaDays), v.Left!.Value)), visits.Count),
                facts.Count(f => f.Active && f.StageCode == s.Code), s.SlaDays);
        }).ToList();

        var sourceNames = await db.Sources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => new { s.Code, s.Name }, ct);
        var sources = cohort.GroupBy(f => f.SourceId).Select(g =>
        {
            var (all, relevant, hires) = (g.Count(), g.Count(f => f.Relevant), g.Count(f => f.HiredAt is not null));
            return new AnalyticsSourceDto(sourceNames[g.Key].Code, sourceNames[g.Key].Name, all, relevant, hires,
                AnalyticsMath.Percent(relevant, all), AnalyticsMath.Percent(hires, all));
        }).OrderByDescending(s => s.Applications).ThenBy(s => s.Name).ToList();

        var movers = facts.SelectMany(f => f.Moves).ToLookup(x => x);
        var interviewed = interviews.Select(i => i.ApplicationId).ToLookup(x => x);
        var names = (await access.GetUsers(recruiterIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        string Name(Guid id) => names.GetValueOrDefault(id) ?? "—";
        var recruiters = facts.Where(f => f.RecruiterId is not null).GroupBy(f => f.RecruiterId!.Value)
            .Select(g => new AnalyticsRecruiterDto(g.Key, Name(g.Key), g.Count(f => f.InCohort), movers[g.Key].Count(),
                g.Sum(f => interviewed[f.Id].Count()), g.Count(f => f.HiredAt is { } at && InPeriod(at)), g.Count(f => f.Active), g.Count(f => f.Overdue)))
            .OrderByDescending(x => x.Applications).ThenBy(x => x.Name).ToList();

        var byVacancy = facts.ToLookup(f => f.VacancyId);
        var vacancyRows = vacancies.Select(v =>
        {
            var own = byVacancy[v.Id].ToList();
            var made = own.SelectMany(f => decisions[f.Id]).Where(x => InPeriod(x.CreatedAt)).ToList();
            return new AnalyticsVacancyDto(v.Id, v.Title, v.DepartmentName, v.Status, v.OpenedAt, v.ClosedAt, (int)Days(v.OpenedAt, v.ClosedAt ?? now),
                v.Openings, v.HiredCount, own.Count(f => f.InCohort), own.Count(f => f.Active), own.Count(f => f.Overdue),
                made.Count(x => x.Decision == DecisionKind.Approve), made.Count(x => x.Decision == DecisionKind.Reject),
                own.Count(f => f.Active && order.GetValueOrDefault(f.StageCode, -1) >= decisionFrom && !decisions[f.Id].Any()));
        }).OrderBy(v => v.Status == VacancyStatus.Open ? 0 : 1).ThenByDescending(v => v.AgeDays).ThenBy(v => v.Title).ToList();

        return new RecruitingAnalyticsDto(from, to, summary, stageRows, sources, recruiters, vacancyRows,
            periodVacancies.DistinctBy(v => v.DepartmentId).Select(v => new AnalyticsRefDto(v.DepartmentId, v.DepartmentName)).OrderBy(x => x.Name).ToList(),
            periodVacancies.Select(v => new AnalyticsRefDto(v.Id, v.Title)).OrderBy(x => x.Name).ToList(),
            recruiterIds.Select(id => new AnalyticsRefDto(id, Name(id))).OrderBy(x => x.Name).ToList());
    }
}
