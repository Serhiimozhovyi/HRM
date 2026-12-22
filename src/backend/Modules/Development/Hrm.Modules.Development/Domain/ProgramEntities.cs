using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Domain;

// ---- Зріз 2, PR 1: програми, правила автопризначення, тригери (ADR-0023). Лише id, коди й дати: імен і посад у develop немає. ----

public static class ProgramStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";
}

public static class EnrolmentStatuses
{
    public const string Active = "active";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";
}

public static class EnrolmentSources
{
    public const string Manual = "manual";
    public const string Rule = "rule";

    /// <summary>Дія «програма» ІПР (PR 3): <c>source_ref</c> — id плану.</summary>
    public const string Idp = "idp";
}

public static class EnrolmentCancelReasons
{
    public const string ByAdmin = "by_admin";
    public const string EmploymentEnded = "employment_ended";

    /// <summary>Дію «програма» вилучено з ІПР або план скасовано (PR 3).</summary>
    public const string IdpRemoved = "idp_removed";
}

/// <summary>
/// Тригери правил. <c>reserve</c> (людину внесено до резерву) і <c>mentor</c> (стала наставником наступника) нічого не призначають самі: правило дає пропозицію
/// координатору (<see cref="Proposed"/>), бо автоматичний курс розкрив би номінацію (Q-178, Q-368).
/// </summary>
public static class LearningTriggers
{
    public const string Hire = "hire";
    public const string Transfer = "transfer";
    public const string Manager = "manager";
    public const string Reserve = "reserve";
    public const string Mentor = "mentor";

    /// <summary>Став наставником новачка (Q-179): людина про це знає, тож курс призначається сам, на відміну від <see cref="Mentor"/>.</summary>
    public const string NewcomerMentor = "newcomer_mentor";

    public static readonly IReadOnlyList<string> Supported = [Hire, Transfer, Manager, Reserve, Mentor, NewcomerMentor];

    /// <summary>Тригери, за якими HRM лише пропонує навчання координатору. Подій тригерів і рядків застосування для них немає.</summary>
    public static readonly IReadOnlyList<string> Proposed = [Reserve, Mentor];

    /// <summary>Тригери, які утримує запобіжник проходу (прийоми — ніколи).</summary>
    public static readonly IReadOnlyList<string> Guarded = [Transfer, Manager];

    public static string HireRef(Guid employmentId) => $"hire:{employmentId}";

    /// <summary>Один раз на справу й наставника: повторний прохід події не дублює.</summary>
    public static string NewcomerMentorRef(Guid caseId, Guid personId) => $"newcomer_mentor:{caseId}:{personId}";

    /// <summary>
    /// Переведення з датою виявлення (за Києвом): повтор A→B→A→B у межах ретенції — нова подія; дублі в межах доби (імпорт і 07:00) відкидає
    /// унікальний <c>source_ref</c>.
    /// </summary>
    public static string TransferRef(Guid employmentId, Guid positionId, DateOnly detectedOn) => $"transfer:{employmentId}:{positionId}:{detectedOn:yyyy-MM-dd}";

    /// <summary>Призначення керівником з датою виявлення (за Києвом): повторне «став керівником» після зняття — нова подія, у межах доби — одна.</summary>
    public static string ManagerRef(Guid employmentId, DateOnly detectedOn) => $"manager:{employmentId}:{detectedOn:yyyy-MM-dd}";
}

public static class RuleTargets
{
    public const string Course = "course";
    public const string Program = "program";
}

public static class RuleStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Archived = "archived";
}

public static class TriggerRunReasons
{
    public const string Schedule = "schedule";
    public const string OrgImported = "org_imported";
}

public static class TriggerRunStatuses
{
    public const string Running = "running";
    public const string Finished = "finished";
    public const string Held = "held";
    public const string Confirmed = "confirmed";
    public const string Discarded = "discarded";
    public const string Failed = "failed";
}

public static class RuleOutcomes
{
    public const string Assigned = "assigned";
    public const string Enrolled = "enrolled";
    public const string SkippedExisting = "skipped_existing";
    public const string SkippedCompleted = "skipped_completed";
    public const string SkippedInactive = "skipped_inactive";
    public const string SkippedStale = "skipped_stale";
    public const string SkippedTargetArchived = "skipped_target_archived";

