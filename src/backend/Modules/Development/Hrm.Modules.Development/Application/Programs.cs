using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

// ---- DTO програм (префікс Learning: імена OpenAPI унікальні) ----

public sealed record LearningProgramCourseDto(Guid CourseId, string Title, string Kind, int? DueDays, string CourseStatus, int Position);

public sealed record LearningProgramDto(
    Guid Id, string Title, string? Description, string Status, IReadOnlyList<LearningProgramCourseDto> Courses, int ActiveEnrolments, DateTimeOffset CreatedAt, uint Version);

public sealed record LearningProgramPageDto(IReadOnlyList<LearningProgramDto> Items, string? NextCursor);

public sealed record LearningProgramCourseBody(Guid CourseId, string? Kind, int? DueDays);

public sealed record LearningProgramBody(string? Title, string? Description, IReadOnlyList<LearningProgramCourseBody>? Courses, uint? Version);

public sealed record LearningProgramEnrolBody(IReadOnlyList<Guid>? PersonIds, DateOnly? StartedOn);

/// <summary>
/// Результат запису: створено (id записів), уже в програмі, неактивні (без активних трудових відносин), пропущені курси (архівні — для всіх записів разом)
/// і курси, уже активно призначені особам (не дублюються, рахуються в прогресі).
/// </summary>
public sealed record LearningProgramEnrolResultDto(int Created, IReadOnlyList<Guid> EnrolmentIds, int AlreadyEnrolled, int Inactive, int SkippedCourses, int ExistingAssignments);

public sealed record LearningProgramEnrolmentDto(
    Guid Id, Guid ProgramId, string ProgramTitle, Guid PersonId, string PersonName, Guid DepartmentId, string? DepartmentName, string Source, Guid? RuleId,
    DateOnly StartedOn, string Status, DateOnly? CompletedOn, string? CancelReason, int MandatoryDone, int MandatoryTotal, uint Version);

public sealed record LearningProgramEnrolmentPageDto(IReadOnlyList<LearningProgramEnrolmentDto> Items, string? NextCursor);

public sealed record LearningVersionBody(uint? Version);

/// <summary>Курс програми в «Моєму навчанні»: статус призначення (якщо є) і чи пройдено після старту запису.</summary>
public sealed record MyLearningProgramCourseDto(Guid CourseId, string Title, string Kind, bool Done, Guid? AssignmentId, string? Status, DateOnly? DueOn);

public sealed record MyLearningProgramDto(
    Guid EnrolmentId, string Title, DateOnly StartedOn, string Status, int MandatoryDone, int MandatoryTotal, IReadOnlyList<MyLearningProgramCourseDto> Courses);

/// <summary>Запис осіб на програму (вручну й правилом): один запис і призначення кожного курсу одним рішенням. Прав не перевіряє.</summary>
internal sealed class ProgramEnroller(DevelopmentDbContext db, AssignmentFactory factory, LearningPeople people)
{
    public sealed record Outcome(ProgramEnrolment Enrolment, int CreatedAssignments, int ExistingAssignments);

    public sealed record Prepared(LearningProgram Program, List<(ProgramCourse Link, Course Course)> Courses, int Archived);

    public async Task<Prepared> Prepare(Guid programId, CancellationToken ct)
    {
        var program = await db.Programs.FirstOrDefaultAsync(p => p.Id == programId, ct) ?? throw LearningAccess.ProgramNotFound();
        var links = await db.ProgramCourses.AsNoTracking().Where(c => c.ProgramId == programId).OrderBy(c => c.Position).ToListAsync(ct);
        var ids = links.Select(l => l.CourseId).ToList();
        var courses = await db.Courses.Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        // Архівований курс у програмі лишається, але нові записи його пропускають.
        var usable = links.Where(l => courses.TryGetValue(l.CourseId, out var c) && c.Status == CourseStatuses.Active).Select(l => (l, courses[l.CourseId])).ToList();
        return new Prepared(program, usable, links.Count - usable.Count);
    }

