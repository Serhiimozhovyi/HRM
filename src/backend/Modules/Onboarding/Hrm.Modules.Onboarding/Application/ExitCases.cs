using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Спільні операції справ звільнення: пошук, шаблон, перерахунок строків.</summary>
internal static class ExitRulesHelper
{
    public const string AccountModule = "Offboarding";

    public static async Task<Guid> SelectTemplate(OnboardingDbContext db, CaseBuilder builder, Guid? positionId, Guid departmentId, CancellationToken ct) =>
        await builder.SelectTemplate(positionId, departmentId, ct, TemplateProcesses.Offboarding)
            ?? await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Offboarding)
                .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct)
            ?? throw new AppException("template_missing", "Немає шаблону звільнення за замовчуванням.", 409);

    public static void EnsureLastDay(DateOnly lastDay, DateOnly today)
    {
        if (ExitRules.ValidateLastDay(lastDay, today) is { } error) throw new AppException("last_day_out_of_range", error);
    }

    public static async Task Guard(OnboardingDbContext db, IFeatureToggles toggles, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) throw new NotFoundException("not_found", "Не знайдено.");
    }
}

// ---- Довідка ----

public sealed record GetExitReferenceQuery : IQuery<ExitReferenceDto>;

internal sealed class GetExitReferenceHandler(OnboardingDbContext db) : IQueryHandler<GetExitReferenceQuery, ExitReferenceDto>
{
    public async Task<ExitReferenceDto> Handle(GetExitReferenceQuery query, CancellationToken ct) =>
        new(ExitStatuses.Active.Concat([ExitStatuses.Closed, ExitStatuses.Cancelled]).ToList(), ExitReasonCategories.All,
            // Довідник причин — довідкові назви; відповіді працівників тут не віддаються.
            (await db.Reasons.AsNoTracking().Where(r => r.Active).OrderBy(r => r.SortOrder).ThenBy(r => r.Code).ToListAsync(ct))
                .Select(r => new ExitReasonDto(r.Code, r.Category, r.Title)).ToList(),
            ExitLegalBases.All.Select(x => new ExitLegalBasisDto(x.Key, x.Value)).ToList(), ExitPhases.All, Categories.Exit, AssigneeKinds.Exit,
            ExitInterviewModes.All);
}

// ---- Пошук працівника і його трудових відносин ----

public sealed record SearchExitPeopleQuery(string Query) : IQuery<IReadOnlyList<ExitPersonHitDto>>;

/// <summary>
/// Пошук працівника для нової справи: лише особи, у яких є трудові відносини в підрозділах області <c>offboarding.case.manage</c>
/// (чужий підрозділ не розкриває навіть ПІБ). Org — лише через контракт <see cref="IEmployeeDirectory"/>.
/// </summary>
internal sealed class SearchExitPeopleHandler(IEmployeeDirectory employees, IDataScope scope, TimeProvider time) : IQueryHandler<SearchExitPeopleQuery, IReadOnlyList<ExitPersonHitDto>>
{
    private const int Limit = 20;

    public async Task<IReadOnlyList<ExitPersonHitDto>> Handle(SearchExitPeopleQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        if (allowed.Unrestricted)
            return (await employees.Search(query.Query, Limit, ct)).Select(h => new ExitPersonHitDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName)).ToList();
        // Область — у запиті, до ліміту: інакше на поширене прізвище людина з області випадала б за перші збіги по всій компанії.
        var result = (await employees.SearchInDepartments(query.Query, allowed.DepartmentIds, Kyiv.Today(time), Limit, ct))
            .Select(h => new ExitPersonHitDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName)).ToList();
        if (result.Count == Limit) return result;
        // Доповнюємо тими, хто в області лише за сумісництвом або вже завершеними відносинами (основне чинне призначення — не в ній).
        var found = result.Select(r => r.PersonId).ToHashSet();
        foreach (var h in await employees.Search(query.Query, 50, ct))
        {
            if (result.Count == Limit) break;
            if (found.Contains(h.PersonId) || !(await employees.GetEmployments(h.PersonId, ct)).Any(e => allowed.Allows(e.DepartmentId))) continue;
            result.Add(new ExitPersonHitDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName));
        }
        return result;
    }
}

public sealed record ListExitEmploymentsQuery(Guid PersonId) : IQuery<IReadOnlyList<ExitEmploymentDto>>;

