using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

public static class MandatoryStates
{
    public const string Missing = "missing";
    public const string Expired = "expired";
    public const string Expiring = "expiring";
    public const string Valid = "valid";

    /// <summary>За скільки днів до кінця строку вид показується як «скоро спливає».</summary>
    public const int ExpiringDays = 60;

    /// <summary>Строк діє включно з останнім днем. Одноразовий вид з фактом діє безстроково.</summary>
    public static (string State, DateOnly? ValidUntil) Of(int? periodicityMonths, DateOnly? lastCompletedOn, DateOnly today)
    {
        if (lastCompletedOn is not { } last) return (Missing, null);
        if (periodicityMonths is not { } months) return (Valid, null);
        var until = last.AddMonths(months);
        return (until < today ? Expired : until <= today.AddDays(ExpiringDays) ? Expiring : Valid, until);
    }
}

/// <summary>
/// Обов'язкове навчання для працівника (БВ-21) і керівника (БВ-22). Прав не перевіряє: особу або область передає <see cref="LearningViews"/>.
/// </summary>
internal sealed class MandatoryTraining(DevelopmentDbContext db, LearningPeople people, TrainingDashboard dashboard, IMetricFacts org, TimeProvider time)
{
    private const int MaxEvents = 10;

    /// <summary>Види, які охоплюють особу за її основним місцем роботи, зі строком дії; спершу ті, що потребують уваги.</summary>
    public async Task<List<LearningMyMandatoryDto>> Mine(Guid me, CancellationToken ct)
    {
        if ((await people.Placements([me], ct)).GetValueOrDefault(me) is not { Active: true, DepartmentId: { } department, PositionId: { } positionId }) return [];
        var enterprise = (await org.ListDepartments(ct)).FirstOrDefault(d => d.Id == department)?.EnterpriseId ?? Guid.Empty;
        var position = (await org.ListPositions(ct)).FirstOrDefault(p => p.Id == positionId);
        var courses = (await db.Courses.AsNoTracking().Where(c => c.IsMandatory && c.Status == CourseStatuses.Active).ToListAsync(ct))
            .Where(c => NeedRules.Covered(c, positionId, position?.Category, position?.Function, enterprise)).ToList();
        var ids = courses.Select(c => c.Id).ToList();
        var last = await db.Completions.AsNoTracking().Where(c => c.PersonId == me && ids.Contains(c.CourseId)).GroupBy(c => c.CourseId)
            .Select(g => new { g.Key, On = g.Max(c => c.CompletedOn) }).ToDictionaryAsync(x => x.Key, x => x.On, ct);
        var next = (await MyEvents(me).Where(e => ids.Contains(e.CourseId)).Select(e => new { e.CourseId, e.StartsAt }).ToListAsync(ct))
            .GroupBy(e => e.CourseId).ToDictionary(g => g.Key, g => g.Min(e => e.StartsAt));
        var today = Kyiv.Today(time);
        return courses.Select(c =>
            {
                DateOnly? on = last.TryGetValue(c.Id, out var d) ? d : null;
                var (state, until) = MandatoryStates.Of(c.PeriodicityMonths, on, today);
                return new LearningMyMandatoryDto(c.Id, c.Title, state, on, until, c.PeriodicityMonths, next.TryGetValue(c.Id, out var at) ? at : null);
            })
            .OrderBy(x => x.State switch { MandatoryStates.Expired => 0, MandatoryStates.Missing => 1, MandatoryStates.Expiring => 2, _ => 3 })
            .ThenBy(x => x.ValidUntil ?? DateOnly.MaxValue).ThenBy(x => x.CourseTitle, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Найближчий захід, на який записано особу (той, що триває, теж).</summary>
    public async Task<LearningMyNextEventDto?> NextEvent(Guid me, CancellationToken ct)
    {
        var e = await MyEvents(me).OrderBy(e => e.StartsAt).ThenBy(e => e.Id).FirstOrDefaultAsync(ct);
        if (e is null) return null;
        var course = await db.Courses.AsNoTracking().Where(c => c.Id == e.CourseId).Select(c => c.Title).FirstAsync(ct);
        var responsible = (await people.Cards([e.ResponsiblePersonId], ct)).GetValueOrDefault(e.ResponsiblePersonId)?.FullName;
        return new LearningMyNextEventDto(e.Id, course, e.StartsAt, e.EndsAt, e.Status, e.Location, e.OnlineLinkText, responsible);
    }

    /// <summary>Захід, що вже скінчився, але чекає на факт, найближчим не є.</summary>
    private IQueryable<TrainingEvent> MyEvents(Guid me)
    {
        var now = time.GetUtcNow();
        return db.TrainingEvents.AsNoTracking().Where(e => e.EndsAt >= now && (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress)
                                                    && db.TrainingParticipants.Any(p => p.EventId == e.Id && p.PersonId == me));
    }

    /// <summary>
    /// Показники області за поточний рік, лише кількості. Потреба й «пройшли» — ті самі, що на дашборді HR; «строк сплив» і «ще не проходили» — стан
    /// на сьогодні (вид із коротким строком може бути пройдений цього року й уже спливти), «записані» — серед тих, хто не пройшов або чий строк сплив.
    /// </summary>
    public async Task<LearningTeamMandatoryDto> Team(DepartmentScope scope, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var ids = scope.DepartmentIds.ToList();
        var events = await UpcomingEvents(scope, ids, ct);
        if (await dashboard.Need(today.Year, today, new TrainingStatFilter(), scope, ct) is not { } need)
            return new LearningTeamMandatoryDto(today.Year, null, 0, 0, 0, null, 0, 0, 0, [], events.Items, events.Total);

        var q = db.NeedPeople.AsNoTracking().Where(p => p.CalcId == need.CalcId);
        if (!scope.Unrestricted) q = q.Where(p => ids.Contains(p.DepartmentId));
        var now = time.GetUtcNow();
        // Стан — за останнім проходженням на сьогодні, а не за строком з розрахунку: проходження могли внести пізніше, а короткий строк — сплинути ще цього року.
        var open = await TrainingDashboard.Pairs(db, q, today.Year, today)
            .Select(x => new
            {
                x.CourseId, x.PersonId, x.Done, Months = db.Courses.Where(c => c.Id == x.CourseId).Select(c => c.PeriodicityMonths).First(),
                Last = db.Completions.Where(c => c.CourseId == x.CourseId && c.PersonId == x.PersonId).Max(c => (DateOnly?)c.CompletedOn)
            })
            .Select(x => new { x.CourseId, x.PersonId, x.Done, Never = x.Last == null, Expired = x.Last != null && x.Months != null && x.Last.Value.AddMonths(x.Months.Value) < today })
            .Where(x => !x.Done || x.Expired)
            .Select(x => new
            {
                x.CourseId, x.Never, x.Expired,
                Enrolled = db.TrainingParticipants.Any(p => p.PersonId == x.PersonId && db.TrainingEvents.Any(e => e.Id == p.EventId && e.CourseId == x.CourseId && e.EndsAt >= now
                                                                                             && (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress)))
            })
            .GroupBy(x => x.CourseId)
            .Select(g => new { g.Key, Enrolled = g.Count(x => x.Enrolled), Expired = g.Count(x => x.Expired), Never = g.Count(x => x.Never) }).ToDictionaryAsync(x => x.Key, ct);
        var courseIds = need.Rows.Select(r => r.CourseId).Distinct().ToList();
        var titles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var rows = need.Rows.GroupBy(r => r.CourseId).Select(g =>
            {
                var o = open.GetValueOrDefault(g.Key);
                return new LearningTeamMandatoryRowDto(g.Key, titles.GetValueOrDefault(g.Key) ?? "—", g.Sum(r => r.Need), g.Sum(r => r.Done), o?.Enrolled ?? 0, o?.Expired ?? 0, o?.Never ?? 0);
            })
            .OrderByDescending(r => r.Expired).ThenByDescending(r => r.Need - r.Done).ThenBy(r => r.CourseTitle, StringComparer.CurrentCulture).ToList();
        return new LearningTeamMandatoryDto(today.Year, need.CalculatedAt, need.People, rows.Sum(r => r.Need), rows.Sum(r => r.Done), TrainingDashboard.Percent(need.Rows),
            rows.Sum(r => r.Enrolled), rows.Sum(r => r.Expired), rows.Sum(r => r.Never), rows, events.Items, events.Total);
    }

    private async Task<(List<LearningTeamEventDto> Items, int Total)> UpcomingEvents(DepartmentScope scope, List<Guid> ids, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var q = db.TrainingEvents.AsNoTracking().Where(e => e.EndsAt >= now && (e.Status == TrainingEventStatuses.Planned || e.Status == TrainingEventStatuses.InProgress)
                                                            && db.TrainingParticipants.Any(p => p.EventId == e.Id && (scope.Unrestricted || ids.Contains(p.DepartmentId))));
        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Take(MaxEvents)
            .Select(e => new LearningTeamEventDto(e.Id, db.Courses.Where(c => c.Id == e.CourseId).Select(c => c.Title).First(), e.StartsAt, e.EndsAt, e.Status, e.Location,
                db.TrainingParticipants.Count(p => p.EventId == e.Id && (scope.Unrestricted || ids.Contains(p.DepartmentId))))).ToListAsync(ct);
        return (items, total);
    }
}

/// <summary><c>State</c>: missing — ще не проходив, expired — строк сплив, expiring — спливає за 60 днів, valid. <c>ValidUntil</c> null — безстроково або проходження немає.</summary>
public sealed record LearningMyMandatoryDto(Guid CourseId, string CourseTitle, string State, DateOnly? LastCompletedOn, DateOnly? ValidUntil, int? PeriodicityMonths, DateTimeOffset? NextEventAt);

public sealed record LearningMyNextEventDto(
    Guid Id, string CourseTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, string? Location, string? OnlineLinkText, string? ResponsibleName);

/// <summary><c>CalculatedAt</c> null — потребу цього року ще не розраховано. Кількості пар «людина × вид», <c>People</c> — люди.</summary>
public sealed record LearningTeamMandatoryDto(
    int Year, DateTimeOffset? CalculatedAt, int People, int Need, int Done, int? Percent, int Enrolled, int Expired, int Never,
    IReadOnlyList<LearningTeamMandatoryRowDto> Rows, IReadOnlyList<LearningTeamEventDto> Events, int EventsTotal);

public sealed record LearningTeamMandatoryRowDto(Guid CourseId, string CourseTitle, int Need, int Done, int Enrolled, int Expired, int Never);

/// <summary><c>Participants</c> — записані лише з області читача.</summary>
public sealed record LearningTeamEventDto(Guid Id, string CourseTitle, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, string? Location, int Participants);
