using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Domain;

public static class RegistrationStatuses
{
    public const string Conscript = "conscript";
    public const string Liable = "liable";
    public const string Reservist = "reservist";
    public const string NotRegistered = "not_registered";
    public const string Removed = "removed";

    public static readonly IReadOnlyList<string> All = [Conscript, Liable, Reservist, NotRegistered, Removed];
}

public static class ServiceStatuses
{
    public const string None = "none";
    public const string Mobilized = "mobilized";
    public const string Demobilized = "demobilized";

    public static readonly IReadOnlyList<string> All = [None, Mobilized, Demobilized];
}

public static class MilitaryChangeKinds
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string StatusChanged = "status_changed";
    public const string ReservationChanged = "reservation_changed";
    public const string DeferralChanged = "deferral_changed";
    public const string Mobilized = "mobilized";
    public const string Demobilized = "demobilized";
    public const string Removed = "removed";
    public const string Restored = "restored";
}

/// <summary>Коди полів запису військового обліку (в журналі змін: лише коди, значення — зашифровані).</summary>
public static class MilitaryFields
{
    public const string RegistrationStatus = "registration_status";
    public const string ServiceStatus = "service_status";
    public const string Reserved = "reserved";
    public const string ReservedFrom = "reserved_from";
    public const string ReservedUntil = "reserved_until";
    public const string MobilizedOn = "mobilized_on";
    public const string DemobilizedOn = "demobilized_on";
    public const string Deferred = "deferred";
    public const string DeferredUntil = "deferred_until";
    public const string Tcc = "tcc";
    public const string ReservationRef = "reservation_ref";
}

/// <summary>
/// Запис військового обліку працівника (копія 1С, ADR-0017). <b>Усі</b> доменні поля — <c>[Sensitive]</c>: у <c>audit.change_log</c> лише назви
/// полів. ТЦК й номер рішення про бронювання — шифр <c>v1:</c> (<c>hradmin.military_record:{id}:tcc|reservation_ref</c>), шифрує сервіс застосунку.
/// Особа — <c>person_id</c> без зовнішнього ключа між схемами.
/// </summary>
public sealed class MilitaryRecord : Entity
{
    public string Source { get; private set; } = "";
    [Sensitive] public string ExtRef { get; private set; } = "";
    [Sensitive] public Guid PersonId { get; private set; }

    /// <summary>Знімок основного місця роботи: маршрут і область (оновлюється імпортом і щоденною джобою).</summary>
    [Sensitive] public Guid? DepartmentId { get; private set; }

    [Sensitive] public string RegistrationStatus { get; private set; } = RegistrationStatuses.NotRegistered;
    [Sensitive] public string ServiceStatus { get; private set; } = ServiceStatuses.None;
    [Sensitive] public bool Reserved { get; private set; }
    [Sensitive] public DateOnly? ReservedFrom { get; private set; }
    [Sensitive] public DateOnly? ReservedUntil { get; private set; }
    [Sensitive] public DateOnly? MobilizedOn { get; private set; }
    [Sensitive] public DateOnly? DemobilizedOn { get; private set; }
    /// <summary>Відстрочка від призову (Q-324), окремо від бронювання. Підставу навмисно не зберігаємо: вона може розкрити здоров'я чи сімейний стан.</summary>
    [Sensitive] public bool Deferred { get; private set; }

    /// <summary>Відстрочка чинна до; null — строку в джерелі немає.</summary>
    [Sensitive] public DateOnly? DeferredUntil { get; private set; }
    [Sensitive] public string Tcc { get; private set; } = "";
    [Sensitive] public string ReservationRef { get; private set; } = "";
    public Guid ImportId { get; private set; }
    [Sensitive] public DateTimeOffset? RemovedFromSourceAt { get; private set; }

    private MilitaryRecord() { }

    public MilitaryRecord(Guid id, string source, string extRef, Guid importId)
    {
        Id = id;
        Source = source;
        ExtRef = extRef;
        ImportId = importId;
    }