    /// <summary>Новачка виключено з автоматизації у справі адаптації.</summary>
    public const string SkippedExcluded = "skipped_excluded";

    public static readonly IReadOnlyList<string> All = [Assigned, Enrolled, SkippedExisting, SkippedCompleted, SkippedInactive, SkippedStale, SkippedTargetArchived, SkippedExcluded];
}

/// <summary>Переходи правила: <c>draft → active ⇄ paused → archived</c>; архів — з будь-якого, крім архіву.</summary>
public static class RuleLifecycle
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [RuleStatuses.Draft] = [RuleStatuses.Active, RuleStatuses.Archived],
        [RuleStatuses.Active] = [RuleStatuses.Paused, RuleStatuses.Archived],
        [RuleStatuses.Paused] = [RuleStatuses.Active, RuleStatuses.Archived],
        [RuleStatuses.Archived] = []
    };

    public static bool CanMove(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);

    /// <summary>
    /// Правило застосовується до події лише вперед (ADR-0023, п. 4): статус <c>active</c> на момент застосування і подію виявлено не раніше останньої
    /// активації. Події, оброблені під час паузи, для правила втрачені: після відновлення <c>activated_at</c> новий.
    /// </summary>
    public static bool AppliesTo(string status, DateTimeOffset? activatedAt, DateTimeOffset detectedAt) =>
        status == RuleStatuses.Active && activatedAt is { } at && at <= detectedAt;
}

/// <summary>Знімок основного місця роботи з попереднього проходу (рядок <c>placement_seen</c>).</summary>
public sealed record SeenPlacement(Guid EmploymentId, Guid DepartmentId, Guid PositionId, bool IsManager);

/// <summary>Основне місце роботи зараз (з Org) і ознака «керівник».</summary>
public sealed record ObservedPlacement(Guid PersonId, Guid EmploymentId, Guid DepartmentId, Guid PositionId, bool IsManager);

/// <summary>Прийом у вікні lookback: трудові відносини й дата початку (<c>NewHire</c> Org).</summary>
public sealed record HireInfo(Guid EmploymentId, DateOnly StartDate);

/// <summary>Виявлена подія тригера (ще не записана): <see cref="SourceRef"/> унікальний.</summary>
public sealed record DetectedTrigger(
    string Trigger, string SourceRef, Guid PersonId, Guid EmploymentId, Guid DepartmentId, Guid PositionId, Guid? PrevPositionId, DateOnly OccurredOn);

/// <summary>Результат звірки однієї особи: події й новий стан знімка.</summary>
public sealed record TriggerDiffResult(IReadOnlyList<DetectedTrigger> Events, SeenPlacement Snapshot, bool SnapshotChanged);

