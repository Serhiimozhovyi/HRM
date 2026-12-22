using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Дашборд обов'язкового навчання (БВ-20) в області <c>development.events.report</c>: лише кількості. Потреба — з останнього завершеного розрахунку року; виконаною
/// вважаємо пару «людина × вид», яку пройдено в цьому році або строк якої вже пізніший за його кінець. Пройдене до розрахунку теж рахуємо, тож повторний розрахунок
/// серед року відсотка не міняє.
/// </summary>
internal sealed class TrainingDashboard(DevelopmentDbContext db, LearningAccess access, LearningPeople people, TrainingStats stats, IMetricFacts org, TimeProvider time)
{
    public async Task<LearningDashboardDto> Get(LearningDashboardFilter f, CancellationToken ct)
    {
        var scope = await access.EventsReport(ct);
        var (from, to) = Period(f, Kyiv.Today(time).Year);
        var filter = new TrainingStatFilter(f.EnterpriseId, Blank(f.Function), Blank(f.Category), f.CourseId);
        var period = await stats.Load(from, to, filter, scope, ct);
        var need = await Need(from.Year, to, filter, scope, ct);

        var enterprises = await org.ListEnterprises(ct);
        var enterpriseById = enterprises.ToDictionary(e => e.Id);
        var courses = await db.Courses.AsNoTracking().Where(c => c.IsMandatory || db.TrainingEvents.Any(e => e.CourseId == c.Id)).Select(c => new { c.Id, c.Title }).ToListAsync(ct);
        var rows = period.Participations;
        var outside = period.Briefings.ToLookup(b => b.EnterpriseId, b => b.Outside);

        var byEnterprise = rows.Select(r => r.EnterpriseId).Concat(period.Briefings.Select(b => b.EnterpriseId)).Concat(need?.Rows.Select(n => n.EnterpriseId) ?? []).Distinct()
            .Select(id => Row(enterpriseById.GetValueOrDefault(id)?.Name, rows.Where(r => r.EnterpriseId == id), outside[id].Sum(), need?.Rows.Where(n => n.EnterpriseId == id)));
        var byCluster = Clusters();
        var titles = await db.Courses.AsNoTracking().Select(c => new { c.Id, c.Title }).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        // Інструктажі з довільною темою не прив'язані до виду — у розрізі видів їх немає.
        var byCourse = rows.Select(r => r.CourseId).Concat(period.Briefings.Where(b => b.CourseId != null).Select(b => b.CourseId!.Value)).Concat(need?.Rows.Select(n => n.CourseId) ?? [])
            .Where(id => id != Guid.Empty).Distinct()
            .Select(id => Row(titles.GetValueOrDefault(id), rows.Where(r => r.CourseId == id), period.Briefings.Where(b => b.CourseId == id).Sum(b => b.Outside), need?.Rows.Where(n => n.CourseId == id)));

        var visible = scope.Unrestricted ? null : (await org.ListDepartments(ct)).Where(d => scope.Allows(d.Id)).Select(d => d.EnterpriseId).ToHashSet();
        var positions = await org.ListPositions(ct);
        var functions = positions.FunctionNames();
        string? FunctionLabel(string? code) => code is null ? null : functions.GetValueOrDefault(code) ?? code;
        return new LearningDashboardDto(from, to,
            need is null ? null : new LearningDashboardNeedDto(need.CalculatedAt, need.People, need.Rows.Sum(n => n.Need), need.Rows.Sum(n => n.Done), Percent(need.Rows)),
            TrainingStats.Sum(rows, period.Briefings.Sum(b => b.Outside)),
            new LearningDashboardEventsDto(Count(TrainingEventStatuses.Planned), Count(TrainingEventStatuses.InProgress), Count(TrainingEventStatuses.Done), Count(TrainingEventStatuses.Cancelled),
                period.Events.Count(e => e.Rescheduled), period.Briefings.Count),
            Sorted(byEnterprise), Sorted(byCluster), Sorted(ByText(r => r.Function, FunctionLabel)), Sorted(ByText(r => r.Category)), Sorted(byCourse),
            new LearningDashboardOptionsDto(
                enterprises.Where(e => visible is null || visible.Contains(e.Id)).OrderBy(e => e.Name, StringComparer.CurrentCulture).Select(e => new LearningDashboardOptionDto(e.Id, e.Name)).ToList(),
                Values(positions.Select(p => p.Function)).Select(c => new LearningCoverageOptionDto(c, FunctionLabel(c)!)).OrderBy(o => o.Label, StringComparer.CurrentCulture).ToList(), Values(positions.Select(p => p.Category)),
                courses.OrderBy(c => c.Title, StringComparer.CurrentCulture).Select(c => new LearningDashboardOptionDto(c.Id, c.Title)).ToList()),
            !scope.Unrestricted);

        int Count(string status) => period.Events.Count(e => e.Status == status);

        IEnumerable<LearningDashboardRowDto> Clusters()
        {
            string? Of(Guid id) => enterpriseById.GetValueOrDefault(id)?.Cluster;
            return rows.Select(r => Of(r.EnterpriseId)).Concat(period.Briefings.Select(b => Of(b.EnterpriseId))).Concat(need?.Rows.Select(n => Of(n.EnterpriseId)) ?? []).Distinct()
                .Select(c => Row(c, rows.Where(r => Of(r.EnterpriseId) == c), period.Briefings.Where(b => Of(b.EnterpriseId) == c).Sum(b => b.Outside), need?.Rows.Where(n => Of(n.EnterpriseId) == c)));
        }

        // За посадою потреба не розкладається: розрахунок зберігає лише людину й вид.
        IEnumerable<LearningDashboardRowDto> ByText(Func<TrainingParticipation, string?> key, Func<string?, string?>? label = null) =>
            rows.GroupBy(key).Select(g => Row(label is null ? g.Key : label(g.Key), g, 0, null));
    }

