using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Каталог курсів: курси LMS лише для читання (окрім строку за замовчуванням і напряму), курси HRM веде адміністратор навчання.</summary>
internal sealed class LearningCatalog(DevelopmentDbContext db, CursorProtector cursors)
{
    private sealed record Cursor(string Title, Guid Id);

    public static AppException ReadOnly() => new("course_read_only", "Курс з LMS змінюється лише в LMS: тут можна задати строк за замовчуванням і напрям.", 409);

    public async Task<LearningCoursePageDto> List(string? q, string? direction, string? source, string? status, string? cursor, int? limit, CancellationToken ct)
    {
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = db.Courses.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = $"%{q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(c => EF.Functions.ILike(c.Title, pattern));
        }
        if (!string.IsNullOrEmpty(direction)) query = query.Where(c => c.Direction == direction);
        if (source == "hrm") query = query.Where(c => c.Source == CourseSources.Hrm);
        else if (source == "lms") query = query.Where(c => c.Source.StartsWith(CourseSources.LmsPrefix));
        query = query.Where(c => c.Status == (status == CourseStatuses.Archived ? CourseStatuses.Archived : CourseStatuses.Active));
        if (cursors.Unprotect<Cursor>(cursor) is { } cur)
            query = query.Where(c => string.Compare(c.Title, cur.Title) > 0 || (c.Title == cur.Title && c.Id.CompareTo(cur.Id) > 0));
        var rows = await query.OrderBy(c => c.Title).ThenBy(c => c.Id).Take(take + 1)
            .Select(c => new { Course = c, Version = EF.Property<uint>(c, "xmin") }).ToListAsync(ct);
        var items = rows.Take(take).Select(r => Dto(r.Course, r.Version)).ToList();
        return new LearningCoursePageDto(items, rows.Count > take ? cursors.Protect(new Cursor(items[^1].Title, items[^1].Id)) : null);
    }

    public static LearningCourseDto Dto(Course c, uint version) =>
        new(c.Id, c.Source, c.IsLms, c.ExtRef, c.Title, c.Provider, c.Direction, c.Format, c.Hours, c.Url, c.Description, c.DefaultDueDays, c.Status, c.ArchivedFromSourceAt, version);

    private LearningCourseDto Dto(Course c) => Dto(c, db.Entry(c).Property<uint>("xmin").CurrentValue);

    public async Task<LearningCourseDto> Create(LearningCourseBody body, CancellationToken ct)
    {
        if (CourseRules.Validate(body) is { } error) throw new AppException(error, "Перевірте поля курсу.");
        var c = Course.NewHrm(body.Title!, body.Provider, body.Direction ?? CourseDirections.Other, body.Format!, body.Hours, body.Url, body.Description, body.DefaultDueDays);
        db.Courses.Add(c);
        await db.SaveChangesAsync(ct);
        return Dto(c);
    }

    public async Task<LearningCourseDto> Update(Guid id, LearningCourseBody body, CancellationToken ct)
    {
        var c = await db.Courses.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.CourseNotFound();
        if (body.Version is { } v) db.Entry(c).Property<uint>("xmin").OriginalValue = v;
        if (c.IsLms)
        {
            // Поля з LMS не змінюємо: збіг із поточним значенням дозволено (клієнт шле форму цілком).
            var same = (body.Title is null || body.Title.Trim() == c.Title) && (body.Provider is null || body.Provider == c.Provider) && (body.Format is null || body.Format == c.Format)
                       && (body.Hours is null || body.Hours == c.Hours) && (body.Url is null || body.Url == c.Url) && (body.Description is null || body.Description == c.Description);
            if (!same) throw ReadOnly();
            if (body.Direction is not null && !CourseDirections.All.Contains(body.Direction)) throw new AppException("course_direction_invalid", "Невідомий напрям.");
            if (body.DefaultDueDays is { } d && (d < 1 || d > 365)) throw new AppException("course_due_days_invalid", "Строк за замовчуванням від 1 до 365 днів.");
            c.UpdateLocal(body.DefaultDueDays, body.Direction);
        }
        else
        {
            if (CourseRules.Validate(body) is { } error) throw new AppException(error, "Перевірте поля курсу.");
            c.UpdateHrm(body.Title!, body.Provider, body.Direction ?? CourseDirections.Other, body.Format!, body.Hours, body.Url, body.Description, body.DefaultDueDays);
        }
        db.Touch(c);
        await db.SaveChangesAsync(ct);
        return Dto(c);
    }

    public async Task<LearningCourseDto> SetArchived(Guid id, bool archive, CancellationToken ct)
    {
        var c = await db.Courses.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.CourseNotFound();
        if (c.IsLms) throw ReadOnly();
        if (archive) c.Archive();
        else c.Restore();
        db.Touch(c);
        await db.SaveChangesAsync(ct);
        return Dto(c);
    }
}