    public void Set(
        Guid personId, Guid? departmentId, string registrationStatus, string serviceStatus, bool reserved, DateOnly? reservedFrom, DateOnly? reservedUntil,
        DateOnly? mobilizedOn, DateOnly? demobilizedOn, string tccCipher, string reservationRefCipher, Guid importId)
    {
        PersonId = personId;
        DepartmentId = departmentId;
        RegistrationStatus = registrationStatus;
        ServiceStatus = serviceStatus;
        Reserved = reserved;
        ReservedFrom = reservedFrom;
        ReservedUntil = reservedUntil;
        MobilizedOn = mobilizedOn;
        DemobilizedOn = demobilizedOn;
        Tcc = tccCipher;
        ReservationRef = reservationRefCipher;
        ImportId = importId;
    }

    public void SetDeferral(bool deferred, DateOnly? until) => (Deferred, DeferredUntil) = (deferred, deferred ? until : null);

    public void SetDepartment(Guid? departmentId) => DepartmentId = departmentId;

    public void MarkRemoved(DateTimeOffset at) => RemovedFromSourceAt = at;
    public void Restore() => RemovedFromSourceAt = null;

    public bool IsLive => RemovedFromSourceAt is null;
}

/// <summary>Журнал змін запису: коди змінених полів і зашифроване «було/стало» тільки для них. Сам журнал не пишеться в change_log.</summary>
public sealed class MilitaryChange : Entity
{
    [Sensitive] public Guid RecordId { get; private set; }
    public Guid? ImportId { get; private set; }
    public DateTimeOffset At { get; private set; }
    [Sensitive] public string Kind { get; private set; } = "";
    [Sensitive] public string[] Fields { get; private set; } = [];

    /// <summary>Шифр JSON «було/стало» (<c>hradmin.military_change:{id}:values</c>).</summary>
    [Sensitive] public string Values { get; private set; } = "";

    private MilitaryChange() { }

    public MilitaryChange(Guid id, Guid recordId, Guid? importId, DateTimeOffset at, string kind, string[] fields, string valuesCipher)
    {
        Id = id;
        RecordId = recordId;
        ImportId = importId;
        At = at;
        Kind = kind;
        Fields = fields;
        Values = valuesCipher;
    }
}

/// <summary>Журнал обміну з 1С (ADR-0011): хто, коли, через який адаптер, підсумок і помилки (рядок і код, без значень).</summary>
public sealed class MilitaryImport : Entity
{
    public string Adapter { get; private set; } = "";
    public string Source { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }
    public int Created { get; private set; }
    public int Updated { get; private set; }
    public int Removed { get; private set; }
    public int Rejected { get; private set; }
    public string ErrorsJson { get; private set; } = "[]";

    private MilitaryImport() { }

    public MilitaryImport(Guid id, string adapter, string source, DateTimeOffset startedAt, Guid? byUserId, bool dryRun)
    {
        Id = id;
        Adapter = adapter;
        Source = source;
        StartedAt = startedAt;
        ByUserId = byUserId;
        DryRun = dryRun;
    }

    public void Finish(DateTimeOffset at, int created, int updated, int removed, int rejected, string errorsJson)
    {
        FinishedAt = at;
        Created = created;
        Updated = updated;
        Removed = removed;
        Rejected = rejected;
        ErrorsJson = errorsJson;
    }
}

public static class DeadlineStatuses
{
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Closed = "closed";
    public const string Superseded = "superseded";
}

public static class DeadlineCloseReasons
{
    public const string SourceRemoved = "source_removed";
    public const string DateChanged = "date_changed";
    public const string EmploymentEnded = "employment_ended";
    public const string Resolved = "resolved";
}

