using System.Net.Mail;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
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
    IOrgDirectory org, IFutureEmployeeLookup futureEmployees, IAcceptedOfferDirectory offers, CaseBuilder builder, ISettings settings, TimeProvider time)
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
            ?? await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Onboarding).Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (templateId is null) throw new InvalidOperationException("Немає шаблону адаптації за замовчуванням.");

        var c = OnboardingCase.Create(CaseSources.Recruiting, application.ApplicationId, application.CandidateId, personId,
            contact?.FullName ?? "—", contact?.Email, departmentId, unit?.DepartmentName ?? application.DepartmentName, unit?.Id,
            unit?.PositionId, unit?.PositionName ?? application.VacancyTitle, evt.ManagerUserId, templateId.Value, !positionKnown);
        // Керівника визначає Recruiting: керівник штатної одиниці (якщо його особу прив'язано до облікового запису), інакше автор заявки на
        // підбір. Без нього справа без керівника («призначте керівника», погодження — кадровику): рекрутер, що створив заявку кандидата, ним не стає.
        await ApplyOffer(c, ct);
        db.Cases.Add(c);
        await builder.AddTasks(c, templateId.Value, [], ct);
        await builder.PlanCheckpoints(c, ct);
        CaseLog.Add(db, c.Id, "created", null, time.GetUtcNow(),
            new { source = c.Source, applicationId = c.ApplicationId, templateId, managerMissing = c.ManagerMissing });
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

    /// <summary>
    /// Дата виходу й випробувальний строк — з прийнятого оферу (БВ-1), щоб кадровик не вносив їх удруге. Дату поза допустимими межами
    /// не переносимо: її вкаже кадровик. Строк 0 міс. — випробування немає, тож і кінця немає; не вказано — типовий із налаштувань.
    /// </summary>
    private async Task ApplyOffer(OnboardingCase c, CancellationToken ct)
    {
        var terms = await offers.Get(c.ApplicationId!.Value, ct);
        if (terms?.StartDate is not { } start || !StartDateRules.InRange(start, Kyiv.Today(time))) return;
        c.SetSchedule(start, null, null, null);
        var days = await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct);
        var max = await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct);
        c.SetProbationEnd(Deadlines.ProbationEnd(start, terms.ProbationMonths, days, max));
    }
}

// ---- Список ----

public sealed record ListCasesQuery(string? Status, Guid? DepartmentId, DateOnly? StartFrom, DateOnly? StartTo, bool? Overdue, string? Cursor, int Limit,
    Guid? ApplicationId = null, string? Q = null) : IQuery<Page<CaseListItemDto>>;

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
        if (NameSearch.Pattern(query.Q) is { } name) q = q.Where(c => EF.Functions.ILike(c.NewcomerName, name));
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
            r.Case.Status, r.Done, r.Total, r.Overdue, r.Case.PositionCheck, r.Case.Source, r.Case.ManagerUserId, r.Case.ManagerUserId == null)).ToList();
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

