using System.Globalization;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Calendar;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// Співбесіди (БВ-14): вільні слоти за зайнятістю учасників у HRM і відсутностями з 1С, перенесення, скасування, .ics.
// Календар Outlook — за тоглом recruiting.outlook (InterviewCalendar, ADR-0036). Без нього зайнятість поза HRM не видно, а посилання вставляють вручну.

public sealed record InterviewPersonDto(Guid UserId, string Name);

public sealed record InterviewDto(
    Guid Id, Guid ApplicationId, string CandidateName, Guid VacancyId, string VacancyTitle, string DepartmentName,
    string Kind, string Format, string? Place, string? Note, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Status, string? CancelReason,
    string? OrganizerName, IReadOnlyList<InterviewPersonDto> Participants, bool NotifyCandidate, bool CanManage,
    string? CalendarStatus = null, string? Recording = null);

/// <summary>Стан запису для списку: чи є що робити чи слухати. Порожньо — функцію вимкнено або користувачу запис не доступний.</summary>
public static class InterviewRecordingStates
{
    /// <summary>Кандидата ще не питали про згоду.</summary>
    public const string Unasked = "unasked";
    public const string Refused = "refused";
    public const string Consented = "consented";
    public const string Ready = "ready";

    public static string Of(InterviewRecording? r) => r switch
    {
        null => Unasked,
        { IsOpen: true, HasContent: true } => Ready,
        { IsOpen: true } => Consented,
        _ => Refused
    };
}

/// <summary>Кого можна запросити: лише ті, хто вже бачить кандидата; <paramref name="Suggested"/> — керівник вакансії й рекрутер заявки.</summary>
public sealed record InterviewInviteeDto(Guid UserId, string Name, bool Suggested);

