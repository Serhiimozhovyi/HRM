using System.Net.Mail;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.Onboarding.Application;

internal static class InputRules
{
    public static bool IsEmail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 320) return false;
        return MailAddress.TryCreate(value.Trim(), out var address) && address.Address == value.Trim() && address.Host.Contains('.');
    }
}

// ---- Створення справи з події «найнято» ----

/// <summary>
/// Recruiting → Onboarding: заявка найнята — створюється справа новачка (тогл onboarding.auto-create). Ідемпотентно: справа
/// одна на заявку (унікальний індекс), повторна доставка й паралельні події не дублюють її. Inbox-запис іде з єдиним
/// SaveChanges цього обробника (OnboardingDbContext у конструкторі).
/// </summary>
internal sealed class ApplicationHiredHandler(
    OnboardingDbContext db, IFeatureToggles toggles, IApplicationDirectory applications, ICandidateContactDirectory contacts,
    IOrgDirectory org, IFutureEmployeeLookup futureEmployees, CaseBuilder builder, TimeProvider time)
    : IIntegrationEventHandler<ApplicationStageChanged>
{
    public async Task Handle(ApplicationStageChanged evt, CancellationToken ct)
    {
        if (evt.ToStage != RecruitingStages.Hired) return;
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.AutoCreateFeature.Key, ct)) return;
        if (await db.Cases.AnyAsync(c => c.ApplicationId == evt.ApplicationId, ct)) return;

        var application = await applications.Get(evt.ApplicationId, ct);
        if (application is null || application.Status != ApplicationStatuses.Hired) return;
        var contact = await contacts.Get(application.CandidateId, ct);
        var unit = application.StaffingUnitId is { } unitId ? await org.GetStaffingUnit(unitId, ct) : null;
        var personId = await futureEmployees.Get(application.ApplicationId, ct);

        var departmentId = unit?.DepartmentId ?? application.DepartmentId;
        var positionKnown = unit?.PositionId is not null;
        // Без штатної одиниці (посади) — лише шаблон «за замовчуванням» і позначка «перевірте посаду».
        var templateId = (positionKnown ? await builder.SelectTemplate(unit!.PositionId, departmentId, ct) : null)
            ?? await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (templateId is null) throw new InvalidOperationException("Немає шаблону адаптації за замовчуванням.");

        var c = OnboardingCase.Create(CaseSources.Recruiting, application.ApplicationId, application.CandidateId, personId,
            contact?.FullName ?? "—", contact?.Email, departmentId, unit?.DepartmentName ?? application.DepartmentName, unit?.Id,
            unit?.PositionId, unit?.PositionName ?? application.VacancyTitle, evt.ManagerUserId ?? application.CreatedBy, templateId.Value, !positionKnown);
        db.Cases.Add(c);
        await builder.AddTasks(c, templateId.Value, [], ct);
        CaseLog.Add(db, c.Id, "created", null, time.GetUtcNow(), new { source = c.Source, applicationId = c.ApplicationId, templateId });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельна подія вже створила справу цієї заявки.
            db.ChangeTracker.Clear();
        }
    }
}

// ---- Список ----

public sealed record ListCasesQuery(string? Status, Guid? DepartmentId, DateOnly? StartFrom, DateOnly? StartTo, bool? Overdue, string? Cursor, int Limit,
    Guid? ApplicationId = null) : IQuery<Page<CaseListItemDto>>;

internal sealed class ListCasesHandler(OnboardingDbContext db, CaseAccess access, TimeProvider time)
    : IQueryHandler<ListCasesQuery, Page<CaseListItemDto>>
{
    private static readonly string[] NotCounted = [TaskStatuses.Cancelled, TaskStatuses.NotNeeded, TaskStatuses.Rejected];

    public async Task<Page<CaseListItemDto>> Handle(ListCasesQuery query, CancellationToken ct)
    {
        var limit = Math.Clamp(query.Limit, 1, 100);
        var today = Kyiv.Today(time);
        var q = (await access.Visible(OnboardingPermissions.CaseRead, ct)).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Status)) q = q.Where(c => c.Status == query.Status);
        if (query.DepartmentId is { } department) q = q.Where(c => c.DepartmentId == department);
        if (query.ApplicationId is { } application) q = q.Where(c => c.ApplicationId == application);
        if (query.StartFrom is { } from) q = q.Where(c => c.StartDate >= from);
        if (query.StartTo is { } to) q = q.Where(c => c.StartDate <= to);
        if (query.Overdue == true) q = q.Where(c => db.Tasks.Any(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today));
        if (query.Cursor is not null && Guid.TryParse(query.Cursor, out var after)) q = q.Where(c => c.Id.CompareTo(after) < 0);

        var rows = await q.OrderByDescending(c => c.Id).Take(limit + 1).Select(c => new
        {
            Case = c,
            Done = db.Tasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.Done),
            Total = db.Tasks.Count(t => t.CaseId == c.Id && !NotCounted.Contains(t.Status)),
            Overdue = db.Tasks.Any(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today)
        }).ToListAsync(ct);
        var items = rows.Take(limit).Select(r => new CaseListItemDto(
            r.Case.Id, r.Case.NewcomerName, r.Case.PositionName, r.Case.DepartmentId, r.Case.DepartmentName, r.Case.StartDate,
            r.Case.Status, r.Done, r.Total, r.Overdue, r.Case.PositionCheck, r.Case.Source, r.Case.ManagerUserId)).ToList();
        return new Page<CaseListItemDto>(items, rows.Count > limit ? items[^1].Id.ToString() : null);
    }
}

