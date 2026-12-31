using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Domain;

// ---- Кадрові події: журнал обробки наказу (TDD «hr-events-orders», ADR-0025) ----

public static class HrEventStatuses
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string AwaitingConfirmation = "awaiting_confirmation";
    public const string Done = "done";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> Live = [Open, InProgress, AwaitingConfirmation];
    public static readonly IReadOnlyList<string> All = [Open, InProgress, AwaitingConfirmation, Done, Cancelled];
}

public static class HrEventOrigins
{
    public const string Request = "request";
    public const string Onboarding = "onboarding";
    public const string Offboarding = "offboarding";
    public const string Manual = "manual";
}

public static class HrEventStepStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Done = "done";
    public const string Skipped = "skipped";
    public const string WaitingAdapter = "waiting_adapter";
    public const string Failed = "failed";

    /// <summary>Крок, що зараз виконується (активний, чекає адаптер чи адаптер не впорався).</summary>
    public static readonly IReadOnlyList<string> Current = [Active, WaitingAdapter, Failed];

    public static bool IsClosed(string status) => status is Done or Skipped;
}

/// <summary>
/// Задача ІТ «змінити доступи» після наказу про переведення (БВ-2). null у події — задачі немає (інший вид, наказу ще немає або його зареєстровано до
/// появи задач).
/// </summary>
public static class HrEventAccessStates
{
    public const string Open = "open";
    public const string Done = "done";
}

public static class HrEventDoneOrigins
{
    public const string Manual = "manual";
    public const string Adapter = "adapter";
    public const string Reconcile = "reconcile";
    public const string Source = "source";
}

public static class HrEventLogKinds
{
    public const string Created = "created";
    public const string Claimed = "claimed";
    public const string StepDone = "step_done";
    public const string StepSkipped = "step_skipped";
    public const string StepReopened = "step_reopened";
    public const string Mismatch = "mismatch";
    public const string AdapterSubmitted = "adapter_submitted";
    public const string AdapterFailed = "adapter_failed";
    public const string Reconciled = "reconciled";
    public const string Cancelled = "cancelled";
    public const string Done = "done";

    /// <summary>ІТ змінив доступи працівника після переведення.</summary>
    public const string AccessChanged = "access_changed";

    /// <summary>Стрічка приєднала справу Onboarding до ручної події (PR 4).</summary>
    public const string SourceAttached = "source_attached";

    /// <summary>Джерело змінило дату події (після виконаного <c>onec</c> — ще й розбіжність <c>date_differs</c>: наказ треба змінити).</summary>
    public const string SourceChanged = "source_changed";

    /// <summary>Стрічка не знайшла справу-джерело (видалено, знеособлено): позначка без скасування.</summary>
    public const string SourceMissing = "source_missing";

    /// <summary>Ретенція стерла примітки й причини.</summary>
    public const string Purged = "purged";
}

/// <summary>Коди системного скасування події (в історії; текст причини не копіюється з джерела).</summary>
public static class HrEventCancelCodes
{
    public const string RequestCancelled = "request_cancelled";

    /// <summary>Запит закрито вручну «Виконано» (тогли вимкнено) до наказу в 1С.</summary>
    public const string RequestDone = "request_done";

    /// <summary>Справу Onboarding скасовано до наказу в 1С (PR 4).</summary>
    public const string SourceCancelled = "source_cancelled";
}

public static class HrEventMismatchCodes
{
    public const string DateDiffers = "date_differs";
    public const string PositionDiffers = "position_differs";
    public const string NotFoundAfterDays = "not_found_after_days";
}

/// <summary>Коди попереджень (<c>checks</c>): нічого не блокують, показуються в картці й списку.</summary>
public static class HrEventCheckCodes
{
    public const string StaffingUnitMissing = "staffing_unit_missing";
    public const string StaffingUnitOccupied = "staffing_unit_occupied";
    public const string PositionNotInDepartment = "position_not_in_department";
    public const string PersonNotRegistered = "person_not_registered";
    public const string EmploymentEnded = "employment_ended";
    public const string EffectiveDatePast = "effective_date_past";
}

/// <summary>Каталог видів і кроків: назви для екранів і повідомлень, набір кроків за видом (з Settings <c>docnet-kinds</c> і <c>confirm-kinds</c>).</summary>
public static class HrEventCatalog
{
    public static readonly IReadOnlyList<string> DefaultDocNetKinds = [HrEventKinds.Hire, HrEventKinds.Transfer, HrEventKinds.SalaryChange, HrEventKinds.Dismissal];
    public static readonly IReadOnlyList<string> DefaultConfirmKinds = [HrEventKinds.Hire, HrEventKinds.Transfer, HrEventKinds.Dismissal];

    public static string KindName(string kind) => kind switch
    {
        HrEventKinds.Hire => "Прийом",
        HrEventKinds.Transfer => "Переведення",
        HrEventKinds.SalaryChange => "Зміна окладу",
        HrEventKinds.Dismissal => "Звільнення",
        _ => kind
    };

    public static string StepName(string step) => step switch
    {
        HrEventSteps.Prepare => "Дані й документи",
        HrEventSteps.OneC => "Наказ у 1С",
        HrEventSteps.DocNet => "Підписання в DocNet",
        HrEventSteps.Confirm => "Зміна в копії 1С",
        _ => step
    };

    /// <summary>Кроки виду в порядку виконання: <c>prepare</c> і <c>onec</c> завжди, <c>docnet</c> і <c>confirm</c> — за налаштуваннями.</summary>
    public static IReadOnlyList<string> StepsFor(string kind, IReadOnlyCollection<string> docNetKinds, IReadOnlyCollection<string> confirmKinds)
    {
        var steps = new List<string> { HrEventSteps.Prepare, HrEventSteps.OneC };
        if (docNetKinds.Contains(kind)) steps.Add(HrEventSteps.DocNet);
        if (confirmKinds.Contains(kind)) steps.Add(HrEventSteps.Confirm);
        return steps;
    }

    /// <summary>Чи потрібні цільові підрозділ і посада (переведення) чи цільовий підрозділ як область (прийом).</summary>
    public static bool NeedsEmployment(string kind) => kind != HrEventKinds.Hire;
}

