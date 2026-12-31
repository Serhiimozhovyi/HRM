using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Погодження оферу (TDD offer-approval, PR 2) ----

public static class OfferProcess
{
    public const string SourceModule = "Recruiting";

    /// <summary>Ключ процесу кроку: <c>recruiting.offer.manager</c>, <c>recruiting.offer.salary</c>, <c>recruiting.offer.hrbp</c>.</summary>
    public static string KeyOf(string kind) => $"recruiting.offer.{kind}";

    public static string PermissionOf(string kind) => kind switch
    {
        OfferStepKinds.Manager => RecruitingPermissions.OfferApprove,
        OfferStepKinds.Salary => RecruitingPermissions.OfferApproveSalary,
        OfferStepKinds.Hrbp => RecruitingPermissions.OfferApproveHrbp,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    /// <summary>Екран рішення: окрема сторінка оферу, бо C&amp;B не має права на картку найму (<c>recruiting.candidate.read</c>).</summary>
    public static string Link(Guid applicationId) => $"/recruiting/offers/{applicationId}";
}

/// <summary>Закриття оферу разом із заявкою (відмова, зняття): у транзакції викликача, без SaveChanges.</summary>
internal static class OfferClosing
{
    private static readonly string[] Unfinished = [OfferStatuses.Draft, OfferStatuses.OnApproval];
    private static readonly string[] Open = [.. Unfinished, OfferStatuses.Approved, OfferStatuses.Sent];

    public static Task Cancel(RecruitingDbContext db, IReadOnlyCollection<Guid> applicationIds, DateTimeOffset now, CancellationToken ct) =>
        Cancel(db, applicationIds, Open, now, ct);

    /// <summary>Кандидата прийнято без завершеного погодження: чернетка чи раунд уже нічого не вирішують, а погоджений офер лишається в історії як є.</summary>
    public static Task CancelUnfinished(RecruitingDbContext db, Guid applicationId, DateTimeOffset now, CancellationToken ct) =>
        Cancel(db, [applicationId], Unfinished, now, ct);

