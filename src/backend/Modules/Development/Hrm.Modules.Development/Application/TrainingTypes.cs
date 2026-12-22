using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8, БВ-9), PR 1: довідник видів обов'язкового навчання. Вид — курс каталогу з ознакою «обов'язкове», періодичністю, тривалістю за
/// замовчуванням і правилом охоплення (посади, категорії, функції, підприємства з Org — лише id і коди). Перелік затверджує адміністратор навчання (Q-290).
/// </summary>
internal sealed class TrainingTypes(DevelopmentDbContext db, IMetricFacts org, CursorProtector cursors)
{
    public const int MaxCoverageItems = 200;
    public const int MaxPeriodicityMonths = 120;
    public const decimal MaxDurationHours = 999m;

    private sealed record Cursor(string Title, Guid Id);

    public async Task<LearningTrainingTypePageDto> List(string? q, string? mandatory, string? periodicity, string? direction, string? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Courses.AsNoTracking().Where(c => c.Status == CourseStatuses.Active);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(c => EF.Functions.ILike(c.Title, pattern));
        }
        if (mandatory == "mandatory") query = query.Where(c => c.IsMandatory);
        else if (mandatory == "optional") query = query.Where(c => !c.IsMandatory);
        if (periodicity == "periodic") query = query.Where(c => c.IsMandatory && c.PeriodicityMonths != null);
        else if (periodicity == "once") query = query.Where(c => c.IsMandatory && c.PeriodicityMonths == null);
        if (!string.IsNullOrEmpty(direction)) query = query.Where(c => c.Direction == direction);
        if (cursors.Unprotect<Cursor>(cursor) is { } cur)
            query = query.Where(c => string.Compare(c.Title, cur.Title) > 0 || (c.Title == cur.Title && c.Id.CompareTo(cur.Id) > 0));
        var rows = await query.OrderBy(c => c.Title).ThenBy(c => c.Id).Take(take + 1)
            .Select(c => new { Course = c, Version = EF.Property<uint>(c, "xmin") }).ToListAsync(ct);
        var items = rows.Take(take).Select(r => Dto(r.Course, r.Version)).ToList();
        var mandatoryCount = await db.Courses.CountAsync(c => c.Status == CourseStatuses.Active && c.IsMandatory, ct);
        return new LearningTrainingTypePageDto(items, rows.Count > take ? cursors.Protect(new Cursor(items[^1].Title, items[^1].CourseId)) : null, mandatoryCount);
    }

    public async Task<LearningTrainingTypeDto> Get(Guid courseId, CancellationToken ct)
    {
        var row = await db.Courses.AsNoTracking().Where(x => x.Id == courseId).Select(c => new { Course = c, Version = EF.Property<uint>(c, "xmin") }).FirstOrDefaultAsync(ct)
                  ?? throw LearningAccess.CourseNotFound();
        return Dto(row.Course, row.Version);
    }

    public async Task<LearningTrainingTypeDto> Update(Guid courseId, LearningTrainingTypeBody body, CancellationToken ct)
    {
        var c = await db.Courses.FirstOrDefaultAsync(x => x.Id == courseId, ct) ?? throw LearningAccess.CourseNotFound();
        if (c.Status != CourseStatuses.Active && body.IsMandatory)
            throw new AppException("course_archived", "Архівний курс не може бути обов'язковим видом навчання. Спершу поверніть його з архіву.", 409);
        if (body.PeriodicityMonths is { } p && (p < 1 || p > MaxPeriodicityMonths))
            throw new AppException("periodicity_invalid", $"Періодичність — від 1 до {MaxPeriodicityMonths} місяців або «одноразово».");
        if (body.DefaultDurationHours is { } h && (h <= 0 || h > MaxDurationHours))
            throw new AppException("duration_invalid", "Тривалість — більше 0 і не більше 999 годин.");
        var positions = Distinct(body.PositionIds);
        var enterprises = Distinct(body.EnterpriseIds);
        var categories = Clean(body.Categories);
        var functions = Clean(body.Functions);
        if (positions.Length > MaxCoverageItems || enterprises.Length > MaxCoverageItems || categories.Length > MaxCoverageItems || functions.Length > MaxCoverageItems)
            throw new AppException("coverage_too_many", $"У правилі охоплення — не більше {MaxCoverageItems} значень кожного виду.");
        if (positions.Length > 0 || enterprises.Length > 0)
        {
            var knownPositions = (await org.ListPositions(ct)).Select(x => x.Id).ToHashSet();
            var knownEnterprises = (await org.ListEnterprises(ct)).Select(x => x.Id).ToHashSet();
            if (positions.Any(x => !knownPositions.Contains(x)) || enterprises.Any(x => !knownEnterprises.Contains(x)))
                throw new AppException("coverage_invalid", "Посаду чи підприємство з правила охоплення не знайдено в оргструктурі.");
        }
        if (body.Version is { } v) db.Entry(c).Property<uint>("xmin").OriginalValue = v;
        c.SetMandatory(body.IsMandatory, body.PeriodicityMonths, body.DefaultDurationHours, positions, categories, functions, enterprises);
        db.Touch(c);
        await db.SaveChangesAsync(ct);
        return Dto(c, db.Entry(c).Property<uint>("xmin").CurrentValue);
    }

    /// <summary>Значення для правила охоплення: посади з категорією й функцією, підприємства (без персональних даних).</summary>
    public async Task<LearningTrainingTypeOptionsDto> Options(CancellationToken ct)
    {
        var positions = (await org.ListPositions(ct)).OrderBy(p => p.Name).ToList();
        var functions = positions.FunctionNames();
        var enterprises = (await org.ListEnterprises(ct)).OrderBy(e => e.Name).ToList();
        return new LearningTrainingTypeOptionsDto(
            positions.Select(p => new LearningCoverageOptionDto(p.Id.ToString(), p.Name)).ToList(),
            positions.Select(p => p.Category).OfType<string>().Where(s => s.Length > 0).Distinct().Order().Select(s => new LearningCoverageOptionDto(s, s)).ToList(),
            positions.Select(p => p.Function).OfType<string>().Where(s => s.Length > 0).Distinct().Select(s => new LearningCoverageOptionDto(s, functions.GetValueOrDefault(s) ?? s))
                .OrderBy(o => o.Label, StringComparer.CurrentCulture).ToList(),
            enterprises.Select(e => new LearningCoverageOptionDto(e.Id.ToString(), e.Name)).ToList());
    }

    private static LearningTrainingTypeDto Dto(Course c, uint version) =>
        new(c.Id, c.Title, c.Direction, c.Format, c.IsLms, c.Status, c.IsMandatory, c.PeriodicityMonths, c.DefaultDurationHours,
            c.CoveragePositionIds, c.CoverageCategories, c.CoverageFunctions, c.CoverageEnterpriseIds, version);

    private static Guid[] Distinct(IReadOnlyList<Guid>? ids) => ids is null ? [] : ids.Where(x => x != Guid.Empty).Distinct().ToArray();

    private static string[] Clean(IReadOnlyList<string>? values) =>
        values is null ? [] : values.Select(v => v?.Trim() ?? "").Where(v => v.Length is > 0 and <= 200).Distinct().ToArray();
}

