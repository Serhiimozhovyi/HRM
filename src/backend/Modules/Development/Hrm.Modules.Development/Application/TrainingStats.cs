using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Одна участь: людина в заході чи інструктажі. Підрозділ і підприємство — знімок на час запису; функція й категорія — за посадою зараз (для звільнених — останньою).</summary>
internal sealed record TrainingParticipation(
    Guid SourceId, bool Briefing, string Status, Guid CourseId, Guid PersonId, Guid DepartmentId, Guid EnterpriseId, string? Function, string? Category, bool Planned, bool Attended, decimal Hours);

/// <summary>Захід періоду: проведений — за фактичною датою, решта — за запланованою.</summary>
internal sealed record TrainingPeriodEvent(Guid Id, Guid CourseId, string Status, DateOnly On, Guid? EnterpriseId, bool Rescheduled, decimal Hours);

/// <summary><c>Outside</c> — люди, яких немає в системі (Q-294): лише кількістю.</summary>
internal sealed record TrainingPeriodBriefing(Guid Id, Guid? CourseId, string Topic, DateOnly On, Guid DepartmentId, Guid EnterpriseId, int Named, int Outside, decimal Hours);

internal sealed record TrainingPeriod(IReadOnlyList<TrainingPeriodEvent> Events, IReadOnlyList<TrainingPeriodBriefing> Briefings, IReadOnlyList<TrainingParticipation> Participations);

internal sealed record TrainingStatFilter(Guid? EnterpriseId = null, string? Function = null, string? Category = null, Guid? CourseId = null)
{
    public bool ByPosition => Function is not null || Category is not null;
}

/// <summary>
/// Кількості обов'язкового навчання (БВ-17): люди й участі окремо, план і факт окремо, інструктажі окремо від заходів. Одна основа для дашборда й місячного звіту.
/// Прав не перевіряє: область передає викликач.
/// </summary>
internal sealed class TrainingStats(DevelopmentDbContext db, LearningPeople people, IMetricFacts org)
{
    /// <summary><paramref name="scope"/> null — уся компанія.</summary>
    public async Task<TrainingPeriod> Load(DateOnly from, DateOnly to, TrainingStatFilter f, DepartmentScope? scope, CancellationToken ct)
    {
        var start = Kyiv.StartOf(from);
        var end = Kyiv.StartOf(to.AddDays(1));
        var limited = scope is { Unrestricted: false };
        var allowed = limited ? scope!.DepartmentIds.ToList() : [];
        var events = await db.TrainingEvents.AsNoTracking()
            .Where(e => (e.Status == TrainingEventStatuses.Done ? e.ActualDate >= from && e.ActualDate <= to : e.StartsAt >= start && e.StartsAt < end)
                        && (f.CourseId == null || e.CourseId == f.CourseId))
            .Select(e => new { e.Id, e.CourseId, e.Status, e.StartsAt, e.ActualDate, e.EnterpriseId, e.RescheduleCount, e.DurationHours, e.ActualDurationHours }).ToListAsync(ct);
        var byId = events.ToDictionary(e => e.Id, e => new TrainingPeriodEvent(e.Id, e.CourseId, e.Status, e.ActualDate ?? Kyiv.DateOf(e.StartsAt), e.EnterpriseId, e.RescheduleCount > 0,
            e.ActualDurationHours ?? e.DurationHours));
        var eventIds = byId.Keys.ToList();
        var participants = await db.TrainingParticipants.AsNoTracking()
            .Where(p => eventIds.Contains(p.EventId) && (!limited || allowed.Contains(p.DepartmentId)) && (f.EnterpriseId == null || p.EnterpriseId == f.EnterpriseId))
            .Select(p => new { p.EventId, p.PersonId, p.DepartmentId, p.EnterpriseId, p.Planned, p.Attended }).ToListAsync(ct);

        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var briefings = (await db.Briefings.AsNoTracking()
                .Where(b => b.HeldOn >= from && b.HeldOn <= to && (!limited || allowed.Contains(b.DepartmentId)) && (f.CourseId == null || b.CourseId == f.CourseId))
                .Select(b => new { b.Id, b.CourseId, b.Topic, b.HeldOn, b.DepartmentId, b.ParticipantsCount, b.DurationHours }).ToListAsync(ct))
            .Where(b => f.EnterpriseId is null || enterpriseOf.GetValueOrDefault(b.DepartmentId) == f.EnterpriseId).ToDictionary(b => b.Id);
        var briefingIds = briefings.Keys.ToList();
        var briefed = await db.BriefingParticipants.AsNoTracking().Where(p => briefingIds.Contains(p.BriefingId)).ToListAsync(ct);

        var positionOf = await Positions(participants.Select(p => p.PersonId).Concat(briefed.Select(p => p.PersonId)), ct);
        var rows = new List<TrainingParticipation>(participants.Count + briefed.Count);
        foreach (var p in participants)
        {
            var e = byId[p.EventId];
            var position = positionOf.GetValueOrDefault(p.PersonId);
            rows.Add(new TrainingParticipation(e.Id, false, e.Status, e.CourseId, p.PersonId, p.DepartmentId, p.EnterpriseId, position?.Function, position?.Category, p.Planned, p.Attended == true, e.Hours));
        }
        foreach (var p in briefed)
        {
            var b = briefings[p.BriefingId];
            var position = positionOf.GetValueOrDefault(p.PersonId);
            rows.Add(new TrainingParticipation(b.Id, true, TrainingEventStatuses.Done, b.CourseId ?? Guid.Empty, p.PersonId, b.DepartmentId, enterpriseOf.GetValueOrDefault(b.DepartmentId),
                position?.Function, position?.Category, false, true, b.DurationHours));
        }
        if (f.ByPosition) rows = rows.Where(r => Matches(f, r.Function, r.Category)).ToList();

        // Захід без жодної видимої людини рахуємо лише там, де він точно «свій»: уся компанія або обране підприємство, без фільтра посад.
        var present = rows.Where(r => !r.Briefing).Select(r => r.SourceId).ToHashSet();
        var shown = byId.Values.Where(e => present.Contains(e.Id) || (!limited && !f.ByPosition && (f.EnterpriseId is null || e.EnterpriseId == f.EnterpriseId))).OrderBy(e => e.On).ThenBy(e => e.Id).ToList();
        var named = rows.Where(r => r.Briefing).GroupBy(r => r.SourceId).ToDictionary(g => g.Key, g => g.Count());
        var listed = briefed.GroupBy(p => p.BriefingId).ToDictionary(g => g.Key, g => g.Count());
        var shownBriefings = briefings.Values.Where(b => !f.ByPosition || named.ContainsKey(b.Id)).OrderBy(b => b.HeldOn).ThenBy(b => b.Id)
            .Select(b => new TrainingPeriodBriefing(b.Id, b.CourseId, b.Topic, b.HeldOn, b.DepartmentId, enterpriseOf.GetValueOrDefault(b.DepartmentId), named.GetValueOrDefault(b.Id),
                f.ByPosition ? 0 : Math.Max(0, b.ParticipantsCount - listed.GetValueOrDefault(b.Id)), b.DurationHours)).ToList();
        return new TrainingPeriod(shown, shownBriefings, rows);
    }