public sealed record InterviewSlotDto(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

/// <summary><paramref name="CalendarOn"/> — слоти враховують Outlook; <paramref name="CalendarUnavailable"/> — він зараз не відповів;
/// <paramref name="CalendarUnknown"/> — обрані учасники без пошти, їхньої зайнятості в Outlook не видно.</summary>
public sealed record InterviewOptionsDto(
    IReadOnlyList<InterviewInviteeDto> People, IReadOnlyList<InterviewSlotDto> Slots, bool CandidateHasEmail, bool LettersEnabled,
    bool CalendarOn, bool CalendarUnavailable, IReadOnlyList<string> CalendarUnknown);

public static class InterviewSettings
{
    public const string DayStart = "recruiting.interview-day-start";
    public const string DayEnd = "recruiting.interview-day-end";
    public const string ReminderHours = "recruiting.interview-reminder-hours";
    public const int DefaultDayStart = 9;
    public const int DefaultDayEnd = 18;
    public const int DefaultReminderHours = 24;
}

/// <summary>Зайнятий проміжок: інша співбесіда або день відсутності. Причину відсутності не показуємо.</summary>
public sealed record BusyInterval(Guid? UserId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, bool Absence, bool Calendar = false);

public static class InterviewSlots
{
    public const int StepMinutes = 30;

    /// <summary>Вільні проміжки в робочі години буднів (час Києва), найближчі першими.</summary>
    public static IReadOnlyList<InterviewSlotDto> Find(
        DateOnly from, int days, int minutes, int dayStart, int dayEnd, DateTimeOffset now, IReadOnlyCollection<BusyInterval> busy, int max)
    {
        var result = new List<InterviewSlotDto>();
        for (var i = 0; i < days && result.Count < max; i++)
        {
            var day = from.AddDays(i);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            for (var at = dayStart * 60; at + minutes <= dayEnd * 60 && result.Count < max; at += StepMinutes)
            {
                var start = KyivCalendar.At(day, at);
                var end = start.AddMinutes(minutes);
                if (start > now && !busy.Any(b => b.StartsAt < end && b.EndsAt > start)) result.Add(new InterviewSlotDto(start, end));
            }
        }
        return result;
    }
}

internal sealed class InterviewPlanner(
    RecruitingDbContext db, IAccessDirectory access, IEmploymentFacts employment, ISettings settings, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
{
    /// <summary>Усі, хто за своєю роллю вже бачить кандидатів цього підрозділу: запрошення не відкриває картку нікому новому.</summary>
    public async Task<IReadOnlyList<InterviewInviteeDto>> People(JobApplication application, CancellationToken ct)
    {
        var users = await access.FindUsersByPermission(RecruitingPermissions.CandidateRead, application.DepartmentId, ct);
        var requisition = await (from v in db.Vacancies.AsNoTracking()
                                 join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                                 where v.Id == application.VacancyId
                                 select new { r.CreatedBy, r.ManagerPersonId }).FirstAsync(ct);
        var suggested = new HashSet<Guid?> { requisition.CreatedBy, application.RecruiterId };
        if (requisition.ManagerPersonId is { } person) suggested.Add(await access.FindUserByEmployee(person, ct));
        return [.. users.DistinctBy(u => u.UserId).Select(u => new InterviewInviteeDto(u.UserId, u.Name, suggested.Contains(u.UserId)))
            .OrderByDescending(p => p.Suggested).ThenBy(p => p.Name, StringComparer.Create(CultureInfo.GetCultureInfo("uk-UA"), true))];
    }

    /// <summary>Коли зайняті учасники й сам кандидат. <paramref name="except"/> — співбесіда, яку переносять.</summary>
    public async Task<List<BusyInterval>> Busy(
        IReadOnlyCollection<Guid> userIds, Guid candidateId, DateOnly from, DateOnly to, Guid? except, CancellationToken ct)
    {
        DateTimeOffset start = KyivCalendar.StartOf(from), end = KyivCalendar.StartOf(to.AddDays(1));
        var ids = userIds.ToList();
        var planned = db.Interviews.AsNoTracking().Where(i => i.Status == InterviewStatuses.Planned && i.StartsAt < end && i.EndsAt > start && i.Id != except);
        var busy = (await (from i in planned
                           join p in db.InterviewParticipants.AsNoTracking() on i.Id equals p.InterviewId
                           where ids.Contains(p.UserId)
                           select new { p.UserId, i.StartsAt, i.EndsAt }).ToListAsync(ct))
            .Select(x => new BusyInterval(x.UserId, x.StartsAt, x.EndsAt, false)).ToList();
        busy.AddRange((await (from i in planned
                              join a in db.Applications.AsNoTracking() on i.ApplicationId equals a.Id
                              where a.CandidateId == candidateId
                              select new { i.StartsAt, i.EndsAt }).ToListAsync(ct))
            .Select(x => new BusyInterval(null, x.StartsAt, x.EndsAt, false)));

        var persons = await access.GetEmployeeIds(ids, ct);
        if (persons.Count == 0) return busy;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var absent = await employment.ListAbsentPersons([.. persons.Values.Distinct()], day, ct);
            busy.AddRange(persons.Where(p => absent.Contains(p.Value))
                .Select(p => new BusyInterval(p.Key, KyivCalendar.StartOf(day), KyivCalendar.StartOf(day.AddDays(1)), true)));
        }
        return busy;
    }

    public async Task<IReadOnlyList<InterviewSlotDto>> Slots(
        IReadOnlyCollection<Guid> userIds, Guid candidateId, DateOnly from, int days, int minutes, Guid? except,
        CalendarSnapshot calendar, CancellationToken ct)
    {
        var dayStart = Math.Clamp(await settings.Get(InterviewSettings.DayStart, InterviewSettings.DefaultDayStart, ct), 0, 23);
        var dayEnd = Math.Clamp(await settings.Get(InterviewSettings.DayEnd, InterviewSettings.DefaultDayEnd, ct), dayStart + 1, 24);
        var busy = await Busy(userIds, candidateId, from, from.AddDays(days - 1), except, ct);
        busy.AddRange(calendar.Busy);
        return InterviewSlots.Find(from, days, minutes, dayStart, dayEnd, time.GetUtcNow(), busy, 200);
    }

    /// <summary>Перевірка перед збереженням: запрошені — з дозволеного кола, проміжки не перетинаються (якщо користувач не вирішив інакше).</summary>
    public async Task Ensure(JobApplication application, InterviewInput input, Guid? except, CalendarSnapshot calendar, CancellationToken ct)
    {
        var people = (await People(application, ct)).ToDictionary(p => p.UserId, p => p.Name);
        if (input.ParticipantIds.Any(id => !people.ContainsKey(id)))
            throw new AppException("interview_participant_forbidden", "Запросити можна лише того, хто бачить кандидатів цього підрозділу.", 422);
        if (input.IgnoreConflicts) return;
        var busy = await Busy(input.ParticipantIds, application.CandidateId, KyivCalendar.DateOf(input.StartsAt), KyivCalendar.DateOf(input.EndsAt), except, ct);
        busy.AddRange(calendar.Busy);
        var clashes = busy.Where(b => b.StartsAt < input.EndsAt && b.EndsAt > input.StartsAt).ToList();
        if (clashes.Count == 0) return;
        // Нашу співбесіду видно і в HRM, і в Outlook: називаємо людину один раз, точнішою причиною.
        var names = clashes.Where(c => !c.Calendar || !clashes.Any(o => o.UserId == c.UserId && !o.Calendar))
            .Select(c => c.UserId is { } id ? $"{people[id]} ({(c.Calendar ? "зустріч в Outlook" : c.Absence ? "відсутній(-я)" : "інша співбесіда")})" : "кандидат (інша співбесіда)").Distinct();
        throw new AppException("interview_conflict", $"Час зайнятий: {string.Join(", ", names)}.", 409);
    }

    public async Task<List<InterviewDto>> ToDto(IReadOnlyList<Interview> rows, Func<JobApplication, bool> canManage, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var applicationIds = rows.Select(r => r.ApplicationId).Distinct().ToList();
        var applications = await (from a in db.Applications.AsNoTracking()
                                  join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                                  join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                                  where applicationIds.Contains(a.Id)
                                  select new { Application = a, c.FullName, v.Title, v.DepartmentName }).ToDictionaryAsync(x => x.Application.Id, ct);
        var participants = await db.InterviewParticipants.AsNoTracking().Where(p => ids.Contains(p.InterviewId)).ToListAsync(ct);
        var userIds = participants.Select(p => (Guid?)p.UserId).Concat(rows.Select(r => r.OrganizerUserId)).OfType<Guid>().Distinct().ToList();
        var names = (await access.GetUsers(userIds, ct)).ToDictionary(u => u.UserId, u => u.Name);
        var recordings = await toggles.IsEnabled(RecruitingFeatureKeys.InterviewRecording, ct)
            ? await db.InterviewRecordings.AsNoTracking().Where(r => ids.Contains(r.InterviewId)).ToDictionaryAsync(r => r.InterviewId, ct) : null;
        return [.. rows.Select(r =>
        {
            var a = applications[r.ApplicationId];
            var manages = canManage(a.Application);
            // Те саме коло, що в RecordingAccess: хто керує, організатор, учасники.
            var hears = recordings is not null && (manages || (user.UserId is { } me
                && (r.OrganizerUserId == me || participants.Any(p => p.InterviewId == r.Id && p.UserId == me))));
            return new InterviewDto(r.Id, r.ApplicationId, a.FullName, a.Application.VacancyId, a.Title, a.DepartmentName, r.Kind, r.Format, r.Place, r.Note,
                r.StartsAt, r.EndsAt, r.Status, r.CancelReason, r.OrganizerUserId is { } o ? names.GetValueOrDefault(o) : null,
                [.. participants.Where(p => p.InterviewId == r.Id).Select(p => new InterviewPersonDto(p.UserId, names.GetValueOrDefault(p.UserId, "—"))).OrderBy(p => p.Name)],
                r.NotifyCandidate, manages, r.CalendarStatus,
                hears ? InterviewRecordingStates.Of(recordings!.GetValueOrDefault(r.Id)) : null);
        })];
    }

    /// <summary>Паралельне планування на той самий час: перевірка зайнятості й запис — під одним замком.</summary>
    public async Task<T> Locked<T>(Func<Task<T>> action, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext('recruit.interview'))", ct);
        var result = await action();
        await tx.CommitAsync(ct);
        return result;
    }
}