// ---- Картка й історія ----

public sealed record GetCaseQuery(Guid Id) : IQuery<CaseCardDto>;

internal sealed class GetCaseHandler(CaseAccess access, CaseViews views) : IQueryHandler<GetCaseQuery, CaseCardDto>
{
    public async Task<CaseCardDto> Handle(GetCaseQuery query, CancellationToken ct) =>
        await views.Card(await access.Load(query.Id, OnboardingPermissions.CaseRead, ct), ct);
}

public sealed record GetHistoryQuery(Guid Id) : IQuery<IReadOnlyList<HistoryItemDto>>;

internal sealed class GetHistoryHandler(OnboardingDbContext db, CaseAccess access, IAccessDirectory directory)
    : IQueryHandler<GetHistoryQuery, IReadOnlyList<HistoryItemDto>>
{
    public async Task<IReadOnlyList<HistoryItemDto>> Handle(GetHistoryQuery query, CancellationToken ct)
    {
        var c = await access.Load(query.Id, OnboardingPermissions.CaseRead, ct);
        var rows = await db.Events.AsNoTracking().Where(e => e.CaseId == c.Id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        var users = await UserNames.Load(directory, rows.Select(r => r.ActorUserId), ct);
        return rows.Select(r => new HistoryItemDto(r.Id, r.Kind, r.ActorUserId,
            r.ActorUserId is { } a && users.TryGetValue(a, out var u) ? u.Name : null, r.At, CaseViews.ParseObject(r.DataJson))).ToList();
    }
}

// ---- Ручне створення ----

public sealed record CreateCaseCommand(
    Guid StaffingUnitId, string FullName, string? PersonalEmail, Guid? ManagerUserId, DateOnly? StartDate) : ICommand<CaseCardDto>;

internal sealed class CreateCaseValidator : AbstractValidator<CreateCaseCommand>
{
    public CreateCaseValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(300).WithMessage("Вкажіть ПІБ новачка (до 300 символів).");
        RuleFor(x => x.PersonalEmail).Must(e => e is null || InputRules.IsEmail(e)).WithMessage("Вкажіть коректний особистий email.");
    }
}

internal sealed class CreateCaseHandler(
    OnboardingDbContext db, IOrgDirectory org, IDataScope scope, ICurrentUser user, IAccessDirectory directory, CaseBuilder builder,
    CaseViews views, ISettings settings, TimeProvider time) : ICommandHandler<CreateCaseCommand, CaseCardDto>
{
    public async Task<CaseCardDto> Handle(CreateCaseCommand command, CancellationToken ct)
    {
        // Ручна справа (найм поза ATS) — лише кадровик; рекрутер працює зі справами з найму.
        if (!user.Has(OnboardingPermissions.PlanEdit)) throw new ForbiddenException();
        var unit = await org.GetStaffingUnit(command.StaffingUnitId, ct);
        var allowed = await scope.DepartmentIds(OnboardingPermissions.CaseWrite, ct);
        if (unit is null || !allowed.Allows(unit.DepartmentId))
            throw new NotFoundException("staffing_unit_not_found", "Штатну одиницю не знайдено.");
        if (command.ManagerUserId is { } manager && (await directory.GetUsers([manager], ct)).Count == 0)
            throw new AppException("user_not_found", "Керівника не знайдено.");
        var today = Kyiv.Today(time);
        if (command.StartDate is { } start) StartDateRules.Ensure(start, today);

        var templateId = await builder.SelectTemplate(unit.PositionId, unit.DepartmentId, ct)
            ?? throw new InvalidOperationException("Немає шаблону адаптації за замовчуванням.");
        var c = OnboardingCase.Create(CaseSources.Manual, null, null, null, command.FullName, command.PersonalEmail, unit.DepartmentId,
            unit.DepartmentName, unit.Id, unit.PositionId, unit.PositionName, command.ManagerUserId, templateId, unit.PositionId is null);
        if (command.StartDate is { } date)
        {
            var days = await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct);
            c.SetSchedule(date, null, null, null, Deadlines.ProbationEnd(date, days));
        }
        db.Cases.Add(c);
        await builder.AddTasks(c, templateId, [], ct);
        await builder.PlanCheckpoints(c, ct);
        CaseLog.Add(db, c.Id, "created", user.UserId, time.GetUtcNow(), new { source = c.Source, templateId });
        await db.SaveChangesAsync(ct);
        return await views.Card(c, ct);
    }
}