/// <summary>Вид навчання: курс каталогу з ознакою обов'язковості. <c>PeriodicityMonths</c> null — одноразово; охоплення порожнє — усі працівники.</summary>
public sealed record LearningTrainingTypeDto(
    Guid CourseId, string Title, string Direction, string Format, bool FromLms, string Status, bool IsMandatory, int? PeriodicityMonths, decimal? DefaultDurationHours,
    IReadOnlyList<Guid> PositionIds, IReadOnlyList<string> Categories, IReadOnlyList<string> Functions, IReadOnlyList<Guid> EnterpriseIds, uint Version);

public sealed record LearningTrainingTypePageDto(IReadOnlyList<LearningTrainingTypeDto> Items, string? NextCursor, int MandatoryCount);

public sealed record LearningCoverageOptionDto(string Value, string Label);

public sealed record LearningTrainingTypeOptionsDto(
    IReadOnlyList<LearningCoverageOptionDto> Positions, IReadOnlyList<LearningCoverageOptionDto> Categories, IReadOnlyList<LearningCoverageOptionDto> Functions,
    IReadOnlyList<LearningCoverageOptionDto> Enterprises);

public sealed record LearningTrainingTypeBody(
    bool IsMandatory, int? PeriodicityMonths, decimal? DefaultDurationHours, IReadOnlyList<Guid>? PositionIds, IReadOnlyList<string>? Categories,
    IReadOnlyList<string>? Functions, IReadOnlyList<Guid>? EnterpriseIds, uint? Version);