public sealed record InterviewInput(
    string Kind, string Format, string? Place, string? Note, DateTimeOffset StartsAt, DateTimeOffset EndsAt,
    IReadOnlyList<Guid> ParticipantIds, bool NotifyCandidate, bool IgnoreConflicts)
{
    public InterviewTerms Terms => new(Kind, Format, Place, Note, StartsAt.ToUniversalTime(), EndsAt.ToUniversalTime(), NotifyCandidate);
}

internal sealed class InterviewInputValidator : AbstractValidator<InterviewInput>
{
    public InterviewInputValidator(TimeProvider time)
    {
        RuleFor(x => x.Kind).Must(InterviewKinds.All.Contains).WithMessage("Вид співбесіди: hr, manager або final.");
        RuleFor(x => x.Format).Must(InterviewFormats.All.Contains).WithMessage("Формат: online, office або phone.");
        RuleFor(x => x.Place).MaximumLength(500).WithMessage("Місце або посилання — до 500 символів.");
        RuleFor(x => x.Place).NotEmpty().When(x => x.Format == InterviewFormats.Office).WithMessage("Вкажіть адресу або кімнату.");
        RuleFor(x => x.Note).MaximumLength(2000).WithMessage("Примітка — до 2000 символів.");
        RuleFor(x => x.StartsAt).Must(at => at > time.GetUtcNow()).WithMessage("Час початку вже минув.");
        RuleFor(x => x.EndsAt).Must((x, end) => end - x.StartsAt is var d && d >= TimeSpan.FromMinutes(15) && d <= TimeSpan.FromHours(8))
            .WithMessage("Тривалість — від 15 хвилин до 8 годин.");
        RuleFor(x => x.ParticipantIds).Must(p => p.Count is >= 1 and <= 15 && p.Distinct().Count() == p.Count).WithMessage("Оберіть від 1 до 15 учасників.");
    }
}

