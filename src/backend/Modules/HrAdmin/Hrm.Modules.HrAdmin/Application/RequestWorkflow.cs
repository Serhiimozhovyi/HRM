using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Працівник (або лише підрозділ) запиту: знімок з Org на момент створення чи надсилання.</summary>
internal sealed record RequestSubject(
    Guid? PersonId, Guid? EmploymentId, string FullName, string PositionName, Guid DepartmentId, string DepartmentName);

/// <summary>Доступність виду: тогл виду (<c>hr-requests.pay</c>, <c>hr-requests.dismissal</c>), для звільнення ще й <c>offboarding</c>.</summary>
internal sealed class RequestAvailability(IFeatureToggles toggles)
{
    public async Task<bool> IsAvailable(RequestType type, CancellationToken ct)
    {
        if (!type.Active) return false;
        if (type.FeatureKey is { } key && !await toggles.IsEnabled(key, ct)) return false;
        // Звільнення без процесу звільнення в Onboarding нікуди не веде: вид недоступний, поки offboarding вимкнено.
        if (type.Fulfilment == RequestFulfilment.Offboarding && !await OffboardingOn(ct)) return false;
        return true;
    }

    /// <summary>Процес звільнення в Onboarding увімкнено (тогли <c>onboarding</c> і <c>offboarding</c>; HR Admin знає лише ключі).</summary>
    /// <summary>Передача навчання в Development увімкнена (тогли <c>development</c> і <c>development.hr-requests</c>; HR Admin знає лише ключі).</summary>
    public async Task<bool> DevelopmentOn(CancellationToken ct) => await toggles.IsEnabled("development", ct) && await toggles.IsEnabled("development.hr-requests", ct);

    /// <summary>Погоджені переведення й зміни окладу йдуть у кадрові події (тогли <c>hr-events</c> і <c>hr-events.requests</c>).</summary>
    public async Task<bool> HrEventsOn(CancellationToken ct) =>
        await toggles.IsEnabled(HrEventFeatureKeys.Module, ct) && await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct);

    /// <summary>Перевірка нового окладу C&amp;B перед погодженням переведення (БВ-2). Вимкнено — рішення не чекає на C&amp;B.</summary>
    public Task<bool> PayReviewOn(CancellationToken ct) => toggles.IsEnabled(HrAdminFeatureKeys.PayReview, ct);

    public async Task<bool> OffboardingOn(CancellationToken ct) => await toggles.IsEnabled("onboarding", ct) && await toggles.IsEnabled("offboarding", ct);

    public async Task Ensure(RequestType type, CancellationToken ct)
    {
        if (!await IsAvailable(type, ct)) throw new AppException("type_unavailable", "Цей вид запиту зараз недоступний.");
    }
}

/// <summary>Працівник і підрозділ запиту з Org з перевіркою області <c>hradmin.request.create</c> (чужий підрозділ — 404).</summary>
internal sealed class SubjectResolver(IEmployeeDirectory employees, IOrgOverview overview)
{
    public static NotFoundException EmploymentNotFound() => new("employment_not_found", "Трудові відносини не знайдено.");
    public static NotFoundException DepartmentNotFound() => new("department_not_found", "Підрозділ не знайдено.");

    public async Task<RequestSubject> Resolve(RequestType type, Guid? employmentId, Guid? departmentId, RequestScopes s, CancellationToken ct)
    {
        if (employmentId is { } id)
        {
            var employment = await employees.GetEmployment(id, ct);
            if (employment is null || !s.Create.Allows(employment.DepartmentId)) throw EmploymentNotFound();
            var card = await employees.GetCard(employment.PersonId, ct);
            return new RequestSubject(employment.PersonId, employment.EmploymentId, card?.FullName ?? "—", employment.PositionName, employment.DepartmentId,
                employment.DepartmentName);
        }
        if (type.Subject == "required")
            throw new AppException("subject_required", "Оберіть працівника зі своєї області.");
        if (departmentId is not { } department || !s.Create.Allows(department)) throw DepartmentNotFound();
        var node = (await overview.GetDepartmentTree([department], ct)).FirstOrDefault(d => d.Id == department) ?? throw DepartmentNotFound();
        return new RequestSubject(null, null, "", "", node.Id, node.Name);
    }
}

/// <summary>Перевірки Org, які форма сама зробити не може: цільовий підрозділ, посада, наставник.</summary>
internal sealed class FormChecks(IOrgDirectory org, IEmployeeDirectory employees)
{
    public async Task<IReadOnlyList<FormIssue>> Check(object form, CancellationToken ct)
    {
        var issues = new List<FormIssue>();
        switch (form)
        {
            case TransferForm f:
                if (f.TargetDepartmentId is { } department && !await org.DepartmentExists(department, ct)) issues.Add(new("targetDepartmentId", "Цільовий підрозділ не знайдено."));
                if (f.TargetPositionId is { } position && await org.GetPositionName(position, ct) is null) issues.Add(new("targetPositionId", "Цільову посаду не знайдено."));
                break;
            case ReserveForm f:
                if (f.TargetPositionId is { } reservePosition && await org.GetPositionName(reservePosition, ct) is null) issues.Add(new("targetPositionId", "Цільову посаду не знайдено."));
                break;
            case MentorForm f:
                if (f.MentorPersonId is { } mentor && await employees.GetCard(mentor, ct) is null) issues.Add(new("mentorPersonId", "Наставника не знайдено."));
                break;
        }
        return issues;
    }