    private static async Task Cancel(RecruitingDbContext db, IReadOnlyCollection<Guid> applicationIds, string[] statuses, DateTimeOffset now, CancellationToken ct)
    {
        if (applicationIds.Count == 0) return;
        var offers = await db.Offers.Where(o => applicationIds.Contains(o.ApplicationId) && statuses.Contains(o.Status)).ToListAsync(ct);
        if (offers.Count == 0) return;
        var ids = offers.Select(o => o.Id).ToList();
        var steps = await db.OfferSteps.Where(s => ids.Contains(s.OfferId)).ToListAsync(ct);
        foreach (var offer in offers) offer.Cancel(now, steps.Where(s => s.OfferId == offer.Id));
    }
}

/// <summary>
/// Хто погоджує крок і чи може це зробити поточний користувач. Правила ті самі для вхідних, рішення й сповіщень: крок керівника — лише керівник
/// цієї вакансії; крок C&amp;B — лише з <c>org.salary.read</c> на підрозділ (не бачить суми — не погоджує); той, хто подав, свій офер не вирішує.
/// </summary>
internal sealed class OfferApprovals(
    RecruitingDbContext db, IProcessEngine engine, IAccessDirectory access, IOrgDirectory org, Visibility visibility, IDataScope scope, ICurrentUser user)
{
    /// <summary>Кроки для підрозділу: керівник і C&amp;B завжди; HRBP — за найближчим правилом угору по дереву підрозділів.</summary>
    public async Task<IReadOnlyList<string>> Kinds(Guid departmentId, CancellationToken ct) =>
        (await Rule(departmentId, ct))?.HrbpApproval == true
            ? [OfferStepKinds.Manager, OfferStepKinds.Salary, OfferStepKinds.Hrbp]
            : [OfferStepKinds.Manager, OfferStepKinds.Salary];

    /// <param name="inheritedOnly">Лише правила вищих підрозділів, без власного.</param>
    public async Task<OfferDepartmentRule?> Rule(Guid departmentId, CancellationToken ct, bool inheritedOnly = false)
    {
        // Від кореня до самого підрозділу: чинне правило — останнє знайдене.
        var path = (await org.GetAncestors(departmentId, ct)).ToList();
        if (path.Count == 0) path = [departmentId];
        if (inheritedOnly) path.Remove(departmentId);
        var rules = await db.OfferRules.AsNoTracking().Where(r => path.Contains(r.DepartmentId)).ToListAsync(ct);
        return rules.MaxBy(r => path.IndexOf(r.DepartmentId));
    }

    /// <summary>
    /// Активні користувачі, які можуть вирішити крок, крім того, хто подав. Крок C&amp;B: хто вніс оклад, той його не погоджує, якщо в області є інший
    /// C&amp;B (Q-340); якщо він єдиний, погоджує сам, а історія це показує (<see cref="OfferStepDto.BySalaryAuthor"/>).
    /// </summary>
    public async Task<IReadOnlyList<Guid>> Approvers(string kind, Guid vacancyId, Guid departmentId, Guid? submittedBy, Guid? salarySetBy, CancellationToken ct)
    {
        IEnumerable<Guid> ids = (await access.FindUsersByPermission(OfferProcess.PermissionOf(kind), departmentId, ct)).Select(u => u.UserId);
        if (kind == OfferStepKinds.Manager) ids = ids.Intersect(await Managers(vacancyId, ct));
        if (kind == OfferStepKinds.Salary)
            ids = ids.Intersect((await access.FindUsersByPermission(OrgPermissionCodes.SalaryRead, departmentId, ct)).Select(u => u.UserId));
        // Без перегляду оферу погоджувач отримав би завдання, якого не може відкрити.
        ids = ids.Intersect((await access.FindUsersByPermission(RecruitingPermissions.OfferRead, departmentId, ct)).Select(u => u.UserId));
        var approvers = ids.Where(id => id != submittedBy).Distinct().ToList();
        return kind == OfferStepKinds.Salary && approvers.Count > 1 ? approvers.Where(id => id != salarySetBy).ToList() : approvers;
    }

    /// <summary>Керівники вакансії: автор заявки на підбір і обліковий запис керівника штатної одиниці (як <see cref="Visibility.ManagesVacancy"/>).</summary>
    public async Task<IReadOnlyList<Guid>> Managers(Guid vacancyId, CancellationToken ct)
    {
        var source = await (from v in db.Vacancies.AsNoTracking()
                            join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                            where v.Id == vacancyId
                            select new { r.CreatedBy, r.ManagerPersonId }).FirstOrDefaultAsync(ct);
        var ids = new List<Guid>();
        if (source?.CreatedBy is { } author) ids.Add(author);
        if (source?.ManagerPersonId is { } person && await access.FindUserByEmployee(person, ct) is { } manager) ids.Add(manager);
        return ids.Distinct().ToList();
    }

    /// <summary>Оклад вніс поточний користувач, а в області є інший C&amp;B: погоджує той, інший.</summary>
    public async Task<bool> BlockedAsSalaryAuthor(string kind, Offer offer, Guid vacancyId, CancellationToken ct) =>
        kind == OfferStepKinds.Salary && user.UserId is { } me && offer.SalarySetBy == me
        && (await Approvers(kind, vacancyId, offer.DepartmentId, offer.SubmittedBy, me, ct)).Any(id => id != me);

    public async Task<bool> CanDecide(string kind, JobApplication application, Offer offer, CancellationToken ct) =>
        await HasRight(kind, application, ct) && !await BlockedAsSalaryAuthor(kind, offer, application.VacancyId, ct);

    public async Task<bool> HasRight(string kind, JobApplication application, CancellationToken ct)
    {
        var permission = OfferProcess.PermissionOf(kind);
        if (!user.Has(permission) || !(await scope.DepartmentIds(permission, ct)).Allows(application.DepartmentId)) return false;
        return kind switch
        {
            OfferStepKinds.Manager => await visibility.ManagesVacancy(application, ct),
            OfferStepKinds.Salary => (await SalaryScope.Load(scope, ct)).Allows(application.DepartmentId),
            _ => true
        };
    }

    /// <summary>Запуск кроку в Processes; ідемпотентний за id кроку. Не зберігає <see cref="RecruitingDbContext"/>.</summary>
    public async Task EnsureRun(Offer offer, OfferApprovalStep step, string departmentName, CancellationToken ct)
    {
        if (step.ProcessRunId is not null) return;
        var started = await engine.Start(new ProcessStart(
            OfferProcess.KeyOf(step.Kind), OfferProcess.SourceModule, step.Id, offer.DepartmentId, OfferProcess.PermissionOf(step.Kind),
            offer.SubmittedBy ?? throw new InvalidOperationException("Офер на погодженні без ініціатора."),
            "Погодити офер", $"{offer.PositionName}, {departmentName}"[..Math.Min(500, offer.PositionName.Length + 2 + departmentName.Length)],
            OfferProcess.Link(offer.ApplicationId), null,
            // Лише id і версія: без суми, умов і ПІБ (RFC: payload без ПД).
            new Dictionary<string, string>
            {
                ["offer_id"] = offer.Id.ToString(), ["version"] = offer.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["application_id"] = offer.ApplicationId.ToString()
            }), ct);
        step.Started(started.RunId);
    }

    /// <summary>Закриває запуски скасованих кроків. За кореляцією, а не за збереженим id: запуск міг створитися, а збереження в Recruiting — ні.</summary>
    public async Task CloseRuns(Guid offerId, CancellationToken ct)
    {
        var ids = await db.OfferSteps.AsNoTracking().Where(s => s.OfferId == offerId && s.Status == OfferStepStatuses.Cancelled).Select(s => s.Id).ToListAsync(ct);
        if (ids.Count == 0) return;
        foreach (var run in await engine.FindByCorrelation(OfferProcess.SourceModule, ids, ct)) await engine.Cancel(run.RunId, ct);
    }

    /// <summary>Застосовує рішення до оферу в пам'яті; рядок оферу торкається завжди, щоб паралельні рішення двох кроків серіалізував xmin.</summary>
    public async Task<bool> Apply(Guid stepId, bool approved, Guid? by, DateTimeOffset at, CancellationToken ct)
    {
        var step = await db.OfferSteps.FirstOrDefaultAsync(s => s.Id == stepId, ct);
        if (step is null) return false;
        var offer = await db.Offers.FirstAsync(o => o.Id == step.OfferId, ct);
        var steps = await db.OfferSteps.Where(s => s.OfferId == offer.Id).ToListAsync(ct);
        if (!offer.ApplyDecision(steps, step, approved, by, at)) return false;
        Concurrency.Touch(db, offer);
        return true;
    }
}

public sealed record SubmitOfferCommand(Guid ApplicationId, uint? RowVersion) : ICommand<OfferDto>;

internal sealed class SubmitOfferHandler(RecruitingDbContext db, OfferAccess offers, OfferApprovals approvals, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SubmitOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(SubmitOfferCommand command, CancellationToken ct)
    {
        var application = await offers.Writable(command.ApplicationId, ct);
        OfferAccess.EnsureActive(application);
        OfferAccess.EnsureOfferStage(application);
        var offer = await offers.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        if (command.RowVersion is { } expected) db.Entry(offer).Property<uint>("xmin").OriginalValue = expected;
        var me = user.UserId ?? throw new ForbiddenException();
        var now = time.GetUtcNow();
        var kinds = await approvals.Kinds(application.DepartmentId, ct);
        var steps = offer.Submit(kinds, me, now, KyivCalendar.DateOf(now));
        // Без погоджувача крок завис би назавжди: краще відмовити одразу й сказати, кого бракує.
        foreach (var kind in kinds)
            if ((await approvals.Approvers(kind, application.VacancyId, application.DepartmentId, me, offer.SalarySetBy, ct)).Count == 0)
                throw new AppException("offer_no_approver", $"Немає кому погодити офер: {OfferErrors.NoApprover(kind)}.", 409,
                    new Dictionary<string, object?> { ["step"] = kind });
        db.OfferSteps.AddRange(steps);
        await offers.Save(ct);
        // Запуски Processes створює обробник події offer-submitted (outbox, з повторами), а рішення — ще й сам, якщо подія не дійшла.
        return OfferDto.From(offer, await offers.SalaryVisible(application, ct), offers.RowVersion(offer));
    }
}

public sealed record DecideOfferCommand(Guid ApplicationId, Guid StepId, bool Approve, string? Comment) : ICommand<OfferDto>;

internal sealed class DecideOfferValidator : AbstractValidator<DecideOfferCommand>
{
    public DecideOfferValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
        RuleFor(x => x.Comment).NotEmpty().When(x => !x.Approve).WithMessage("Поясніть, що змінити в умовах.");
    }
}