public sealed record InterviewOptionsQuery(Guid ApplicationId, DateOnly? From, int Days, int Minutes, IReadOnlyList<Guid>? ParticipantIds, Guid? Except)
    : IQuery<InterviewOptionsDto>;

internal sealed class InterviewOptionsHandler(
    RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, InterviewCalendar calendar, IFeatureToggles toggles, TimeProvider time)
    : IQueryHandler<InterviewOptionsQuery, InterviewOptionsDto>
{
    public async Task<InterviewOptionsDto> Handle(InterviewOptionsQuery query, CancellationToken ct)
    {
        var application = await visibility.Application(query.ApplicationId, RecruitingPermissions.ApplicationMove, ct);
        var people = await planner.People(application, ct);
        var chosen = (query.ParticipantIds ?? [.. people.Where(p => p.Suggested).Select(p => p.UserId)]).Where(id => people.Any(p => p.UserId == id)).Distinct().Take(15).ToList();
        var today = KyivCalendar.DateOf(time.GetUtcNow());
        var from = query.From is { } f && f > today ? f : today;
        var days = Math.Clamp(query.Days, 1, 14);
        var outlook = await calendar.Snapshot(chosen, from, from.AddDays(days - 1), query.Except, ct);
        var slots = await planner.Slots(chosen, application.CandidateId, from, days, Math.Clamp(query.Minutes, 15, 480), query.Except, outlook, ct);
        var hasEmail = await db.Candidates.AsNoTracking().AnyAsync(c => c.Id == application.CandidateId && c.Email != null, ct);
        return new InterviewOptionsDto(people, slots, hasEmail, await toggles.IsEnabled(RecruitingModule.LettersFeature.Key, ct),
            outlook.On, outlook.Unavailable, outlook.Unknown);
    }
}

public sealed record PlanInterviewCommand(Guid ApplicationId, InterviewInput Input) : ICommand<InterviewDto>;

internal sealed class PlanInterviewValidator : AbstractValidator<PlanInterviewCommand>
{
    public PlanInterviewValidator(TimeProvider time) => RuleFor(x => x.Input).SetValidator(new InterviewInputValidator(time)).OverridePropertyName("");
}