    internal sealed record NeedCount(Guid CourseId, Guid EnterpriseId, int Need, int Done);

    internal sealed record NeedTotals(Guid CalcId, DateTimeOffset? CalculatedAt, int People, IReadOnlyList<NeedCount> Rows);

    /// <summary>Пара «людина × вид» з розрахунку; <c>Done</c> — навчання пройдено цього року або діє довше за рік.</summary>
    internal sealed class NeedPair
    {
        public Guid PersonId { get; init; }
        public Guid CourseId { get; init; }
        public Guid EnterpriseId { get; init; }
        public DateOnly? ValidUntil { get; init; }
        public bool Done { get; init; }
    }

    internal static IQueryable<NeedPair> Pairs(DevelopmentDbContext db, IQueryable<NeedPerson> people, int year, DateOnly to)
    {
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = NeedRules.YearEnd(year);
        return from p in people
            join c in db.Courses on p.CourseId equals c.Id
            select new NeedPair
            {
                PersonId = p.PersonId, CourseId = p.CourseId, EnterpriseId = p.EnterpriseId, ValidUntil = p.ValidUntil,
                Done = db.Completions.Any(x => x.CourseId == p.CourseId && x.PersonId == p.PersonId && x.CompletedOn <= to
                                               && (c.PeriodicityMonths == null || x.CompletedOn >= yearStart || x.CompletedOn.AddMonths(c.PeriodicityMonths.Value) > yearEnd))
            };
    }

