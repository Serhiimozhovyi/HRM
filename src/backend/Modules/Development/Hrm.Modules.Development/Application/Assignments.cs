using ClosedXML.Excel;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

public sealed record LearningAssignmentFilter(Guid? CourseId, Guid? DepartmentId, string? Status, string? Kind, string? Source, bool? Overdue);

/// <summary>Результат створення: або призначення, або id наявного активного (409 <c>already_assigned</c>).</summary>
public sealed record LearningAssignResult(LearningAssignmentDto? Assignment, Guid? ExistingId);

/// <summary>Призначення: одиничне, масове, рекомендації керівника, скасування, ручне проходження, строк, «Почати», список і вивантаження.</summary>
internal sealed class LearningAssignments(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, AssignmentFactory factory, LearningCrypto crypto, CursorProtector cursors, IOrgDirectory org,
    IOrgOverview overview, IEmploymentFacts facts, IAccessLog accessLog, ISettings settings, TimeProvider time)
{
    private sealed record Cursor(DateOnly? Due, Guid Id);

    // ---- Створення ----

    public async Task<LearningAssignResult> Assign(LearningAssignBody b, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var kind = b.Kind ?? AssignmentKinds.Mandatory;
        if (kind is not (AssignmentKinds.Mandatory or AssignmentKinds.Recommended)) throw new AppException("invalid_kind", "Вид призначення: обов'язкове чи рекомендоване.");
        var course = await ActiveCourse(b.CourseId, ct);
        var pl = (await people.Placements([b.PersonId], ct)).GetValueOrDefault(b.PersonId);
        if (pl?.DepartmentId is not { } dept || !scope.Allows(dept)) throw LearningAccess.PersonNotFound();
        if (!pl.Active) throw new AppException("employment_inactive", "У працівника немає активних трудових відносин.");
        if (b.DueDays is < 1 or > 730) throw new AppException("due_days_invalid", "Строк у днях — від 1 до 730.");
        if (b.DueOn is { } due && due < Kyiv.Today(time)) throw new AppException("due_in_past", "Дедлайн не може бути в минулому.");
        if (await ExistingActive(course.Id, [b.PersonId], ct) is { Count: > 0 } existing) return new LearningAssignResult(null, existing.Values.First());

        var user = (await people.Users([b.PersonId], ct)).TryGetValue(b.PersonId, out var u) ? u : (Guid?)null;
        var hasKey = (await people.LearnerKeys([b.PersonId], ct)).ContainsKey(b.PersonId);
        var cx = await factory.Begin(ct);
        var a = factory.Add(cx, course, b.PersonId, pl, user, hasKey, kind, AssignmentSources.Manual, null, access.Me, b.DueOn, b.DueDays, b.Note);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            var found = await ExistingActive(course.Id, [b.PersonId], ct);
            return new LearningAssignResult(null, found.Values.FirstOrDefault());
        }
        return new LearningAssignResult(ToDto(a, course, cx.Today), null);
    }

    public async Task<LearningBulkPreviewDto> BulkPreview(LearningBulkBody b, CancellationToken ct)
    {
        var (course, departments) = await BulkInput(b, ct);
        var all = await Candidates(departments, b.PositionIds, ct);
        var existing = await ExistingActive(course.Id, all.Select(x => x.PersonId), ct);
        var receive = all.Where(x => !existing.ContainsKey(x.PersonId)).ToList();
        var cards = await people.Cards(receive.Take(20).Select(x => x.PersonId), ct);
        var names = receive.Take(20).Select(x => cards.TryGetValue(x.PersonId, out var c) ? c.FullName : "—").ToList();
        return new LearningBulkPreviewDto(receive.Count, all.Count - receive.Count, 0, names);
    }

    public async Task<LearningBulkResultDto> Bulk(LearningBulkBody b, CancellationToken ct)
    {
        var (course, departments) = await BulkInput(b, ct);
        var kind = b.Kind ?? AssignmentKinds.Mandatory;
        var all = await Candidates(departments, b.PositionIds, ct);
        var batch = new AssignmentBatch(Guid.CreateVersion7(), course.Id, kind, b.DueOn, b.DueDays, departments.ToArray(), b.PositionIds?.ToArray(), access.Me, time.GetUtcNow());
        db.Batches.Add(batch);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        int created = 0, skipped = 0;
        try
        {
            foreach (var page in all.Chunk(500))
            {
                var (c, sk) = await BulkPage(course.Id, page, kind, batch.Id, b, ct);
                created += c;
                skipped += sk;
            }
        }
        finally
        {
            // Лічильники пакета фіксуються завжди, навіть якщо сторінка впала: видно, скільки створено до збою (повтор допише решту без дублів).
            db.ChangeTracker.Clear();
            var row = await db.Batches.FirstAsync(x => x.Id == batch.Id, CancellationToken.None);
            row.Count(created, skipped, 0);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return new LearningBulkResultDto(batch.Id, created, skipped, 0);
    }

    /// <summary>
    /// Сторінка масового призначення — окрема транзакція. Конфлікт частково унікального індексу (23505: хтось призначив той самий курс тій самій особі
    /// між читанням і записом) не зупиняє пакет: сторінка перечитує наявні активні призначення й повторюється (до 3 спроб).
    /// </summary>
    private async Task<(int Created, int Skipped)> BulkPage(Guid courseId, ActiveEmployment[] page, string kind, Guid batchId, LearningBulkBody b, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var existing = await ExistingActive(courseId, page.Select(x => x.PersonId), ct);
            var fresh = page.Where(x => !existing.ContainsKey(x.PersonId)).ToList();
            var users = await people.Users(fresh.Select(x => x.PersonId), ct);
            var keys = await people.LearnerKeys(fresh.Select(x => x.PersonId), ct);
            var cx = await factory.Begin(ct);
            var courseRow = await db.Courses.FirstAsync(c => c.Id == courseId, ct);
            foreach (var x in fresh)
            {
                var pl = new PersonPlacement(x.PersonId, true, x.EmploymentId, x.DepartmentId, null, null, null, null);
                factory.Add(cx, courseRow, x.PersonId, pl, users.TryGetValue(x.PersonId, out var u) ? u : null, keys.ContainsKey(x.PersonId), kind, AssignmentSources.Bulk,
                    batchId.ToString(), access.Me, b.DueOn, b.DueDays, null);
            }
            try
            {
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
                return (fresh.Count, page.Length - fresh.Count);
            }
            catch (DbUpdateException ex) when (IsUnique(ex) && attempt < 3)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>Посади в підрозділах області (з піддеревом) для масового призначення за посадами: id, назва, кількість працівників. Без підрозділів — 400; чужий — 404.</summary>
    public async Task<IReadOnlyList<LearningPositionDto>> Positions(IReadOnlyList<Guid>? departmentIds, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        if (departmentIds is not { Count: > 0 }) throw new AppException("departments_required", "Оберіть підрозділи.");
        var departments = new HashSet<Guid>();
        foreach (var d in departmentIds.Distinct())
        {
            if (!scope.Allows(d)) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
            foreach (var id in await org.GetSubtree(d, ct)) departments.Add(id);
        }
        var rows = await overview.GetStaffing(departments.ToList(), Kyiv.Today(time), ct);
        return rows.GroupBy(r => r.PositionId)
            .Select(g => new LearningPositionDto(g.Key, g.First().PositionName, g.Sum(r => r.People)))
            .OrderBy(p => p.Name, StringComparer.CurrentCulture).ThenBy(p => p.Id).ToList();
    }

    private async Task<(Course Course, List<Guid> Departments)> BulkInput(LearningBulkBody b, CancellationToken ct)
    {
        if (b.DueOn is { } due && due < Kyiv.Today(time)) throw new AppException("due_in_past", "Дедлайн не може бути в минулому.");
        var scope = await access.Manage(ct);
        var kind = b.Kind ?? AssignmentKinds.Mandatory;
        if (kind is not (AssignmentKinds.Mandatory or AssignmentKinds.Recommended)) throw new AppException("invalid_kind", "Вид призначення: обов'язкове чи рекомендоване.");
        var course = await ActiveCourse(b.CourseId, ct);
        if (b.DepartmentIds is not { Count: > 0 }) throw new AppException("departments_required", "Оберіть підрозділи.");
        if (b.DueDays is < 1 or > 730) throw new AppException("due_days_invalid", "Строк у днях — від 1 до 730.");
        var departments = new HashSet<Guid>();
        foreach (var d in b.DepartmentIds.Distinct())
        {
            if (!scope.Allows(d)) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
            foreach (var id in await org.GetSubtree(d, ct)) departments.Add(id);
        }
        if (departments.Count == 0) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
        return (course, departments.ToList());
    }

    private async Task<List<ActiveEmployment>> Candidates(List<Guid> departments, IReadOnlyList<Guid>? positions, CancellationToken ct)
    {
        var max = await settings.Get(DevelopmentSettings.BulkMax, DevelopmentSettings.DefaultBulkMax, ct);
        var result = new List<ActiveEmployment>();
        Guid? after = null;
        while (true)
        {
            var page = await facts.ListActiveEmployments(departments, positions, after, 500, ct);
            result.AddRange(page);
            if (result.Count > max) throw new AppException("bulk_too_large", $"Понад {max} працівників за раз: поділіть призначення за підрозділами.");
            if (page.Count < 500) break;
            after = page[^1].EmploymentId;
        }
        return result;
    }

    // ---- Рекомендації керівника ----

    public async Task<LearningRecommendResultDto> Recommend(LearningRecommendBody b, CancellationToken ct)
    {
        var scope = await access.AssignTeam(ct);
        var max = await settings.Get(DevelopmentSettings.TeamRecommendMax, DevelopmentSettings.DefaultTeamRecommendMax, ct);
        var ids = (b.PersonIds ?? []).Distinct().ToList();
        if (ids.Count == 0) throw new AppException("people_required", "Оберіть працівників.");
        if (ids.Count > max) throw new AppException("too_many_people", $"Не більше {max} працівників за раз.");
        var course = await ActiveCourse(b.CourseId, ct);
        if (b.DueOn is { } due && due < Kyiv.Today(time)) throw new AppException("due_in_past", "Дедлайн не може бути в минулому.");
        var placements = await people.Placements(ids, ct);
        // Чужий підрозділ чи невідома особа — 404 на весь запит: нічого не створюємо.
        foreach (var id in ids)
            if (!placements.TryGetValue(id, out var p) || p.DepartmentId is not { } d || !scope.Allows(d)) throw LearningAccess.PersonNotFound();
        var existing = await ExistingActive(course.Id, ids, ct);
        var users = await people.Users(ids, ct);
        var keys = await people.LearnerKeys(ids, ct);
        var cx = await factory.Begin(ct);
        var created = new List<Assignment>();
        foreach (var id in ids)
        {
            var pl = placements[id];
            if (!pl.Active || existing.ContainsKey(id)) continue;
            created.Add(factory.Add(cx, course, id, pl, users.TryGetValue(id, out var u) ? u : null, keys.ContainsKey(id), AssignmentKinds.Recommended, AssignmentSources.Team, null,
                access.Me, b.DueOn, null, null));
        }
        await db.SaveChangesAsync(ct);
        return new LearningRecommendResultDto(created.Count, ids.Count - created.Count, created.Select(a => a.Id).ToList());
    }

    public async Task CancelRecommendation(Guid id, CancellationToken ct)
    {
        var scope = await access.AssignTeam(ct);
        var a = await db.Assignments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null || !scope.Allows(a.DepartmentId) || a.Source != AssignmentSources.Team || a.Kind != AssignmentKinds.Recommended || a.AssignedByUserId != access.Me)
            throw LearningAccess.AssignmentNotFound();
        a.Cancel(time.GetUtcNow(), CancelReasons.ByAdmin);
        db.Touch(a);
        await db.SaveChangesAsync(ct);
    }

    // ---- Керування ----

    public async Task<LearningAssignmentDto> Cancel(Guid id, LearningCancelBody? body, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var a = await Load(id, scope, ct);
        if (body?.Version is { } v) db.Entry(a).Property<uint>("xmin").OriginalValue = v;
        a.Cancel(time.GetUtcNow(), CancelReasons.ByAdmin);
        if (!string.IsNullOrWhiteSpace(body?.Note)) a.SetNote(crypto.ProtectAssignmentNote(a.Id, body.Note));
        db.Touch(a);
        await db.SaveChangesAsync(ct);
        return await One(a.Id, ct);
    }

    public async Task<LearningAssignmentDto> SetDue(Guid id, LearningDueBody body, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var a = await Load(id, scope, ct);
        if (!a.IsActive) throw new AppException("invalid_status", "Дедлайн змінюється в активного призначення.", 409);
        if (body.Version is { } v) db.Entry(a).Property<uint>("xmin").OriginalValue = v;
        if (body.DueOn is null && a.Kind == AssignmentKinds.Mandatory) throw new AppException("due_required", "Обов'язковому курсу потрібен дедлайн.");
        if (body.DueOn is { } due && due < Kyiv.Today(time)) throw new AppException("due_in_past", "Дедлайн не може бути в минулому.");
        a.SetDue(body.DueOn);
        db.Touch(a);
        await db.SaveChangesAsync(ct);
        return await One(a.Id, ct);
    }

    public async Task<LearningAssignmentDto> Complete(Guid id, LearningCompleteBody body, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var a = await Load(id, scope, ct);
        var today = Kyiv.Today(time);
        if (body.CompletedOn > today) throw new AppException("date_in_future", "Дата проходження не може бути в майбутньому.");
        ValidateCompletion(body.Hours, body.Score);
        if (body.Version is { } v) db.Entry(a).Property<uint>("xmin").OriginalValue = v;
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == a.CourseId, ct);
        var completion = await db.Completions.FirstOrDefaultAsync(c => c.CourseId == a.CourseId && c.PersonId == a.PersonId && c.CompletedOn == body.CompletedOn, ct);
        if (completion is null)
        {
            var cid = Guid.CreateVersion7();
            completion = new Completion(cid, a.CourseId, a.PersonId, body.CompletedOn, body.Score, body.Hours ?? course.Hours, CompletionSources.Manual, null, access.Me,
                crypto.ProtectCompletionNote(cid, body.Note));
            db.Completions.Add(completion);
        }
        else completion.KeepAsManual(access.Me);
        a.Complete(body.CompletedOn, completion.Source, completion.Id);
        db.Touch(a);
        await db.SaveChangesAsync(ct);
        return await One(a.Id, ct);
    }

    public async Task<LearningCompletionDto> Record(LearningCompletionBody b, CancellationToken ct)
    {
        var scope = await access.Completions(ct);
        var course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == b.CourseId, ct) ?? throw LearningAccess.CourseNotFound();
        var pl = (await people.Placements([b.PersonId], ct)).GetValueOrDefault(b.PersonId);
        if (pl?.DepartmentId is not { } dept || !scope.Allows(dept)) throw LearningAccess.PersonNotFound();
        if (b.CompletedOn > Kyiv.Today(time)) throw new AppException("date_in_future", "Дата проходження не може бути в майбутньому.");
        ValidateCompletion(b.Hours, b.Score);
        if (await db.Completions.AnyAsync(c => c.CourseId == b.CourseId && c.PersonId == b.PersonId && c.CompletedOn == b.CompletedOn, ct))
            throw new AppException("already_recorded", "Це проходження вже записано.", 409);
        var id = Guid.CreateVersion7();
        var c = new Completion(id, course.Id, b.PersonId, b.CompletedOn, b.Score, b.Hours ?? course.Hours, CompletionSources.Manual, null, access.Me, crypto.ProtectCompletionNote(id, b.Note));
        db.Completions.Add(c);
        var active = await db.Assignments.FirstOrDefaultAsync(a => a.CourseId == course.Id && a.PersonId == b.PersonId && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress), ct);
        if (active is not null && AssignmentRules.CompletionCloses(Kyiv.DateOf(active.AssignedAt), b.CompletedOn)) active.Complete(b.CompletedOn, CompletionSources.Manual, id);
        await db.SaveChangesAsync(ct);
        return new LearningCompletionDto(c.Id, course.Id, course.Title, c.CompletedOn, c.Hours, c.Score, c.Source, false);
    }

    /// <summary>Стани призначення й запису в LMS словами для файлу Excel (ті самі, що на екрані).</summary>
    internal static string ExportText(string code) => code switch
    {
        AssignmentStatuses.Assigned => "призначено",
        AssignmentStatuses.InProgress => "проходить",
        AssignmentStatuses.Completed => "пройдено",
        AssignmentStatuses.Cancelled => "скасовано",
        AssignmentDeadlines.Overdue => "прострочено",
        EnrolStatuses.NotNeeded => "не потрібен",
        EnrolStatuses.Pending => "чекає запису",
        EnrolStatuses.Enrolled => "записано",
        EnrolStatuses.Failed => "не вдалося записати",
        EnrolStatuses.NoLearner => "працівника не знайдено в LMS",
        EnrolStatuses.UnenrolPending => "чекає зняття з курсу",
        EnrolStatuses.Unenrolled => "знято з курсу",
        _ => code
    };

    private static void ValidateCompletion(decimal? hours, decimal? score)
    {
        if (hours is { } h && (h <= 0 || h > 1000)) throw new AppException("hours_invalid", "Години — від 0 до 1000.");
        if (score is { } s && (s < 0 || s > 100)) throw new AppException("score_invalid", "Оцінка — від 0 до 100.");
    }

    // ---- Працівник ----

    public async Task<LearningAssignmentDto> Start(Guid id, CancellationToken ct)
    {
        var me = access.Employee;
        var a = me is null ? null : await db.Assignments.FirstOrDefaultAsync(x => x.Id == id && x.PersonId == me, ct);
        if (a is null) throw LearningAccess.AssignmentNotFound();
        if (a.Kind != AssignmentKinds.Recommended) throw new AppException("not_recommended", "Почати можна рекомендований курс.", 409);
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == a.CourseId, ct);
        var hasKey = (await people.LearnerKeys([a.PersonId], ct)).ContainsKey(a.PersonId);
        a.Start(time.GetUtcNow(), course.IsLms, hasKey);
        db.Touch(a);
        await db.SaveChangesAsync(ct);
        return ToDto(a, course, Kyiv.Today(time));
    }

    // ---- Читання ----

    public async Task<LearningAdminPageDto> List(LearningAssignmentFilter f, string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var today = Kyiv.Today(time);
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var query = await Filtered(scope, f, today, ct);
        var withoutAccount = await query.CountAsync(a => a.UserId == null && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress), ct);
        if (cursors.Unprotect<Cursor>(cursor) is { } cur)
            query = cur.Due is null
                ? query.Where(a => a.DueOn == null && a.Id.CompareTo(cur.Id) > 0)
                : query.Where(a => a.DueOn == null || a.DueOn > cur.Due || (a.DueOn == cur.Due && a.Id.CompareTo(cur.Id) > 0));
        var rows = await query.OrderBy(a => a.DueOn).ThenBy(a => a.Id).Take(take + 1)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c.Title, Version = EF.Property<uint>(a, "xmin") }).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = await people.Cards(page.Select(r => r.a.PersonId), ct);
        var depts = await facts.GetDepartmentNames(page.Select(r => r.a.DepartmentId).Distinct().ToList(), ct);
        var items = page.Select(r => new LearningAdminRowDto(r.a.Id, r.a.PersonId, cards.TryGetValue(r.a.PersonId, out var c) ? c.FullName : "—",
            depts.GetValueOrDefault(r.a.DepartmentId), r.a.CourseId, r.Title, r.a.Kind, r.a.Status, AssignmentDeadlines.Display(r.a.Kind, r.a.Status, r.a.DueOn, today), r.a.DueOn,
            r.a.LmsEnrolStatus, r.a.UserId != null, r.Version)).ToList();
        var last = page.Count > 0 ? page[^1].a : null;
        return new LearningAdminPageDto(items, rows.Count > take && last is not null ? cursors.Protect(new Cursor(last.DueOn, last.Id)) : null, withoutAccount);
    }

    public async Task<(byte[] Content, string Name)> Export(LearningAssignmentFilter f, CancellationToken ct)
    {
        var scope = await access.Manage(ct);
        var today = Kyiv.Today(time);
        var query = await Filtered(scope, f, today, ct);
        var rows = await query.OrderBy(a => a.DueOn).ThenBy(a => a.Id).Take(10_000)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c.Title }).ToListAsync(ct);
        var cards = await people.Cards(rows.Select(r => r.a.PersonId), ct);
        var depts = await facts.GetDepartmentNames(rows.Select(r => r.a.DepartmentId).Distinct().ToList(), ct);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("assignments");
        string[] headers = ["Працівник", "Підрозділ", "Курс", "Вид", "Статус", "Дедлайн", "Запис у LMS", "Є обліковий запис"];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
        var r0 = 2;
        foreach (var r in rows)
        {
            ws.Cell(r0, 1).Value = cards.TryGetValue(r.a.PersonId, out var c) ? c.FullName : "—";
            ws.Cell(r0, 2).Value = depts.GetValueOrDefault(r.a.DepartmentId) ?? "";
            ws.Cell(r0, 3).Value = r.Title;
            ws.Cell(r0, 4).Value = r.a.Kind == AssignmentKinds.Mandatory ? "обов'язкове" : "рекомендоване";
            ws.Cell(r0, 5).Value = ExportText(AssignmentDeadlines.Display(r.a.Kind, r.a.Status, r.a.DueOn, today));
            ws.Cell(r0, 6).Value = r.a.DueOn?.ToString("dd.MM.yyyy") ?? "";
            ws.Cell(r0, 7).Value = ExportText(r.a.LmsEnrolStatus);
            ws.Cell(r0, 8).Value = r.a.UserId != null ? "так" : "ні";
            r0++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        await accessLog.RecordMany("learning_export", [Guid.Empty], AccessActions.Export, $"count={rows.Count}", ct);
        return (ms.ToArray(), $"assignments-{today:yyyy-MM-dd}.xlsx");
    }

    private async Task<IQueryable<Assignment>> Filtered(DepartmentScope scope, LearningAssignmentFilter f, DateOnly today, CancellationToken ct)
    {
        var q = db.Assignments.AsNoTracking().InScope(scope);
        if (f.CourseId is { } course) q = q.Where(a => a.CourseId == course);
        if (f.DepartmentId is { } dept)
        {
            if (!scope.Allows(dept)) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
            var ids = (await org.GetSubtree(dept, ct)).ToList();
            q = q.Where(a => ids.Contains(a.DepartmentId));
        }
        if (!string.IsNullOrEmpty(f.Kind)) q = q.Where(a => a.Kind == f.Kind);
        if (!string.IsNullOrEmpty(f.Source)) q = q.Where(a => a.Source == f.Source);
        if (f.Status == AssignmentDeadlines.Overdue || f.Overdue == true)
            q = q.Where(a => a.Kind == AssignmentKinds.Mandatory && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress) && a.DueOn < today);
        else if (!string.IsNullOrEmpty(f.Status)) q = q.Where(a => a.Status == f.Status);
        return q;
    }

    private async Task<LearningAssignmentDto> One(Guid id, CancellationToken ct)
    {
        var row = await db.Assignments.AsNoTracking().Where(a => a.Id == id)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c, Version = EF.Property<uint>(a, "xmin") }).FirstAsync(ct);
        return ToDto(row.a, row.c, Kyiv.Today(time), row.Version);
    }

    private LearningAssignmentDto ToDto(Assignment a, Course c, DateOnly today) => ToDto(a, c, today, db.Entry(a).Property<uint>("xmin").CurrentValue);

    public static LearningAssignmentDto ToDto(Assignment a, Course c, DateOnly today, uint version) =>
        new(a.Id, c.Id, c.Title, c.Source, c.IsLms, c.Url, c.Direction, c.Format, c.Hours, a.Kind, a.Source, a.Status, AssignmentDeadlines.Display(a.Kind, a.Status, a.DueOn, today),
            Kyiv.DateOf(a.AssignedAt), a.DueOn, a.CompletedOn, a.CompletionSource, a.LmsEnrolStatus, a.UserId != null, version);

    private async Task<Assignment> Load(Guid id, DepartmentScope scope, CancellationToken ct)
    {
        var a = await db.Assignments.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null || !scope.Allows(a.DepartmentId)) throw LearningAccess.AssignmentNotFound();
        return a;
    }

    private async Task<Course> ActiveCourse(Guid id, CancellationToken ct)
    {
        var course = await db.Courses.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw LearningAccess.CourseNotFound();
        if (course.Status != CourseStatuses.Active) throw new AppException("course_archived", "Курс в архіві: нові призначення неможливі.", 409);
        return course;
    }

    /// <summary>Активні призначення курсу для осіб: особа → id призначення.</summary>
    private async Task<Dictionary<Guid, Guid>> ExistingActive(Guid courseId, IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var chunk in personIds.Distinct().Chunk(1000))
            foreach (var x in await db.Assignments.AsNoTracking().Where(a => a.CourseId == courseId && chunk.Contains(a.PersonId)
                                 && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress)).Select(a => new { a.PersonId, a.Id }).ToListAsync(ct))
                result[x.PersonId] = x.Id;
        return result;
    }

    private static bool IsUnique(DbUpdateException ex) => ex.InnerException is Npgsql.PostgresException { SqlState: "23505" };
}