internal sealed class PlanInterviewHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, InterviewCalendar calendar, ICurrentUser user)
    : ICommandHandler<PlanInterviewCommand, InterviewDto>
{
    public async Task<InterviewDto> Handle(PlanInterviewCommand command, CancellationToken ct)
    {
        var application = await visibility.Application(command.ApplicationId, RecruitingPermissions.ApplicationMove, ct);
        if (application.Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: співбесіду призначити не можна.", 409);
        var outlook = await calendar.Snapshot(command.Input, null, ct);
        var interview = await planner.Locked(async () =>
        {
            await planner.Ensure(application, command.Input, null, outlook, ct);
            var row = Interview.Plan(application.Id, command.Input.Terms, user.UserId, outlook.On);
            db.Interviews.Add(row);
            db.InterviewParticipants.AddRange(command.Input.ParticipantIds.Select(id => new InterviewParticipant(row.Id, id)));
            await db.SaveChangesAsync(ct);
            return row;
        }, ct);
        return (await planner.ToDto([interview], _ => true, ct))[0];
    }
}

internal static class InterviewLoader
{
    /// <summary>Співбесіда, якою користувач керує: переміщення заявки в її області; чужа — 404.</summary>
    public static async Task<(Interview Interview, JobApplication Application)> Managed(RecruitingDbContext db, Visibility visibility, Guid id, CancellationToken ct)
    {
        var interview = await db.Interviews.FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw NotFound();
        try
        {
            return (interview, await visibility.Application(interview.ApplicationId, RecruitingPermissions.ApplicationMove, ct));
        }
        catch (NotFoundException) { throw NotFound(); }
    }

    public static NotFoundException NotFound() => new("interview_not_found", "Співбесіду не знайдено.");
}

public sealed record MoveInterviewCommand(Guid Id, InterviewInput Input) : ICommand<InterviewDto>;

internal sealed class MoveInterviewValidator : AbstractValidator<MoveInterviewCommand>
{
    public MoveInterviewValidator(TimeProvider time) => RuleFor(x => x.Input).SetValidator(new InterviewInputValidator(time)).OverridePropertyName("");
}

internal sealed class MoveInterviewHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, InterviewCalendar calendar) : ICommandHandler<MoveInterviewCommand, InterviewDto>
{
    public async Task<InterviewDto> Handle(MoveInterviewCommand command, CancellationToken ct)
    {
        var (interview, application) = await InterviewLoader.Managed(db, visibility, command.Id, ct);
        var outlook = await calendar.Snapshot(command.Input, interview.Id, ct);
        await planner.Locked(async () =>
        {
            await planner.Ensure(application, command.Input, interview.Id, outlook, ct);
            var current = await db.InterviewParticipants.Where(p => p.InterviewId == interview.Id).ToListAsync(ct);
            var removed = current.Where(p => !command.Input.ParticipantIds.Contains(p.UserId)).ToList();
            interview.Move(command.Input.Terms, [.. removed.Select(p => p.UserId)], outlook.On);
            db.InterviewParticipants.RemoveRange(removed);
            db.InterviewParticipants.AddRange(command.Input.ParticipantIds.Where(id => current.All(p => p.UserId != id)).Select(id => new InterviewParticipant(interview.Id, id)));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await planner.ToDto([interview], _ => true, ct))[0];
    }
}

public sealed record CancelInterviewCommand(Guid Id, string? Reason) : ICommand<InterviewDto>;

internal sealed class CancelInterviewValidator : AbstractValidator<CancelInterviewCommand>
{
    public CancelInterviewValidator() => RuleFor(x => x.Reason).MaximumLength(500).WithMessage("Причина — до 500 символів.");
}

internal sealed class CancelInterviewHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner) : ICommandHandler<CancelInterviewCommand, InterviewDto>
{
    public async Task<InterviewDto> Handle(CancelInterviewCommand command, CancellationToken ct)
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.Id, ct);
        interview.Cancel(command.Reason);
        await db.SaveChangesAsync(ct);
        return (await planner.ToDto([interview], _ => true, ct))[0];
    }
}

public sealed record CompleteInterviewCommand(Guid Id, bool Attended) : ICommand<InterviewDto>;

internal sealed class CompleteInterviewHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, TimeProvider time)
    : ICommandHandler<CompleteInterviewCommand, InterviewDto>
{
    public async Task<InterviewDto> Handle(CompleteInterviewCommand command, CancellationToken ct)
    {
        var (interview, _) = await InterviewLoader.Managed(db, visibility, command.Id, ct);
        interview.Complete(command.Attended, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return (await planner.ToDto([interview], _ => true, ct))[0];
    }
}

/// <summary>Співбесіди видимих заявок; <paramref name="Mine"/> — лише ті, де користувач учасник або організатор.</summary>
public sealed record ListInterviewsQuery(DateOnly? From, DateOnly? To, bool Mine, string? Status, Guid? ApplicationId) : IQuery<IReadOnlyList<InterviewDto>>;

internal sealed class ListInterviewsHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, IDataScope scope, ICurrentUser user)
    : IQueryHandler<ListInterviewsQuery, IReadOnlyList<InterviewDto>>
{
    public async Task<IReadOnlyList<InterviewDto>> Handle(ListInterviewsQuery query, CancellationToken ct)
    {
        var visible = await visibility.Applications(RecruitingPermissions.CandidateRead, ct);
        var q = db.Interviews.AsNoTracking().Where(i => visible.Any(a => a.Id == i.ApplicationId));
        if (query.ApplicationId is { } application) q = q.Where(i => i.ApplicationId == application);
        if (query.From is { } from) { var start = KyivCalendar.StartOf(from); q = q.Where(i => i.EndsAt > start); }
        if (query.To is { } to) { var end = KyivCalendar.StartOf(to.AddDays(1)); q = q.Where(i => i.StartsAt < end); }
        if (!string.IsNullOrEmpty(query.Status)) q = q.Where(i => i.Status == query.Status);
        if (query.Mine)
        {
            var me = user.UserId;
            q = q.Where(i => i.OrganizerUserId == me || db.InterviewParticipants.Any(p => p.InterviewId == i.Id && p.UserId == me));
        }
        var rows = await q.OrderBy(i => i.StartsAt).ThenBy(i => i.Id).Take(500).ToListAsync(ct);
        var manage = await scope.DepartmentIds(RecruitingPermissions.ApplicationMove, ct);
        return await planner.ToDto(rows, a => manage.Allows(a.DepartmentId) || (manage.Own && user.UserId is { } me && a.CreatedBy == me), ct);
    }
}