/// <summary>Робочі дні: понеділок–п'ятниця (календаря свят у платформі немає — припущення, Q-205).</summary>
public static class WorkingDays
{
    public static bool IsWorking(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    public static DateOnly Add(DateOnly from, int days)
    {
        var step = days >= 0 ? 1 : -1;
        var left = Math.Abs(days);
        var d = from;
        while (left > 0)
        {
            d = d.AddDays(step);
            if (IsWorking(d)) left--;
        }
        return d;
    }
}

/// <summary>Строки кроків (Settings <c>hr-events.sla-days</c> = N і <c>hr-events.lead-days</c> = M, робочі дні).</summary>
public sealed record HrEventTerms(IReadOnlyDictionary<string, int> Sla, IReadOnlyDictionary<string, int> Lead)
{
    public static readonly IReadOnlyDictionary<string, int> DefaultSla =
        new Dictionary<string, int> { [HrEventSteps.Prepare] = 2, [HrEventSteps.OneC] = 3, [HrEventSteps.DocNet] = 3, [HrEventSteps.Confirm] = 14 };

    public static readonly IReadOnlyDictionary<string, int> DefaultLead =
        new Dictionary<string, int> { [HrEventSteps.Prepare] = 5, [HrEventSteps.OneC] = 3, [HrEventSteps.DocNet] = 1 };

    /// <summary>Робочі дні на зміну доступів після дати переведення чи реєстрації наказу (Settings <c>hr-events.access-days</c>).</summary>
    public int AccessDays { get; init; } = 1;

    public static readonly HrEventTerms Default = new(DefaultSla, DefaultLead);

    /// <summary>
    /// <c>due_on = max(A, min(A + N, дата − M))</c> у робочих днях. Для <c>confirm</c> M немає, а A — <c>max(активація, дата події)</c>.
    /// Нижня межа A: подія з датою в минулому не народжується простроченою.
    /// </summary>
    public DateOnly DueOn(string step, DateOnly activatedOn, DateOnly effectiveDate)
    {
        var n = Sla.TryGetValue(step, out var sla) ? sla : DefaultSla.GetValueOrDefault(step, 0);
        if (step == HrEventSteps.Confirm)
        {
            var start = activatedOn > effectiveDate ? activatedOn : effectiveDate;
            return WorkingDays.Add(start, n);
        }
        var due = WorkingDays.Add(activatedOn, n);
        if (Lead.TryGetValue(step, out var m))
        {
            var byDate = WorkingDays.Add(effectiveDate, -m);
            if (byDate < due) due = byDate;
        }
        return due < activatedOn ? activatedOn : due;
    }
}

/// <summary>
/// Номер наказу чи документа DocNet: 1–64 символи — латиниця, кирилиця (з «ї», «є», «ґ», «і»), цифри, пробіл, «№», «/», «-», «.», і хоча б
/// одна цифра (так ПІБ у поле не потрапить).
/// </summary>
public static partial class HrEventReference
{
    public const int MaxLength = 64;

    [GeneratedRegex(@"^[A-Za-zА-Яа-яЇїЄєҐґІі0-9 №/.\-]{1,64}$")]
    private static partial Regex Allowed();

    public static bool IsValid(string? value) =>
        value is { Length: > 0 and <= MaxLength } && Allowed().IsMatch(value) && value.Any(char.IsAsciiDigit) && value.Trim().Length > 0;

    /// <summary>Межа правдоподібності дати наказу (роки): не раніше за дату події мінус рік і не пізніше за сьогодні плюс рік.</summary>
    public const int MaxDateYears = 1;

    /// <summary>Дата наказу в межах <c>[дата події − 1 рік, сьогодні + 1 рік]</c>: ловить описки в році, не забороняючи наказів «заднім числом».</summary>
    public static bool DateIsPlausible(DateOnly referenceDate, DateOnly effectiveDate, DateOnly today) =>
        referenceDate >= effectiveDate.AddYears(-MaxDateYears) && referenceDate <= today.AddYears(MaxDateYears);
}

/// <summary>Факти для попереджень (рахує сервіс застосунку з Org): правила — чисті.</summary>
public sealed record HrEventCheckFacts(
    string Kind, bool PersonRegistered, Guid? StaffingUnitId, bool StaffingUnitOccupied, Guid? TargetPositionId, bool PositionInTargetDepartment,
    DateOnly? EmploymentEndDate, DateOnly EffectiveDate, DateOnly Today, int BackdateDays);

public static class HrEventChecks
{
    public static string[] Evaluate(HrEventCheckFacts f)
    {
        var codes = new List<string>();
        var placement = f.Kind is HrEventKinds.Hire or HrEventKinds.Transfer;
        if (placement && f.StaffingUnitId is null) codes.Add(HrEventCheckCodes.StaffingUnitMissing);
        if (placement && f.StaffingUnitOccupied) codes.Add(HrEventCheckCodes.StaffingUnitOccupied);
        if (placement && f.TargetPositionId is not null && !f.PositionInTargetDepartment) codes.Add(HrEventCheckCodes.PositionNotInDepartment);
        if (f.Kind == HrEventKinds.Hire && !f.PersonRegistered) codes.Add(HrEventCheckCodes.PersonNotRegistered);
        if (f.EmploymentEndDate is { } end && end < f.Today && end < f.EffectiveDate) codes.Add(HrEventCheckCodes.EmploymentEnded);
        if (f.EffectiveDate < f.Today.AddDays(-Math.Max(0, f.BackdateDays))) codes.Add(HrEventCheckCodes.EffectiveDatePast);
        return [.. codes];
    }
}

/// <summary>
/// Кадрова подія — журнал обробки одного наказу (прийом, переведення, зміна окладу, звільнення) з кроками <c>prepare → onec → docnet → confirm</c>.
/// Погоджень немає (ADR-0025). ПІБ і сум тут немає; примітка й причина скасування — шифр (<c>hradmin.hr_event:{id}:…</c>, SDR-0001).
/// </summary>
public sealed class HrEvent : Entity
{
    private readonly List<HrEventStep> _steps = [];
    private readonly List<HrEventLog> _log = [];