internal sealed class GetHistoryHandler(OnboardingDbContext db, CaseAccess access, IAccessDirectory directory, IAccessLog log)
    : IQueryHandler<GetHistoryQuery, IReadOnlyList<HistoryItemDto>>
{
    private static readonly string[] DecisionKinds = ["decision", "decision_ack", "decision_reset"];

    public async Task<IReadOnlyList<HistoryItemDto>> Handle(GetHistoryQuery query, CancellationToken ct)
    {
        var c = await access.Load(query.Id, OnboardingPermissions.CaseRead, ct);
        var rows = await db.Events.AsNoTracking().Where(e => e.CaseId == c.Id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        var users = await UserNames.Load(directory, rows.Select(r => r.ActorUserId), ct);
        // Зміст рішення по ВТ (пройшов / продовжено / достроково) — оцінка працівника: лише тим, хто бачить відгуки, і з
        // записом у журнал доступу; іншим — лише факт «рішення ухвалено».
        var feedback = await access.CanSeeFeedback(c, ct);
        if (feedback && rows.Any(r => DecisionKinds.Contains(r.Kind))) await log.Record("onboarding_case", c.Id, AccessActions.FeedbackRead, ct);
        // Причина виключення з автоматизації — вільний текст: лише кадровику й керівнику справи, з власної таблиці (момент той самий, що й у події).
        var reasons = rows.Any(r => r.Kind == CaseEventKinds.AutomationExcluded) && (access.IsManager(c) || await access.CanManage(c, ct))
            ? (await db.AutomationExclusions.AsNoTracking().Where(x => x.CaseId == c.Id).ToListAsync(ct)).ToDictionary(x => x.ExcludedAt, x => x.Reason) : [];
        return rows.Select(r => new HistoryItemDto(r.Id, r.Kind, r.ActorUserId,
            r.ActorUserId is { } a && users.TryGetValue(a, out var u) ? u.Name : null, r.At,
            DecisionKinds.Contains(r.Kind) && !feedback ? CaseViews.ParseObject("{}")
                : r.Kind == CaseEventKinds.AutomationExcluded && reasons.GetValueOrDefault(r.At) is { } reason
                    ? System.Text.Json.JsonSerializer.SerializeToElement(new { reason })
                    : CaseViews.ParseObject(r.DataJson))).ToList();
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
        // Ручна справа (найм поза ATS) — лише кадровик (onboarding.case.manage і його область); рекрутер працює зі справами з найму.
        if (!user.Has(OnboardingPermissions.CaseManage)) throw new ForbiddenException();
        var unit = await org.GetStaffingUnit(command.StaffingUnitId, ct);
        var allowed = await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct);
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
            c.SetSchedule(date, null, null, null);
            c.SetProbationEnd(Deadlines.ProbationEnd(date, days));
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

    public static bool InRange(DateOnly start, DateOnly today) => start >= today.AddDays(-MaxPastDays) && start <= today.AddDays(MaxFutureDays);

    public static void Ensure(DateOnly start, DateOnly today)
    {
        if (!InRange(start, today))
            throw new AppException("start_date_out_of_range",
                $"Дата виходу має бути в межах від {MaxPastDays} днів тому до {MaxFutureDays} днів уперед.");
    }
}

// ---- Редагування справи ----

public sealed record UpdateCaseCommand(
    Guid Id, uint Version, DateOnly? StartDate, TimeOnly? FirstDayTime, string? WorkAddress, string? MeetBy, DateOnly? ProbationEndDate,
    Guid? MentorUserId, Guid? ManagerUserId, bool? PaperMode, string? PersonalEmail = null) : ICommand<CaseCardDto>;

internal sealed class UpdateCaseValidator : AbstractValidator<UpdateCaseCommand>
{
    public UpdateCaseValidator()
    {
        RuleFor(x => x.WorkAddress).MaximumLength(500).WithMessage("Адреса не може бути довшою за 500 символів.");
        RuleFor(x => x.MeetBy).MaximumLength(300).WithMessage("Поле «хто зустріне» не може бути довшим за 300 символів.");
        RuleFor(x => x.PersonalEmail).Must(e => e is null || InputRules.IsEmail(e)).WithMessage("Вкажіть коректний особистий email.");
    }
}

/// <summary>
/// Редагування справи. Рекрутер і кадровик (<c>onboarding.case.write</c>) ведуть дату, час, адресу й «хто зустріне»; лише кадровик
/// (<c>onboarding.case.manage</c>) — наставника, керівника, паперовий режим, особистий email і кінець ВТ (до виходу; після — лише
/// рішенням по ВТ). Поле, не передане (null), лишає збережене значення для кінця ВТ, особистого email і паперового режиму;
/// наставник і керівник передаються завжди (null — зняти). Точки перепланування — лише коли змінилася дата виходу.
/// </summary>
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
        var hr = await access.CanManage(c, ct);

        var mentorChanged = command.MentorUserId != c.MentorUserId;
        var managerChanged = command.ManagerUserId != c.ManagerUserId;
        var paperChanged = command.PaperMode is { } paperMode && paperMode != c.PaperMode;
        var email = string.IsNullOrWhiteSpace(command.PersonalEmail) ? null : command.PersonalEmail.Trim();
        var emailChanged = email is not null && email != c.PersonalEmail;
        var endChanged = command.ProbationEndDate is { } givenEnd && givenEnd != c.ProbationEndDate;
        var startChanged = command.StartDate != c.StartDate;

        if ((mentorChanged || managerChanged || paperChanged || emailChanged) && !hr) throw new ForbiddenException();
        if (startChanged)
        {
            if (c.Status != CaseStatuses.Preboarding)
                throw new AppException("start_date_locked", "Дату виходу можна змінювати лише до виходу новачка.", 409);
            if (command.StartDate is { } date) StartDateRules.Ensure(date, today);
        }
        if (endChanged)
        {
            if (c.Status != CaseStatuses.Preboarding)
                throw new AppException("probation_end_locked",
                    "Після виходу новачка кінець випробувального терміну змінюється лише рішенням керівника (продовження).", 409);
            if (!hr) throw new ForbiddenException();
        }

        var users = new List<Guid>();
        if (mentorChanged && command.MentorUserId is { } mentor) users.Add(mentor);
        if (managerChanged && command.ManagerUserId is { } manager) users.Add(manager);
        var known = (await directory.GetUsers(users, ct)).Select(u => u.UserId).ToHashSet();
        if (users.Any(u => !known.Contains(u))) throw new AppException("user_not_found", "Користувача не знайдено.");
        if (command.MentorUserId is { } m && m == c.NewcomerUserId) throw new AppException("mentor_is_newcomer", "Наставник не може бути новачком.");
        if (command.ManagerUserId is { } mg && mg == c.NewcomerUserId) throw new AppException("manager_is_newcomer", "Керівник не може бути новачком своєї справи.");

        // Кінець ВТ: нова дата виходу — за замовчуванням від неї; явна дата кадровика — лише до виходу; інакше — збережений.
        var end = c.ProbationEndDate;
        if (startChanged)
        {
            var days = await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct);
            end = command.StartDate is { } newStart ? Deadlines.ProbationEnd(newStart, days) : null;
        }
        if (endChanged) end = command.ProbationEndDate;
        if (command.StartDate is not { } start) end = null;
        else if ((startChanged || endChanged) && end is { } e)
        {
            var max = await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct);
            if (e < start || Deadlines.DayNumber(start, e) > max)
                throw new AppException("probation_end_invalid", $"Кінець випробувального терміну має бути в межах {max} днів від дати виходу.");
        }

        c.SetSchedule(command.StartDate, command.FirstDayTime, command.WorkAddress, command.MeetBy);
        c.SetProbationEnd(end);
        if (paperChanged) c.SetPaperMode(command.PaperMode!.Value);
        if (emailChanged) c.SetPersonalEmail(email!);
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
            // Новий керівник має отримати запити на погодження, що вже чекають.
            if (managerChanged) task.ReannounceApproval(c);
        }
        // Точки плануються від дати виходу лише до виходу: інакше збережене продовження (перенесена підсумкова точка) лишається.
        if (startChanged) await builder.PlanCheckpoints(c, ct);
        if (startChanged || endChanged) CaseLog.Add(db, c.Id, "schedule_changed", user.UserId, now, new { startDate = c.StartDate, endDate = c.ProbationEndDate });
        if (mentorChanged) CaseLog.Add(db, c.Id, "mentor_assigned", user.UserId, now, new { mentorUserId = c.MentorUserId });
        if (managerChanged) CaseLog.Add(db, c.Id, "manager_changed", user.UserId, now, new { managerUserId = c.ManagerUserId });
        if (paperChanged) CaseLog.Add(db, c.Id, "paper_mode", user.UserId, now, new { paperMode = c.PaperMode });
        if (emailChanged) CaseLog.Add(db, c.Id, "personal_email_changed", user.UserId, now);

        // Автонадсилання welcome-листа: лише вперше, коли дані листа повні (подальші зміни — кнопкою).
        if (c.WelcomeVersion == 0 && c.WelcomeDataComplete
            && await toggles.IsEnabled(OnboardingModule.WelcomeAutoSendFeature.Key, ct))
            welcome.Send(c, user.UserId, now, db);
        await db.SaveChangesAsync(ct);
        return await views.Card(c, ct);
    }
}