/// <summary>
/// Строк (кінець договору, випробувального терміну, умови, декрету чи бронювання), за яким рахуються пороги. Ключ джерела
/// (<see cref="SourceRef"/>) стабільний; нова дата створює новий рядок (<c>(source_ref, due_on)</c> унікальний), старий стає <c>superseded</c>.
/// Для бронювання (<c>area = military</c>) рядок не пишеться в change_log.
/// </summary>
public sealed class Deadline : Entity
{
    public string Area { get; private set; } = DeadlineAreas.Employment;
    public string Kind { get; private set; } = "";
    public string SourceRef { get; private set; } = "";
    public Guid PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public DateOnly DueOn { get; private set; }
    public string Status { get; private set; } = DeadlineStatuses.Active;
    public string? ClosedReason { get; private set; }

    /// <summary>Знімок адресата-керівника (null — зв'язку з обліковим записом немає, Q-33: «керівника не повідомлено»).</summary>
    public Guid? ManagerUserId { get; private set; }

    private Deadline() { }

    public Deadline(string area, string kind, string sourceRef, Guid personId, Guid? employmentId, Guid? departmentId, DateOnly dueOn, Guid? managerUserId)
    {
        Area = area;
        Kind = kind;
        SourceRef = sourceRef;
        PersonId = personId;
        EmploymentId = employmentId;
        DepartmentId = departmentId;
        DueOn = dueOn;
        ManagerUserId = managerUserId;
    }

    public bool IsMilitary => Area == DeadlineAreas.Military;
    public bool IsLive => Status is DeadlineStatuses.Active or DeadlineStatuses.Expired;

    public void SetPlacement(Guid? departmentId, Guid? managerUserId)
    {
        DepartmentId = departmentId;
        ManagerUserId = managerUserId;
    }

    public void Supersede()
    {
        Status = DeadlineStatuses.Superseded;
        ClosedReason = DeadlineCloseReasons.DateChanged;
    }

    public void Close(string reason)
    {
        Status = DeadlineStatuses.Closed;
        ClosedReason = reason;
    }

    public void Expire() => Status = DeadlineStatuses.Expired;

    /// <summary>Задачу строку відкрили знову: строк, закритий резолюцією, знову живий (прострочений, якщо дата минула), щоб джоба вела його далі.</summary>
    public void Reactivate(DateOnly today)
    {
        Status = DueOn < today ? DeadlineStatuses.Expired : DeadlineStatuses.Active;
        ClosedReason = null;
    }

    /// <summary>Записує крок і подію <c>hr-deadlines.step-reached</c> (одна транзакція з кроком).</summary>
    public DeadlineStep AddStep(int threshold, string status, IReadOnlyList<string> audiences, IReadOnlyList<Guid> recipientIds, string recipientsJson, DateTimeOffset at)
    {
        var step = new DeadlineStep(Id, threshold, status, audiences.ToArray(), recipientIds.ToArray(), recipientsJson, at);
        if (status == DeadlineStepStatuses.Sent && audiences.Count > 0)
            // Військовий строк: у outbox лише id, поріг і коди адресатів (дата кінця бронювання — військові дані).
            Raise(IsMilitary
                ? new HrDeadlineStepReached(Id, Area, null, threshold, audiences, DepartmentId, null)
                : new HrDeadlineStepReached(Id, Area, Kind, threshold, audiences, DepartmentId, DueOn));
        return step;
    }
}

public static class DeadlineStepStatuses
{
    public const string Sent = "sent";
    public const string Skipped = "skipped";
}

/// <summary>Крок порогу строку: унікальний <c>(deadline_id, threshold_days)</c> — ідемпотентність порогу.</summary>
public sealed class DeadlineStep : Entity
{
    public Guid DeadlineId { get; private set; }
    public int ThresholdDays { get; private set; }
    public string Status { get; private set; } = DeadlineStepStatuses.Sent;
    public string[] Audiences { get; private set; } = [];
    public Guid[] RecipientUserIds { get; private set; } = [];

    /// <summary>JSON «код адресата → id користувачів» (рішення HR Admin на момент кроку).</summary>
    public string Recipients { get; private set; } = "{}";

    public DateTimeOffset At { get; private set; }

