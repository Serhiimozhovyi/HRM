using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Попередження події (TDD «Перевірки»): штатна одиниця й посада за <c>IOrgOverview.GetStaffing</c>, трудові відносини, дата в минулому.</summary>
internal sealed class HrEventChecker(IOrgDirectory org, IOrgOverview overview, ISettings settings)
{
    public async Task<string[]> Evaluate(
        string kind, bool personRegistered, Guid? unitId, Guid? targetDepartment, Guid? targetPosition, EmploymentInfo? employment, DateOnly effective, DateOnly today,
        CancellationToken ct)
    {
        var occupied = false;
        var positionInDepartment = true;
        if (targetDepartment is { } dep && (unitId is not null || targetPosition is not null))
        {
            var staffing = await overview.GetStaffing([dep], effective, ct);
            if (unitId is { } u && await org.GetStaffingUnit(u, ct) is { PositionId: { } unitPosition })
                occupied = staffing.Where(r => r.PositionId == unitPosition).Sum(r => r.PlannedRate - r.FilledFte) <= 0;
            if (targetPosition is { } p)
            {
                positionInDepartment = staffing.Any(r => r.PositionId == p);
                // Штатну одиницю ще не вказано (переведення із запиту): вільну ставку рахуємо за цільовою посадою в цільовому підрозділі.
                if (unitId is null && positionInDepartment)
                    occupied = staffing.Where(r => r.PositionId == p).Sum(r => r.PlannedRate - r.FilledFte) <= 0;
            }
        }
        var backdate = await settings.Get(HrAdminSettings.BackdateDays, HrAdminSettings.DefaultBackdateDays, ct);
        return HrEventChecks.Evaluate(new HrEventCheckFacts(kind, personRegistered, unitId, occupied, targetPosition, positionInDepartment, employment?.EndDate, effective, today,
            backdate));
    }
}

/// <summary>
/// Усе, що потрібно для відкриття події з погодженого запиту, обчислене заздалегідь (налаштування, форма, попередження з Org):
/// <see cref="RequestWorkflow.Apply"/> лишається синхронним і лише додає подію в той самий <see cref="HrAdminDbContext"/>.
/// </summary>
internal sealed record HrEventSeed(
    string Kind, Guid? PersonId, Guid? EmploymentId, Guid DepartmentId, Guid? TargetDepartmentId, Guid? TargetPositionId, DateOnly EffectiveDate,
    DateOnly? TemporaryUntil, IReadOnlyList<string> Steps, string[] Checks, HrEventTerms Terms, DateOnly Today);