/// <summary>
/// Наставник справи: кадровик або керівник своєї справи (у шаблоні за замовчуванням є задача керівника «Призначити наставника»).
/// Окремий вузький ендпоінт, бо керівник не має <c>onboarding.case.write</c> і не змінює інших полів справи.
/// </summary>
public sealed record AssignMentorCommand(Guid Id, Guid? MentorUserId) : ICommand<CaseCardDto>;

internal sealed class AssignMentorHandler(
    OnboardingDbContext db, CaseAccess access, ICurrentUser user, IAccessDirectory directory, CaseViews views, TimeProvider time)
    : ICommandHandler<AssignMentorCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(AssignMentorCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForPlanEdit(command.Id, ct);
            c.EnsureActive();
            if (command.MentorUserId == c.MentorUserId) return await views.Card(c, ct);
            if (command.MentorUserId is { } mentor)
            {
                if ((await directory.GetUsers([mentor], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
                if (mentor == c.NewcomerUserId) throw new AppException("mentor_is_newcomer", "Наставник не може бути новачком.");
            }
            c.SetMentor(command.MentorUserId);
            db.Touch(c);
            foreach (var task in await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct)) task.SyncAssignee(c);
            CaseLog.Add(db, c.Id, "mentor_assigned", user.UserId, time.GetUtcNow(), new { mentorUserId = c.MentorUserId });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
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
            var c = await access.LoadForManage(command.Id, ct);
            if (c.Status != CaseStatuses.Preboarding)
                throw new AppException("case_not_preboarding", "Перезастосувати шаблон можна лише до виходу новачка.", 409);
            var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == command.TemplateId && t.Active && t.Process == TemplateProcesses.Onboarding, ct)
                ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            // Невиконані задачі з попереднього шаблону замінюються; виконані, «не потрібно» й додані вручну лишаються. Задача з
            // вкладенням не видаляється, а скасовується: файл лишається прив'язаним (його бачать і видаляє ретенція).
            var replaced = tasks.Where(t => t.ItemId is not null && t.IsUnfinished).ToList();
            foreach (var task in replaced)
                if (task.FileId is null) db.Tasks.Remove(task);
                else task.Cancel();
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
            var c = await access.LoadForManage(command.Id, ct);
            var now = time.GetUtcNow();
            c.Cancel(command.Reason, now);
            foreach (var task in await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct)) task.Cancel();
            CaseLog.Add(db, c.Id, "cancelled", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record LinkUserCommand(Guid Id, Guid? UserId) : ICommand<CaseCardDto>;

/// <summary>
/// Ручна прив'язка облікового запису новачка кадровиком. Не можна прив'язати керівника чи наставника справи, того, хто видав
/// робочу пошту (закрив задачу «обліковий запис»), себе, а також користувача, вже прив'язаного до іншої активної справи.
/// </summary>
internal sealed class LinkUserHandler(
    OnboardingDbContext db, CaseAccess access, ICurrentUser user, IAccessDirectory directory, CaseViews views, TimeProvider time)
    : ICommandHandler<LinkUserCommand, CaseCardDto>
{
    public Task<CaseCardDto> Handle(LinkUserCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            c.EnsureActive();
            var now = time.GetUtcNow();
            var tasks = await db.Tasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
            if (command.UserId is { } userId)
            {
                if ((await directory.GetUsers([userId], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
                var issuer = NewcomerLinkRules.AccountIssuer(tasks);
                NewcomerLinkRules.EnsureNotParticipant(c, userId, issuer);
                if (userId == access.Me) throw new AppException("link_self", "Власний обліковий запис до справи новачка не прив'язується.");
                if (await db.Cases.AnyAsync(x => x.Id != c.Id && x.NewcomerUserId == userId
                        && (x.Status == CaseStatuses.Preboarding || x.Status == CaseStatuses.Probation || x.Status == CaseStatuses.Extended), ct))
                    throw new AppException("user_linked_elsewhere", "Цей обліковий запис уже прив'язано до іншої активної справи новачка.", 409);
                c.LinkUser(userId);
                CaseLog.Add(db, c.Id, "user_linked", user.UserId, now, new { userId, auto = false, accountIssuedBy = issuer });
            }
            else
            {
                c.Unlink();
                CaseLog.Add(db, c.Id, "user_unlinked", user.UserId, now);
            }
            db.Touch(c);
            foreach (var task in tasks) task.SyncAssignee(c);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

/// <summary>Спільні правила прив'язки (ручної й автоматичної).</summary>
internal static class NewcomerLinkRules
{
    /// <summary>Хто видав робочу пошту: виконавець закритої задачі «обліковий запис».</summary>
    public static Guid? AccountIssuer(IEnumerable<CaseTask> tasks) =>
        tasks.Where(t => t.Category == Categories.Account && t.Status == TaskStatuses.Done).OrderByDescending(t => t.DoneAt).Select(t => t.DoneBy).FirstOrDefault();

    public static bool IsParticipant(OnboardingCase c, Guid userId, Guid? issuer) =>
        userId == c.ManagerUserId || userId == c.MentorUserId || userId == issuer;

    public static void EnsureNotParticipant(OnboardingCase c, Guid userId, Guid? issuer)
    {
        if (userId == c.ManagerUserId) throw new AppException("manager_is_newcomer", "Керівник справи не може бути її новачком.");
        if (userId == c.MentorUserId) throw new AppException("mentor_is_newcomer", "Наставник не може бути новачком.");
        if (userId == issuer) throw new AppException("link_is_account_issuer", "Обліковий запис того, хто видав робочу пошту, не може бути обліковим записом новачка.");
    }
}

// ---- Джерела для Notifications ----

internal sealed class NewcomerSource(OnboardingDbContext db) : INewcomerSource
{
    public Task<bool> HasActiveCase(string email, CancellationToken ct = default)
    {
        var norm = OnboardingCase.NormalizeEmail(email);
        return db.Cases.AsNoTracking().AnyAsync(c => c.WorkEmailNorm == norm
            && (c.Status == CaseStatuses.Preboarding || c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended), ct);
    }
}

internal sealed class NewcomerContactDirectory(OnboardingDbContext db, IFeatureToggles toggles) : INewcomerContactDirectory
{
    public async Task<NewcomerContact?> Get(Guid caseId, CancellationToken ct = default)
    {
        var exclusions = await AutomationExclusions.Enabled(toggles, ct);
        return await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
            .Select(c => new NewcomerContact(c.Id, c.DepartmentId, c.NewcomerName, c.PersonalEmail, c.PositionName, c.DepartmentName,
                c.NewcomerUserId, c.ManagerUserId, c.MentorUserId,
                exclusions && db.AutomationExclusions.Any(x => x.CaseId == c.Id && x.ResumedAt == null)) { PersonId = c.PersonId }).FirstOrDefaultAsync(ct);
    }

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
            c.DepartmentName, c.StartDate, c.FirstDayTime?.ToString("HH\\:mm"), c.WorkAddress, c.MeetBy, contact?.Name, contact?.Email, bring, c.IsActive);
    }
}
