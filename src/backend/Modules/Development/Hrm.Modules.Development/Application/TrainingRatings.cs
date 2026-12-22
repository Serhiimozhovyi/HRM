using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Оцінка навчання (БВ-3): присутній учасник оцінює проведений захід протягом кількох днів після внесення факту й може змінити свою оцінку. Координатор
/// (<c>development.events.manage</c>) бачить кількість, а середнє й коментарі — коли оцінок достатньо; авторів не бачить ніхто.
/// </summary>
internal sealed class TrainingRatings(
    DevelopmentDbContext db, LearningAccess access, TrainingEvents events, LearningCrypto crypto, ISettings settings, TimeProvider time, ILogger<TrainingRatings> logger)
{
    public async Task<IReadOnlyList<LearningMyRatingDto>> Mine(CancellationToken ct)
    {
        if (access.Employee is not { } me) return [];
        var days = await WindowDays(settings, logger, ct);
        var since = time.GetUtcNow().AddDays(-days);
        var rows = await db.TrainingEvents.AsNoTracking()
            .Where(e => e.Status == TrainingEventStatuses.Done && e.FactAt != null && e.FactAt >= since && e.ResponsiblePersonId != me
                        && db.TrainingParticipants.Any(p => p.EventId == e.Id && p.PersonId == me && p.Attended == true))
            .Join(db.Courses, e => e.CourseId, c => c.Id, (e, c) => new { Event = e, c.Title }).OrderByDescending(x => x.Event.ActualDate).ThenBy(x => x.Event.Id).Take(50).ToListAsync(ct);
        var ids = rows.Select(r => r.Event.Id).ToList();
        var mine = await db.EventRatings.AsNoTracking().Where(r => r.PersonId == me && ids.Contains(r.EventId)).ToDictionaryAsync(r => r.EventId, ct);
        return rows.Select(r => Dto(r.Event, r.Title, mine.GetValueOrDefault(r.Event.Id), days)).ToList();
    }

    public async Task<LearningMyRatingDto> Rate(Guid eventId, LearningRatingBody body, CancellationToken ct)
    {
        var me = access.Employee ?? throw NotFound();
        var e = await db.TrainingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId, ct) ?? throw NotFound();
        // Чужий, непроведений захід і захід, де людини не було, — однаковий 404.
        if (e.Status != TrainingEventStatuses.Done || e.FactAt is not { } factAt || e.ResponsiblePersonId == me
            || !await db.TrainingParticipants.AnyAsync(p => p.EventId == eventId && p.PersonId == me && p.Attended == true, ct)) throw NotFound();
        var days = await WindowDays(settings, logger, ct);
        var now = time.GetUtcNow();
        if (now > factAt.AddDays(days)) throw new AppException("rating_closed", $"Оцінити захід можна протягом {days} днів після проведення.", 409);
        if (body.Stars is < RatingRules.MinStars or > RatingRules.MaxStars) throw new AppException("stars_invalid", "Оцінка: від 1 до 5.");
        if (body.Comment is { } text && text.Trim().Length > RatingRules.MaxComment) throw new AppException("comment_too_long", $"Коментар: до {RatingRules.MaxComment} символів.");
        var rating = await db.EventRatings.FirstOrDefaultAsync(r => r.EventId == eventId && r.PersonId == me, ct);
        if (rating is null) db.EventRatings.Add(rating = new EventRating(eventId, me));
        rating.Set(body.Stars, crypto.ProtectRating(rating.Id, body.Comment), now);
        await db.SaveChangesAsync(ct);
        var title = await db.Courses.AsNoTracking().Where(c => c.Id == e.CourseId).Select(c => c.Title).FirstAsync(ct);
        return Dto(e, title, rating, days);
    }

    /// <summary>Оцінка одного заходу: кількість завжди; середнє й коментарі без авторів і дат — від порога.</summary>
    public async Task<LearningEventRatingDto> Event(Guid eventId, CancellationToken ct)
    {
        var scope = await access.EventsManage(ct);
        var e = await db.TrainingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null || !await events.InScope(e, scope, ct)) throw NotFound();
        var min = await MinCount(ct);
        if (e.Status != TrainingEventStatuses.Done) return new LearningEventRatingDto(min, 0, 0, null, []);
        var attended = await db.TrainingParticipants.CountAsync(p => p.EventId == eventId && p.Attended == true, ct);
        var rows = await Counted().Where(r => r.EventId == eventId).ToListAsync(ct);
        // Порядок за текстом, а не за часом: черговість відповідей не підказує, хто автор.
        var comments = rows.Count < min ? [] : rows.Select(r => crypto.Rating(r.Id, r.Comment)).Where(c => c.Length > 0).Order(StringComparer.CurrentCulture).ToList();
        return new LearningEventRatingDto(min, attended, rows.Count, RatingRules.Average(rows.Sum(r => r.Stars), rows.Count, min), comments);
    }

    /// <summary>Оцінки за рік проведення: за видами й заходами. Період — лише цілий рік: довільні межі дали б змогу виділити прихований захід.</summary>
    public async Task<LearningRatingsDto> Year(int? year, CancellationToken ct)
    {
        var scope = await access.EventsManage(ct);
        var today = Kyiv.Today(time);
        var y = year ?? today.Year;
        if (y < 2000 || y > today.Year) throw new AppException("year_invalid", "Оберіть рік, що вже почався.");
        var (from, to) = (new DateOnly(y, 1, 1), new DateOnly(y, 12, 31));
        var query = db.TrainingEvents.AsNoTracking().Where(e => e.Status == TrainingEventStatuses.Done && e.ActualDate >= from && e.ActualDate <= to);
        if (await events.VisibleEnterprises(scope, ct) is { } allowed)
        {
            var ids = allowed.ToList();
            query = query.Where(e => e.EnterpriseId == null || ids.Contains(e.EnterpriseId.Value));
        }
        var rows = await query.Join(db.Courses, e => e.CourseId, c => c.Id, (e, c) => new { e.Id, e.CourseId, CourseTitle = c.Title, e.Title, e.ActualDate }).ToListAsync(ct);
        var rated = await Counted().Where(r => query.Any(e => e.Id == r.EventId)).GroupBy(r => r.EventId)
            .Select(g => new { g.Key, Sum = g.Sum(r => r.Stars), Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => (g.Sum, g.Count), ct);
        var attended = await db.TrainingParticipants.AsNoTracking().Where(p => p.Attended == true && query.Any(e => e.Id == p.EventId)).GroupBy(p => p.EventId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var min = await MinCount(ct);
        var types = rows.GroupBy(r => new { r.CourseId, r.CourseTitle }).Select(g =>
        {
            var list = g.Select(r => rated.GetValueOrDefault(r.Id)).ToList();
            return new LearningTypeRatingDto(g.Key.CourseId, g.Key.CourseTitle, g.Sum(r => attended.GetValueOrDefault(r.Id)), list.Sum(x => x.Count), RatingRules.TypeAverage(list, min),
                g.OrderByDescending(r => r.ActualDate).ThenBy(r => r.Id).Select(r =>
                {
                    var (sum, count) = rated.GetValueOrDefault(r.Id);
                    return new LearningRatedEventDto(r.Id, r.Title, r.ActualDate!.Value, attended.GetValueOrDefault(r.Id), count, RatingRules.Average(sum, count, min));
                }).ToList());
        }).OrderBy(t => t.CourseTitle, StringComparer.CurrentCulture).ToList();
        return new LearningRatingsDto(y, min, types);
    }

    internal static Task<int> WindowDays(ISettings settings, ILogger logger, CancellationToken ct) =>
        DevelopmentSettings.Bounded(settings, DevelopmentSettings.RatingWindowDays, DevelopmentSettings.DefaultRatingWindowDays, 1, 180, logger, ct);

    private Task<int> MinCount(CancellationToken ct) =>
        DevelopmentSettings.Bounded(settings, DevelopmentSettings.RatingMinCount, DevelopmentSettings.DefaultRatingMinCount, RatingRules.MinCountFloor, 50, logger, ct);

    /// <summary>Рахуються лише оцінки тих, хто за чинним фактом був присутній: після виправлення факту зайві зникають самі.</summary>
    private IQueryable<EventRating> Counted() =>
        db.EventRatings.AsNoTracking().Where(r => db.TrainingParticipants.Any(p => p.EventId == r.EventId && p.PersonId == r.PersonId && p.Attended == true));

    private LearningMyRatingDto Dto(TrainingEvent e, string course, EventRating? r, int days) =>
        new(e.Id, course, e.Title, e.ActualDate!.Value, Kyiv.DateOf(e.FactAt!.Value.AddDays(days)), r?.Stars, r is null ? null : crypto.Rating(r.Id, r.Comment));

    private static NotFoundException NotFound() => new("event_not_found", "Захід не знайдено.");
}

public sealed record LearningRatingBody(int Stars, string? Comment);

/// <summary>Проведений захід, який може оцінити користувач. <c>Stars</c> null — ще не оцінено; <c>RateUntil</c> — останній день.</summary>
public sealed record LearningMyRatingDto(Guid EventId, string CourseTitle, string? Title, DateOnly HeldOn, DateOnly RateUntil, int? Stars, string? Comment);

/// <summary><c>Average</c> null — оцінок менше за <c>MinCount</c>; тоді й коментарів немає.</summary>
public sealed record LearningEventRatingDto(int MinCount, int Attended, int Count, decimal? Average, IReadOnlyList<string> Comments);

public sealed record LearningRatedEventDto(Guid EventId, string? Title, DateOnly HeldOn, int Attended, int Count, decimal? Average);

public sealed record LearningTypeRatingDto(Guid CourseId, string CourseTitle, int Attended, int Count, decimal? Average, IReadOnlyList<LearningRatedEventDto> Events);

public sealed record LearningRatingsDto(int Year, int MinCount, IReadOnlyList<LearningTypeRatingDto> Types);