internal sealed class ListExitEmploymentsHandler(OnboardingDbContext db, IEmployeeDirectory employees, IDataScope scope)
    : IQueryHandler<ListExitEmploymentsQuery, IReadOnlyList<ExitEmploymentDto>>
{
    public async Task<IReadOnlyList<ExitEmploymentDto>> Handle(ListExitEmploymentsQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        var rows = (await employees.GetEmployments(query.PersonId, ct)).Where(e => allowed.Allows(e.DepartmentId)).ToList();
        var ids = rows.Select(r => r.EmploymentId).ToList();
        var active = (await db.ExitCases.AsNoTracking().Where(c => c.EmploymentId != null && ids.Contains(c.EmploymentId.Value) && (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated))
            .Select(c => c.EmploymentId!.Value).ToListAsync(ct)).ToHashSet();
        return rows.Select(e => new ExitEmploymentDto(e.EmploymentId, e.PersonId, e.DepartmentName, e.PositionName, e.StartDate, e.EndDate, active.Contains(e.EmploymentId))).ToList();
    }
}

// ---- Список ----

public sealed record ListExitCasesQuery(string? Status, Guid? DepartmentId, DateOnly? From, DateOnly? To, bool? Overdue, string? Cursor, int Limit,
    Guid? RequestId = null, string? Q = null) : IQuery<Page<ExitListItemDto>>;

internal sealed class ListExitCasesHandler(OnboardingDbContext db, ExitAccess access, TimeProvider time) : IQueryHandler<ListExitCasesQuery, Page<ExitListItemDto>>
{
    private static readonly string[] NotCounted = [TaskStatuses.Cancelled, TaskStatuses.NotNeeded, TaskStatuses.Rejected];

    public async Task<Page<ExitListItemDto>> Handle(ListExitCasesQuery query, CancellationToken ct)
    {
        var limit = Math.Clamp(query.Limit, 1, 100);
        var today = Kyiv.Today(time);
        var q = (await access.Visible(ct)).AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Status)) q = q.Where(c => c.Status == query.Status);
        if (query.DepartmentId is { } department) q = q.Where(c => c.DepartmentId == department);
        if (NameSearch.Pattern(query.Q) is { } name) q = q.Where(c => EF.Functions.ILike(c.LeaverName, name));
        if (query.From is { } from) q = q.Where(c => c.LastDay >= from);
        if (query.To is { } to) q = q.Where(c => c.LastDay <= to);
        if (query.RequestId is { } request) q = q.Where(c => c.RequestId == request || c.LinkedRequestId == request);
        if (query.Overdue == true) q = q.Where(c => db.ExitTasks.Any(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today));
        if (query.Cursor is not null && Guid.TryParse(query.Cursor, out var after)) q = q.Where(c => c.Id.CompareTo(after) < 0);

        var rows = await q.OrderByDescending(c => c.Id).Take(limit + 1).Select(c => new
        {
            Case = c,
            Done = db.ExitTasks.Count(t => t.CaseId == c.Id && t.Status == TaskStatuses.Done),
            Total = db.ExitTasks.Count(t => t.CaseId == c.Id && !NotCounted.Contains(t.Status)),
            Overdue = db.ExitTasks.Any(t => t.CaseId == c.Id && t.Status == TaskStatuses.Open && t.DueDate < today)
        }).ToListAsync(ct);
        var items = rows.Take(limit).Select(r => new ExitListItemDto(
            r.Case.Id, r.Case.LeaverName, r.Case.PositionName, r.Case.DepartmentId, r.Case.DepartmentName, r.Case.LastDay, r.Case.Status,
            r.Case.ReasonCategory, r.Done, r.Total, r.Overdue, r.Case.ManagerUserId, r.Case.ManagerUserId == null,
            ExitRules.OrgDateDiffers(r.Case.OrgEndDate, r.Case.LastDay), r.Case.Source)).ToList();
        return new Page<ExitListItemDto>(items, rows.Count > limit ? items[^1].Id.ToString() : null);
    }
}

// ---- Картка, історія ----

public sealed record GetExitCaseQuery(Guid Id) : IQuery<ExitCardDto>;

internal sealed class GetExitCaseHandler(ExitAccess access, ExitViews views) : IQueryHandler<GetExitCaseQuery, ExitCardDto>
{
    public async Task<ExitCardDto> Handle(GetExitCaseQuery query, CancellationToken ct) => await views.Card(await access.Load(query.Id, ct), ct);
}

public sealed record GetExitHistoryQuery(Guid Id) : IQuery<IReadOnlyList<HistoryItemDto>>;