/// <summary>
/// Рішення за кроком: спершу в Processes (там же <c>self_approval</c> і коментар), потім в офері. Збій між двома збереженнями довершує подія
/// <c>processes.completed</c>. Крок прив'язаний до версії оферу, тож рішення за вже скасованою версією неможливе.
/// </summary>
internal sealed class DecideOfferHandler(
    RecruitingDbContext db, OfferAccess offers, OfferApprovals approvals, IProcessEngine engine, IManualApprovals manual, ICurrentUser user, TimeProvider time)
    : ICommandHandler<DecideOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(DecideOfferCommand command, CancellationToken ct)
    {
        var application = await offers.Readable(command.ApplicationId, ct);
        var offer = await offers.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        var step = await db.OfferSteps.FirstOrDefaultAsync(s => s.Id == command.StepId, ct);
        if (step is null || offer.Status != OfferStatuses.OnApproval || step.OfferId != offer.Id || !step.IsPending)
            throw new AppException("offer_step_closed", "Це погодження вже закрите: оновіть сторінку.", 409);
        if (!await approvals.HasRight(step.Kind, application, ct)) throw new ForbiddenException();
        if (offer.SubmittedBy == user.UserId) throw new AppException("self_approval", "Офер, який ви подали, має погодити інша людина.", 409);
        if (await approvals.BlockedAsSalaryAuthor(step.Kind, offer, application.VacancyId, ct))
            throw new AppException("offer_salary_author", "Оклад внесли ви, тож погодити його має інший C&B цього підрозділу.", 409);
        OfferAccess.EnsureActive(application);
        OfferAccess.EnsureOfferStage(application);

        if (step.ProcessRunId is null)
        {
            var department = await db.Vacancies.Where(v => v.Id == application.VacancyId).Select(v => v.DepartmentName).FirstAsync(ct);
            await approvals.EnsureRun(offer, step, department, ct);
            try { await offers.Save(ct); }
            catch (AppException)
            {
                // Офер скасовано, поки створювався запуск: прибирання за подією вже могло пройти без нього.
                await approvals.CloseRuns(offer.Id, ct);
                throw;
            }
        }
        var run = (await engine.Get([step.ProcessRunId!.Value], ct)).FirstOrDefault();
        if (run is { Status: ProcessRunStatuses.Completed, Outcome: { } done })
        {
            // Рішення вже прийнято, але до оферу не дійшло (збій між збереженнями): довершуємо його, а не приймаємо друге.
            await Apply(step.Id, done == ProcessOutcomes.Approved, run.DecidedByUserId, run.DecidedAt ?? time.GetUtcNow(), ct);
            throw new AppException("offer_step_closed", "Це погодження вже закрите: оновіть сторінку.", 409);
        }
        var result = await manual.Decide(step.ProcessRunId.Value, command.Approve, command.Comment, ct);
        var applied = await Apply(step.Id, command.Approve, user.UserId, result.DecidedAt ?? time.GetUtcNow(), ct);

        db.ChangeTracker.Clear();
        // Не застосовано: або те саме рішення вже довершила подія, або раунд тим часом закрили — тоді «погоджено» було б неправдою.
        if (!applied && !await db.OfferSteps.AnyAsync(s => s.Id == step.Id && s.DecidedBy == user.UserId
                && s.Status == (command.Approve ? OfferStepStatuses.Approved : OfferStepStatuses.Rejected), ct))
            throw new AppException("offer_step_closed", "Це погодження вже закрите: оновіть сторінку.", 409);
        var fresh = await offers.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        return OfferDto.From(fresh, await offers.SalaryVisible(application, ct), offers.RowVersion(fresh));
    }

    private Task<bool> Apply(Guid stepId, bool approve, Guid? by, DateTimeOffset at, CancellationToken ct) =>
        Concurrency.Retry(db, async () =>
        {
            db.ChangeTracker.Clear();
            if (!await approvals.Apply(stepId, approve, by, at, ct)) return false;
            await db.SaveChangesAsync(ct);
            return true;
        });
}