    public async Task<Dictionary<Guid, MetricPosition?>> Positions(IEnumerable<Guid> persons, CancellationToken ct)
    {
        var positions = (await org.ListPositions(ct)).ToDictionary(p => p.Id);
        return (await people.Placements(persons, ct)).ToDictionary(x => x.Key, x => x.Value.PositionId is { } id ? positions.GetValueOrDefault(id) : null);
    }

    public static bool Matches(TrainingStatFilter f, string? function, string? category) =>
        (f.Function is null || string.Equals(f.Function, function, StringComparison.OrdinalIgnoreCase)) && (f.Category is null || string.Equals(f.Category, category, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Підсумок набору участей. Людина у двох заходах — одна людина й дві участі. Скасовані заходи в «заплановано» не входять, якщо <paramref name="withCancelled"/> не задано.
    /// </summary>
    public static LearningTrainingStatDto Sum(IEnumerable<TrainingParticipation> rows, int outside = 0, bool withCancelled = false)
    {
        var all = rows as IReadOnlyCollection<TrainingParticipation> ?? rows.ToList();
        var planned = all.Where(r => r is { Briefing: false, Planned: true } && (withCancelled || r.Status != TrainingEventStatuses.Cancelled)).ToList();
        var attended = all.Where(r => r is { Briefing: false, Attended: true, Status: TrainingEventStatuses.Done }).ToList();
        var briefed = all.Where(r => r.Briefing).ToList();
        return new LearningTrainingStatDto(People(planned), planned.Count, People(attended), attended.Count, attended.Sum(r => r.Hours), People(briefed), briefed.Count, briefed.Sum(r => r.Hours), outside);
    }

    private static int People(List<TrainingParticipation> rows) => rows.Select(r => r.PersonId).Distinct().Count();
}

/// <summary>
/// Люди й участі: заплановані й присутні на заходах, поіменно проінструктовані; <c>OutsideCount</c> — учасники інструктажів, яких немає в системі. Години — людино-години.
/// </summary>
public sealed record LearningTrainingStatDto(
    int PlannedPeople, int PlannedParticipations, int AttendedPeople, int AttendedParticipations, decimal Hours, int BriefedPeople, int BriefedParticipations, decimal BriefingHours, int OutsideCount);
