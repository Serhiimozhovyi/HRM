using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// Прив'язка облікового запису новачка до справи за підтвердженим робочим email (<c>email_verified</c> з Keycloak). Автоматично —
/// лише коли збіг рівно один (дві й більше активні справи — нічого не прив'язуємо, кадровику запис <c>link_ambiguous</c>) і
/// обліковий запис безпечно вважати новачковим: задачу «обліковий запис» закрито, користувач з'явився в HRM <b>після</b> цього
/// (перший вхід новачка — після видачі пошти) і він не керівник, не наставник і не той, хто видав пошту. Інакше — запис
/// <c>link_needs_hr</c>: прив'язує кадровик вручну. Так помилково введена в задачу адреса чинного працівника не відкриває
/// йому справу новачка.
/// </summary>
internal sealed class NewcomerLinker(
    OnboardingDbContext db, ICurrentUser user, IAccessDirectory directory, TimeProvider time, ILogger<NewcomerLinker> logger)
{
    public async Task<OnboardingCase?> Resolve(CancellationToken ct)
    {
        var me = user.UserId ?? throw new ForbiddenException();
        var linked = await db.Cases.Where(c => c.NewcomerUserId == me && c.Status != CaseStatuses.Cancelled)
            .OrderByDescending(c => c.Id).ToListAsync(ct);
        var current = linked.FirstOrDefault(c => c.IsActive);
        if (current is not null) return current;

        // Повторний найм: стара (завершена) справа не заступає нову активну, знайдену за робочим email.
        return await TryLink(me, ct) ?? linked.FirstOrDefault();
    }

    private async Task<OnboardingCase?> TryLink(Guid me, CancellationToken ct)
    {
        if (user.VerifiedEmail is not { } email) return null;
        var norm = OnboardingCase.NormalizeEmail(email);
        var candidates = await db.Cases.Where(c => c.WorkEmailNorm == norm && c.NewcomerUserId == null
            && (c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)).ToListAsync(ct);
        var now = time.GetUtcNow();
        if (candidates.Count == 1)
        {
            var c = candidates[0];
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            var issuer = NewcomerLinkRules.AccountIssuer(tasks);
            var issuedAt = tasks.Where(t => t.Category == Categories.Account && t.Status == TaskStatuses.Done).Max(t => t.DoneAt);
            var firstSeen = await directory.GetCreatedAt(me, ct);
            var reason = NewcomerLinkRules.IsParticipant(c, me, issuer) ? "participant"
                : issuedAt is null ? "account_task_open"
                : firstSeen is null || firstSeen <= issuedAt ? "account_existed"
                : null;
            if (reason is not null)
            {
                if (!await db.Events.AnyAsync(e => e.CaseId == c.Id && e.Kind == "link_needs_hr" && e.ActorUserId == me, ct))
                {
                    CaseLog.Add(db, c.Id, "link_needs_hr", me, now, new { userId = me, reason });
                    await db.SaveChangesAsync(ct);
                }
                logger.LogWarning("Автоприв'язку новачка не виконано: {Reason}", reason);
                return null;
            }
            c.LinkUser(me);
            db.Touch(c);
            foreach (var task in tasks) task.SyncAssignee(c);
            CaseLog.Add(db, c.Id, "user_linked", me, now, new { userId = me, auto = true, accountIssuedBy = issuer });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                // Паралельний запит уже прив'язав справу: читаємо результат.
                db.ChangeTracker.Clear();
                return await db.Cases.FirstOrDefaultAsync(x => x.NewcomerUserId == me && x.Status != CaseStatuses.Cancelled
                    && (x.Status == CaseStatuses.Preboarding || x.Status == CaseStatuses.Probation || x.Status == CaseStatuses.Extended), ct);
            }
            return c;
        }
        if (candidates.Count > 1)
        {
            foreach (var c in candidates)
                if (!await db.Events.AnyAsync(e => e.CaseId == c.Id && e.Kind == "link_ambiguous" && e.ActorUserId == me, ct))
                    CaseLog.Add(db, c.Id, "link_ambiguous", me, now, new { count = candidates.Count });
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Прив'язку за робочим email не виконано: збігів {Count}", candidates.Count);
        }
        return null;
    }
}

public sealed record GetMyPlanQuery : IQuery<MyPlanDto>;