// ---- Правила підрозділу ----

/// <summary>Правила оферу: погодження HRBP — для підрозділу вакансії, <see cref="OfferRequired"/> (Q-303) — лише для цієї вакансії. <see cref="Inherited"/> — діє правило вищого підрозділу (або типове «без HRBP»).</summary>
public sealed record OfferRulesDto(Guid DepartmentId, string DepartmentName, bool HrbpApproval, bool Inherited, bool OfferRequired, bool CanEdit);

public sealed record GetOfferRulesQuery(Guid VacancyId) : IQuery<OfferRulesDto>;

internal sealed class GetOfferRulesHandler(Visibility visibility, OfferApprovals approvals, IDataScope scope) : IQueryHandler<GetOfferRulesQuery, OfferRulesDto>
{
    public async Task<OfferRulesDto> Handle(GetOfferRulesQuery query, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(query.VacancyId, RecruitingPermissions.OfferRead, ct);
        var rule = await approvals.Rule(vacancy.DepartmentId, ct);
        var canEdit = (await scope.DepartmentIds(RecruitingPermissions.RequisitionApprove, ct)).Allows(vacancy.DepartmentId);
        return new OfferRulesDto(vacancy.DepartmentId, vacancy.DepartmentName, rule?.HrbpApproval == true, rule?.DepartmentId != vacancy.DepartmentId, vacancy.OfferRequired, canEdit);
    }
}