    /// <summary>Потреба року за останнім завершеним розрахунком у межах області; null — розрахунку ще немає. Прав не перевіряє.</summary>
    internal async Task<NeedTotals?> Need(int year, DateOnly to, TrainingStatFilter f, DepartmentScope scope, CancellationToken ct)
    {
        var calc = await db.NeedCalcs.AsNoTracking().Where(c => c.Year == year && c.Status == NeedCalcStatuses.Done && (c.CourseId == null || c.CourseId == f.CourseId))
            .OrderByDescending(c => c.CalculatedAt).FirstOrDefaultAsync(ct);
        if (calc is null) return null;
        var q = db.NeedPeople.AsNoTracking().Where(p => p.CalcId == calc.Id && (f.CourseId == null || p.CourseId == f.CourseId) && (f.EnterpriseId == null || p.EnterpriseId == f.EnterpriseId));
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(p => ids.Contains(p.DepartmentId));
        }
        if (f.ByPosition)
        {
            var positions = await stats.Positions(await q.Select(p => p.PersonId).Distinct().ToListAsync(ct), ct);
            var match = positions.Where(x => TrainingStats.Matches(f, x.Value?.Function, x.Value?.Category)).Select(x => x.Key).ToList();
            q = q.Where(p => match.Contains(p.PersonId));
        }
        var rows = await Pairs(db, q, year, to)
            .GroupBy(x => new { x.CourseId, x.EnterpriseId }).Select(g => new { g.Key.CourseId, g.Key.EnterpriseId, Need = g.Count(), Done = g.Count(x => x.Done) }).ToListAsync(ct);
        var needPeople = (await q.Select(p => p.PersonId).Distinct().ToListAsync(ct)).ToHashSet();
        var earlier = await DoneBefore(calc, year, to, f, scope, ct);
        needPeople.UnionWith(earlier.Select(x => x.PersonId));
        var counts = rows.Select(r => new NeedCount(r.CourseId, r.EnterpriseId, r.Need, r.Done))
            .Concat(earlier.GroupBy(x => (x.CourseId, x.EnterpriseId)).Select(g => new NeedCount(g.Key.CourseId, g.Key.EnterpriseId, g.Count(), g.Count(x => x.Done)))).ToList();
        return new NeedTotals(calc.Id, calc.CalculatedAt, needPeople.Count, counts);
    }

    private sealed record EarlierDone(Guid PersonId, Guid CourseId, Guid EnterpriseId, bool Done);

    /// <summary>
    /// Хто потребував навчання на початок року й пройшов його ще до розрахунку: у розрахунку їх уже немає. Правило те саме (<see cref="NeedRules"/>), місце роботи —
    /// поточне, звільнених, як і розрахунок, не беремо.
    /// </summary>
    private async Task<List<EarlierDone>> DoneBefore(NeedCalc calc, int year, DateOnly to, TrainingStatFilter f, DepartmentScope scope, CancellationToken ct)
    {
        var yearStart = new DateOnly(year, 1, 1);
        var courses = await db.Courses.AsNoTracking()
            .Where(c => c.IsMandatory && c.Status == CourseStatuses.Active && (calc.CourseId == null || c.Id == calc.CourseId) && (f.CourseId == null || c.Id == f.CourseId)).ToDictionaryAsync(c => c.Id, ct);
        var courseIds = courses.Keys.ToList();
        var yearEnd = NeedRules.YearEnd(year);
        var pairs = await db.Completions.AsNoTracking()
            .Where(c => courseIds.Contains(c.CourseId) && c.CompletedOn >= yearStart && c.CompletedOn <= yearEnd && !db.NeedPeople.Any(p => p.CalcId == calc.Id && p.CourseId == c.CourseId && p.PersonId == c.PersonId))
            .GroupBy(c => new { c.CourseId, c.PersonId })
            .Select(g => new
            {
                g.Key.CourseId, g.Key.PersonId, First = g.Min(c => c.CompletedOn),
                Before = db.Completions.Where(x => x.CourseId == g.Key.CourseId && x.PersonId == g.Key.PersonId && x.CompletedOn < yearStart).Max(x => (DateOnly?)x.CompletedOn)
            }).ToListAsync(ct);
        var needed = pairs.Where(x => NeedRules.Verdict(courses[x.CourseId].PeriodicityMonths, x.Before, year).Needs).ToList();
        if (needed.Count == 0) return [];
        var placements = await people.Placements(needed.Select(x => x.PersonId), ct);
        var positions = (await org.ListPositions(ct)).ToDictionary(p => p.Id);
        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var result = new List<EarlierDone>();
        foreach (var x in needed)
        {
            if (placements.GetValueOrDefault(x.PersonId) is not { Active: true, DepartmentId: { } department, PositionId: { } position } || !scope.Allows(department)
                || !enterpriseOf.TryGetValue(department, out var enterprise) || (f.EnterpriseId is { } only && only != enterprise)) continue;
            var p = positions.GetValueOrDefault(position);
            if (!TrainingStats.Matches(f, p?.Function, p?.Category) || !NeedRules.Covered(courses[x.CourseId], position, p?.Category, p?.Function, enterprise)) continue;
            result.Add(new EarlierDone(x.PersonId, x.CourseId, enterprise, x.First <= to));
        }
        return result;
    }

    private static LearningDashboardRowDto Row(string? name, IEnumerable<TrainingParticipation> rows, int outside, IEnumerable<NeedCount>? need)
    {
        var n = need?.ToList();
        return new LearningDashboardRowDto(name, TrainingStats.Sum(rows, outside), n?.Sum(x => x.Need), n?.Sum(x => x.Done), n is null ? null : Percent(n));
    }

    /// <summary>Округлення вниз: 100 % — лише коли виконано все.</summary>
    internal static int? Percent(IReadOnlyList<NeedCount> rows) => rows.Sum(r => r.Need) is var need and > 0 ? rows.Sum(r => r.Done) * 100 / need : null;

    private static List<LearningDashboardRowDto> Sorted(IEnumerable<LearningDashboardRowDto> rows) => rows.OrderBy(r => r.Name is null).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList();

    private static List<string> Values(IEnumerable<string?> values) => values.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCulture).ToList();

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static (DateOnly From, DateOnly To) Period(LearningDashboardFilter f, int thisYear)
    {
        var year = f.Year ?? thisYear;
        if (year < 2020 || year > thisYear + 5 || f.Quarter is < 1 or > 4 || f.Month is < 1 or > 12 || (f.Quarter is not null && f.Month is not null))
            throw new AppException("period_invalid", "Оберіть рік і, за потреби, один місяць або один квартал.");
        var from = new DateOnly(year, f.Month ?? ((f.Quarter ?? 1) - 1) * 3 + 1, 1);
        return (from, from.AddMonths(f.Month is not null ? 1 : f.Quarter is not null ? 3 : 12).AddDays(-1));
    }
}

