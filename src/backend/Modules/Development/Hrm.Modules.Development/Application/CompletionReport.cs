using Microsoft.Extensions.Logging;
using ClosedXML.Excel;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Рядок зведення: підприємство × напрям. Лише кількості й години.</summary>
public sealed record LearningCompletionReportRowDto(Guid? EnterpriseId, string EnterpriseName, string Direction, int People, int Completions, decimal Hours);

public sealed record LearningCompletionReportDto(DateOnly From, DateOnly To, int People, int Completions, decimal Hours, IReadOnlyList<LearningCompletionReportRowDto> Rows);

public sealed record LearningPopularCourseDto(Guid CourseId, string CourseTitle, int Completions);

/// <summary>
/// Ефективність навчання команди за останні 365 днів (БВ-6): години, проходження, популярні курси й середня оцінка заходів, де була команда.
/// <c>AverageRating</c> null — оцінок замало.
/// </summary>
public sealed record LearningTeamEffectivenessDto(int People, int Completions, decimal Hours, decimal? HoursPerPerson, decimal? AverageRating, IReadOnlyList<LearningPopularCourseDto> TopCourses);

/// <summary>
/// Звіт про пройдене навчання (БВ-7): хто, де, що, за яким напрямом, коли й скільки годин. Проходження не мають підрозділу, тому підрозділ і область — за
/// чинним (або останнім) місцем роботи людини. Оцінок знань у звіті немає.
/// </summary>
internal sealed class CompletionReport(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, IEmploymentFacts facts, IOrgDirectory orgDir, IMetricFacts org, ISettings settings, IAccessLog accessLog,
    TimeProvider time, ILogger<CompletionReport> logger)
{
    private const int MaxRows = 20_000;
    private const int MaxRangeDays = 366;
    private const int TopCourses = 5;

    private sealed record Item(Guid PersonId, Guid CourseId, string Title, string Direction, DateOnly On, decimal Hours, Guid DepartmentId);

    private sealed record Loaded(DateOnly From, DateOnly To, IReadOnlyList<Item> Items, IReadOnlyDictionary<Guid, MetricDepartment> Departments, IReadOnlyDictionary<Guid, string> Enterprises)
    {
        public Guid? EnterpriseOf(Item i) => Departments.GetValueOrDefault(i.DepartmentId)?.EnterpriseId;
        public string EnterpriseName(Guid? id) => id is { } e ? Enterprises.GetValueOrDefault(e) ?? "—" : "—";
    }

    public async Task<LearningCompletionReportDto> Get(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct)
    {
        var d = await Load(from, to, departmentId, ct);
        return new LearningCompletionReportDto(d.From, d.To, d.Items.Select(i => i.PersonId).Distinct().Count(), d.Items.Count, d.Items.Sum(i => i.Hours), Summary(d));
    }

    public async Task<(byte[] Content, string Name)> Export(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct)
    {
        var d = await Load(from, to, departmentId, ct);
        var cards = await people.Cards(d.Items.Select(i => i.PersonId), ct);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Пройдене навчання");
        Header(ws, "Працівник", "Підприємство", "Підрозділ", "Курс", "Напрям", "Дата", "Години");
        var r = 2;
        foreach (var i in d.Items)
        {
            ws.Cell(r, 1).Value = cards.TryGetValue(i.PersonId, out var c) ? c.FullName : "—";
            ws.Cell(r, 2).Value = d.EnterpriseName(d.EnterpriseOf(i));
            ws.Cell(r, 3).Value = d.Departments.GetValueOrDefault(i.DepartmentId)?.Name ?? "—";
            ws.Cell(r, 4).Value = i.Title;
            ws.Cell(r, 5).Value = DirectionName(i.Direction);
            ws.Cell(r, 6).Value = i.On.ToDateTime(TimeOnly.MinValue);
            ws.Cell(r, 6).Style.DateFormat.Format = "dd.mm.yyyy";
            ws.Cell(r++, 7).Value = i.Hours;
        }
        var total = wb.AddWorksheet("Зведення");
        Header(total, "Підприємство", "Напрям", "Людей", "Проходжень", "Години");
        r = 2;
        foreach (var s in Summary(d))
        {
            total.Cell(r, 1).Value = s.EnterpriseName;
            total.Cell(r, 2).Value = DirectionName(s.Direction);
            total.Cell(r, 3).Value = s.People;
            total.Cell(r, 4).Value = s.Completions;
            total.Cell(r++, 5).Value = s.Hours;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        await accessLog.RecordMany("learning_export", [Guid.Empty], AccessActions.Export, $"completions;count={d.Items.Count}", ct);
        return (ms.ToArray(), $"completions-{d.From:yyyy-MM-dd}-{d.To:yyyy-MM-dd}.xlsx");
    }

    /// <summary>Показники команди; права й підрозділи вже перевірив викликач.</summary>
    public async Task<LearningTeamEffectivenessDto> Effectiveness(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct)
    {
        var persons = new HashSet<Guid>();
        Guid? after = null;
        while (departmentIds.Count > 0)
        {
            var page = await facts.ListActiveEmployments(departmentIds, null, after, 500, ct);
            foreach (var e in page) persons.Add(e.PersonId);
            if (page.Count < 500) break;
            after = page[^1].EmploymentId;
        }
        var ids = persons.ToList();
        var since = Kyiv.Today(time).AddDays(-365);
        var byCourse = await db.Completions.AsNoTracking().Where(c => ids.Contains(c.PersonId) && c.CompletedOn >= since)
            .Join(db.Courses, c => c.CourseId, k => k.Id, (c, k) => new { k.Id, k.Title, Hours = c.Hours ?? k.Hours ?? 0m })
            .GroupBy(x => new { x.Id, x.Title }).Select(g => new { g.Key.Id, g.Key.Title, Count = g.Count(), Hours = g.Sum(x => x.Hours) }).ToListAsync(ct);
        var hours = byCourse.Sum(c => c.Hours);

        // Оцінка — лише заходів, де оцінок не менше порога, і вся разом (не «оцінки моєї команди»): автора не вирахувати ні з малої команди, ні відніманням підрозділів.
        var min = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.RatingMinCount, DevelopmentSettings.DefaultRatingMinCount, RatingRules.MinCountFloor, 50, logger, ct);
        var rated = await db.EventRatings.AsNoTracking()
            .Where(r => db.TrainingParticipants.Any(p => p.EventId == r.EventId && p.PersonId == r.PersonId && p.Attended == true)
                        && db.TrainingEvents.Any(e => e.Id == r.EventId && e.Status == TrainingEventStatuses.Done && e.ActualDate >= since)
                        && db.TrainingParticipants.Any(p => p.EventId == r.EventId && p.Attended == true && ids.Contains(p.PersonId)))
            .GroupBy(r => r.EventId).Select(g => new { Sum = g.Sum(r => r.Stars), Count = g.Count() }).Where(x => x.Count >= min).ToListAsync(ct);
        return new LearningTeamEffectivenessDto(ids.Count, byCourse.Sum(c => c.Count), hours, ids.Count == 0 ? null : Math.Round(hours / ids.Count, 1, MidpointRounding.AwayFromZero),
            RatingRules.Average(rated.Sum(r => r.Sum), rated.Sum(r => r.Count), min),
            byCourse.OrderByDescending(c => c.Count).ThenBy(c => c.Title, StringComparer.CurrentCulture).Take(TopCourses).Select(c => new LearningPopularCourseDto(c.Id, c.Title, c.Count)).ToList());
    }

    private async Task<Loaded> Load(DateOnly? from, DateOnly? to, Guid? departmentId, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var end = to ?? Kyiv.Today(time);
        var start = from ?? new DateOnly(end.Year, 1, 1);
        if (end < start || end.DayNumber - start.DayNumber > MaxRangeDays)
            throw new AppException("range_invalid", $"Період — до {MaxRangeDays} днів, кінець не раніше початку.");
        HashSet<Guid>? only = null;
        if (departmentId is { } dep)
        {
            if (!scope.Allows(dep)) throw LearningAccess.DepartmentNotFound();
            only = (await orgDir.GetSubtree(dep, ct)).ToHashSet();
        }
        var rows = await db.Completions.AsNoTracking().Where(c => c.CompletedOn >= start && c.CompletedOn <= end)
            .Join(db.Courses, c => c.CourseId, k => k.Id, (c, k) => new { c.PersonId, c.CourseId, k.Title, k.Direction, c.CompletedOn, Hours = c.Hours ?? k.Hours ?? 0m, c.Id })
            .OrderByDescending(x => x.CompletedOn).ThenBy(x => x.Id).Take(MaxRows + 1).ToListAsync(ct);
        if (rows.Count > MaxRows) throw new AppException("too_many_rows", $"За період понад {MaxRows} проходжень: оберіть коротший період.", 409);
        var placements = await people.Placements(rows.Select(r => r.PersonId).Distinct().ToList(), ct);
        var items = new List<Item>();
        foreach (var r in rows)
            if (placements.GetValueOrDefault(r.PersonId)?.DepartmentId is { } d && scope.Allows(d) && (only is null || only.Contains(d)))
                items.Add(new Item(r.PersonId, r.CourseId, r.Title, r.Direction, r.CompletedOn, r.Hours, d));
        return new Loaded(start, end, items, (await org.ListDepartments(ct)).ToDictionary(d => d.Id), (await org.ListEnterprises(ct)).ToDictionary(e => e.Id, e => e.Name));
    }

    private static List<LearningCompletionReportRowDto> Summary(Loaded d) =>
        d.Items.GroupBy(i => (Enterprise: d.EnterpriseOf(i), i.Direction))
            .Select(g => new LearningCompletionReportRowDto(g.Key.Enterprise, d.EnterpriseName(g.Key.Enterprise), g.Key.Direction, g.Select(i => i.PersonId).Distinct().Count(), g.Count(), g.Sum(i => i.Hours)))
            .OrderBy(r => r.EnterpriseName, StringComparer.CurrentCulture).ThenByDescending(r => r.Hours).ThenBy(r => r.Direction, StringComparer.Ordinal).ToList();

    private static void Header(IXLWorksheet ws, params string[] names)
    {
        for (var i = 0; i < names.Length; i++) ws.Cell(1, i + 1).Value = names[i];
        ws.Row(1).Style.Font.Bold = true;
    }

    private static string DirectionName(string code) => code switch
    {
        CourseDirections.Hard => "Професійні навички",
        CourseDirections.Soft => "Гнучкі навички",
        CourseDirections.Safety => "Охорона праці й безпека",
        CourseDirections.Ecology => "Екологія",
        CourseDirections.Quality => "Якість",
        _ => "Інше"
    };
}