internal sealed class GetExitHistoryHandler(OnboardingDbContext db, ExitAccess access, IAccessDirectory directory)
    : IQueryHandler<GetExitHistoryQuery, IReadOnlyList<HistoryItemDto>>
{
    public async Task<IReadOnlyList<HistoryItemDto>> Handle(GetExitHistoryQuery query, CancellationToken ct)
    {
        var c = await access.Load(query.Id, ct);
        var rows = await db.ExitEvents.AsNoTracking().Where(e => e.CaseId == c.Id).OrderBy(e => e.At).ThenBy(e => e.Id).ToListAsync(ct);
        var users = await UserNames.Load(directory, rows.Select(r => r.ActorUserId), ct);
        return rows.Select(r => new HistoryItemDto(r.Id, r.Kind, r.ActorUserId, r.ActorUserId is { } a && users.TryGetValue(a, out var u) ? u.Name : null,
            r.At, CaseViews.ParseObject(r.DataJson))).ToList();
    }
}

// ---- Створення ----

/// <summary><paramref name="LeaverUserId"/> — обліковий запис працівника, якщо його не знайдено за особою Org (Q-33); перевіряється в Access.</summary>
public sealed record CreateExitCaseCommand(
    Guid EmploymentId, DateOnly LastDay, DateOnly? NoticeDate, string? ReasonCategory, Guid? ManagerUserId, Guid? LeaverUserId = null)
    : ICommand<ExitCardDto>;

internal sealed class CreateExitCaseValidator : AbstractValidator<CreateExitCaseCommand>
{
    public CreateExitCaseValidator()
    {
        RuleFor(x => x.ReasonCategory).Must(c => c is null || ExitReasonCategories.All.Contains(c)).WithMessage("Невідома категорія звільнення.");
    }
}