    /// <summary>
    /// Створює запис (без збереження) і призначення курсів: строк — <c>started_on + due_days</c>, далі строк курсу, далі загальний. Курс, уже активно
    /// призначений особі, не дублюється. Подія <c>development.program-assigned</c> — з нагадуваннями й обліковим записом.
    /// </summary>
    public async Task<Outcome> Enrol(AssignmentFactory.Context cx, Prepared p, Guid personId, PersonPlacement placement, Guid? userId, bool hasLearnerKey, DateOnly startedOn,
        string source, string? sourceRef, Guid? by, CancellationToken ct)
    {
        var courseIds = p.Courses.Select(c => c.Course.Id).ToArray();
        var enrolment = new ProgramEnrolment(p.Program.Id, personId, placement.DepartmentId!.Value, source, sourceRef, startedOn, by, courseIds,
            p.Courses.Where(c => c.Link.Kind == AssignmentKinds.Mandatory).Select(c => c.Course.Id).ToArray());
        db.Enrolments.Add(enrolment);
        var existing = (await db.Assignments.AsNoTracking().Where(a => a.PersonId == personId && courseIds.Contains(a.CourseId)
                && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)).Select(a => a.CourseId).ToListAsync(ct)).ToHashSet();
        var created = 0;
        foreach (var (link, course) in p.Courses)
        {
            if (existing.Contains(course.Id)) continue;
            DateOnly? due = link.DueDays is { } d ? startedOn.AddDays(d)
                : link.Kind == AssignmentKinds.Mandatory ? startedOn.AddDays(course.DefaultDueDays ?? cx.DefaultDueDays) : null;
            factory.Add(cx, course, personId, placement, userId, hasLearnerKey, link.Kind, AssignmentSources.Program, p.Program.Id.ToString(), by, due, null, null, enrolment.Id);
            created++;
        }
        if (userId is not null && cx.RemindersOn) enrolment.RaiseAssigned();
        return new Outcome(enrolment, created, existing.Count);
    }

    public Task<Dictionary<Guid, Guid>> Users(IEnumerable<Guid> persons, CancellationToken ct) => people.Users(persons, ct);
}

/// <summary>Прогрес записів: пройдені курси запису (проходження чи пройдене призначення не раніше дня старту).</summary>
internal sealed class ProgramProgress(DevelopmentDbContext db)
{
    public async Task<Dictionary<Guid, HashSet<Guid>>> Done(IReadOnlyCollection<ProgramEnrolment> enrolments, CancellationToken ct)
    {
        var result = enrolments.ToDictionary(e => e.Id, _ => new HashSet<Guid>());
        if (enrolments.Count == 0) return result;
        var persons = enrolments.Select(e => e.PersonId).Distinct().ToList();
        var courses = enrolments.SelectMany(e => e.CourseIds).Distinct().ToList();
        var completions = await db.Completions.AsNoTracking().Where(c => persons.Contains(c.PersonId) && courses.Contains(c.CourseId))
            .Select(c => new { c.PersonId, c.CourseId, c.CompletedOn }).ToListAsync(ct);
        var assignments = await db.Assignments.AsNoTracking().Where(a => persons.Contains(a.PersonId) && courses.Contains(a.CourseId) && a.Status == AssignmentStatuses.Completed)
            .Select(a => new { a.PersonId, a.CourseId, CompletedOn = a.CompletedOn!.Value }).ToListAsync(ct);
        var facts = completions.Concat(assignments).ToList();
        foreach (var e in enrolments)
            foreach (var f in facts.Where(f => f.PersonId == e.PersonId && f.CompletedOn >= e.StartedOn && e.CourseIds.Contains(f.CourseId)))
                result[e.Id].Add(f.CourseId);
        return result;
    }

    public static (int Done, int Total) Mandatory(ProgramEnrolment e, IReadOnlySet<Guid> done)
    {
        var required = e.MandatoryCourseIds.Length > 0 ? e.MandatoryCourseIds : e.CourseIds;
        return (required.Count(done.Contains), required.Length);
    }
}

