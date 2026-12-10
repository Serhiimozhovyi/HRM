using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Погоджений запит HR на навчання (TDD «Погоджені запити HR на навчання»): <c>hr-requests.training-approved</c> → <c>learning_request</c>. Ідемпотентно за
/// <c>hr_request_id</c>. DbContext у конструкторі: inbox-запис іде з єдиним <c>SaveChanges</c> цього обробника (правило власності IdempotencyScope).
/// </summary>
internal sealed class TrainingApprovedHandler(DevelopmentDbContext db, IHrTrainingRequests hr, IFeatureToggles toggles)
    : IIntegrationEventHandler<HrTrainingApproved>
{
    public async Task Handle(HrTrainingApproved evt, CancellationToken ct)
    {
        // Тогли вимкнено: запис не створюємо; hr-requests-sync повертає такий запит кадровику.
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) || !await toggles.IsEnabled(DevelopmentFeatureKeys.HrRequests, ct)) return;
        if (await db.Requests.AnyAsync(r => r.HrRequestId == evt.RequestId, ct)) return;
        var info = await hr.Get(evt.RequestId, ct);
        // Запит закрито, повернуто кадровику чи без форми: запису не створюємо; hr-requests-sync після повторів поверне його кадровику (handover_failed).
        if (info is null || info.Status != HrRequestStatuses.Approved || !info.HandedToDevelopment) return;
        var request = new LearningRequest(info.RequestId, info.Number, info.PersonId, info.EmploymentId, info.DepartmentId, info.InitiatorUserId,
            string.IsNullOrWhiteSpace(info.Program) ? "Навчання" : info.Program, info.Provider, info.Format, info.DateFrom, info.DateTo);
        db.Requests.Add(request);
        request.RaiseReceived();
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Порт для HR Admin (<c>hr-requests-sync</c>): стан запису Development за запитами HR (<c>new</c>, <c>assigned</c>, <c>returned</c>).</summary>
internal sealed class TrainingIntakeLookup(DevelopmentDbContext db) : ITrainingIntakeLookup
{
    public async Task<IReadOnlyDictionary<Guid, string>> Intakes(IReadOnlyCollection<Guid> requestIds, CancellationToken ct = default) =>
        requestIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Requests.AsNoTracking().Where(r => requestIds.Contains(r.HrRequestId)).ToDictionaryAsync(r => r.HrRequestId, r => r.Status, ct);
}