    private DeadlineStep() { }

    public DeadlineStep(Guid deadlineId, int thresholdDays, string status, string[] audiences, Guid[] recipientUserIds, string recipients, DateTimeOffset at)
    {
        DeadlineId = deadlineId;
        ThresholdDays = thresholdDays;
        Status = status;
        Audiences = audiences;
        RecipientUserIds = recipientUserIds;
        Recipients = recipients;
        At = at;
    }
}

public static class ControlTaskStatuses
{
    public const string Open = "open";
    public const string Done = "done";
    public const string Dismissed = "dismissed";
    public const string AutoClosed = "auto_closed";
}

public static class ControlTaskStages
{
    public const string Task = "task";
    public const string Documents = "documents";
    public const string Submitted = "submitted";

    public static readonly IReadOnlyList<string> All = [Task, Documents, Submitted];
}

public static class ControlResolutions
{
    public const string NoLongerFound = "no_longer_found";
    public const string DateChanged = "date_changed";
    public const string RuleDisabled = "rule_disabled";
    public const string SourceRemoved = "source_removed";
    public const string EmploymentEnded = "employment_ended";

    // Резолюції кадровика.
    public const string Extended = "extended";
    public const string Ended = "ended";
    public const string MadePermanent = "made_permanent";
    public const string Returned = "returned";
    public const string Other = "other";
    public const string NotApplicable = "not_applicable";
    public const string CorrectIn1C = "correct_in_1c";
    public const string FixedIn1C = "fixed_in_1c";

    public static readonly IReadOnlyList<string> DeadlineResolutions = [Extended, Ended, MadePermanent, Returned, Other];
    public static readonly IReadOnlyList<string> ReservationResolutions = [Extended, Ended, Other];
    public static readonly IReadOnlyList<string> DismissReasons = [CorrectIn1C, NotApplicable, Other];
}

public static class ControlEventKinds
{
    public const string Opened = "opened";
    public const string Claimed = "claimed";
    public const string Staged = "staged";
    public const string Resolved = "resolved";
    public const string Dismissed = "dismissed";
    public const string Reopened = "reopened";
    public const string ReopenedByCheck = "reopened_by_check";
    public const string AutoClosed = "auto_closed";

    /// <summary>Дію над задачею, яку взяв інший виконавець, виконав інший користувач з тим самим дозволом в області: задача переходить до нього.</summary>
    public const string TakenOver = "taken_over";
}