/// <summary>
/// Подія з погодженого запиту HR на переведення чи зміну окладу (TDD «Входи», п. 1). <see cref="Prepare"/> — асинхронна частина (тогли, налаштування,
/// форма, Org), <see cref="Open"/> — синхронна: додає подію з кроками в контекст, викликач робить єдиний <c>SaveChanges</c>.
/// Оклад з форми в подію не переноситься: лише цільові підрозділ і посада, дати.
/// </summary>
internal sealed class HrEventOpener(
    HrAdminDbContext db, RequestAvailability availability, RequestCrypto crypto, IEmployeeDirectory people, HrEventChecker checker, ISettings settings, TimeProvider time,
    ILogger<HrEventOpener> logger)
{
    public static string? KindOf(string requestType) => requestType switch
    {
        HrRequestTypes.Transfer => HrEventKinds.Transfer,
        HrRequestTypes.SalaryChange => HrEventKinds.SalaryChange,
        _ => null
    };

    /// <summary>
    /// Null, якщо подію не відкриваємо: рішення не «погоджено», запит уже не чекає рішення (результат застосовано — <c>Apply</c> нічого не змінить), вид не
    /// переведення чи зміна окладу, вимкнено <c>hr-events</c> чи <c>hr-events.requests</c>. Збій підготовки (Org, Settings, форма) рішення не зупиняє:
    /// запит погоджується без передачі (<c>Handover = null</c>), подію відкриє наздоганяння <c>hr-events-sync</c>.
    /// </summary>
    public async Task<HrEventSeed?> Prepare(HrRequest r, string typeCode, string? outcome, CancellationToken ct)
    {
        if (outcome != HrRequestOutcomes.Approved || KindOf(typeCode) is not { } kind) return null;
        if (r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval)) return null;
        if (!await availability.HrEventsOn(ct)) return null;
        try
        {
            return await Seed(r, kind, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Без ПД: лише id запиту й тип винятку (повідомлення може містити дані форми).
            logger.LogWarning("Кадрову подію для запиту {RequestId} не підготовлено ({ErrorType}); запит погоджується без передачі, подію відкриє hr-events-sync",
                r.Id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Те саме без перевірки тоглів і рішення (наздоганяння вже перевірило їх саме).</summary>
    public async Task<HrEventSeed?> Seed(HrRequest r, string kind, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var cfg = await HrEventConfig.Load(settings, ct);
        var form = string.IsNullOrEmpty(r.Payload) ? null : RequestForms.Parse(r.TypeCode, crypto.Unprotect(r.Id, "payload", r.Payload));
        var employment = r.SubjectEmploymentId is { } employmentId ? await people.GetEmployment(employmentId, ct) : null;
        Guid? targetDepartment = null, targetPosition = null;
        DateOnly? until = null;
        var effective = r.EffectiveDate ?? (r.DecidedAt is { } decided ? Kyiv.DateOf(decided) : today);
        if (form is TransferForm t)
        {
            targetDepartment = t.TargetDepartmentId;
            targetPosition = t.TargetPositionId;
            until = t.TemporaryUntil;
            effective = t.EffectiveDate ?? effective;
        }
        else if (form is SalaryChangeForm s) effective = s.EffectiveDate ?? effective;
        var checks = await checker.Evaluate(kind, true, null, targetDepartment, targetPosition, employment, effective, today, ct);
        return new HrEventSeed(kind, r.SubjectPersonId, r.SubjectEmploymentId, r.DepartmentId, targetDepartment, targetPosition, effective, until, cfg.StepsFor(kind), checks,
            cfg.Terms, today);
    }

    /// <summary>Додає подію з кроками в контекст (без збереження). Виконавця немає, автор — система: повідомлення отримують усі кадровики області.</summary>
    public HrEvent Open(HrRequest r, HrEventSeed seed, DateTimeOffset now, bool backfilled)
    {
        var e = HrEvent.Open(seed.Kind, HrEventOrigins.Request, HrEvent.RequestSourceRef(r.Id), r.Id, seed.PersonId, seed.EmploymentId, seed.DepartmentId,
            seed.TargetDepartmentId, seed.TargetPositionId, null, seed.EffectiveDate, seed.TemporaryUntil, seed.Steps, seed.Checks, backfilled, null, now, seed.Today,
            seed.Terms);
        db.HrEvents.Add(e);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandedToHrEvent, HrRequestStatuses.Approved, HrRequestStatuses.Approved, null, now, new { eventId = e.Id, backfilled }));
        return e;
    }
}

/// <summary>Зв'язок подія ↔ запит: виконана подія закриває запит, скасований запит скасовує подію, картка запиту бачить стан події.</summary>
internal sealed class HrEventRequestLink(HrAdminDbContext db, TimeProvider time)
{
    /// <summary>Подія стала <c>done</c>: запит, переданий у неї, стає виконаним у тій самій транзакції (викликач зберігає). Інакше — нічого.</summary>
    public async Task AfterChange(HrEvent e, CancellationToken ct)
    {
        if (e.Status != HrEventStatuses.Done || e.RequestId is not { } requestId) return;
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct);
        var now = time.GetUtcNow();
        if (r is null || !r.CompleteByHrEvent(now)) return;
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Done, HrRequestStatuses.Approved, HrRequestStatuses.Done, null, now, new { handedOver = RequestHandovers.HrEvent, eventId = e.Id }));
        db.Touch(r);
    }

    /// <summary>Скасування погодженого запиту: жива подія з нього скасовується (до наказу в 1С) або 409 <c>hr_event_registered</c>. Без збереження.</summary>
    public async Task OnRequestCancelled(HrRequest r, Guid? by, CancellationToken ct)
    {
        if (r.Handover != RequestHandovers.HrEvent) return;
        var sourceRef = HrEvent.RequestSourceRef(r.Id);
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.SourceRef == sourceRef, ct);
        if (e is null || !e.CancelByRequest(by, time.GetUtcNow())) return;
        db.Touch(e);
        db.TrackNewLog(e);
    }

    /// <summary>
    /// Запит, переданий у подію, закрито вручну «Виконано» (тогли вимкнено): жива подія скасовується з кодом <c>request_done</c>, поки наказ не внесено
    /// в 1С. Наказ уже в 1С — подія лишається: кадровик доводить її кроки вручну (її завершення запиту вже не змінить). Без збереження.
    /// </summary>
    public async Task OnRequestDone(HrRequest r, Guid? by, CancellationToken ct)
    {
        if (r.Handover != RequestHandovers.HrEvent) return;
        var sourceRef = HrEvent.RequestSourceRef(r.Id);
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.SourceRef == sourceRef, ct);
        if (e is null || !e.IsLive || e.OrderRegistered || !e.CancelByRequest(by, time.GetUtcNow(), HrEventCancelCodes.RequestDone)) return;
        db.Touch(e);
        db.TrackNewLog(e);
    }

    /// <summary>
    /// Запит-джерело події, якщо модуль запитів увімкнено й користувач бачить запит (та сама видимість, що в <c>getHrRequest</c>); інакше null.
    /// Показ обмеженого запиту пишеться в журнал доступу, як перегляд картки.
    /// </summary>
    public static async Task<HrEventSourceRequestDto?> SourceFor(RequestAccess access, IFeatureToggles toggles, Guid requestId, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return null;
        var s = await access.Scopes(ct);
        var r = await access.Visible(s).AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return null;
        await access.RecordView(r, s, ct);
        return new HrEventSourceRequestDto(r.Id, HrRequestNumber.Format(r.Number), r.Status, r.Status == HrRequestStatuses.Done);
    }

    public async Task<HrRequestHrEventDto?> ForRequest(Guid requestId, CancellationToken ct)
    {
        var sourceRef = HrEvent.RequestSourceRef(requestId);
        var row = await db.HrEvents.AsNoTracking().Where(e => e.SourceRef == sourceRef)
            .Select(e => new { e.Id, e.Number, e.Status, e.CurrentStep }).FirstOrDefaultAsync(ct);
        return row is null ? null : new HrRequestHrEventDto(row.Id, HrEventNumber.Format(row.Number), row.Status, row.CurrentStep,
            row.CurrentStep is { } step ? HrEventCatalog.StepName(step) : null);
    }
}