    /// <summary>Номер з послідовності БД (показ <c>HE-000123</c>).</summary>
    public long Number { get; private set; }

    public string Kind { get; private set; } = "";
    public string Origin { get; private set; } = HrEventOrigins.Manual;
    public string? SourceRef { get; private set; }
    public Guid? RequestId { get; private set; }
    public Guid? PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }

    /// <summary>Область: поточний підрозділ (для прийому — цільовий).</summary>
    public Guid DepartmentId { get; private set; }

    public Guid? TargetDepartmentId { get; private set; }
    public Guid? TargetPositionId { get; private set; }
    public Guid? StaffingUnitId { get; private set; }
    public DateOnly EffectiveDate { get; private set; }
    public DateOnly? TemporaryUntil { get; private set; }
    public string Status { get; private set; } = HrEventStatuses.Open;
    public string? CurrentStep { get; private set; }
    public Guid? HandlerUserId { get; private set; }
    public string[] Checks { get; private set; } = [];
    public string? MismatchCode { get; private set; }

    /// <summary>Відкрито наздоганянням (джерело старше за добу): прострочення видно, але <c>step-overdue</c> не публікується.</summary>
    public bool Backfilled { get; private set; }

    public DateTimeOffset? DoneAt { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    /// <summary>Стан справи-джерела зі стрічки Onboarding (<see cref="HrEventSourceStatuses"/>); null — джерело не Onboarding.</summary>
    public string? SourceStatus { get; private set; }

    /// <summary>Коли стрічка востаннє змінила подію (не кожен запуск: незмінна подія не переписується раз на 15 хвилин).</summary>
    public DateTimeOffset? SourceSyncedAt { get; private set; }

    /// <summary>«Наказ оформлено» джерела, яке стрічка вже обробила (закриття <c>onec</c> з джерела — один раз).</summary>
    public DateTimeOffset? SourceOrderAckSeenAt { get; private set; }

    /// <summary>Коли стрічка приєднала справу Onboarding до ручної події.</summary>
    public DateTimeOffset? SourceAttachedAt { get; private set; }

    /// <summary>
    /// Коли стрічка повторно передала в справу Onboarding «наказ внесено» (<c>hr-events.order-registered</c>), бо справа його не отримала: приєднання
    /// після ручного <c>onec</c>, тогл <c>hr-events.onboarding</c> був вимкнений під час виконання кроку (ревʼю PR 4). Раз на подію.
    /// </summary>
    public DateTimeOffset? OrderPropagatedAt { get; private set; }

    /// <summary>Те саме для «підписано в DocNet» (<c>hr-events.order-signed</c>, пункти кроку 5 справи адаптації). Раз на подію.</summary>
    public DateTimeOffset? SignedPropagatedAt { get; private set; }

    /// <summary>Стан задачі ІТ «змінити доступи» (<see cref="HrEventAccessStates"/>).</summary>
    public string? AccessStatus { get; private set; }

    public DateOnly? AccessDueOn { get; private set; }
    public DateTimeOffset? AccessDoneAt { get; private set; }
    public Guid? AccessDoneBy { get; private set; }

    [Sensitive] public string Note { get; private set; } = "";
    [Sensitive] public string CancelReason { get; private set; } = "";

    public IReadOnlyList<HrEventStep> Steps => _steps;
    public IReadOnlyList<HrEventLog> Log => _log;

    private HrEvent() { }

    public bool IsLive => HrEventStatuses.Live.Contains(Status);

    public HrEventStep? Active => _steps.FirstOrDefault(s => HrEventStepStatuses.Current.Contains(s.Status));

    /// <summary>
    /// Відкриває подію: кроки за каталогом, перший крок активний з терміном, лог <c>created</c> і подія <c>hr-events.opened</c>. Шифри примітки
    /// сервіс створює заздалегідь (id відомий до збереження).
    /// </summary>
    public static HrEvent Open(
        string kind, string origin, string? sourceRef, Guid? requestId, Guid? personId, Guid? employmentId, Guid departmentId, Guid? targetDepartmentId,
        Guid? targetPositionId, Guid? staffingUnitId, DateOnly effectiveDate, DateOnly? temporaryUntil, IReadOnlyList<string> steps, string[] checks, bool backfilled,
        Guid? by, DateTimeOffset now, DateOnly today, HrEventTerms terms, Func<HrEvent, string>? noteCipher = null)
    {
        if (!HrEventKinds.All.Contains(kind)) throw new AppException("validation", "Невідомий вид кадрової події.");
        if (steps.Count == 0) throw new AppException("validation", "Подія без кроків.");
        var e = new HrEvent
        {
            Kind = kind, Origin = origin, SourceRef = sourceRef, RequestId = requestId, PersonId = personId, EmploymentId = employmentId, DepartmentId = departmentId,
            TargetDepartmentId = targetDepartmentId, TargetPositionId = targetPositionId, StaffingUnitId = staffingUnitId, EffectiveDate = effectiveDate,
            TemporaryUntil = temporaryUntil, Checks = checks, Backfilled = backfilled
        };
        e.CreatedBy = by;
        if (noteCipher is not null) e.Note = noteCipher(e);
        for (var i = 0; i < steps.Count; i++) e._steps.Add(new HrEventStep(e.Id, steps[i], i + 1));
        e._steps[0].Activate(now, today, terms.DueOn(steps[0], today, effectiveDate));
        e.Recalc(now);
        e.AddLog(now, by, HrEventLogKinds.Created, null, new { kind, origin });
        e.Raise(new HrEventOpened(e.Id, kind, departmentId, sourceRef));
        return e;
    }

    /// <summary>
    /// Подія зі справи Onboarding (фаза <c>feed</c>): прийом — область і цільове місце з справи адаптації, звільнення — трудові відносини. Автор — система.
    /// </summary>
    public static HrEvent OpenFromSource(
        HrEventSourceState s, IReadOnlyList<string> steps, string[] checks, bool backfilled, DateTimeOffset now, DateOnly today, HrEventTerms terms)
    {
        if (s.EffectiveDate is not { } date) throw new AppException("validation", "Справа без дати події.");
        var hire = s.Kind == HrEventKinds.Hire;
        var e = Open(s.Kind, hire ? HrEventOrigins.Onboarding : HrEventOrigins.Offboarding, s.SourceRef, s.RequestId, s.PersonId, hire ? null : s.EmploymentId,
            s.DepartmentId, hire ? s.DepartmentId : null, hire ? s.PositionId : null, hire ? s.StaffingUnitId : null, date, null, steps, checks, backfilled, null, now,
            today, terms);
        e.SourceStatus = s.Status;
        e.SourceSyncedAt = now;
        return e;
    }

    /// <summary>
    /// Стрічка приєднує справу Onboarding до відкритої ручної події без джерела (та сама особа, вид і дата ±30 днів): <c>origin</c> і кроки не змінюються,
    /// лог <c>source_attached</c> і <c>hr-events.opened</c> з посиланням (Onboarding запам'ятовує подію в справі).
    /// </summary>
    public bool AttachSource(string sourceRef, Guid? requestId, DateTimeOffset now)
    {
        if (!IsLive || SourceRef is not null) return false;
        SourceRef = sourceRef;
        RequestId ??= requestId;
        SourceAttachedAt = now;
        SourceSyncedAt = now;
        AddLog(now, null, HrEventLogKinds.SourceAttached, null, new { sourceRef });
        Raise(new HrEventOpened(Id, Kind, DepartmentId, sourceRef));
        return true;
    }

    /// <summary>
    /// Оновлення живої події зі стрічки: стан джерела, особа, трудові відносини, підрозділ, місце й дата. Зміна дати після виконаного <c>onec</c> — лог
    /// <c>source_changed</c> і <c>date_differs</c> (наказ треба змінити; сама подія цього не робить). Справу не знайдено — лише позначка <c>missing</c> і лог
    /// <c>source_missing</c> (раз). Повертає true, якщо щось змінилось.
    /// </summary>
    public bool SyncFromSource(HrEventSourceState s, DateTimeOffset now)
    {
        if (!IsLive) return false;
        var changed = false;
        if (s.Status != SourceStatus)
        {
            if (s.Status == HrEventSourceStatuses.Missing) AddLog(now, null, HrEventLogKinds.SourceMissing, null, null);
            SourceStatus = s.Status;
            changed = true;
        }
        if (s.Status == HrEventSourceStatuses.Missing)
        {
            if (changed) SourceSyncedAt = now;
            return changed;
        }
        var hire = Kind == HrEventKinds.Hire;
        if (s.PersonId is { } person && PersonId != person) { PersonId = person; changed = true; }
        if (!hire && s.EmploymentId is { } employment && EmploymentId != employment) { EmploymentId = employment; changed = true; }
        if (s.DepartmentId != Guid.Empty && DepartmentId != s.DepartmentId) { DepartmentId = s.DepartmentId; changed = true; }
        if (hire)
        {
            // Лише непорожні значення джерела: справа без посади чи штатної одиниці не стирає того, що вже є в події (напр., вніс кадровик у ручній).
            if (s.DepartmentId != Guid.Empty && TargetDepartmentId != s.DepartmentId) { TargetDepartmentId = s.DepartmentId; changed = true; }
            if (s.PositionId is { } position && TargetPositionId != position) { TargetPositionId = position; changed = true; }
            if (s.StaffingUnitId is { } unit && StaffingUnitId != unit) { StaffingUnitId = unit; changed = true; }
        }
        if (s.EffectiveDate is { } date && date != EffectiveDate)
        {
            var from = EffectiveDate;
            EffectiveDate = date;
            changed = true;
            var registered = OrderRegistered;
            AddLog(now, null, HrEventLogKinds.SourceChanged, null, new { field = "effective_date", from, to = date, orderRegistered = registered });
            if (registered) FlagMismatch(HrEventMismatchCodes.DateDiffers, now);
        }
        if (changed) SourceSyncedAt = now;
        return changed;
    }

    public void SetChecks(string[] checks) => Checks = checks;

    /// <summary>
    /// Справу-джерело скасовано: до виконаного <c>onec</c> подія скасовується (код <c>source_cancelled</c> в історії); після — false, подія лишається
    /// з <c>source_status = cancelled</c> і вхідною дією «скасуйте наказ у 1С».
    /// </summary>
    public bool CancelBySource(DateTimeOffset now)
    {
        if (!IsLive || OrderRegistered) return false;
        CloseCancelled(null, now, HrEventCancelCodes.SourceCancelled);
        return true;
    }

    /// <summary>
    /// «Наказ оформлено» в джерелі (TDD «Закриття <c>onec</c> з джерела»): один раз за значенням <paramref name="orderAckAt"/>. <c>onec</c> уже виконано —
    /// лише позначка. Інакше попередні незакриті кроки — <c>skipped(source)</c> без причини, <c>onec</c> — <c>done(source)</c> без номера з датою позначки
    /// за Києвом (<paramref name="referenceDate"/>), далі наступний крок. <c>hr-events.order-registered</c> не публікується. Повертає true, якщо подію змінено.
    /// </summary>
    public bool ApplySourceOrderAck(DateTimeOffset orderAckAt, DateOnly referenceDate, DateTimeOffset now, DateOnly today, HrEventTerms terms)
    {
        if (SourceOrderAckSeenAt == orderAckAt) return false;
        SourceOrderAckSeenAt = orderAckAt;
        var onec = _steps.FirstOrDefault(s => s.Code == HrEventSteps.OneC);
        if (!IsLive || onec is null || HrEventStepStatuses.IsClosed(onec.Status)) return true;
        foreach (var before in _steps.Where(s => s.Seq < onec.Seq && !HrEventStepStatuses.IsClosed(s.Status)).OrderBy(s => s.Seq))
        {
            before.Skip(HrEventDoneOrigins.Source, null, now, "");
            AddLog(now, null, HrEventLogKinds.StepSkipped, before.Code, new { origin = HrEventDoneOrigins.Source });
        }
        onec.Complete(HrEventDoneOrigins.Source, null, now, null, referenceDate, "");
        AddLog(now, null, HrEventLogKinds.StepDone, onec.Code, new { origin = HrEventDoneOrigins.Source, referenceDate });
        Advance(now, today, terms, null);
        return true;
    }

    /// <summary>
    /// Повторна передача результату події в справу Onboarding (ревʼю PR 4, «загублений наказ оформлено»): <c>onec</c> виконано в події (вручну чи адаптером), а
    /// справа «наказ оформлено» не має — <c>hr-events.order-registered</c> ще раз (<see cref="OrderPropagatedAt"/>); прийом з виконаним чи пропущеним
    /// <c>docnet</c>, а пункти кроку 5 справи ще відкриті, — <c>hr-events.order-signed</c> ще раз (<see cref="SignedPropagatedAt"/>). Кожне — не частіше за раз
    /// на подію: обробник Onboarding ідемпотентний, а другий пропуск (справу закрито, немає категорії) лишається видимим у справі. Лише жива чи виконана подія з
    /// активною справою-джерелом. Повертає true, якщо щось передано.
    /// </summary>
    public bool PropagateToSource(HrEventSourceState s, DateTimeOffset now)
    {
        if (Status == HrEventStatuses.Cancelled || !HrEventSourceRefs.IsOnboarding(SourceRef) || s.Status != HrEventSourceStatuses.Active) return false;
        var changed = false;
        var onec = _steps.FirstOrDefault(x => x.Code == HrEventSteps.OneC);
        if (OrderPropagatedAt is null && s.OrderAckAt is null
            && onec is { Status: HrEventStepStatuses.Done, DoneOrigin: HrEventDoneOrigins.Manual or HrEventDoneOrigins.Adapter, ReferenceDate: { } registeredOn })
        {
            OrderPropagatedAt = now;
            Raise(new HrEventOrderRegistered(Id, Kind, SourceRef, registeredOn));
            changed = true;
        }
        var docnet = _steps.FirstOrDefault(x => x.Code == HrEventSteps.DocNet);
        if (Kind == HrEventKinds.Hire && SignedPropagatedAt is null && s.SignPending && docnet is not null && HrEventStepStatuses.IsClosed(docnet.Status))
        {
            SignedPropagatedAt = now;
            Raise(new HrEventOrderSigned(Id, Kind, SourceRef, docnet.Status == HrEventStepStatuses.Skipped));
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Скасувати вручну можна ручну подію без джерела, а також подію, джерело якої скасовано чи не знайдено (кадровик вирішує сам, PR 4).
    /// </summary>
    public bool CanCancelManually =>
        (Origin == HrEventOrigins.Manual && SourceRef is null) || SourceStatus is HrEventSourceStatuses.Cancelled or HrEventSourceStatuses.Missing;

    /// <summary>Ретенція: примітки, причини скасування й пропуску стираються; особа, дати й номер наказу лишаються. Лог <c>purged</c> і <c>hr-events.purged</c>.</summary>
    public bool Purge(DateTimeOffset now)
    {
        if (IsLive || PurgedAt is not null) return false;
        Note = "";
        CancelReason = "";
        foreach (var step in _steps) step.Wipe();
        PurgedAt = now;
        AddLog(now, null, HrEventLogKinds.Purged, null, null);
        Raise(new HrEventPurged(Id));
        return true;
    }

    public void EnsureLive()
    {
        if (!IsLive) throw new AppException("hr_event_closed", "Подію вже закрито.", 409);
    }

    /// <summary>Стати виконавцем. Повторне взяття своєю ж подією нічого не змінює (без запису в історії): повертає <c>false</c>.</summary>
    public bool Claim(Guid userId, DateTimeOffset now)
    {
        EnsureLive();
        if (HandlerUserId == userId) return false;
        HandlerUserId = userId;
        AddLog(now, userId, HrEventLogKinds.Claimed, null, null);
        return true;
    }

    private HrEventStep CurrentOf(string code)
    {
        EnsureLive();
        var active = Active;
        if (active is null || active.Code != code) throw new AppException("invalid_step", "Цей крок зараз не активний.", 409);
        return active;
    }

    /// <summary>Закриває активний крок <paramref name="code"/> і активує наступний (або завершує подію).</summary>
    public void CompleteStep(
        string code, string origin, Guid? by, DateTimeOffset now, DateOnly today, HrEventTerms terms, string? reference, DateOnly? referenceDate, string noteCipher)
    {
        var step = CurrentOf(code);
        if (ReferenceProblem(code, origin, reference, referenceDate, today) is { } problem) throw problem;
        step.Complete(origin, by, now, reference, referenceDate, noteCipher);
        if (code == HrEventSteps.Confirm) MismatchCode = null;
        AddLog(now, by, HrEventLogKinds.StepDone, code, new { origin, referenceDate });
        if (code == HrEventSteps.OneC) OpenAccessChange(today, terms);
        // Наказ, внесений у події (не з джерела), — у джерело (Onboarding): «наказ оформлено», пункти кроку 4; підписання — пункти кроку 5.
        if (code == HrEventSteps.OneC && origin is HrEventDoneOrigins.Manual or HrEventDoneOrigins.Adapter && referenceDate is { } registeredOn)
            Raise(new HrEventOrderRegistered(Id, Kind, SourceRef, registeredOn));
        if (code == HrEventSteps.DocNet) Raise(new HrEventOrderSigned(Id, Kind, SourceRef, false));
        Advance(now, today, terms, by);
    }

    /// <summary>
    /// Наказ про переведення зареєстровано: ІТ має змінити доступи. Строк — робочі дні після дати переведення або реєстрації, що пізніше. Уже виконана задача
    /// після повернення й повторного закриття кроку не відкривається знову.
    /// </summary>
    private void OpenAccessChange(DateOnly today, HrEventTerms terms)
    {
        if (Kind != HrEventKinds.Transfer || AccessStatus is not null) return;
        AccessStatus = HrEventAccessStates.Open;
        var dueOn = WorkingDays.Add(EffectiveDate > today ? EffectiveDate : today, terms.AccessDays);
        AccessDueOn = dueOn;
        Raise(new HrEventAccessChangeOpened(Id, DepartmentId, TargetDepartmentId, PersonId, dueOn));
    }

    private void DropAccessChange()
    {
        if (AccessStatus != HrEventAccessStates.Open) return;
        AccessStatus = null;
        AccessDueOn = null;
    }

    /// <summary>ІТ змінив доступи. Подію могли вже завершити: задача від цього не залежить.</summary>
    public void CompleteAccessChange(Guid by, DateTimeOffset now)
    {
        if (AccessStatus != HrEventAccessStates.Open) throw new AppException("access_change_closed", "Доступи вже позначено як змінені або наказ повернуто.", 409);
        AccessStatus = HrEventAccessStates.Done;
        AccessDoneAt = now;
        AccessDoneBy = by;
        AddLog(now, by, HrEventLogKinds.AccessChanged, null, null);
    }

    /// <summary>Номер і дата закриття кроку не проходять правил <see cref="CompleteStep"/>: помилка (не кидається) або null. Адаптер перевіряє відповідь до змін.</summary>
    public AppException? ReferenceProblem(string code, string origin, string? reference, DateOnly? referenceDate, DateOnly today)
    {
        if (code == HrEventSteps.OneC && origin != HrEventDoneOrigins.Source && (string.IsNullOrWhiteSpace(reference) || referenceDate is null))
            return new AppException("reference_required", "Вкажіть номер і дату наказу.", 422);
        if (code == HrEventSteps.DocNet && string.IsNullOrWhiteSpace(reference))
            return new AppException("reference_required", "Вкажіть номер документа DocNet.", 422);
        if (reference is not null && !HrEventReference.IsValid(reference))
            return new AppException("validation", "Номер: до 64 символів — літери, цифри, пробіл, «№», «/», «-», «.» і хоча б одна цифра.", 422);
        if (referenceDate is { } rd && origin != HrEventDoneOrigins.Source && !HrEventReference.DateIsPlausible(rd, EffectiveDate, today))
            return new AppException("validation",
                $"Дата наказу має бути не раніше ніж за {HrEventReference.MaxDateYears} рік до дати події й не пізніше ніж через {HrEventReference.MaxDateYears} рік від сьогодні.", 422);
        return null;
    }

    /// <summary>Пропуск активного кроку з причиною (лише <c>docnet</c>).</summary>
    public void SkipStep(string code, Guid? by, DateTimeOffset now, DateOnly today, HrEventTerms terms, string reasonCipher)
    {
        if (code != HrEventSteps.DocNet) throw new AppException("invalid_step", "Пропустити можна лише крок DocNet.", 409);
        var step = CurrentOf(code);
        if (string.IsNullOrEmpty(reasonCipher)) throw new AppException("reason_required", "Вкажіть причину пропуску.", 422);
        step.Skip(HrEventDoneOrigins.Manual, by, now, reasonCipher);
        AddLog(now, by, HrEventLogKinds.StepSkipped, code, null);
        Raise(new HrEventOrderSigned(Id, Kind, SourceRef, true));
        Advance(now, today, terms, by);
    }

    /// <summary>Повертає останній виконаний крок, поки подія не завершена.</summary>
    public void ReopenStep(string code, Guid? by, DateTimeOffset now, DateOnly today, HrEventTerms terms)
    {
        EnsureLive();
        var last = _steps.Where(s => HrEventStepStatuses.IsClosed(s.Status)).OrderBy(s => s.Seq).LastOrDefault();
        if (last is null || last.Code != code) throw new AppException("invalid_step", "Повернути можна лише останній виконаний крок.", 409);
        if (last.Code == HrEventSteps.OneC && last.DoneOrigin == HrEventDoneOrigins.Source)
            throw new AppException("step_closed_by_source", "Наказ оформлено в джерелі: виправте його там.", 409);
        // Подія зі справою Onboarding: «наказ оформлено» вже пішов у справу (hr-events.order-registered) чи піде повторною передачею. Повернення onec
        // відкрило б гонку: стрічка побачила б позначку справи, поставлену цією ж подією, і закрила б крок «з джерела» (ревʼю PR 4). Тож лише 409.
        if (last.Code == HrEventSteps.OneC && (SourceOrderAckSeenAt is not null || HrEventSourceRefs.IsOnboarding(SourceRef)))
            throw new AppException("order_already_propagated", "Справа вже має «наказ оформлено» з цієї події: виправте наказ і справу, а не подію.", 409);
        if (Active is { } current)
        {
            // Розбіжність стосується саме кроку confirm: повернули попередній — звірка почнеться заново.
            if (current.Code == HrEventSteps.Confirm) MismatchCode = null;
            current.Deactivate();
        }
        if (last.Code == HrEventSteps.OneC) DropAccessChange();
        last.Reopen(now, today, terms.DueOn(last.Code, today, EffectiveDate));
        AddLog(now, by, HrEventLogKinds.StepReopened, code, null);
        Recalc(now);
    }

    public void Cancel(Guid? by, DateTimeOffset now, string reasonCipher)
    {
        EnsureLive();
        if (!CanCancelManually)
            throw new AppException("not_manual_origin", "Скасувати вручну можна лише ручну подію без джерела або подію, джерело якої скасовано чи не знайдено.", 409);
        if (string.IsNullOrEmpty(reasonCipher)) throw new AppException("reason_required", "Вкажіть причину скасування.", 422);
        CancelReason = reasonCipher;
        CloseCancelled(by, now, null);
    }

    /// <summary>Скасування: поточний крок більше не виконується (термін і прострочення не діють), лог і <c>hr-events.closed</c>.</summary>
    private void CloseCancelled(Guid? by, DateTimeOffset now, string? reason)
    {
        Active?.Deactivate();
        DropAccessChange();
        Status = HrEventStatuses.Cancelled;
        CancelledAt = now;
        CurrentStep = null;
        AddLog(now, by, HrEventLogKinds.Cancelled, null, reason is null ? null : new { reason });
        Raise(new HrEventClosed(Id, SourceRef, Status));
    }

    /// <summary>Крок <c>onec</c> виконано (наказ внесено в 1С будь-яким шляхом).</summary>
    public bool OrderRegistered => _steps.Any(s => s.Code == HrEventSteps.OneC && HrEventStepStatuses.IsClosed(s.Status));

    /// <summary>Джерело події — запит HR (<c>hradmin.hr_request:{id}</c>).</summary>
    public static string RequestSourceRef(Guid requestId) => $"hradmin.hr_request:{requestId}";

    /// <summary>
    /// Погоджений запит HR скасовано: подія з цього запиту скасовується, поки наказ не внесено в 1С; після — 409 <c>hr_event_registered</c>
    /// (наказ треба скасувати в 1С, сама подія цього не робить). Причина — лише код в історії (текст причини лишається в запиті). Закрита подія — без змін (false).
    /// </summary>
    public bool CancelByRequest(Guid? by, DateTimeOffset now, string reason = HrEventCancelCodes.RequestCancelled)
    {
        if (!IsLive) return false;
        if (OrderRegistered)
            throw new AppException("hr_event_registered", "Наказ за цим запитом уже внесено в 1С (кадрова подія): спершу скасуйте наказ.", 409);
        CloseCancelled(by, now, reason);
        return true;
    }

    /// <summary>Прострочений <c>confirm</c>: зміну в копії 1С не знайдено (раз на код).</summary>
    public bool FlagMismatch(string code, DateTimeOffset now)
    {
        if (MismatchCode == code) return false;
        MismatchCode = code;
        AddLog(now, null, HrEventLogKinds.Mismatch, CurrentStep, new { code });
        return true;
    }

    /// <summary>
    /// Розбіжність з копією 1С від звірки (<c>date_differs</c>, <c>position_differs</c>): позначка й подія <c>hr-events.mismatch</c> раз на код.
    /// </summary>
    public bool FlagReconcileMismatch(string code, DateTimeOffset now)
    {
        if (!FlagMismatch(code, now)) return false;
        Raise(new HrEventMismatch(Id, code, DepartmentId, HandlerUserId));
        return true;
    }

    /// <summary>Наступна звірка вже не бачить розбіжності (<c>date_differs</c>, <c>position_differs</c>): позначку знято. <c>not_found_after_days</c> не знімається.</summary>
    public bool ClearReconcileMismatch(DateTimeOffset now)
    {
        if (MismatchCode is not (HrEventMismatchCodes.DateDiffers or HrEventMismatchCodes.PositionDiffers)) return false;
        var code = MismatchCode;
        MismatchCode = null;
        AddLog(now, null, HrEventLogKinds.Reconciled, CurrentStep, new { cleared = code });
        return true;
    }

    /// <summary>Звірка з копією 1С знайшла зміну: <c>confirm</c> закривається з <c>done_origin = reconcile</c>, подія — <c>done</c>.</summary>
    public void ConfirmByReconcile(DateTimeOffset now, DateOnly today, HrEventTerms terms) =>
        CompleteStep(HrEventSteps.Confirm, HrEventDoneOrigins.Reconcile, null, now, today, terms, null, null, "");

    /// <summary>Адаптер прийняв наказ (<c>accepted</c>): крок чекає відповіді (<c>waiting_adapter</c>) з id у зовнішній системі.</summary>
    public void AdapterAccepted(string code, string? externalRef, DateTimeOffset now)
    {
        var step = CurrentOf(code);
        step.WaitForAdapter(externalRef);
        AddLog(now, null, HrEventLogKinds.AdapterSubmitted, code, null);
    }

    /// <summary>Адаптер зареєстрував наказ (документ): крок <c>done</c> з <c>done_origin = adapter</c>, номером і датою від адаптера.</summary>
    public void AdapterRegistered(string code, string? reference, DateOnly? referenceDate, DateTimeOffset now, DateOnly today, HrEventTerms terms) =>
        CompleteStep(code, HrEventDoneOrigins.Adapter, null, now, today, terms, reference, referenceDate ?? today, "");

    /// <summary>
    /// Невдала спроба адаптера: <paramref name="terminal"/> (відмова) чи вичерпано <paramref name="maxAttempts"/> — крок <c>failed</c> (вхідна дія кадровику,
    /// ручне закриття лишається). Повертає true, якщо крок став <c>failed</c>.
    /// </summary>
    public bool AdapterAttemptFailed(string code, string? errorCode, bool terminal, int maxAttempts, DateTimeOffset now)
    {
        var step = CurrentOf(code);
        if (!step.AttemptFailed(terminal, maxAttempts)) return false;
        AddLog(now, null, HrEventLogKinds.AdapterFailed, code, new { error = errorCode });
        return true;
    }

    /// <summary>Повтор кроку, на якому адаптер не впорався: крок знову активний, лічильник спроб — з нуля.</summary>
    public void RetryAdapter(string code, Guid? by, DateTimeOffset now)
    {
        var step = CurrentOf(code);
        if (step.Status != HrEventStepStatuses.Failed) throw new AppException("invalid_step", "Повторити можна лише крок, на якому адаптер не впорався.", 409);
        step.ResetAdapter();
        AddLog(now, by, HrEventLogKinds.StepReopened, code, new { retry = true });
    }

    public void RaiseOverdue(HrEventStep step) => Raise(new HrEventStepOverdue(Id, step.Code, DepartmentId, HandlerUserId, step.ActivatedAt));

    private void Advance(DateTimeOffset now, DateOnly today, HrEventTerms terms, Guid? by)
    {
        var next = _steps.Where(s => s.Status == HrEventStepStatuses.Pending).OrderBy(s => s.Seq).FirstOrDefault();
        next?.Activate(now, today, terms.DueOn(next.Code, today, EffectiveDate));
        Recalc(now);
        if (Status != HrEventStatuses.Done) return;
        AddLog(now, by, HrEventLogKinds.Done, null, null);
        Raise(new HrEventClosed(Id, SourceRef, Status));
    }

    /// <summary>Статус з кроків: до виконаного <c>onec</c> — <c>open</c>, далі <c>in_progress</c>, активний <c>confirm</c> — <c>awaiting_confirmation</c>.</summary>
    private void Recalc(DateTimeOffset now)
    {
        var active = Active;
        if (active is null)
        {
            if (_steps.All(s => HrEventStepStatuses.IsClosed(s.Status)))
            {
                Status = HrEventStatuses.Done;
                DoneAt = now;
            }
            CurrentStep = null;
            return;
        }
        CurrentStep = active.Code;
        DoneAt = null;
        var onecDone = _steps.Any(s => s.Code == HrEventSteps.OneC && HrEventStepStatuses.IsClosed(s.Status));
        Status = active.Code == HrEventSteps.Confirm ? HrEventStatuses.AwaitingConfirmation : onecDone ? HrEventStatuses.InProgress : HrEventStatuses.Open;
    }

    /// <summary>Записи однієї дії отримують строго зростаючий час (крок 1 мкс — точність timestamptz), бо історію сортуємо
    /// за <c>at</c>, а UUIDv7 в межах однієї мілісекунди не впорядкований.</summary>
    private void AddLog(DateTimeOffset at, Guid? by, string kind, string? step, object? data)
    {
        if (_log.Count > 0 && at <= _log[^1].At) at = _log[^1].At.AddTicks(10);
        _log.Add(new HrEventLog(Id, at, by, kind, step, data is null ? "{}" : JsonSerializer.Serialize(data, LogJson)));
    }

    private static readonly JsonSerializerOptions LogJson = new(JsonSerializerDefaults.Web);
}

/// <summary>Крок події: унікальний <c>(event_id, code)</c>. Примітка й причина пропуску — шифр.</summary>
public sealed class HrEventStep : Entity
{
    public Guid EventId { get; private set; }
    public string Code { get; private set; } = "";
    public int Seq { get; private set; }
    public string Status { get; private set; } = HrEventStepStatuses.Pending;
    public DateTimeOffset? ActivatedAt { get; private set; }
    public DateOnly? DueOn { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }
    public Guid? DoneBy { get; private set; }
    public string? DoneOrigin { get; private set; }
    public string? Reference { get; private set; }
    public DateOnly? ReferenceDate { get; private set; }
    public string? ExternalRef { get; private set; }
    [Sensitive] public string Note { get; private set; } = "";
    [Sensitive] public string SkipReason { get; private set; } = "";

    /// <summary>Коли повідомили про прострочення (раз на активацію; повернення кроку скидає).</summary>
    public DateOnly? OverdueNotifiedOn { get; private set; }

    /// <summary>Невдалі спроби адаптера 1С/DocNet поспіль (Settings <c>hr-events.adapter-max-attempts</c>); активація кроку скидає.</summary>
    public int AdapterAttempts { get; private set; }

    private HrEventStep() { }

    public HrEventStep(Guid eventId, string code, int seq)
    {
        EventId = eventId;
        Code = code;
        Seq = seq;
    }

    public bool IsCurrent => HrEventStepStatuses.Current.Contains(Status);
    public bool IsOverdue(DateOnly today) => IsCurrent && DueOn is { } due && due < today;

    public void Activate(DateTimeOffset now, DateOnly today, DateOnly dueOn)
    {
        Status = HrEventStepStatuses.Active;
        ActivatedAt = now;
        DueOn = dueOn;
        OverdueNotifiedOn = null;
        AdapterAttempts = 0;
        ExternalRef = null;
    }

    public void WaitForAdapter(string? externalRef)
    {
        Status = HrEventStepStatuses.WaitingAdapter;
        ExternalRef = string.IsNullOrWhiteSpace(externalRef) ? null : externalRef.Trim();
        AdapterAttempts = 0;
    }

    /// <summary>Спроба адаптера не вдалася: відмова чи вичерпано спроби — <c>failed</c> (true); інакше крок лишається, де був.</summary>
    public bool AttemptFailed(bool terminal, int maxAttempts)
    {
        AdapterAttempts++;
        if (!terminal && AdapterAttempts < Math.Max(1, maxAttempts)) return false;
        Status = HrEventStepStatuses.Failed;
        return true;
    }

    public void ResetAdapter()
    {
        Status = HrEventStepStatuses.Active;
        AdapterAttempts = 0;
        ExternalRef = null;
    }

    public void Deactivate()
    {
        Status = HrEventStepStatuses.Pending;
        ActivatedAt = null;
        DueOn = null;
        OverdueNotifiedOn = null;
        AdapterAttempts = 0;
        ExternalRef = null;
    }

    public void Complete(string origin, Guid? by, DateTimeOffset now, string? reference, DateOnly? referenceDate, string noteCipher)
    {
        Status = HrEventStepStatuses.Done;
        DoneOrigin = origin;
        DoneBy = by;
        DoneAt = now;
        Reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        ReferenceDate = referenceDate;
        Note = noteCipher;
    }

    public void Skip(string origin, Guid? by, DateTimeOffset now, string reasonCipher)
    {
        Status = HrEventStepStatuses.Skipped;
        DoneOrigin = origin;
        DoneBy = by;
        DoneAt = now;
        SkipReason = reasonCipher;
    }

    public void Reopen(DateTimeOffset now, DateOnly today, DateOnly dueOn)
    {
        DoneOrigin = null;
        DoneBy = null;
        DoneAt = null;
        SkipReason = "";
        Reference = null;
        ReferenceDate = null;
        Note = "";
        Activate(now, today, dueOn);
    }

    public void MarkOverdueNotified(DateOnly today) => OverdueNotifiedOn = today;

    /// <summary>Ретенція: примітка й причина пропуску стираються; номер і дата наказу лишаються (це не ПД).</summary>
    public void Wipe()
    {
        Note = "";
        SkipReason = "";
    }
}

/// <summary>Історія події: лише коди, дати й id (<c>data</c>). Сама історія в change_log не пишеться.</summary>
public sealed class HrEventLog : Entity
{
    public Guid EventId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public Guid? ByUserId { get; private set; }
    public string Kind { get; private set; } = "";
    public string? Step { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private HrEventLog() { }

    public HrEventLog(Guid eventId, DateTimeOffset at, Guid? by, string kind, string? step, string dataJson)
    {
        EventId = eventId;
        At = at;
        ByUserId = by;
        Kind = kind;
        Step = step;
        DataJson = dataJson;
    }
}