/// <summary>
/// Задача контролю: за строком (<c>deadline</c>), подією військового обліку (<c>military</c>) чи знахідкою нічної перевірки (<c>data</c>).
/// Одна жива задача на знахідку: частковий унікальний <c>(kind, subject_key) where status in ('open','dismissed')</c>. Примітка — шифр.
/// Задачі військових дозволів у change_log не пишуться (вид і ключ розкривають факт військового обліку).
/// </summary>
public sealed class ControlTask : Entity
{
    public string Area { get; private set; } = ControlAreas.Data;
    public string Kind { get; private set; } = "";
    public string SubjectKey { get; private set; } = "";
    public Guid? DeadlineId { get; private set; }
    public Guid? PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }
    public Guid? MilitaryRecordId { get; private set; }
    public Guid? DepartmentId { get; private set; }

    /// <summary>Дозвіл того, хто виконує (<c>hradmin.deadline.handle</c>, <c>hradmin.data-check.*</c>, <c>hradmin.military.handle</c>).</summary>
    public string Permission { get; private set; } = "";

    public Guid? AssigneeUserId { get; private set; }
    public string Status { get; private set; } = ControlTaskStatuses.Open;
    public string? Stage { get; private set; }
    public DateOnly? DueOn { get; private set; }
    public DateOnly FirstSeenOn { get; private set; }
    public DateOnly LastSeenOn { get; private set; }
    public string? Resolution { get; private set; }
    [Sensitive] public string Note { get; private set; } = "";
    public DateTimeOffset? ClosedAt { get; private set; }
    public Guid? ClosedBy { get; private set; }

    /// <summary>Коли задача потрапила в ранковий дайджест (null — ще ні); лише для задач даних.</summary>
    public DateTimeOffset? NotifiedAt { get; private set; }

    private ControlTask() { }

    public ControlTask(
        string area, string kind, string subjectKey, string permission, Guid? departmentId, Guid? personId, Guid? employmentId, Guid? militaryRecordId,
        Guid? deadlineId, DateOnly? dueOn, DateOnly today, string? stage = null)
    {
        Area = area;
        Kind = kind;
        SubjectKey = subjectKey;
        Permission = permission;
        DepartmentId = departmentId;
        PersonId = personId;
        EmploymentId = employmentId;
        MilitaryRecordId = militaryRecordId;
        DeadlineId = deadlineId;
        DueOn = dueOn;
        FirstSeenOn = today;
        LastSeenOn = today;
        Stage = stage;
    }

    public bool IsMilitary => Area == ControlAreas.Military || Permission.StartsWith("hradmin.military.", StringComparison.Ordinal);
    public bool IsLive => Status is ControlTaskStatuses.Open or ControlTaskStatuses.Dismissed;

    public void RaiseOpened() => Raise(new HrControlTaskOpened(Id, Area, Kind, DepartmentId));
    public void RaiseMilitaryEvent() => Raise(new HrMilitaryEvent(Id));

    public void MarkNotified(DateTimeOffset at) => NotifiedAt = at;

    public void Seen(DateOnly today, Guid? departmentId)
    {
        LastSeenOn = today;
        DepartmentId = departmentId;
    }

    public void SetDue(DateOnly? dueOn) => DueOn = dueOn;

    public void Claim(Guid userId) => AssigneeUserId = userId;

    public void SetStage(string stage) => Stage = stage;

    public void SetNote(string noteCipher) => Note = noteCipher;

    public void Resolve(string resolution, Guid? by, DateTimeOffset at)
    {
        Status = ControlTaskStatuses.Done;
        Resolution = resolution;
        ClosedAt = at;
        ClosedBy = by;
    }

    public void Dismiss(string reason, Guid by, DateTimeOffset at)
    {
        Status = ControlTaskStatuses.Dismissed;
        Resolution = reason;
        ClosedAt = at;
        ClosedBy = by;
    }

    public void AutoClose(string resolution, DateTimeOffset at)
    {
        Status = ControlTaskStatuses.AutoClosed;
        Resolution = resolution;
        ClosedAt = at;
        ClosedBy = null;
    }

    public void Reopen(DateOnly today)
    {
        Status = ControlTaskStatuses.Open;
        Resolution = null;
        ClosedAt = null;
        ClosedBy = null;
        LastSeenOn = today;
        NotifiedAt = null;
    }
}

/// <summary>Історія задачі (без значень і ПІБ): подія, хто, резолюція.</summary>
public sealed class ControlTaskEvent : Entity
{
    public Guid TaskId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string Kind { get; private set; } = "";
    public Guid? ActorUserId { get; private set; }
    public string? Code { get; private set; }

    private ControlTaskEvent() { }

    public ControlTaskEvent(Guid taskId, DateTimeOffset at, string kind, Guid? actorUserId, string? code = null)
    {
        TaskId = taskId;
        At = at;
        Kind = kind;
        ActorUserId = actorUserId;
        Code = code;
    }
}

/// <summary>
/// Коди запусків у <c>check_run</c>. Військові фази пишуть окремі рядки (<c>military-*</c>, <c>data-check-military</c>): екран HR читає лише
/// невійськові, щоб кількості знахідок військового обліку не потрапляли до <c>hr_admin</c>.
/// </summary>
public static class CheckJobs
{
    public const string Deadlines = "deadlines";
    public const string MilitaryDeadlines = "military-deadlines";
    public const string MilitaryEvents = "military-events";
    public const string DataCheck = "data-check";
    public const string DataCheckMilitary = "data-check-military";
    public const string MilitarySync = "military-sync";
    public const string Retention = "retention";
    public const string PersonalDataReminder = "personal-data-reminder";