/// <summary>Екран «Запити на навчання»: картка, призначення курсу з запиту, повернення кадровику.</summary>
internal sealed class LearningRequests(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, AssignmentFactory factory, IHrTrainingRequests hr, IEmploymentFacts facts, ISettings settings,
    TimeProvider time, ILogger<LearningRequests> logger)
{
    public async Task<LearningRequestPageDto> List(string? status, CancellationToken ct)
    {
        var scope = await access.Requests(ct);
        var q = db.Requests.AsNoTracking().AsQueryable();
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(r => ids.Contains(r.DepartmentId));
        }
        q = q.Where(r => r.Status == (string.IsNullOrEmpty(status) ? LearningRequestStatuses.New : status));
        var rows = await q.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(200).ToListAsync(ct);
        return new LearningRequestPageDto(await Dtos(rows, ct));
    }

    public async Task<LearningRequestDto> Get(Guid id, CancellationToken ct)
    {
        var r = await Load(id, ct);
        return (await Dtos([r], ct))[0];
    }

    private async Task<List<LearningRequestDto>> Dtos(IReadOnlyList<LearningRequest> rows, CancellationToken ct)
    {
        var days = await settings.Get(DevelopmentSettings.RequestDays, DevelopmentSettings.DefaultRequestDays, ct);
        var today = Kyiv.Today(time);
        var depts = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        var cards = await people.Cards(rows.Where(r => r.PersonId != null).Select(r => r.PersonId!.Value), ct);
        return rows.Select(r =>
        {
            var due = Kyiv.DateOf(r.CreatedAt).AddDays(days);
            return new LearningRequestDto(r.Id, r.HrRequestNumber, r.HrRequestId, r.DepartmentId, depts.GetValueOrDefault(r.DepartmentId) ?? "", r.ProgramTitle, r.Provider, r.Format,
                r.DateFrom, r.DateTo, r.Status, r.AssignmentId, Kyiv.DateOf(r.CreatedAt), due, r.Status == LearningRequestStatuses.New && due < today,
                r.PersonId is { } p && cards.TryGetValue(p, out var c) ? c.FullName : null);
        }).ToList();
    }

    private async Task<LearningRequest> Load(Guid id, CancellationToken ct)
    {
        var scope = await access.Requests(ct);
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null || !scope.Allows(r.DepartmentId)) throw LearningAccess.RequestNotFound();
        return r;
    }

    public async Task<LearningRequestDto> Assign(Guid id, LearningRequestAssignBody body, CancellationToken ct)
    {
        var r = await Load(id, ct);
        if (r.Status != LearningRequestStatuses.New) throw new AppException("request_already_handled", "Запит уже оброблено.", 409);
        await EnsureStillHandedOver(r, ct);
        if (r.PersonId is not { } personId) throw new AppException("request_without_person", "У запиті немає працівника: призначити курс неможливо.");
        if ((body.CourseId is null) == (body.NewCourse is null)) throw new AppException("course_required", "Оберіть курс з каталогу або створіть новий.");
        var pl = (await people.Placements([personId], ct)).GetValueOrDefault(personId);
        if (pl?.DepartmentId is null) throw LearningAccess.PersonNotFound();
        if (!pl.Active) throw new AppException("employment_inactive", "У працівника немає активних трудових відносин.");

        Course course;
        if (body.CourseId is { } courseId)
        {
            course = await db.Courses.FirstOrDefaultAsync(c => c.Id == courseId, ct) ?? throw LearningAccess.CourseNotFound();
            if (course.Status != CourseStatuses.Active) throw new AppException("course_archived", "Курс в архіві: нові призначення неможливі.", 409);
        }
        else
        {
            var n = body.NewCourse!;
            var spec = new LearningCourseBody(n.Title ?? r.ProgramTitle, n.Provider ?? r.Provider, n.Direction, n.Format ?? CourseFormats.FromRequest(r.Format), n.Hours, n.Url, n.Description,
                n.DefaultDueDays, null);
            if (CourseRules.Validate(spec) is { } error) throw new AppException(error, "Перевірте поля курсу.");
            course = Course.NewHrm(spec.Title!, spec.Provider, spec.Direction ?? CourseDirections.Other, spec.Format!, spec.Hours, spec.Url, spec.Description, spec.DefaultDueDays, r.HrRequestId);
            db.Courses.Add(course);
        }

        var existing = await db.Assignments.FirstOrDefaultAsync(a => a.CourseId == course.Id && a.PersonId == personId
                                                                     && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress), ct);
        Guid assignmentId;
        if (existing is not null) assignmentId = existing.Id;
        else
        {
            var users = await people.Users([personId], ct);
            var keys = await people.LearnerKeys([personId], ct);
            var cx = await factory.Begin(ct);
            var due = body.DueOn ?? r.DateTo;
            if (due is { } d && d < cx.Today) due = null;
            var a = factory.Add(cx, course, personId, pl, users.TryGetValue(personId, out var u) ? u : null, keys.ContainsKey(personId), AssignmentKinds.Mandatory,
                AssignmentSources.HrRequest, r.HrRequestId.ToString(), access.Me, due, null, null);
            assignmentId = a.Id;
        }
        r.Assign(assignmentId, access.Me, time.GetUtcNow());
        await db.SaveChangesAsync(ct);

        await Notify(r, ct, () => hr.Complete(r.HrRequestId, assignmentId, access.Me, ct));
        return (await Dtos([r], ct))[0];
    }

    /// <summary>
    /// Запит HR уже не в розвитку (тогл вимикали, і hr-requests-sync повернув його кадровику; кадровик закрив чи скасував): запис стає <c>returned</c> без
    /// виклику HR Admin, а дія — 409 <c>request_withdrawn</c>. Так призначення курсу не закриває запит поверх ручної роботи HR.
    /// </summary>
    private async Task EnsureStillHandedOver(LearningRequest r, CancellationToken ct)
    {
        var info = await hr.Get(r.HrRequestId, ct);
        if (info is { HandedToDevelopment: true }) return;
        r.Withdraw(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        throw new AppException("request_withdrawn", "Запит HR уже не в розвитку (повернуто кадровику чи закрито): призначати за ним не можна.", 409);
    }

    public async Task<LearningRequestDto> Return(Guid id, CancellationToken ct)
    {
        var r = await Load(id, ct);
        r.Return(access.Me, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await Notify(r, ct, () => hr.Release(r.HrRequestId, access.Me, ct));
        return (await Dtos([r], ct))[0];
    }

    /// <summary>Окреме збереження HR Admin; збій не губить рішення: <c>development-sync</c> повторить.</summary>
    private async Task Notify(LearningRequest r, CancellationToken ct, Func<Task> call)
    {
        try
        {
            await call();
            r.HrDone(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Запит HR {RequestId} не позначено виконаним одразу ({ErrorType}); повтор — development-sync", r.HrRequestId, ex.GetType().Name);
        }
    }
}