public sealed record LearningDashboardFilter(int? Year, int? Quarter, int? Month, Guid? EnterpriseId, string? Function, string? Category, Guid? CourseId);

/// <summary><c>Need</c> — пар «людина × вид» у розрахунку року, <c>Done</c> — з них пройдено до кінця періоду.</summary>
public sealed record LearningDashboardNeedDto(DateTimeOffset? CalculatedAt, int People, int Need, int Done, int? Percent);

/// <summary>Кількість заходів за станом; <c>Rescheduled</c> — ознака, а не стан (захід уже пораховано в одному зі станів).</summary>
public sealed record LearningDashboardEventsDto(int Planned, int InProgress, int Done, int Cancelled, int Rescheduled, int Briefings);

/// <summary><c>Name</c> null — «не визначено». <c>Need</c>, <c>NeedDone</c>, <c>Percent</c> null — розрахунку немає або розріз за посадою.</summary>
public sealed record LearningDashboardRowDto(string? Name, LearningTrainingStatDto Stat, int? Need, int? NeedDone, int? Percent);

public sealed record LearningDashboardOptionDto(Guid Id, string Name);

public sealed record LearningDashboardOptionsDto(
    IReadOnlyList<LearningDashboardOptionDto> Enterprises, IReadOnlyList<LearningCoverageOptionDto> Functions, IReadOnlyList<string> Categories, IReadOnlyList<LearningDashboardOptionDto> Courses);

/// <summary><c>Need</c> null — потребу за рік ще не розраховано. <c>Partial</c> — область вужча за «все».</summary>
public sealed record LearningDashboardDto(
    DateOnly From, DateOnly To, LearningDashboardNeedDto? Need, LearningTrainingStatDto Total, LearningDashboardEventsDto Events,
    IReadOnlyList<LearningDashboardRowDto> ByEnterprise, IReadOnlyList<LearningDashboardRowDto> ByCluster, IReadOnlyList<LearningDashboardRowDto> ByFunction,
    IReadOnlyList<LearningDashboardRowDto> ByCategory, IReadOnlyList<LearningDashboardRowDto> ByCourse, LearningDashboardOptionsDto Options, bool Partial);