internal sealed class GetMyPlanHandler(
    OnboardingDbContext db, NewcomerLinker linker, CaseViews views, IAccessDirectory directory, TimeProvider time)
    : IQueryHandler<GetMyPlanQuery, MyPlanDto>
{
    public async Task<MyPlanDto> Handle(GetMyPlanQuery query, CancellationToken ct)
    {
        var c = await linker.Resolve(ct);
        if (c is null || c.Status == CaseStatuses.Cancelled)
            return new MyPlanDto(false, null, null, null, null, null, null, null, null, null, null, false, [], [], [], [], null, null);
        var today = Kyiv.Today(time);
        // Новачок бачить лише свої задачі (виконавець — новачок), точки, свої анкети й контакти.
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.CaseId == c.Id && t.AssigneeKind == AssigneeKinds.Newcomer && t.Status != TaskStatuses.Cancelled)
            .OrderBy(t => t.SortOrder).ToListAsync(ct);
        var checkpoints = await views.Checkpoints(c.Id, ct);
        var forms = await FormTodos(db, c, checkpoints, Respondents.Employee, ct);
        var people = await UserNames.Load(directory, [c.ManagerUserId, c.MentorUserId], ct);
        var hr = await directory.FindUsersByRole("hr_admin", c.DepartmentId, ct);
        var contacts = new List<ContactDto>();
        if (c.ManagerUserId is { } m && people.TryGetValue(m, out var manager)) contacts.Add(new ContactDto("manager", manager.Name, manager.Email));
        if (c.MentorUserId is { } n && people.TryGetValue(n, out var mentor)) contacts.Add(new ContactDto("mentor", mentor.Name, mentor.Email));
        contacts.AddRange(hr.Take(3).Select(u => new ContactDto("hr", u.Name, u.Email)));

        // Після рішення — лише результат і нова дата (без оцінок і коментарів).
        string? result = null;
        DateOnly? newEnd = null;
        var decided = c.Status is CaseStatuses.Completed or CaseStatuses.Terminated or CaseStatuses.Extended;
        if (decided)
        {
            var latest = await Decisions.Latest(db, c.Id, ct);
            result = latest?.Decision;
            newEnd = latest?.NewEndDate;
        }
        int? day = c.StartDate is { } s && c.Status is CaseStatuses.Probation or CaseStatuses.Extended or CaseStatuses.Completed ? Deadlines.DayNumber(s, today) : null;
        return new MyPlanDto(true, c.Id, c.PositionName, c.DepartmentName, c.StartDate, c.FirstDayTime?.ToString("HH\\:mm"), c.WorkAddress,
            c.MeetBy, c.Status, c.ProbationEndDate, day, c.PaperMode, tasks.Select(t => ListMyTasksHandler.Map(t, c, today)).ToList(), checkpoints,
            forms, contacts, result, newEnd);
    }

    public static async Task<List<MyFormTodoDto>> FormTodos(
        OnboardingDbContext db, OnboardingCase c, IReadOnlyList<CheckpointDto> checkpoints, string respondent, CancellationToken ct)
    {
        var codes = checkpoints.SelectMany(x => x.Forms).Distinct().ToList();
        var forms = await db.Forms.AsNoTracking().Where(f => codes.Contains(f.Code) && f.Active && f.Respondent == respondent).ToListAsync(ct);
        var mine = forms.Select(f => f.Code).Distinct().ToHashSet();
        var titles = forms.GroupBy(f => f.Code).ToDictionary(g => g.Key, g => g.First().Title);
        return checkpoints.Where(x => x.Status != CheckpointStatuses.Scheduled || c.Status != CaseStatuses.Preboarding)
            .SelectMany(x => x.Forms.Where(mine.Contains).Select(code =>
                new MyFormTodoDto(x.Id, code, titles[code], x.Day, x.DueDate, x.SubmittedForms.Contains(code)))).ToList();
    }
}

public sealed record ListMenteesQuery : IQuery<IReadOnlyList<MenteeDto>>;

internal sealed class ListMenteesHandler(OnboardingDbContext db, CaseViews views, ICurrentUser user, TimeProvider time)
    : IQueryHandler<ListMenteesQuery, IReadOnlyList<MenteeDto>>
{
    public async Task<IReadOnlyList<MenteeDto>> Handle(ListMenteesQuery query, CancellationToken ct)
    {
        var me = user.UserId ?? throw new ForbiddenException();
        var today = Kyiv.Today(time);
        var cases = await db.Cases.AsNoTracking().Where(c => c.MentorUserId == me && (c.Status == CaseStatuses.Preboarding
            || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)).OrderByDescending(c => c.Id).Take(100).ToListAsync(ct);
        var result = new List<MenteeDto>();
        foreach (var c in cases)
        {
            var tasks = await db.Tasks.AsNoTracking().Where(t => t.CaseId == c.Id && t.Status != TaskStatuses.Cancelled).ToListAsync(ct);
            var counted = tasks.Where(CaseViews.Counts).ToList();
            var checkpoints = await views.Checkpoints(c.Id, ct);
            int? day = c.StartDate is { } s && c.Status is CaseStatuses.Probation or CaseStatuses.Extended ? Deadlines.DayNumber(s, today) : null;
            result.Add(new MenteeDto(c.Id, c.NewcomerName, c.PositionName, c.DepartmentName, c.StartDate, c.Status, day, c.WorkEmail,
                counted.Count(t => t.Status == TaskStatuses.Done), counted.Count,
                tasks.Where(t => t.AssigneeUserId == me && t.AssigneeKind == AssigneeKinds.Mentor && t.Status == TaskStatuses.Open)
                    .Select(t => ListMyTasksHandler.Map(t, c, today)).ToList(),
                checkpoints, await GetMyPlanHandler.FormTodos(db, c, checkpoints, Respondents.Mentor, ct)));
        }
        return result;
    }
}