internal sealed class CreateExitCaseHandler(
    OnboardingDbContext db, ExitBuilder exitBuilder, CaseBuilder builder, ExitViews views, IEmployeeDirectory employees,
    IOrgDirectory org, IAccessDirectory directory, IDataScope scope, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
    : ICommandHandler<CreateExitCaseCommand, ExitCardDto>
{
    public async Task<ExitCardDto> Handle(CreateExitCaseCommand command, CancellationToken ct)
    {
        var employment = await employees.GetEmployment(command.EmploymentId, ct);
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        // Чужий підрозділ не відрізняється від неіснуючих трудових відносин.
        if (employment is null || !allowed.Allows(employment.DepartmentId)) throw new NotFoundException("employment_not_found", "Трудові відносини не знайдено.");
        if (await db.ExitCases.AnyAsync(c => c.EmploymentId == employment.EmploymentId && (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated), ct))
            throw new AppException("exit_case_exists", "Для цих трудових відносин уже є активна справа звільнення.", 409);
        var today = Kyiv.Today(time);
        ExitRulesHelper.EnsureLastDay(command.LastDay, today);

        var card = await Build(employment, command, ct);
        return card;
    }

    private async Task<ExitCardDto> Build(EmploymentInfo employment, CreateExitCaseCommand command, CancellationToken ct)
    {
        var info = await employees.GetCard(employment.PersonId, ct);
        var leaverUser = command.LeaverUserId ?? await directory.FindUserByEmployee(employment.PersonId, ct);
        // Власна справа звільнення кадровику «не існує», як і в інших діях (самодії заборонені).
        if (leaverUser is { } self && self == user.UserId) throw new NotFoundException("employment_not_found", "Трудові відносини не знайдено.");
        if (command.LeaverUserId is { } explicitLeaver && (await directory.GetUsers([explicitLeaver], ct)).Count == 0)
            throw new AppException("user_not_found", "Користувача не знайдено.");
        var manager = command.ManagerUserId;
        if (manager is { } given)
        {
            if ((await directory.GetUsers([given], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
        }
        else
        {
            var unit = await org.GetStaffingUnit(employment.StaffingUnitId, ct);
            if (unit?.ManagerPersonId is { } managerPerson && managerPerson != employment.PersonId) manager = await directory.FindUserByEmployee(managerPerson, ct);
        }
        if (manager is not null && manager == leaverUser) manager = null;

        var templateId = await ExitRulesHelper.SelectTemplate(db, builder, employment.PositionId, employment.DepartmentId, ct);
        var now = time.GetUtcNow();
        var c = ExitCase.Create(ExitSources.Manual, null, employment.PersonId, employment.EmploymentId, info?.FullName ?? "—", leaverUser, employment.DepartmentId,
            employment.DepartmentName, employment.PositionId, employment.PositionName, manager, templateId, command.LastDay, command.NoticeDate, command.ReasonCategory);
        db.ExitCases.Add(c);
        await exitBuilder.AddTasks(c, templateId, ct);
        if (await toggles.IsEnabled(OnboardingFeatureKeys.ExitInterview, ct)) c.RaiseInterviewInvited();
        ExitLog.Add(db, c.Id, "created", user.UserId, now, new { source = c.Source, templateId, lastDay = c.LastDay });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new AppException("exit_case_exists", "Для цих трудових відносин уже є активна справа звільнення.", 409);
        }
        return await views.Card(c, ct);
    }
}

/// <summary>Справа звільнення з справи адаптації, завершеної достроково (рішення «terminated_early» з оформленим наказом): останній день — день рішення.</summary>
public sealed record CreateExitFromOnboardingCommand(Guid OnboardingCaseId) : ICommand<ExitCardDto>;

internal sealed class CreateExitFromOnboardingHandler(
    OnboardingDbContext db, ExitBuilder exitBuilder, CaseBuilder builder, ExitViews views, IEmployeeDirectory employees, IDataScope scope,
    IFeatureToggles toggles, ICurrentUser user, TimeProvider time) : ICommandHandler<CreateExitFromOnboardingCommand, ExitCardDto>
{
    public async Task<ExitCardDto> Handle(CreateExitFromOnboardingCommand command, CancellationToken ct)
    {
        // Потрібні обидва повноваження кадровика в підрозділі справи: звільнення й адаптації (ендпоінт перевіряє обидва дозволи).
        var allowed = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        var onboardingAllowed = await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct);
        var source = await db.Cases.FirstOrDefaultAsync(x => x.Id == command.OnboardingCaseId, ct);
        if (source is null || !allowed.Allows(source.DepartmentId) || !onboardingAllowed.Allows(source.DepartmentId)) throw CaseAccess.NotFound();
        if (source.NewcomerUserId is { } newcomer && newcomer == user.UserId) throw CaseAccess.NotFound();

        // Ідемпотентність: справа вже створена (скасовану не враховуємо — після скасування можна завести нову).
        var existing = await db.ExitCases.FirstOrDefaultAsync(x => x.OnboardingCaseId == source.Id && x.Status != ExitStatuses.Cancelled, ct);
        if (existing is not null) return await views.Card(existing, ct);

        var decision = await Decisions.Latest(db, source.Id, ct);
        if (source.Status != CaseStatuses.Terminated || decision is not { Decision: ProbationDecisions.TerminatedEarly })
            throw new AppException("exit_source_not_terminated", "Справу звільнення з адаптації можна створити лише після рішення «завершити достроково».", 409);
        if (!decision.Acknowledged)
            throw new AppException("exit_source_not_acked", "Спершу оформіть наказ за рішенням «завершити достроково».", 409);

        var lastDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(decision.DecidedAt, Kyiv.Zone).DateTime);
        var employment = source.PersonId is { } person
            ? (await employees.GetEmployments(person, ct)).Where(e => e.DepartmentId == source.DepartmentId).OrderByDescending(e => e.StartDate).FirstOrDefault()
            : null;
        var templateId = await ExitRulesHelper.SelectTemplate(db, builder, source.PositionId, source.DepartmentId, ct);
        var now = time.GetUtcNow();
        var c = ExitCase.Create(ExitSources.Probation, source.Id, source.PersonId, employment?.EmploymentId, source.NewcomerName, source.NewcomerUserId,
            source.DepartmentId, source.DepartmentName, source.PositionId, source.PositionName, source.ManagerUserId, templateId, lastDay, null,
            ExitReasonCategories.ProbationFailed);
        db.ExitCases.Add(c);
        await exitBuilder.AddTasks(c, templateId, ct);
        if (await toggles.IsEnabled(OnboardingFeatureKeys.ExitInterview, ct)) c.RaiseInterviewInvited();
        ExitLog.Add(db, c.Id, "created", user.UserId, now, new { source = c.Source, onboardingCaseId = source.Id, templateId, lastDay });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new AppException("exit_case_exists", "Для цієї справи вже є активна справа звільнення.", 409);
        }
        return await views.Card(c, ct);
    }
}

// ---- Правка: останній день, повідомлення, керівник ----

/// <summary><paramref name="LeaverUserId"/>: null — не змінювати; інакше обліковий запис працівника (перевіряється в Access).</summary>
public sealed record UpdateExitCaseCommand(Guid Id, uint Version, DateOnly LastDay, DateOnly? NoticeDate, Guid? ManagerUserId, Guid? LeaverUserId = null)
    : ICommand<ExitCardDto>;