    /// <summary>Кадрові події: прострочені кроки (TDD «hr-events-orders»).</summary>
    public const string HrEventsDaily = "hr-events-daily";

    /// <summary>Кадрові події: синхронізація (фази <c>requests</c> — наздоганяння запитів HR, <c>adapters</c> — адаптери 1С і DocNet, <c>feed</c> — стрічка Onboarding).</summary>
    public const string HrEventsSync = "hr-events-sync";

    /// <summary>Кадрові події: нічна звірка з копією 1С (і та сама звірка після <c>org.imported</c>).</summary>
    public const string HrEventsNightly = "hr-events-nightly";

    /// <summary>Кадрові події: ретенція (фаза <c>retention</c> нічної джоби) — знеособлення закритих подій і чищення журналу обмінів.</summary>
    public const string HrEventsRetention = "hr-events-retention";
}

/// <summary>Запуск джоби (шапка «нічна перевірка · дата, час» і моніторинг): кількості й код помилки, без даних.</summary>
public sealed class CheckRun : Entity
{
    public string Job { get; private set; } = "";
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public int Found { get; private set; }
    public int Opened { get; private set; }
    public int Closed { get; private set; }
    public int Failed { get; private set; }
    public string? ErrorCode { get; private set; }
    public bool Manual { get; private set; }

    private CheckRun() { }

    public CheckRun(string job, DateTimeOffset startedAt, bool manual)
    {
        Job = job;
        StartedAt = startedAt;
        Manual = manual;
    }

    /// <summary>Ретенція видалила задачі й строки: Notifications прибирає їхні повідомлення (id, без даних).</summary>
    public void RaisePurged(IReadOnlyList<Guid> taskIds, IReadOnlyList<Guid> deadlineIds) => Raise(new HrControlPurged(taskIds, deadlineIds));

    public void Finish(DateTimeOffset at, int found, int opened, int closed, int failed, string? errorCode)
    {
        FinishedAt = at;
        Found = found;
        Opened = opened;
        Closed = closed;
        Failed = failed;
        ErrorCode = errorCode;
    }
}

/// <summary>
/// Надіслане нагадування працівнику про зміну облікових даних (ТЗ 3 §19, Q-309): після прийому й щороку в дату прийому. Лише особа й дата,
/// щоб не нагадати двічі; адреси й тексту тут немає.
/// </summary>
public sealed class PersonalDataReminder : Entity
{
    public Guid PersonId { get; private set; }
    public DateOnly DueOn { get; private set; }

    private PersonalDataReminder() { }

    public PersonalDataReminder(Guid personId, DateOnly dueOn)
    {
        PersonId = personId;
        DueOn = dueOn;
        Raise(new PersonalDataReminderDue(Id));
    }

    /// <summary>Скільки днів назад наздоганяємо пропущене (джоба не працювала, тогл щойно ввімкнено): старіше не розсилаємо.</summary>
    public const int CatchUpDays = 7;

    /// <summary>Не частіше ніж раз на стільки днів: після переведення з новою датою початку людина не отримує нагадування вдруге поспіль.</summary>
    public const int MinGapDays = 180;

    /// <summary>
    /// Дата нагадування у вікні [<paramref name="today"/> − <see cref="CatchUpDays"/>, <paramref name="today"/>]: день прийому або його річниця
    /// (29 лютого — 28 лютого в невисокосний рік). null — сьогодні нагадувати нема про що.
    /// </summary>
    public static DateOnly? DueDate(DateOnly start, DateOnly today)
    {
        for (var years = Math.Max(0, today.Year - start.Year - 1); years <= today.Year - start.Year; years++)
        {
            var due = start.AddYears(years);
            if (due <= today && due >= today.AddDays(-CatchUpDays)) return due;
        }
        return null;
    }
}