/// <summary>Поле без значення не змінюється. HRBP діє на наступні подання: раунди, що вже йдуть, складу кроків не змінюють.</summary>
public sealed record SetOfferRulesCommand(Guid VacancyId, bool? HrbpApproval = null, bool? OfferRequired = null) : ICommand<OfferRulesDto>;

internal sealed class SetOfferRulesHandler(RecruitingDbContext db, Visibility visibility, OfferApprovals approvals) : ICommandHandler<SetOfferRulesCommand, OfferRulesDto>
{
    public async Task<OfferRulesDto> Handle(SetOfferRulesCommand command, CancellationToken ct)
    {
        var vacancy = await visibility.Vacancy(command.VacancyId, RecruitingPermissions.RequisitionApprove, ct);
        var rule = await db.OfferRules.FirstOrDefaultAsync(r => r.DepartmentId == vacancy.DepartmentId, ct);
        if (command.OfferRequired is { } required) vacancy.SetOfferRequired(required);
        // Збігається з успадкованим — власного правила немає: інакше зняте й знову поставлене «ні» мовчки перекривало б пізніше рішення вищого підрозділу.
        var inherited = (await approvals.Rule(vacancy.DepartmentId, ct, inheritedOnly: true))?.HrbpApproval == true;
        var own = rule is not null;
        var hrbp = rule?.HrbpApproval ?? inherited;
        if (command.HrbpApproval is { } value)
        {
            own = value != inherited;
            hrbp = value;
            if (!own) { if (rule is not null) db.OfferRules.Remove(rule); }
            else if (rule is null) db.OfferRules.Add(new OfferDepartmentRule(vacancy.DepartmentId, value));
            else rule.Set(value);
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("concurrent_update", "Правило змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
        return new OfferRulesDto(vacancy.DepartmentId, vacancy.DepartmentName, hrbp, !own, vacancy.OfferRequired, true);
    }
}

// ---- Події ----

/// <summary>Створює запуски кроків у Processes після подання. Скасовані до того кроки пропускає. Один SaveChanges у кінці (inbox).</summary>
internal sealed class OfferSubmittedHandler(RecruitingDbContext db, OfferApprovals approvals) : IIntegrationEventHandler<OfferSubmitted>
{
    public async Task Handle(OfferSubmitted evt, CancellationToken ct)
    {
        var offer = await db.Offers.FirstOrDefaultAsync(o => o.Id == evt.OfferId, ct);
        if (offer is null) return;
        if (offer.Status != OfferStatuses.OnApproval)
        {
            // Повторна доставка після конфлікту зі скасуванням: запуски могли встигнути створитися.
            await approvals.CloseRuns(offer.Id, ct);
            return;
        }
        var department = await (from a in db.Applications join v in db.Vacancies on a.VacancyId equals v.Id where a.Id == offer.ApplicationId select v.DepartmentName).FirstAsync(ct);
        foreach (var step in await db.OfferSteps.Where(s => s.OfferId == offer.Id && s.Status == OfferStepStatuses.Pending).ToListAsync(ct))
            await approvals.EnsureRun(offer, step, department, ct);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Результат запуску (ручний рушій чи BPMS) → крок оферу. Ідемпотентно: вирішений чи скасований крок не змінюється.</summary>
internal sealed class OfferProcessCompletedHandler(RecruitingDbContext db, OfferApprovals approvals) : IIntegrationEventHandler<ProcessCompleted>
{
    public async Task Handle(ProcessCompleted evt, CancellationToken ct)
    {
        if (evt.SourceModule != OfferProcess.SourceModule || evt.Outcome is not (ProcessOutcomes.Approved or ProcessOutcomes.Rejected)) return;
        if (await approvals.Apply(evt.CorrelationId, evt.Outcome == ProcessOutcomes.Approved, evt.DecidedByUserId, evt.CompletedAt, ct))
            await db.SaveChangesAsync(ct);
    }
}

/// <summary>Раунд закрито (повернуто, скасовано): відкриті запуски інших кроків більше нікому не потрібні. <c>Cancel</c> ідемпотентний.</summary>
internal sealed class OfferRunsCleanup(OfferApprovals approvals)
    : IIntegrationEventHandler<OfferDecided>, IIntegrationEventHandler<OfferCancelled>
{
    public Task Handle(OfferDecided evt, CancellationToken ct) => evt.Approved ? Task.CompletedTask : approvals.CloseRuns(evt.OfferId, ct);
    public Task Handle(OfferCancelled evt, CancellationToken ct) => approvals.CloseRuns(evt.OfferId, ct);
}

internal sealed class ApplicationNoticeDirectory(RecruitingDbContext db, OfferApprovals approvals) : IApplicationNoticeDirectory
{
    public async Task<ApplicationNotice?> Get(Guid applicationId, CancellationToken ct = default)
    {
        var row = await (from a in db.Applications.AsNoTracking()
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         where a.Id == applicationId
                         select new { a.VacancyId, a.DepartmentId, a.RecruiterId, a.CreatedBy, v.Title, v.DepartmentName }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        IReadOnlyList<Guid> recruiters = (row.RecruiterId ?? row.CreatedBy) is { } recruiter ? [recruiter] : [];
        return new ApplicationNotice(applicationId, row.DepartmentId, row.Title, row.DepartmentName, recruiters, await approvals.Managers(row.VacancyId, ct));
    }
}

internal sealed class OfferNoticeDirectory(RecruitingDbContext db, OfferApprovals approvals) : IOfferNoticeDirectory
{
    public async Task<OfferNotice?> Get(Guid offerId, CancellationToken ct = default)
    {
        var row = await (from o in db.Offers.AsNoTracking()
                         join a in db.Applications.AsNoTracking() on o.ApplicationId equals a.Id
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         where o.Id == offerId
                         select new { Offer = o, a.VacancyId, a.RecruiterId, v.DepartmentName }).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var approvers = new List<Guid>();
        if (row.Offer.Status == OfferStatuses.OnApproval)
            foreach (var kind in await db.OfferSteps.AsNoTracking().Where(s => s.OfferId == offerId && s.Status == OfferStepStatuses.Pending).Select(s => s.Kind).ToListAsync(ct))
                approvers.AddRange(await approvals.Approvers(kind, row.VacancyId, row.Offer.DepartmentId, row.Offer.SubmittedBy, row.Offer.SalarySetBy, ct));
        var recruiters = new[] { row.Offer.SubmittedBy, row.RecruiterId }.Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        return new OfferNotice(row.Offer.Id, row.Offer.ApplicationId, row.Offer.PositionName, row.DepartmentName, row.Offer.Status,
            approvers.Distinct().ToList(), recruiters, await approvals.Managers(row.VacancyId, ct));
    }
}