/// <summary>Програми (БВ-1, БВ-4): каталог програм, запис, скасування, список записів.</summary>
internal sealed class LearningPrograms(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, ProgramEnroller enroller, ProgramProgress progress, AssignmentFactory factory,
    CursorProtector cursors, IOrgDirectory org, IEmploymentFacts facts, TimeProvider time)
{
    public const int MaxPeople = 100;

    private sealed record Cursor(string Title, Guid Id);

    private sealed record EnrolmentCursor(Guid Id);

    public async Task<LearningProgramPageDto> List(string? q, string? status, string? cursor, CancellationToken ct)
    {
        var query = db.Programs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var like = $"%{q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_")}%";
            query = query.Where(p => EF.Functions.ILike(p.Title, like));
        }
        query = string.IsNullOrEmpty(status) ? query.Where(p => p.Status == ProgramStatuses.Active) : status == "all" ? query : query.Where(p => p.Status == status);
        if (cursors.Unprotect<Cursor>(cursor) is { } c)
            query = query.Where(p => string.Compare(p.Title, c.Title) > 0 || (p.Title == c.Title && p.Id.CompareTo(c.Id) > 0));
        const int take = 50;
        var rows = await query.OrderBy(p => p.Title).ThenBy(p => p.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var items = await Dtos(page, ct);
        var last = page.LastOrDefault();
        return new LearningProgramPageDto(items, rows.Count > take && last is not null ? cursors.Protect(new Cursor(last.Title, last.Id)) : null);
    }

    public async Task<LearningProgramDto> Get(Guid id, CancellationToken ct)
    {
        var p = await db.Programs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.ProgramNotFound();
        return (await Dtos([p], ct))[0];
    }

    private async Task<List<LearningProgramDto>> Dtos(List<LearningProgram> programs, CancellationToken ct)
    {
        var ids = programs.Select(p => p.Id).ToList();
        var links = await db.ProgramCourses.AsNoTracking().Where(l => ids.Contains(l.ProgramId))
            .Join(db.Courses, l => l.CourseId, c => c.Id, (l, c) => new { l, c.Title, c.Status }).ToListAsync(ct);
        var counts = await db.Enrolments.AsNoTracking().Where(e => ids.Contains(e.ProgramId) && e.Status == EnrolmentStatuses.Active)
            .GroupBy(e => e.ProgramId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var versions = await db.Programs.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, Version = EF.Property<uint>(p, "xmin") })
            .ToDictionaryAsync(x => x.Id, x => x.Version, ct);
        return programs.Select(p => new LearningProgramDto(p.Id, p.Title, p.Description, p.Status,
            links.Where(l => l.l.ProgramId == p.Id).OrderBy(l => l.l.Position)
                .Select(l => new LearningProgramCourseDto(l.l.CourseId, l.Title, l.l.Kind, l.l.DueDays, l.Status, l.l.Position)).ToList(),
            counts.GetValueOrDefault(p.Id), p.CreatedAt, versions.GetValueOrDefault(p.Id))).ToList();
    }

    public async Task<LearningProgramDto> Create(LearningProgramBody b, CancellationToken ct)
    {
        var courses = await Validate(b, ct);
        var p = new LearningProgram(b.Title!, b.Description, access.Me);
        db.Programs.Add(p);
        AddCourses(p.Id, courses);
        await db.SaveChangesAsync(ct);
        return await Get(p.Id, ct);
    }

    /// <summary>Зміна назви й складу: діє лише на нові записи (Q-177). Версія — <c>xmin</c> програми.</summary>
    public async Task<LearningProgramDto> Update(Guid id, LearningProgramBody b, CancellationToken ct)
    {
        var p = await db.Programs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.ProgramNotFound();
        var courses = await Validate(b, ct, p.Id);
        if (b.Version is { } v) db.Entry(p).Property<uint>("xmin").OriginalValue = v;
        p.Update(b.Title!, b.Description);
        db.ProgramCourses.RemoveRange(await db.ProgramCourses.Where(l => l.ProgramId == id).ToListAsync(ct));
        AddCourses(p.Id, courses);
        db.Touch(p);
        await db.SaveChangesAsync(ct);
        return await Get(p.Id, ct);
    }

    public async Task<LearningProgramDto> SetArchived(Guid id, bool archived, CancellationToken ct)
    {
        var p = await db.Programs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.ProgramNotFound();
        p.SetArchived(archived);
        db.Touch(p);
        await db.SaveChangesAsync(ct);
        return await Get(p.Id, ct);
    }

    private void AddCourses(Guid programId, List<LearningProgramCourseBody> courses)
    {
        var i = 0;
        foreach (var c in courses) db.ProgramCourses.Add(new ProgramCourse(programId, c.CourseId, i++, c.Kind ?? AssignmentKinds.Mandatory, c.DueDays));
    }

    private async Task<List<LearningProgramCourseBody>> Validate(LearningProgramBody b, CancellationToken ct, Guid? existing = null)
    {
        var title = b.Title?.Trim() ?? "";
        if (title.Length == 0 || title.Length > 300 || b.Description is { Length: > 2000 }) throw new AppException("program_title_invalid", "Назва програми — до 300 символів, опис — до 2000.");
        var courses = b.Courses ?? [];
        if (courses.Count == 0 || courses.Count > LearningProgram.MaxCourses || courses.Select(c => c.CourseId).Distinct().Count() != courses.Count
            || courses.Any(c => c.Kind is not (null or AssignmentKinds.Mandatory or AssignmentKinds.Recommended)))
            throw new AppException("program_courses_invalid", $"Програма — від 1 до {LearningProgram.MaxCourses} різних курсів; вид — обов'язковий чи рекомендований.");
        if (courses.Any(c => c.DueDays is < 1 or > 730)) throw new AppException("due_days_invalid", "Строк у днях — від 1 до 730.");
        var ids = courses.Select(c => c.CourseId).ToList();
        var found = await db.Courses.AsNoTracking().Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.Status }).ToListAsync(ct);
        // Новий курс у програмі — лише активний; уже наявний у програмі архівний курс лишається (нові записи його пропускають).
        var kept = existing is { } pid ? (await db.ProgramCourses.AsNoTracking().Where(l => l.ProgramId == pid).Select(l => l.CourseId).ToListAsync(ct)).ToHashSet() : [];
        if (found.Count != ids.Count || found.Any(c => c.Status != CourseStatuses.Active && !kept.Contains(c.Id)))
            throw new AppException("program_courses_invalid", "Курс не знайдено або він в архіві.");
        return courses.ToList();
    }

    // ---- Запис ----

    public async Task<LearningProgramEnrolResultDto> Enrol(Guid programId, LearningProgramEnrolBody b, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var ids = (b.PersonIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new AppException("people_required", "Оберіть працівників.");
        if (ids.Count > MaxPeople) throw new AppException("people_too_many", $"Не більше {MaxPeople} працівників за раз.");
        var prepared = await enroller.Prepare(programId, ct);
        if (prepared.Program.Status != ProgramStatuses.Active) throw new AppException("program_archived", "Програма в архіві: нові записи неможливі.", 409);
        if (prepared.Courses.Count == 0) throw new AppException("program_courses_invalid", "У програмі немає активних курсів.");
        var today = Kyiv.Today(time);
        var started = b.StartedOn ?? today;
        if (started < today.AddDays(-30) || started > today.AddDays(365)) throw new AppException("started_on_invalid", "Дата старту — не раніше ніж 30 днів тому й не пізніше ніж за рік.");
        var placements = await people.Placements(ids, ct);
        // Особа поза областю (за підрозділом основного місця) чи невідома — 404 на весь запит: нічого не створюємо.
        foreach (var id in ids)
            if (!placements.TryGetValue(id, out var pl) || pl.DepartmentId is not { } d || !scope.Allows(d)) throw LearningAccess.PersonNotFound();
        var already = await db.Enrolments.AsNoTracking().Where(e => e.ProgramId == programId && ids.Contains(e.PersonId) && e.Status == EnrolmentStatuses.Active)
            .ToDictionaryAsync(e => e.PersonId, e => e.Id, ct);
        if (ids.Count == 1 && already.TryGetValue(ids[0], out var existingId))
            throw new AppException("program_already_enrolled", "Працівник уже в цій програмі.", 409,
                new Dictionary<string, object?> { ["enrolmentId"] = existingId });
        var users = await people.Users(ids, ct);
        var keys = await people.LearnerKeys(ids, ct);
        var cx = await factory.Begin(ct);
        var created = new List<Guid>();
        int inactive = 0, existingAssignments = 0;
        foreach (var id in ids)
        {
            if (already.ContainsKey(id)) continue;
            var pl = placements[id];
            if (!pl.Active) { inactive++; continue; }
            var r = await enroller.Enrol(cx, prepared, id, pl, users.TryGetValue(id, out var u) ? u : null, keys.ContainsKey(id), started, EnrolmentSources.Manual, null, access.Me, ct);
            created.Add(r.Enrolment.Id);
            existingAssignments += r.ExistingAssignments;
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("program_already_enrolled", "Працівника вже записано на цю програму або курс призначено паралельно: повторіть запит.", 409);
        }
        return new LearningProgramEnrolResultDto(created.Count, created, already.Count, inactive, prepared.Archived, existingAssignments);
    }

    public async Task<LearningProgramEnrolmentPageDto> Enrolments(Guid? programId, Guid? departmentId, string? status, string? cursor, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var q = db.Enrolments.AsNoTracking();
        if (!scope.Unrestricted)
        {
            var allowed = scope.DepartmentIds.ToList();
            q = q.Where(e => allowed.Contains(e.DepartmentId));
        }
        if (programId is { } pid) q = q.Where(e => e.ProgramId == pid);
        if (departmentId is { } dept)
        {
            if (!scope.Allows(dept)) throw LearningAccess.DepartmentNotFound();
            var sub = (await org.GetSubtree(dept, ct)).ToList();
            q = q.Where(e => sub.Contains(e.DepartmentId));
        }
        if (!string.IsNullOrEmpty(status)) q = q.Where(e => e.Status == status);
        if (cursors.Unprotect<EnrolmentCursor>(cursor) is { } c) q = q.Where(e => e.Id.CompareTo(c.Id) < 0);
        const int take = 50;
        var rows = await q.OrderByDescending(e => e.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var items = await EnrolmentDtos(page, ct);
        return new LearningProgramEnrolmentPageDto(items, rows.Count > take ? cursors.Protect(new EnrolmentCursor(page[^1].Id)) : null);
    }

    private async Task<List<LearningProgramEnrolmentDto>> EnrolmentDtos(List<ProgramEnrolment> page, CancellationToken ct)
    {
        var ids = page.Select(e => e.Id).ToList();
        var versions = await db.Enrolments.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new { e.Id, V = EF.Property<uint>(e, "xmin") }).ToDictionaryAsync(x => x.Id, x => x.V, ct);
        var programIds = page.Select(e => e.ProgramId).Distinct().ToList();
        var titles = await db.Programs.AsNoTracking().Where(p => programIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        var cards = await people.Cards(page.Select(e => e.PersonId), ct);
        var depts = await facts.GetDepartmentNames(page.Select(e => e.DepartmentId).Distinct().ToList(), ct);
        var done = await progress.Done(page, ct);
        return page.Select(e =>
        {
            var (d, t) = ProgramProgress.Mandatory(e, done[e.Id]);
            // RuleId — лише для запису за правилом: у записі ІПР source_ref — id плану, а не правила.
            Guid? ruleId = e.Source == EnrolmentSources.Rule && Guid.TryParse(e.SourceRef, out var rule) ? rule : null;
            return new LearningProgramEnrolmentDto(e.Id, e.ProgramId, titles.GetValueOrDefault(e.ProgramId) ?? "", e.PersonId, cards.TryGetValue(e.PersonId, out var c) ? c.FullName : "—",
                e.DepartmentId, depts.GetValueOrDefault(e.DepartmentId), e.Source, ruleId, e.StartedOn, e.Status, e.CompletedOn, e.CancelReason, d, t, versions.GetValueOrDefault(e.Id));
        }).ToList();
    }

    /// <summary>Скасування запису: незавершені призначення запису скасовуються (<c>program_cancelled</c>), пройдене лишається.</summary>
    public async Task<LearningProgramEnrolmentDto> Cancel(Guid id, LearningVersionBody? body, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var e = await db.Enrolments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || !scope.Allows(e.DepartmentId)) throw LearningAccess.EnrolmentNotFound();
        if (body?.Version is { } v) db.Entry(e).Property<uint>("xmin").OriginalValue = v;
        var now = time.GetUtcNow();
        e.Cancel(now, EnrolmentCancelReasons.ByAdmin, access.Me);
        foreach (var a in await db.Assignments.Where(a => a.ProgramEnrolmentId == id && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress))
                     .ToListAsync(ct))
        {
            a.Cancel(now, CancelReasons.ProgramCancelled);
            db.Touch(a);
        }
        db.Touch(e);
        await db.SaveChangesAsync(ct);
        return (await EnrolmentDtos([await db.Enrolments.AsNoTracking().FirstAsync(x => x.Id == id, ct)], ct))[0];
    }

    /// <summary>«Моє навчання»: записи на програми (активні й завершені) з прогресом і курсами. Тогл <c>development.rules</c> вимкнено — порожньо.</summary>
    public async Task<List<MyLearningProgramDto>> Mine(Guid personId, CancellationToken ct)
    {
        var enrolments = await db.Enrolments.AsNoTracking().Where(e => e.PersonId == personId && e.Status != EnrolmentStatuses.Cancelled)
            .OrderByDescending(e => e.StartedOn).ThenByDescending(e => e.Id).Take(50).ToListAsync(ct);
        if (enrolments.Count == 0) return [];
        var done = await progress.Done(enrolments, ct);
        var programIds = enrolments.Select(e => e.ProgramId).Distinct().ToList();
        var titles = await db.Programs.AsNoTracking().Where(p => programIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Title, ct);
        var courseIds = enrolments.SelectMany(e => e.CourseIds).Distinct().ToList();
        var courses = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var assignments = await db.Assignments.AsNoTracking().Where(a => a.PersonId == personId && courseIds.Contains(a.CourseId) && a.Status != AssignmentStatuses.Cancelled)
            .Select(a => new { a.Id, a.CourseId, a.Status, a.DueOn, a.ProgramEnrolmentId, a.AssignedAt }).ToListAsync(ct);
        return enrolments.Select(e =>
        {
            var (d, t) = ProgramProgress.Mandatory(e, done[e.Id]);
            var list = e.CourseIds.Select(cid =>
            {
                var a = assignments.Where(x => x.CourseId == cid).OrderByDescending(x => x.ProgramEnrolmentId == e.Id).ThenByDescending(x => x.AssignedAt).FirstOrDefault();
                return new MyLearningProgramCourseDto(cid, courses.GetValueOrDefault(cid) ?? "", e.MandatoryCourseIds.Contains(cid) ? AssignmentKinds.Mandatory : AssignmentKinds.Recommended,
                    done[e.Id].Contains(cid), a?.Id, a?.Status, a?.DueOn);
            }).ToList();
            return new MyLearningProgramDto(e.Id, titles.GetValueOrDefault(e.ProgramId) ?? "", e.StartedOn, e.Status, d, t, list);
        }).ToList();
    }
}