internal static class StartDateRules
{
    public const int MaxPastDays = 90;
    public const int MaxFutureDays = 365;

    public static void Ensure(DateOnly start, DateOnly today)
    {
        if (start < today.AddDays(-MaxPastDays) || start > today.AddDays(MaxFutureDays))
            throw new AppException("start_date_out_of_range",
                $"Дата виходу має бути в межах від {MaxPastDays} днів тому до {MaxFutureDays} днів уперед.");
    }
}

// ---- Редагування справи ----

public sealed record UpdateCaseCommand(
    Guid Id, uint Version, DateOnly? StartDate, TimeOnly? FirstDayTime, string? WorkAddress, string? MeetBy, DateOnly? ProbationEndDate,
    Guid? MentorUserId, Guid? ManagerUserId, bool? PaperMode) : ICommand<CaseCardDto>;

internal sealed class UpdateCaseValidator : AbstractValidator<UpdateCaseCommand>
{
    public UpdateCaseValidator()
    {
        RuleFor(x => x.WorkAddress).MaximumLength(500).WithMessage("Адреса не може бути довшою за 500 символів.");
        RuleFor(x => x.MeetBy).MaximumLength(300).WithMessage("Поле «хто зустріне» не може бути довшим за 300 символів.");
    }
}

internal sealed class UpdateCaseHandler(
    OnboardingDbContext db, CaseAccess access, ICurrentUser user, IAccessDirectory directory, CaseBuilder builder, CaseViews views,
    ISettings settings, IFeatureToggles toggles, WelcomeSender welcome, TimeProvider time) : ICommandHandler<UpdateCaseCommand, CaseCardDto>
{
    public async Task<CaseCardDto> Handle(UpdateCaseCommand command, CancellationToken ct)
    {
        var c = await access.Load(command.Id, OnboardingPermissions.CaseWrite, ct);
        c.EnsureActive();
        db.Entry(c).Property<uint>("xmin").OriginalValue = command.Version;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var hr = user.Has(OnboardingPermissions.PlanEdit);

        // Призначення наставника, керівника й режим «папір» — лише кадровик (рекрутер веде дату, адресу й лист).
        if ((command.MentorUserId != c.MentorUserId || command.ManagerUserId != c.ManagerUserId || (command.PaperMode ?? c.PaperMode) != c.PaperMode) && !hr)
            throw new ForbiddenException();
        if (command.StartDate != c.StartDate)
        {
            if (c.Status != CaseStatuses.Preboarding)
                throw new AppException("start_date_locked", "Дату виходу можна змінювати лише до виходу новачка.", 409);
            if (command.StartDate is { } date) StartDateRules.Ensure(date, today);
        }
        var users = new List<Guid>();
        if (command.MentorUserId is { } mentor) users.Add(mentor);
        if (command.ManagerUserId is { } manager) users.Add(manager);
        var known = (await directory.GetUsers(users, ct)).Select(u => u.UserId).ToHashSet();
        if (users.Any(u => !known.Contains(u))) throw new AppException("user_not_found", "Користувача не знайдено.");
        if (command.MentorUserId is { } m && m == c.NewcomerUserId) throw new AppException("mentor_is_newcomer", "Наставник не може бути новачком.");

        var end = command.ProbationEndDate;
        if (command.StartDate is { } start)
        {
            var days = await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct);
            var max = await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct);
            end ??= Deadlines.ProbationEnd(start, days);
            if (end < start || Deadlines.DayNumber(start, end.Value) > max)
                throw new AppException("probation_end_invalid", $"Кінець випробувального терміну має бути в межах {max} днів від дати виходу.");
        }
        else end = null;

        var startChanged = c.SetSchedule(command.StartDate, command.FirstDayTime, command.WorkAddress, command.MeetBy, end);
        if (command.PaperMode is { } paper) c.SetPaperMode(paper);
        var managerChanged = command.ManagerUserId != c.ManagerUserId;
        var mentorChanged = command.MentorUserId != c.MentorUserId;
        c.SetManager(command.ManagerUserId);
        c.SetMentor(command.MentorUserId);
        db.Touch(c);

        var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
        foreach (var task in tasks)
        {
            if (startChanged)
            {
                if (c.StartDate is null) task.ClearDueWithoutStart();
                else task.Recalculate(c);
            }
            if (managerChanged || mentorChanged) task.SyncAssignee(c);
        }
        await builder.PlanCheckpoints(c, ct);
        if (startChanged) CaseLog.Add(db, c.Id, "schedule_changed", user.UserId, now, new { startDate = c.StartDate, endDate = c.ProbationEndDate });
        if (mentorChanged) CaseLog.Add(db, c.Id, "mentor_assigned", user.UserId, now, new { mentorUserId = c.MentorUserId });
        if (managerChanged) CaseLog.Add(db, c.Id, "manager_changed", user.UserId, now, new { managerUserId = c.ManagerUserId });

        // Автонадсилання welcome-листа: лише вперше, коли дані листа повні (подальші зміни — кнопкою).
        if (c.WelcomeVersion == 0 && c.WelcomeDataComplete
            && await toggles.IsEnabled(OnboardingModule.WelcomeAutoSendFeature.Key, ct))
            welcome.Send(c, user.UserId, now, db);
        await db.SaveChangesAsync(ct);
        return await views.Card(c, ct);
    }
}