/// <summary>
/// Правка справи. Повернення в роботу після «звільнено» — два збереження: спершу справа (з перевіркою xmin), потім <c>Reactivate</c> в Access і
/// окремим збереженням зняття позначки. Збій після першого збереження лишає справу «в роботі» з позначкою вимкнення, і джоба
/// <c>offboarding-daily</c> довершує повернення; обліковий запис не буває ввімкненим, поки справа каже «вимкнено», лише навпаки й до наступного запуску.
/// </summary>
internal sealed class UpdateExitCaseHandler(
    OnboardingDbContext db, ExitAccess access, ExitViews views, IAccessDirectory directory, IUserAccountLifecycle accounts, ICurrentUser user,
    ISettings settings, TimeProvider time, ILogger<UpdateExitCaseHandler> logger) : ICommandHandler<UpdateExitCaseCommand, ExitCardDto>
{
    public async Task<ExitCardDto> Handle(UpdateExitCaseCommand command, CancellationToken ct)
    {
        var c = await access.LoadForManage(command.Id, ct);
        c.EnsureActive();
        db.Entry(c).Property<uint>("xmin").OriginalValue = command.Version;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        if (command.LastDay != c.LastDay) ExitRulesHelper.EnsureLastDay(command.LastDay, today);
        if (command.ManagerUserId != c.ManagerUserId && command.ManagerUserId is { } manager)
        {
            if ((await directory.GetUsers([manager], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
            if (manager == (command.LeaverUserId ?? c.LeaverUserId)) throw new AppException("manager_is_leaver", "Керівником справи не може бути сам працівник.");
        }
        var leaverChanged = command.LeaverUserId is { } newLeaver && newLeaver != c.LeaverUserId;
        if (leaverChanged)
        {
            var leaver = command.LeaverUserId!.Value;
            if (leaver == access.Me) throw new AppException("leaver_is_self", "Не можна вказати власний обліковий запис працівником, що звільняється.");
            if ((await directory.GetUsers([leaver], ct)).Count == 0) throw new AppException("user_not_found", "Користувача не знайдено.");
            if (leaver == command.ManagerUserId) throw new AppException("manager_is_leaver", "Керівником справи не може бути сам працівник.");
            if (c.AccountDeactivatedAt is not null)
                throw new AppException("exit_account_deactivated", "Обліковий запис цієї справи вже вимкнено: інший обліковий запис вказати не можна.", 409);
        }

        var lastDayChanged = c.SetLastDay(command.LastDay);
        var managerChanged = command.ManagerUserId != c.ManagerUserId;
        c.SetNoticeDate(command.NoticeDate);
        c.SetManager(command.ManagerUserId);
        if (leaverChanged) c.SetLeaverUser(command.LeaverUserId);
        var tasks = await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct);
        if (lastDayChanged)
            foreach (var task in tasks.Where(t => t.IsUnfinished)) task.Recalculate(c);
        if (managerChanged)
            foreach (var task in tasks.Where(t => t.IsUnfinished && t.AssigneeKind == AssigneeKinds.Manager)) task.SyncAssignee(c);
        if (leaverChanged)
            foreach (var task in tasks.Where(t => t.IsUnfinished && t.AssigneeKind == AssigneeKinds.Leaver)) task.SyncAssignee(c);

        // Останній день перенесли на майбутнє після переходу в «звільнено» — справа знову в роботі, а обліковий запис, вимкнений саме цією
        // справою, вмикається назад (чужий вимкнений обліковий запис не чіпаємо).
        var reopened = false;
        if (c.Status == ExitStatuses.Separated)
        {
            var at = await OffboardingSettings.ReadDeactivateAt(settings, ct);
            if (!ExitRules.SeparationDue(c.LastDay, at, now, Kyiv.Zone) && c.Reopen())
            {
                reopened = true;
                ExitLog.Add(db, c.Id, "reopened", user.UserId, now);
            }
        }
        ExitLog.Add(db, c.Id, "updated", user.UserId, now, new { lastDay = c.LastDay, lastDayChanged, managerChanged, leaverChanged });
        await db.SaveChangesAsync(ct);

        if (reopened && c.AccountDeactivatedAt is not null)
        {
            try
            {
                if (c.AccountDeactivatedByCase && c.LeaverUserId is { } leaver)
                    await accounts.Reactivate(leaver, ExitRulesHelper.AccountModule, c.Id.ToString(), ct);
                c.ClearAccountDeactivation();
                ExitLog.Add(db, c.Id, "account_reactivated", user.UserId, now);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Справу вже повернуто в роботу; обліковий запис увімкне (чи зніме позначку) наступний запуск offboarding-daily.
                logger.LogWarning(ex, "Обліковий запис справи {CaseId} не ввімкнено одразу; довершить джоба", c.Id);
                db.ChangeTracker.Clear();
                c = await db.ExitCases.FirstAsync(x => x.Id == c.Id, ct);
            }
        }
        return await views.Card(c, ct);
    }
}

// ---- Причина ----

public sealed record SetExitReasonCommand(Guid Id, string Category, string? Code, string? LegalBasis, string? Comment) : ICommand<ExitCardDto>;

internal sealed class SetExitReasonValidator : AbstractValidator<SetExitReasonCommand>
{
    public SetExitReasonValidator()
    {
        RuleFor(x => x.Category).Must(ExitReasonCategories.All.Contains).WithMessage("Невідома категорія звільнення.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.LegalBasis).Must(b => b is null || ExitLegalBases.All.ContainsKey(b)).WithMessage("Невідома підстава звільнення.");
    }
}

internal sealed class SetExitReasonHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SetExitReasonCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(SetExitReasonCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            c.EnsureActive();
            if (!string.IsNullOrWhiteSpace(command.Code))
            {
                var reason = await db.Reasons.AsNoTracking().FirstOrDefaultAsync(r => r.Code == command.Code && r.Active, ct)
                    ?? throw new AppException("reason_unknown", "Невідома причина звільнення.");
                if (reason.Category != command.Category)
                    throw new AppException("reason_category_mismatch", "Причина не належить до обраної категорії.");
            }
            c.SetReason(command.Category, command.Code, command.LegalBasis, command.Comment);
            // Журнал: лише категорія. Код і коментар — чутливі й до історії не потрапляють.
            var now = time.GetUtcNow();
            ExitLog.Add(db, c.Id, "reason_set", user.UserId, now, new { category = c.ReasonCategory });
            // Наказ уже зареєстровано кадровою подією, а категорії не було: «наказ оформлено» ставиться зараз.
            if (c.ApplyPendingHrEventAck(now)) ExitLog.Add(db, c.Id, "order_acked", null, now, new { hrEventId = c.OrderAckHrEventId });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Підтвердження керівника ----

public sealed record ConfirmExitCommand(Guid Id, string Rehire, string? Comment) : ICommand<ExitCardDto>;

internal sealed class ConfirmExitValidator : AbstractValidator<ConfirmExitCommand>
{
    public ConfirmExitValidator()
    {
        RuleFor(x => x.Rehire).Must(ExitRehire.All.Contains).WithMessage("Повторний найм: yes або no.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

internal sealed class ConfirmExitHandler(
    OnboardingDbContext db, ExitAccess access, ExitViews views, ISettings settings, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ConfirmExitCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(ConfirmExitCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.Load(command.Id, ct);
            if (!await access.CanApprove(c, ct)) throw ExitAccess.NotFound();
            var required = await settings.Get(OffboardingSettings.RehireCommentRequiredOnNo, OffboardingSettings.DefaultRehireCommentRequiredOnNo, ct);
            var now = time.GetUtcNow();
            c.ConfirmByManager(access.Me, command.Rehire, command.Comment, now, required);
            ExitLog.Add(db, c.Id, "manager_confirmed", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Наказ і розрахунок ----

public sealed record AckExitOrderCommand(Guid Id, Guid? FileId) : ICommand<ExitCardDto>;
public sealed record AckExitSettlementCommand(Guid Id, Guid? FileId, DateOnly? SettledOn = null, string? Reference = null) : ICommand<ExitCardDto>;
public sealed record AckExitArchiveCommand(Guid Id, string? Reference) : ICommand<ExitCardDto>;

internal sealed class AckExitSettlementValidator : AbstractValidator<AckExitSettlementCommand>
{
    public AckExitSettlementValidator() =>
        RuleFor(x => x.Reference).MaximumLength(64).WithMessage("Номер відомості — до 64 символів.");
}

internal sealed class AckExitArchiveValidator : AbstractValidator<AckExitArchiveCommand>
{
    public AckExitArchiveValidator() =>
        RuleFor(x => x.Reference).MaximumLength(64).WithMessage("Реквізит передачі — до 64 символів.");
}

internal static class ExitAckFiles
{
    /// <summary>Файл наказу чи розрахунку — лише з пунктів цієї справи (чужий файл не прив'язується).</summary>
    public static async Task Ensure(OnboardingDbContext db, Guid caseId, Guid? fileId, CancellationToken ct)
    {
        if (fileId is { } id && !await db.ExitTasks.AnyAsync(t => t.CaseId == caseId && t.FileId == id, ct))
            throw new AppException("file_not_in_case", "Файл не належить пунктам цієї справи.");
    }
}

internal sealed class AckExitOrderHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AckExitOrderCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(AckExitOrderCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            await ExitAckFiles.Ensure(db, c.Id, command.FileId, ct);
            var now = time.GetUtcNow();
            c.AckOrder(access.Me, now);
            ExitLog.Add(db, c.Id, "order_acked", user.UserId, now, new { fileId = command.FileId });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

internal sealed class AckExitSettlementHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AckExitSettlementCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(AckExitSettlementCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            await ExitAckFiles.Ensure(db, c.Id, command.FileId, ct);
            var now = time.GetUtcNow();
            if (command.SettledOn is { } paid && (paid > Kyiv.Today(time) || paid < c.LastDay.AddDays(-60)))
                throw new AppException("settled_on_out_of_range", "Дата виплати — не пізніше за сьогодні й не раніше ніж за 60 днів до останнього дня.");
            c.AckSettlement(access.Me, now, command.SettledOn, command.Reference);
            // Один крок: відкриті пункти категорії «розрахунок» закриваються цією ж дією.
            foreach (var task in await db.ExitTasks.Where(t => t.CaseId == c.Id && t.Category == Categories.Settlement && t.Status == TaskStatuses.Open).ToListAsync(ct))
                task.Complete(access.Me, now, null);
            ExitLog.Add(db, c.Id, "settlement_acked", user.UserId, now, new { fileId = command.FileId });
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

internal sealed class AckExitArchiveHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AckExitArchiveCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(AckExitArchiveCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            var missing = await db.ExitTasks.Where(CaseControl.ExitDocumentMissing).CountAsync(t => t.CaseId == c.Id, ct);
            var now = time.GetUtcNow();
            c.AckArchive(access.Me, now, command.Reference, missing);
            ExitLog.Add(db, c.Id, "archive_acked", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Закриття, скасування ----

public sealed record CloseExitCaseCommand(Guid Id) : ICommand<ExitCardDto>;

internal sealed class CloseExitCaseHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<CloseExitCaseCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(CloseExitCaseCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            if (c.Status != ExitStatuses.Separated)
                throw new AppException("exit_not_separated", "Закрити можна справу після останнього дня (статус «звільнено»).", 409);
            var open = await db.ExitTasks.CountAsync(t => t.CaseId == c.Id && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval), ct);
            if (open > 0) throw new AppException("exit_tasks_open", $"Лишилося незакритих пунктів обхідного листа: {open}.", 409);
            // Q-326: паперові оригінали спершу мають потрапити в особову справу; без них передача в архів закриттю не заважає.
            if (c.ArchiveAckAt is null && await db.ExitTasks.AnyAsync(t => t.CaseId == c.Id && t.PaperOriginal, ct))
                throw new AppException("exit_archive_missing", "У справі є паперові оригінали. Спершу позначте, що документи передано в особову справу.", 409);
            var now = time.GetUtcNow();
            c.Close(now);
            ExitLog.Add(db, c.Id, "closed", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

public sealed record CancelExitCaseCommand(Guid Id, string Reason) : ICommand<ExitCardDto>;

internal sealed class CancelExitCaseValidator : AbstractValidator<CancelExitCaseCommand>
{
    public CancelExitCaseValidator() =>
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000).WithMessage("Вкажіть причину скасування (до 1000 символів).");
}

internal sealed class CancelExitCaseHandler(OnboardingDbContext db, ExitAccess access, ExitViews views, ICurrentUser user, TimeProvider time)
    : ICommandHandler<CancelExitCaseCommand, ExitCardDto>
{
    public Task<ExitCardDto> Handle(CancelExitCaseCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.LoadForManage(command.Id, ct);
            var now = time.GetUtcNow();
            c.Cancel(command.Reason, now);
            foreach (var task in await db.ExitTasks.Where(t => t.CaseId == c.Id).ToListAsync(ct)) task.Cancel();
            ExitLog.Add(db, c.Id, "cancelled", user.UserId, now);
            await db.SaveChangesAsync(ct);
            return await views.Card(c, ct);
        });
}

// ---- Додати пункт ----

public sealed record AddExitTaskCommand(
    Guid CaseId, string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole, int? OffsetDays,
    DateOnly? DueDate, bool RequiresApproval) : ICommand<TaskDto>;

internal sealed class AddExitTaskValidator : AbstractValidator<AddExitTaskCommand>
{
    public AddExitTaskValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(300).WithMessage("Вкажіть назву пункту (до 300 символів).");
        RuleFor(x => x.Description).MaximumLength(2000).WithMessage("Опис не може бути довшим за 2000 символів.");
        RuleFor(x => x.AssigneeKind).Must(AssigneeKinds.Exit.Contains).WithMessage("Виконавець: роль, керівник або працівник, що звільняється.");
        RuleFor(x => x.AssigneeRole).Must((x, r) => x.AssigneeKind != AssigneeKinds.Role ? r is null : r is not null && ExecutorRoles.All.Contains(r))
            .WithMessage("Для виконавця-ролі вкажіть роль; для інших типів роль не вказується.");
        RuleFor(x => x.Phase).Must(ExitPhases.All.Contains).WithMessage("Невідома фаза.");
        RuleFor(x => x.Category).Must(Categories.Exit.Contains).WithMessage("Невідома категорія.");
        RuleFor(x => x.OffsetDays).InclusiveBetween(-60, 60).When(x => x.OffsetDays is not null).WithMessage("Строк від останнього дня — від −60 до 60 днів.");
    }
}

internal sealed class AddExitTaskHandler(OnboardingDbContext db, ExitAccess access, TaskMapper mapper, ICurrentUser user, TimeProvider time)
    : ICommandHandler<AddExitTaskCommand, TaskDto>
{
    public Task<TaskDto> Handle(AddExitTaskCommand command, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            var c = await access.Load(command.CaseId, ct);
            if (!await access.CanEditPlan(c, ct)) throw ExitAccess.NotFound();
            c.EnsureActive();
            var today = Kyiv.Today(time);
            if (command.DueDate is { } due && (due < today.AddDays(-30) || due > today.AddDays(730)))
                throw new AppException("due_out_of_range", "Строк має бути в межах від 30 днів тому до 2 років уперед.");
            var order = (await db.ExitTasks.Where(t => t.CaseId == c.Id).Select(t => (int?)t.SortOrder).MaxAsync(ct) ?? 0) + 1;
            var task = ExitTask.Create(c, null, command.Phase, command.Category, command.Title, command.Description, command.AssigneeKind,
                command.AssigneeRole, command.DueDate is null ? command.OffsetDays : null, command.DueDate, command.DueDate is not null,
                command.RequiresApproval, order, null, today);
            db.ExitTasks.Add(task);
            ExitLog.Add(db, c.Id, "task_added", user.UserId, time.GetUtcNow(), new { taskId = task.Id, category = task.Category });
            await db.SaveChangesAsync(ct);
            return await mapper.One(task, ct);
        });
}

// ---- «Мій вихід» ----

public sealed record GetMyExitQuery : IQuery<MyExitDto>;

internal sealed class GetMyExitHandler(OnboardingDbContext db, ExitViews views, IAccessDirectory directory, ICurrentUser user, TimeProvider time)
    : IQueryHandler<GetMyExitQuery, MyExitDto>
{
    public async Task<MyExitDto> Handle(GetMyExitQuery query, CancellationToken ct)
    {
        var me = user.UserId ?? throw new ForbiddenException();
        var c = await db.ExitCases.AsNoTracking().Where(x => x.LeaverUserId == me && (x.Status == ExitStatuses.InProgress || x.Status == ExitStatuses.Separated))
            .OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("exit_case_not_found", "Справи звільнення немає.");
        var today = Kyiv.Today(time);
        // Лише власні пункти працівника; чужі пункти (ІТ, кадровик) і причина йому не показуються.
        var tasks = await db.ExitTasks.AsNoTracking().Where(t => t.CaseId == c.Id && t.AssigneeUserId == me).OrderBy(t => t.SortOrder).ToListAsync(ct);
        var users = await UserNames.Load(directory, tasks.SelectMany(t => new[] { t.AssigneeUserId, t.DoneBy }), ct);
        var interviews = (await views.InterviewStatuses(c.Id, ct)).Where(i => i.FormCode == ExitFormCodes.Leaver).ToList();
        var open = c.Status == ExitStatuses.InProgress;
        return new MyExitDto(c.Id, c.LastDay, c.Status, c.PositionName, c.DepartmentName, tasks.Select(t => CaseViews.ToDto(t, today, users)).ToList(), interviews,
            open && !interviews.Any(i => i.Submitted),
            // Довідник причин для питання анкети «головна причина»: працівник не має права на /reference.
            (await db.Reasons.AsNoTracking().Where(r => r.Active).OrderBy(r => r.SortOrder).ThenBy(r => r.Code).ToListAsync(ct))
                .Select(r => new ExitReasonDto(r.Code, r.Category, r.Title)).ToList());
    }
}