/// <summary>Звірка знімка з Org (ADR-0023, TDD «Правила й тригери», кроки 4–7). Чиста функція: юніт-тести на таблицях-прикладах.</summary>
public static class TriggerDiff
{
    /// <summary>Категорії посад «керівник» з <c>development.rules.manager-categories</c>: через кому, без регістру й пробілів по краях.</summary>
    public static IReadOnlySet<string> ParseCategories(string? setting) =>
        (setting ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(c => c.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

    /// <summary>«Керівник» = керівник підрозділу основного місця або категорія посади (без регістру) зі списку налаштування.</summary>
    public static bool IsManager(bool isDepartmentHead, string? positionCategory, IReadOnlySet<string> managerCategories) =>
        isDepartmentHead || (positionCategory is { } c && managerCategories.Contains(c.Trim().ToLowerInvariant()));

    /// <summary>
    /// Події для особи: <paramref name="hire"/> — прийом у вікні (подія <c>hire</c> з посадою й підрозділом основного місця); рядка знімка немає — створити,
    /// а якщо є прийом і особа — керівник, ще <c>manager</c>; змінилась посада — <c>transfer</c>; <c>is_manager</c> став істинним — <c>manager</c>.
    /// Лише підрозділ чи відносини змінились — оновити знімок без події (Q-176). Перший прохід (<paramref name="firstRun"/>) дає лише <c>hire</c>.
    /// </summary>
    public static TriggerDiffResult Detect(ObservedPlacement now, SeenPlacement? seen, HireInfo? hire, bool firstRun, DateOnly today)
    {
        var events = new List<DetectedTrigger>();
        var snapshot = new SeenPlacement(now.EmploymentId, now.DepartmentId, now.PositionId, now.IsManager);
        if (hire is { } h)
            events.Add(new DetectedTrigger(LearningTriggers.Hire, LearningTriggers.HireRef(h.EmploymentId), now.PersonId, h.EmploymentId, now.DepartmentId, now.PositionId, null,
                h.StartDate));
        if (firstRun) return new TriggerDiffResult(events, snapshot, seen != snapshot);
        if (seen is null)
        {
            if (hire is not null && now.IsManager)
                events.Add(new DetectedTrigger(LearningTriggers.Manager, LearningTriggers.ManagerRef(now.EmploymentId, today), now.PersonId, now.EmploymentId, now.DepartmentId, now.PositionId,
                    null, today));
            return new TriggerDiffResult(events, snapshot, true);
        }
        if (seen.PositionId != now.PositionId)
            events.Add(new DetectedTrigger(LearningTriggers.Transfer, LearningTriggers.TransferRef(now.EmploymentId, now.PositionId, today), now.PersonId, now.EmploymentId, now.DepartmentId,
                now.PositionId, seen.PositionId, today));
        if (now.IsManager && !seen.IsManager)
            events.Add(new DetectedTrigger(LearningTriggers.Manager, LearningTriggers.ManagerRef(now.EmploymentId, today), now.PersonId, now.EmploymentId, now.DepartmentId, now.PositionId,
                null, today));
        return new TriggerDiffResult(events, snapshot, seen != snapshot);
    }
}

/// <summary>Запобіжник проходу (дзеркало <c>ConfirmDeletes</c> імпорту Org): понад поріг переведень і керівників за прохід — <c>held</c>.</summary>
public static class TriggerGuard
{
    public const int DefaultThreshold = 50;

    public static bool Holds(int transfers, int managers, int threshold, bool anyActiveGuardedRule) => anyActiveGuardedRule && transfers + managers > threshold;

    /// <summary>
    /// Прохід чекає рішення адміністратора: утриманий запобіжником (<c>held</c>) або невдалий (<c>failed</c>), що встиг записати необроблені
    /// <c>transfer</c>/<c>manager</c> (<paramref name="pendingGuarded"/>). Невдалий прохід обробляється як утриманий: одна вхідна дія, confirm/discard.
    /// </summary>
    public static bool AwaitsDecision(string runStatus, bool pendingGuarded) =>
        runStatus == TriggerRunStatuses.Held || (runStatus == TriggerRunStatuses.Failed && pendingGuarded);

    /// <summary>
    /// Чи застосовувати подію проходу: лише з завершених; <c>transfer</c>/<c>manager</c> — з <c>finished</c> чи <c>confirmed</c>; <c>hire</c> і
    /// <c>newcomer_mentor</c> — з будь-якого завершеного (їх не утримуємо).
    /// </summary>
    public static bool Applicable(string trigger, string runStatus, DateTimeOffset? runFinishedAt) =>
        runFinishedAt is not null && (!LearningTriggers.Guarded.Contains(trigger)
            ? runStatus is TriggerRunStatuses.Finished or TriggerRunStatuses.Held or TriggerRunStatuses.Confirmed or TriggerRunStatuses.Discarded or TriggerRunStatuses.Failed
            : runStatus is TriggerRunStatuses.Finished or TriggerRunStatuses.Confirmed);
}

/// <summary>Повторна перевірка події на момент застосування (затримка після утримання чи паузи).</summary>
public static class RuleRecheck
{
    /// <summary>Подія застаріла: для <c>transfer</c> поточна посада знімка інша, для <c>manager</c> особа вже не керівник; рядка знімка немає — застаріла.</summary>
    public static bool IsStale(string trigger, Guid eventPositionId, SeenPlacement? current) => trigger switch
    {
        LearningTriggers.Transfer => current is null || current.PositionId != eventPositionId,
        LearningTriggers.Manager => current is null || !current.IsManager,
        _ => false
    };
}

/// <summary>Програма навчання: набір курсів каталогу (до 30) з видом і строком від старту. Без послідовності (Q-177).</summary>
public sealed class LearningProgram : Entity
{
    public const int MaxCourses = 30;

    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string Status { get; private set; } = ProgramStatuses.Active;
    public Guid CreatedByUserId { get; private set; }

    private LearningProgram() { }

    public LearningProgram(string title, string? description, Guid by)
    {
        Update(title, description);
        CreatedByUserId = by;
    }

    public void Update(string title, string? description)
    {
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
    }

    public void SetArchived(bool archived) => Status = archived ? ProgramStatuses.Archived : ProgramStatuses.Active;
}

/// <summary>Курс програми (PK програма + курс).</summary>
public sealed class ProgramCourse
{
    public Guid ProgramId { get; private set; }
    public Guid CourseId { get; private set; }
    public int Position { get; private set; }
    public string Kind { get; private set; } = Contracts.AssignmentKinds.Mandatory;
    public int? DueDays { get; private set; }

    private ProgramCourse() { }

    public ProgramCourse(Guid programId, Guid courseId, int position, string kind, int? dueDays)
    {
        ProgramId = programId;
        CourseId = courseId;
        Position = position;
        Kind = kind;
        DueDays = dueDays;
    }
}

/// <summary>
/// Запис особи на програму. <see cref="CourseIds"/> і <see cref="MandatoryCourseIds"/> — склад програми на момент запису (без архівних курсів): зміна
/// складу діє лише на нові записи, прогрес рахується за цим знімком.
/// </summary>
public sealed class ProgramEnrolment : Entity
{
    public Guid ProgramId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public string Source { get; private set; } = EnrolmentSources.Manual;
    public string? SourceRef { get; private set; }
    public DateOnly StartedOn { get; private set; }
    public string Status { get; private set; } = EnrolmentStatuses.Active;
    public DateOnly? CompletedOn { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }
    public Guid? ByUserId { get; private set; }
    public Guid[] CourseIds { get; private set; } = [];
    public Guid[] MandatoryCourseIds { get; private set; } = [];

    private ProgramEnrolment() { }

    public ProgramEnrolment(Guid programId, Guid personId, Guid departmentId, string source, string? sourceRef, DateOnly startedOn, Guid? by, Guid[] courseIds,
        Guid[] mandatoryCourseIds)
    {
        ProgramId = programId;
        PersonId = personId;
        DepartmentId = departmentId;
        Source = source;
        SourceRef = sourceRef;
        StartedOn = startedOn;
        ByUserId = by;
        CourseIds = courseIds;
        MandatoryCourseIds = mandatoryCourseIds;
    }

    public bool IsActive => Status == EnrolmentStatuses.Active;

    public void Complete(DateOnly on)
    {
        if (!IsActive) throw new AppException("enrolment_status_invalid", "Запис уже завершено чи скасовано.", 409);
        Status = EnrolmentStatuses.Completed;
        CompletedOn = on;
    }

    /// <summary>Факт заходу виправлено, і обов'язкові курси вже не всі пройдено: завершений запис знову активний.</summary>
    public bool Reopen()
    {
        if (Status != EnrolmentStatuses.Completed) return false;
        Status = EnrolmentStatuses.Active;
        CompletedOn = null;
        return true;
    }

    public void Cancel(DateTimeOffset now, string reason, Guid? by)
    {
        if (!IsActive) throw new AppException("enrolment_status_invalid", "Запис уже завершено чи скасовано.", 409);
        Status = EnrolmentStatuses.Cancelled;
        CancelledAt = now;
        CancelReason = reason;
        if (by is not null) ByUserId = by;
    }

    public void SetDepartment(Guid departmentId) => DepartmentId = departmentId;

    public void RaiseAssigned() => Raise(new Contracts.LearningProgramAssigned(Id));

    /// <summary>Усі обов'язкові пройдено (без обов'язкових — усі курси запису).</summary>
    public bool AllDone(IReadOnlySet<Guid> doneCourses)
    {
        var required = MandatoryCourseIds.Length > 0 ? MandatoryCourseIds : CourseIds;
        return required.Length > 0 && required.All(doneCourses.Contains);
    }
}

/// <summary>Правило автопризначення «тригер → курс або програма» з фільтром підрозділів (з піддеревом) і посад.</summary>
public sealed class AssignmentRule : Entity
{
    public const int MaxFilterItems = 100;

    public string Title { get; private set; } = "";
    public string Trigger { get; private set; } = LearningTriggers.Hire;
    public string Target { get; private set; } = RuleTargets.Course;
    public Guid? CourseId { get; private set; }
    public Guid? ProgramId { get; private set; }
    public string Kind { get; private set; } = Contracts.AssignmentKinds.Mandatory;
    public int? DueDays { get; private set; }
    public Guid[] DepartmentIds { get; private set; } = [];
    public Guid[] PositionIds { get; private set; } = [];
    public bool SkipIfCompleted { get; private set; } = true;
    public string Status { get; private set; } = RuleStatuses.Draft;
    public DateTimeOffset? FirstActivatedAt { get; private set; }
    public DateTimeOffset? ActivatedAt { get; private set; }
    public Guid CreatedByUserId { get; private set; }

    private AssignmentRule() { }

    public AssignmentRule(string title, string trigger, string target, Guid? courseId, Guid? programId, Guid by)
    {
        Title = title.Trim();
        Trigger = trigger;
        SetTarget(target, courseId, programId);
        CreatedByUserId = by;
    }

    public bool Locked => FirstActivatedAt is not null;

    public void Rename(string title) => Title = title.Trim();

    /// <summary>Тригер і ціль змінюються лише до першої активації (інакше 422 <c>rule_locked</c>).</summary>
    public void Retarget(string trigger, string target, Guid? courseId, Guid? programId)
    {
        if (Locked && (trigger != Trigger || target != Target || courseId != CourseId || programId != ProgramId))
            throw new AppException("rule_locked", "Після першої активації тригер і ціль правила незмінні: створіть нове правило.", 422);
        Trigger = trigger;
        SetTarget(target, courseId, programId);
    }

    private void SetTarget(string target, Guid? courseId, Guid? programId)
    {
        Target = target;
        CourseId = target == RuleTargets.Course ? courseId : null;
        ProgramId = target == RuleTargets.Program ? programId : null;
    }

    public void Configure(string kind, int? dueDays, Guid[] departmentIds, Guid[] positionIds, bool skipIfCompleted)
    {
        Kind = kind;
        DueDays = dueDays;
        DepartmentIds = departmentIds;
        PositionIds = positionIds;
        SkipIfCompleted = skipIfCompleted;
    }

    public void Move(string to, DateTimeOffset now)
    {
        if (!RuleLifecycle.CanMove(Status, to)) throw new AppException("rule_status_invalid", $"Перехід правила «{Status}» → «{to}» неможливий.", 422);
        Status = to;
        if (to != RuleStatuses.Active) return;
        FirstActivatedAt ??= now;
        ActivatedAt = now;
    }
}

/// <summary>Останнє побачене основне місце роботи особи (лише id).</summary>
public sealed class PlacementSeenRow
{
    public Guid PersonId { get; private set; }
    public Guid EmploymentId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid PositionId { get; private set; }
    public bool IsManager { get; private set; }
    public DateTimeOffset SeenAt { get; private set; }

    private PlacementSeenRow() { }

    public PlacementSeenRow(Guid personId, SeenPlacement p, DateTimeOffset at)
    {
        PersonId = personId;
        Set(p, at);
    }

    public SeenPlacement Snapshot => new(EmploymentId, DepartmentId, PositionId, IsManager);

    public void Set(SeenPlacement p, DateTimeOffset at)
    {
        EmploymentId = p.EmploymentId;
        DepartmentId = p.DepartmentId;
        PositionId = p.PositionId;
        IsManager = p.IsManager;
        SeenAt = at;
    }
}

/// <summary>Прохід виявлення тригерів: причина, лічильники записаних подій, статус і рішення адміністратора щодо утриманого проходу.</summary>
public sealed class TriggerRun : Entity
{
    public string Reason { get; private set; } = TriggerRunReasons.Schedule;
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string Status { get; private set; } = TriggerRunStatuses.Running;
    public int Hires { get; private set; }
    public int Transfers { get; private set; }
    public int Managers { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    private TriggerRun() { }

    public TriggerRun(string reason, DateTimeOffset at)
    {
        Reason = reason;
        StartedAt = at;
    }

    public void Count(int hires, int transfers, int managers)
    {
        Hires += hires;
        Transfers += transfers;
        Managers += managers;
    }

    public void Finish(bool hold, DateTimeOffset at)
    {
        Status = hold ? TriggerRunStatuses.Held : TriggerRunStatuses.Finished;
        FinishedAt = at;
    }

    public void Fail(DateTimeOffset at)
    {
        Status = TriggerRunStatuses.Failed;
        FinishedAt = at;
    }

    /// <summary>
    /// Рішення щодо проходу, що чекає рішення (<see cref="TriggerGuard.AwaitsDecision"/>: <c>held</c> або <c>failed</c> з необробленими
    /// <c>transfer</c>/<c>manager</c> — <paramref name="pendingGuarded"/>), інакше 409 <c>trigger_run_decided</c>.
    /// </summary>
    public void Decide(bool confirm, Guid by, DateTimeOffset at, bool pendingGuarded = false)
    {
        if (!TriggerGuard.AwaitsDecision(Status, pendingGuarded)) throw new AppException("trigger_run_decided", "Рішення щодо проходу вже ухвалено або прохід не чекає підтвердження.", 409);
        Status = confirm ? TriggerRunStatuses.Confirmed : TriggerRunStatuses.Discarded;
        DecidedByUserId = by;
        DecidedAt = at;
    }
}

/// <summary>
/// Запит повторного проходу (один рядок на ключ): <c>org.imported</c>, що застав замок зайнятим, лишає його, а власник замка після звільнення
/// запускає прохід ще раз — імпорт не губиться до 07:00.
/// </summary>
public sealed class TriggerRerunRequest
{
    public const string TriggersKey = "triggers";

    public string Key { get; private set; } = TriggersKey;
    public DateTimeOffset RequestedAt { get; private set; }

    private TriggerRerunRequest() { }
}

/// <summary>Подія тригера: <see cref="SourceRef"/> унікальний (повторний прохід чи імпорт дублів не дає). Лише id.</summary>
public sealed class TriggerEvent : Entity
{
    public Guid RunId { get; private set; }
    public string Trigger { get; private set; } = "";
    public string SourceRef { get; private set; } = "";
    public Guid PersonId { get; private set; }
    public Guid EmploymentId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid PositionId { get; private set; }
    public Guid? PrevPositionId { get; private set; }
    public DateOnly OccurredOn { get; private set; }
    public DateTimeOffset DetectedAt { get; private set; }
    public DateTimeOffset? ProcessedAt { get; private set; }

    private TriggerEvent() { }

    public void Processed(DateTimeOffset at) => ProcessedAt = at;
}

/// <summary>Застосування правила до події (PK правило + подія): кожна подія застосовує кожне правило не більше одного разу.</summary>
public sealed class RuleApplication
{
    public Guid RuleId { get; private set; }
    public Guid TriggerEventId { get; private set; }
    public string Outcome { get; private set; } = "";
    public Guid? AssignmentId { get; private set; }
    public Guid? ProgramEnrolmentId { get; private set; }
    public DateTimeOffset At { get; private set; }

    private RuleApplication() { }

    public RuleApplication(Guid ruleId, Guid eventId, string outcome, Guid? assignmentId, Guid? enrolmentId, DateTimeOffset at)
    {
        RuleId = ruleId;
        TriggerEventId = eventId;
        Outcome = outcome;
        AssignmentId = assignmentId;
        ProgramEnrolmentId = enrolmentId;
        At = at;
    }
}