// ---- Welcome-лист ----

internal sealed class WelcomeSender
{
    /// <summary>Фіксує відправку: версія листа росте лише після зміни його даних; подія йде в outbox тією ж транзакцією.</summary>
    public int Send(OnboardingCase c, Guid? actor, DateTimeOffset now, OnboardingDbContext db)
    {
        c.EnsureActive();
        if (!c.WelcomeDataComplete)
            throw new AppException("welcome_incomplete",
                "Для листа вкажіть дату й час виходу, адресу, «хто зустріне» та особистий email новачка.");
        if (c.WelcomeVersion > 0 && c.WelcomeFingerprint == c.WelcomeContentFingerprint())
            throw new AppException("welcome_already_sent", "Лист із цими даними вже надіслано. Змініть дані, щоб надіслати повторно.", 409);
        var version = c.MarkWelcomeSent(now);
        CaseLog.Add(db, c.Id, "welcome_sent", actor, now, new { version });
        return version;
    }
}

public sealed record SendWelcomeCommand(Guid Id) : ICommand<CaseCardDto>;

internal sealed class SendWelcomeHandler(OnboardingDbContext db, CaseAccess access, ICurrentUser user, WelcomeSender welcome, CaseViews views, TimeProvider time)
    : ICommandHandler<SendWelcomeCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(SendWelcomeCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.Load(command.Id, OnboardingPermissions.CaseWrite, ct);
            welcome.Send(c, user.UserId, time.GetUtcNow(), db);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Шаблон, скасування, прив'язка ----

public sealed record ApplyTemplateCommand(Guid Id, Guid TemplateId) : ICommand<CaseCardDto>;

internal sealed class ApplyTemplateHandler(
    OnboardingDbContext db, CaseAccess access, ICurrentUser user, CaseBuilder builder, CaseViews views, TimeProvider time)
    : ICommandHandler<ApplyTemplateCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(ApplyTemplateCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            if (!user.Has(OnboardingPermissions.PlanEdit)) throw new ForbiddenException();
            var c = await access.Load(command.Id, OnboardingPermissions.CaseWrite, ct);
            if (c.Status != CaseStatuses.Preboarding)
                throw new AppException("case_not_preboarding", "Перезастосувати шаблон можна лише до виходу новачка.", 409);
            var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == command.TemplateId && t.Active, ct)
                ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            // Невиконані задачі з попереднього шаблону замінюються; виконані, «не потрібно» й додані вручну лишаються.
            var replaced = tasks.Where(t => t.ItemId is not null && t.IsUnfinished).ToList();
            db.Tasks.RemoveRange(replaced);
            var kept = tasks.Except(replaced).ToList();
            c.SetTemplate(template.Id);
            db.Touch(c);
            await builder.AddTasks(c, template.Id, kept, ct);
            CaseLog.Add(db, c.Id, "template_applied", user.UserId, time.GetUtcNow(), new { templateId = template.Id });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record CancelCaseCommand(Guid Id, string Reason) : ICommand<CaseCardDto>;

internal sealed class CancelCaseValidator : AbstractValidator<CancelCaseCommand>
{
    public CancelCaseValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000).WithMessage("Вкажіть причину (до 1000 символів).");
}