    public static void Throw(IEnumerable<FormIssue> issues)
    {
        var failures = issues.Select(i => new ValidationFailure(i.Field, i.Message)).ToList();
        if (failures.Count > 0) throw new ValidationException(failures);
    }
}

/// <summary>
/// Два збереження (ADR-0016): власник зберігає свій стан, потім кличе <see cref="IProcessEngine"/>, потім окремим збереженням ставить позначку.
/// Збій посередині довершують <c>hr-requests-sync</c> і подія <c>processes.completed</c>.
/// </summary>
internal sealed class RequestWorkflow(
    HrAdminDbContext db, IProcessEngine engine, RequestCrypto crypto, RequestAvailability availability, HrEventOpener hrEvents, TimeProvider time,
    ILogger<RequestWorkflow> logger)
{
    /// <summary>
    /// Погодження виду з виконанням через справу звільнення не застосовується, поки процес звільнення вимкнено: інакше запит став би «передано»,
    /// а справа не з'явилася б. Рішення в HRM — 409 <c>offboarding_unavailable</c>; результат BPMS чекає на запуску, <c>hr-requests-sync</c>
    /// застосує його, коли тогли повернуть.
    /// </summary>
    public async Task<bool> ApprovalBlocked(RequestType type, string outcome, CancellationToken ct) =>
        outcome == HrRequestOutcomes.Approved && type.Fulfilment == RequestFulfilment.Offboarding && !await availability.OffboardingOn(ct);

    public static AppException OffboardingUnavailable() =>
        new("offboarding_unavailable", "Процес звільнення зараз вимкнено: погодити звільнення можна, коли його ввімкнуть. Відхилити запит можна.", 409);

    public ProcessStart BuildStart(HrRequest r, RequestType type) =>
        new(HrAdminProcess.KeyOf(type.Code), HrAdminProcess.SourceModule, r.Id, r.DepartmentId, type.DecidePermission, r.InitiatorUserId,
            $"Погодити запит: {type.Name}",
            string.IsNullOrEmpty(r.PositionName) ? $"{HrRequestNumber.Format(r.Number)}: {r.DepartmentName}" : $"{HrRequestNumber.Format(r.Number)}: {r.PositionName}, {r.DepartmentName}",
            $"/hr-requests/{r.Id}", r.DueOn,
            // Лише id, дати й коди: без сум, ПІБ і коментарів (RFC: payload без ПД).
            new Dictionary<string, string>
            {
                ["request_id"] = r.Id.ToString(), ["type"] = type.Code, ["department_id"] = r.DepartmentId.ToString(),
                ["initiator_user_id"] = r.InitiatorUserId.ToString(), ["due_on"] = r.DueOn?.ToString("yyyy-MM-dd") ?? "none"
            },
            // Суб'єкт запиту про себе не бачить кроку погодження й не вирішує його (TDD, «Видимість»).
            r.SubjectUserId is { } subject ? [subject] : null);

    /// <summary>
    /// Запускає процес запиту в статусі <c>submitted</c> і зберігає результат. Збій Start не кидає: запит лишається <c>submitted</c> для джоби.
    /// Якщо запит паралельно скасували (конфлікт xmin), щойно створений запуск скасовується й прив'язується до скасованого запиту: осиротілого
    /// запуску у вхідних не лишається. Повертає false, якщо стан запиту треба перечитати.
    /// </summary>
    public async Task<bool> StartProcess(HrRequest r, RequestType type, CancellationToken ct)
    {
        ProcessStarted started;
        try
        {
            started = await engine.Start(BuildStart(r, type), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Запуск процесу запиту {RequestId} не вдався ({ErrorType}); повтор — hr-requests-sync", r.Id, ex.GetType().Name);
            return false;
        }
        r.ProcessStarted(started.RunId, started.Engine, type.Code, type.DecidePermission);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.ProcessStarted, HrRequestStatuses.Submitted, r.Status, null, time.GetUtcNow(), new { engine = started.Engine }));
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            await AfterStartConflict(r.Id, started, ct);
            return false;
        }
    }

    /// <summary>
    /// Запуск створено, а запит змінився паралельно. Скасований запит — запуск скасовується й прив'язується (повтор скасування — sync).
    /// Інакше (результат уже застосувала подія, чи запит досі <c>submitted</c>) нічого не робимо: Start ідемпотентний, sync довершить.
    /// </summary>
    private async Task AfterStartConflict(Guid requestId, ProcessStarted started, CancellationToken ct)
    {
        var fresh = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct);
        if (fresh is null || fresh.Status != HrRequestStatuses.Cancelled) return;
        await CancelRun(requestId, started.RunId, ct);
        if (!fresh.LinkRun(started.RunId, started.Engine)) return;
        db.Touch(fresh);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Прив'язку зробить hr-requests-sync (пошук запуску за кореляцією).
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Скасування запуску; збій лише в журнал (повтор — hr-requests-sync), кидати тут нікому.</summary>
    public async Task CancelRun(Guid requestId, Guid runId, CancellationToken ct)
    {
        try
        {
            await engine.Cancel(runId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Скасування запуску запиту {RequestId} не вдалося ({ErrorType}); повтор — hr-requests-sync", requestId, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Застосовує результат процесу до запиту (рішення ручного рушія чи подія BPMS). Ідемпотентно: false, якщо вже застосовано або запит скасовано.
    /// Не зберігає: викликач робить єдиний <c>SaveChanges</c>.
    /// </summary>
    public async Task<bool> HandoverOn(RequestType type, CancellationToken ct) =>
        type.Fulfilment == RequestFulfilment.Development && await availability.DevelopmentOn(ct);

    /// <summary>
    /// Погоджений запит на переведення чи зміну окладу відкриває кадрову подію (тогли <c>hr-events</c> і <c>hr-events.requests</c>). Обчислюється
    /// заздалегідь, як <see cref="HandoverOn"/>: тогли, налаштування кроків, форма й попередження з Org. Null — події не буде.
    /// </summary>
    public Task<HrEventSeed?> HrEventOn(HrRequest r, RequestType type, string? outcome, CancellationToken ct) => hrEvents.Prepare(r, type.Code, outcome, ct);

    /// <summary>
    /// Застосовує результат. <paramref name="toHrEvent"/> (з <see cref="HrEventOn"/>) — погоджений запит передається в кадрову подію, і подія додається в той
    /// самий контекст: викликач робить єдиний <c>SaveChanges</c>. <paramref name="backfilled"/> — подія наздоганяння (рішення старше за добу, звірка). Повтор рішення повертає false — другої події не буде (унікальний <c>source_ref</c> — другий запобіжник).
    /// </summary>
    public bool Apply(
        HrRequest r, RequestType type, string outcome, Guid? decidedBy, DateTimeOffset decidedAt, string? comment, Guid? runId, bool toDevelopment = false,
        HrEventSeed? toHrEvent = null, bool backfilled = false)
    {
        if (outcome is not (HrRequestOutcomes.Approved or HrRequestOutcomes.Rejected)) return false;
        var dismissal = type.Fulfilment == RequestFulfilment.Offboarding;
        var from = r.Status;
        var applied = r.ApplyOutcome(outcome, decidedBy, decidedAt, crypto.Protect(r.Id, "decision_comment", comment), dismissal,
            crypto.Protect(r.Id, "done_note", "Передано у справу звільнення."), runId, toDevelopment, toHrEvent is not null);
        if (!applied) return false;
        var kind = outcome == HrRequestOutcomes.Approved ? RequestEventKinds.Approved : RequestEventKinds.Rejected;
        db.Events.Add(new HrRequestEvent(r.Id, kind, from, r.Status == HrRequestStatuses.Done ? HrRequestStatuses.Approved : r.Status, decidedBy, decidedAt));
        if (r.Status == HrRequestStatuses.Done)
            db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Done, HrRequestStatuses.Approved, HrRequestStatuses.Done, null, decidedAt, new { handedOver = "offboarding" }));
        if (r.Handover == RequestHandovers.Development)
            db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandedToDevelopment, HrRequestStatuses.Approved, HrRequestStatuses.Approved, null, decidedAt));
        if (r.Handover == RequestHandovers.HrEvent && toHrEvent is not null) hrEvents.Open(r, toHrEvent, time.GetUtcNow(), backfilled);
        return true;
    }

    /// <summary>
    /// Звіряє запит із запуском: результат, який не дійшов подією (втрачена подія, збій між двома збереженнями). Повертає true, якщо щось застосовано.
    /// Рішення, старше за добу, відкриває подію наздоганяння (<c>backfilled</c>, без повідомлень про прострочення), як фаза <c>requests</c> у <c>hr-events-sync</c>.
    /// Подію з цього запиту паралельно вже відкрив інший шлях (унікальний <c>source_ref</c>) — результат уже застосовано: false.
    /// </summary>
    public async Task<bool> Reconcile(HrRequest r, RequestType type, ProcessRunInfo info, CancellationToken ct)
    {
        if (info.Status != ProcessRunStatuses.Completed || info.Outcome is null) return false;
        if (await ApprovalBlocked(type, info.Outcome, ct)) return false;
        var now = time.GetUtcNow();
        var decidedAt = info.DecidedAt ?? info.CompletedAt ?? now;
        if (!Apply(r, type, info.Outcome, info.DecidedByUserId, decidedAt, info.DecisionComment, info.RunId, await HandoverOn(type, ct),
                await HrEventOn(r, type, info.Outcome, ct), decidedAt < now - HrEventSettings.BackfillAge)) return false;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DecisionRules.IsHrEventDuplicate(ex))
        {
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }
}