public sealed record InterviewCalendarQuery(Guid Id) : IQuery<string>;

internal sealed class InterviewCalendarHandler(RecruitingDbContext db, Visibility visibility, InterviewPlanner planner, TimeProvider time)
    : IQueryHandler<InterviewCalendarQuery, string>
{
    public async Task<string> Handle(InterviewCalendarQuery query, CancellationToken ct)
    {
        var visible = await visibility.Applications(RecruitingPermissions.CandidateRead, ct);
        var interview = await db.Interviews.AsNoTracking().FirstOrDefaultAsync(i => i.Id == query.Id && visible.Any(a => a.Id == i.ApplicationId), ct)
                        ?? throw InterviewLoader.NotFound();
        var dto = (await planner.ToDto([interview], _ => false, ct))[0];
        return InterviewIcs.Build(dto, interview.Sequence, time.GetUtcNow());
    }
}

/// <summary>Файл календаря співбесіди; формат — <see cref="CalendarFile"/>.</summary>
public static class InterviewIcs
{
    public static string Build(InterviewDto i, int sequence, DateTimeOffset now) => CalendarFile.Build(new CalendarEntry(
        i.Id.ToString(), i.StartsAt, i.EndsAt, $"Співбесіда: {i.CandidateName}, {i.VacancyTitle}",
        "Учасники: " + string.Join(", ", i.Participants.Select(p => p.Name)), i.Place, sequence,
        i.Status == InterviewStatuses.Cancelled), "Interviews", now);
}

/// <summary>Заявку закрито будь-яким шляхом (відмова, найм, закриття вакансії, масова дія): заплановані співбесіди знімаються, учасники дізнаються.</summary>
internal sealed class InterviewClosingHandler(RecruitingDbContext db) : IIntegrationEventHandler<ApplicationStageChanged>
{
    public async Task Handle(ApplicationStageChanged evt, CancellationToken ct)
    {
        if (await db.Applications.AsNoTracking().AnyAsync(a => a.Id == evt.ApplicationId && a.Status == ApplicationStatus.Active, ct)) return;
        var planned = await db.Interviews.Where(i => i.ApplicationId == evt.ApplicationId && i.Status == InterviewStatuses.Planned).ToListAsync(ct);
        foreach (var interview in planned) interview.CancelBecauseClosed();
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class InterviewNoticeDirectory(RecruitingDbContext db) : IInterviewNoticeDirectory
{
    public async Task<InterviewNotice?> Get(Guid interviewId, CancellationToken ct = default)
    {
        var row = await (from i in db.Interviews.AsNoTracking()
                         join a in db.Applications.AsNoTracking() on i.ApplicationId equals a.Id
                         join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         where i.Id == interviewId
                         select new { Interview = i, c.FullName, c.Email, v.Title, v.DepartmentName }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var users = await db.InterviewParticipants.AsNoTracking().Where(p => p.InterviewId == interviewId).Select(p => p.UserId).ToListAsync(ct);
        if (row.Interview.OrganizerUserId is { } organizer && !users.Contains(organizer)) users.Add(organizer);
        var x = row.Interview;
        return new InterviewNotice(x.Id, x.ApplicationId, row.FullName, row.Email, row.Title, row.DepartmentName, x.Format, x.Place,
            KyivCalendar.Text(x.StartsAt, x.EndsAt), x.Status, x.Sequence, x.NotifyCandidate, users);
    }
}