internal sealed class CancelCaseHandler(OnboardingDbContext db, CaseAccess access, ICurrentUser user, CaseViews views, TimeProvider time)
    : ICommandHandler<CancelCaseCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(CancelCaseCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            if (!user.Has(OnboardingPermissions.PlanEdit)) throw new ForbiddenException();
            var c = await access.Load(command.Id, OnboardingPermissions.CaseWrite, ct);
            var now = time.GetUtcNow();
            c.Cancel(command.Reason, now);
            foreach (var task in await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct)) task.Cancel();
            CaseLog.Add(db, c.Id, "cancelled", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record LinkUserCommand(Guid Id, Guid? UserId) : ICommand<CaseCardDto>;

internal sealed class LinkUserHandler(
    OnboardingDbContext db, CaseAccess access, ICurrentUser user, IAccessDirectory directory, CaseViews views, TimeProvider time)
    : ICommandHandler<LinkUserCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(LinkUserCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            if (!user.Has(OnboardingPermissions.PlanEdit)) throw new ForbiddenException();
            var c = await access.Load(command.Id, OnboardingPermissions.CaseWrite, ct);
            c.EnsureActive();
            var now = time.GetUtcNow();
            if (command.UserId is { } userId)
            {
                if ((await directory.GetUsers([userId], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
                if (userId == c.MentorUserId) throw new AppException("mentor_is_newcomer", "Наставник не може бути новачком.");
                c.LinkUser(userId);
                CaseLog.Add(db, c.Id, "user_linked", user.UserId, now, new { userId, auto = false });
            }
            else
            {
                c.Unlink();
                CaseLog.Add(db, c.Id, "user_unlinked", user.UserId, now);
            }
            db.Touch(c);
            foreach (var task in await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct)) task.SyncAssignee(c);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Джерела для Notifications ----

internal sealed class NewcomerContactDirectory(OnboardingDbContext db) : INewcomerContactDirectory
{
    public async Task<NewcomerContact?> Get(Guid caseId, CancellationToken ct = default) =>
        await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
            .Select(c => new NewcomerContact(c.Id, c.DepartmentId, c.NewcomerName, c.PersonalEmail, c.PositionName, c.DepartmentName,
                c.NewcomerUserId, c.ManagerUserId, c.MentorUserId)).FirstOrDefaultAsync(ct);

    public async Task<NewcomerTaskInfo?> GetTask(Guid taskId, CancellationToken ct = default) =>
        await db.Tasks.AsNoTracking().Where(t => t.Id == taskId)
            .Select(t => new NewcomerTaskInfo(t.Id, t.CaseId, t.Title, t.Category, t.DueDate)).FirstOrDefaultAsync(ct);
}

internal sealed class WelcomeLetterSource(
    OnboardingDbContext db, IAccessDirectory directory, ISettings settings, CaseAccess access) : IWelcomeLetterSource
{
    public async Task<WelcomeLetter?> Get(Guid caseId, CancellationToken ct = default) =>
        await Build(await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.Id == caseId, ct), ct);

    public async Task<WelcomeLetter?> GetVisible(Guid caseId, CancellationToken ct = default)
    {
        var c = await db.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == caseId, ct);
        if (c is null || !await access.CanSee(c, OnboardingPermissions.CaseWrite, ct)) return null;
        return await Build(c, ct);
    }

    private async Task<WelcomeLetter?> Build(OnboardingCase? c, CancellationToken ct)
    {
        if (c is null) return null;
        // Контакт: наставник, а без нього — керівник (ім'я й робочий email з Access).
        var contact = (await directory.GetUsers([c.MentorUserId ?? c.ManagerUserId ?? Guid.Empty], ct)).FirstOrDefault();
        var bring = (await settings.Get(OnboardingSettings.WelcomeBring, OnboardingSettings.DefaultWelcomeBring, ct))
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        return new WelcomeLetter(c.Id, c.WelcomeVersion, c.WelcomeDataComplete, c.NewcomerName, c.PersonalEmail, c.PositionName,
            c.DepartmentName, c.StartDate, c.FirstDayTime?.ToString("HH\\:mm"), c.WorkAddress, c.MeetBy, contact?.Name, contact?.Email, bring);
    }
}
