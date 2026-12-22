using System.Text.Json;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Domain;

public static class CourseSources
{
    public const string Hrm = "hrm";
    public const string LmsPrefix = "lms:";

    public static bool IsLms(string source) => source.StartsWith(LmsPrefix, StringComparison.Ordinal);

    public static string Lms(string code) => LmsPrefix + code;
}

public static class CourseStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";
}

public static class CourseDirections
{
    public const string Hard = "hard";
    public const string Soft = "soft";
    public const string Safety = "safety";
    public const string Ecology = "ecology";
    public const string Quality = "quality";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Hard, Soft, Safety, Ecology, Quality, Other];
}

public static class CourseFormats
{
    public const string Online = "online";
    public const string Classroom = "classroom";
    public const string Webinar = "webinar";
    public const string External = "external";

    public static readonly IReadOnlyList<string> All = [Online, Classroom, Webinar, External];

    /// <summary>Формат навчання із запиту HR (<c>external|internal|online</c>) → формат курсу.</summary>
    public static string FromRequest(string requestFormat) => requestFormat switch
    {
        "internal" => Classroom,
        "online" => Online,
        _ => External
    };
}

public static class AssignmentStatuses
{
    public const string Assigned = "assigned";
    public const string InProgress = "in_progress";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> Active = [Assigned, InProgress];
}

public static class AssignmentSources
{
    public const string Manual = "manual";
    public const string Bulk = "bulk";
    public const string Team = "team";
    public const string HrRequest = "hr_request";

    /// <summary>Правило автопризначення (зріз 2): <c>source_ref</c> — id правила.</summary>
    public const string Rule = "rule";

    /// <summary>Курс запису на програму (зріз 2): <c>program_enrolment_id</c> заповнено.</summary>
    public const string Program = "program";

    /// <summary>Дія ІПР (зріз 2, PR 3).</summary>
    public const string Idp = "idp";
}

public static class CompletionSources
{
    public const string Lms = "lms";
    public const string Import = "import";
    public const string Manual = "manual";

    /// <summary>Факт проведеного заходу (ТЗ 8, PR 5); <c>ExtRef</c> — id заходу.</summary>
    public const string Event = "event";
}

public static class CancelReasons
{
    public const string ByAdmin = "by_admin";
    public const string EmploymentEnded = "employment_ended";
    public const string CourseArchived = "course_archived";
    public const string Replaced = "replaced";

    /// <summary>Запис на програму скасовано: незавершені курси запису скасовуються.</summary>
    public const string ProgramCancelled = "program_cancelled";

    /// <summary>Дію курсу вилучено з ІПР (PR 3).</summary>
    public const string IdpRemoved = "idp_removed";
}

public static class EnrolStatuses
{
    public const string NotNeeded = "not_needed";
    public const string Pending = "pending";
    public const string Enrolled = "enrolled";
    public const string Failed = "failed";
    public const string NoLearner = "no_learner";
    public const string UnenrolPending = "unenrol_pending";
    public const string Unenrolled = "unenrolled";
}

public static class ReminderSteps
{
    public const string Assigned = "assigned";
    public const string DueSoon = "due_soon";
    public const string Overdue = "overdue";
}

public static class ReminderStatuses
{
    public const string Sent = "sent";
    public const string SkippedNoUser = "skipped_no_user";
    public const string SkippedToggle = "skipped_toggle";

    /// <summary>Крок «за 7 днів» пропущено, бо дедлайн уже минув (наздоганяння після простою).</summary>
    public const string SkippedLate = "skipped_late";

    /// <summary>Учасник заходу вже не працює: нагадування не надсилається.</summary>
    public const string SkippedInactive = "skipped_inactive";

    /// <summary>Новачка виключено з автоматизації у справі адаптації: крок пропущено назавжди, після повернення старі нагадування не надходять.</summary>
    public const string SkippedExcluded = "skipped_excluded";

    /// <summary>Курс запису на програму: замість <c>development.assigned</c> на кожен курс — одна <c>development.program-assigned</c> на запис.</summary>
    public const string Program = "program";
}

public static class LearningRequestStatuses
{
    public const string New = "new";
    public const string Assigned = "assigned";
    public const string Returned = "returned";
}

public static class ExchangeKinds
{
    public const string Import = "import";
    public const string PullCourses = "pull_courses";
    public const string PullCompletions = "pull_completions";
    public const string Push = "push";
    public const string ExportPending = "export_pending";

    /// <summary>Вивантаження «зняти з курсу» (manual): як <see cref="ExportPending"/>, лише для <c>unenrol_pending</c>.</summary>
    public const string ExportUnenrol = "export_unenrol";
    public const string MarkEnrolled = "mark_enrolled";
}

/// <summary>Правила переходів статусів призначення (перевіряються юніт-тестами повністю).</summary>
public static class AssignmentRules
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        [AssignmentStatuses.Assigned] = [AssignmentStatuses.InProgress, AssignmentStatuses.Completed, AssignmentStatuses.Cancelled],
        [AssignmentStatuses.InProgress] = [AssignmentStatuses.Completed, AssignmentStatuses.Cancelled],
        [AssignmentStatuses.Completed] = [],
        [AssignmentStatuses.Cancelled] = []
    };

    public static IReadOnlyList<string> All => Allowed.Keys.ToList();

    public static bool CanMove(string from, string to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);

    /// <summary>
    /// Проходження закриває лише призначення, зроблене не пізніше дня проходження: щорічне призначення охорони праці не закривається торічним
    /// проходженням (Q-100). <paramref name="assignedOn"/> — київська дата призначення.
    /// </summary>
    public static bool CompletionCloses(DateOnly assignedOn, DateOnly completedOn) => completedOn >= assignedOn;
}

/// <summary>Статус призначення для екрана: «прострочено» не зберігається, а рахується від дедлайну й «сьогодні» за Києвом.</summary>
public static class AssignmentDeadlines
{
    public const string Overdue = "overdue";

    public static bool IsOverdue(string kind, string status, DateOnly? dueOn, DateOnly today) =>
        kind == Hrm.Modules.Development.Contracts.AssignmentKinds.Mandatory && AssignmentStatuses.Active.Contains(status) && dueOn is { } due && due < today;

    public static string Display(string kind, string status, DateOnly? dueOn, DateOnly today) => IsOverdue(kind, status, dueOn, today) ? Overdue : status;

    /// <summary>Дедлайн: явна дата, інакше «N днів від призначення» (за Києвом), інакше за замовчуванням курсу, інакше загальний.</summary>
    public static DateOnly? ResolveDue(string kind, DateOnly? dueOn, int? dueDays, int? courseDefault, int settingDefault, DateOnly today)
    {
        if (dueOn is { } d) return d;
        if (dueDays is { } n) return today.AddDays(n);
        if (kind != Hrm.Modules.Development.Contracts.AssignmentKinds.Mandatory) return null;
        return today.AddDays(courseDefault ?? settingDefault);
    }
}

/// <summary>Крок нагадування, який має спрацювати сьогодні (чиста функція: юніт-тести на межах Києва).</summary>
public static class ReminderRules
{
    /// <summary>
    /// Кроки, що належать призначенню на <paramref name="today"/>: <c>due_soon</c> — за <paramref name="dueSoonDays"/> днів до дедлайну включно з днем дедлайну;
    /// <c>overdue</c> — з наступного дня після дедлайну. Якщо дедлайн уже минув, <c>due_soon</c> не надсилається (лише <c>overdue</c>).
    /// Рекомендовані й без дедлайну — без кроків.
    /// </summary>
    public static IReadOnlyList<string> Due(string kind, string status, DateOnly? dueOn, DateOnly today, int dueSoonDays, IReadOnlySet<string> done)
    {
        var steps = new List<string>();
        if (kind != Hrm.Modules.Development.Contracts.AssignmentKinds.Mandatory || !AssignmentStatuses.Active.Contains(status) || dueOn is not { } due) return steps;
        if (today > due)
        {
            if (!done.Contains(ReminderSteps.Overdue)) steps.Add(ReminderSteps.Overdue);
        }
        else if (today >= due.AddDays(-dueSoonDays) && !done.Contains(ReminderSteps.DueSoon))
        {
            steps.Add(ReminderSteps.DueSoon);
        }
        return steps;
    }
}

/// <summary>Поріг архівування курсів LMS, яких немає в знімку: рядки або відсоток від бази (та сама формула, що в військовому обліку й відсутностях).</summary>
public static class ArchiveThreshold
{
    public const int MinBase = 10;

    public static bool NeedsConfirmation(int toArchive, int live, int maxRows, int maxPercent) =>
        toArchive > maxRows || (live >= MinBase && toArchive * 100 > live * maxPercent);
}

public sealed class Course : Entity
{
    public string Source { get; private set; } = CourseSources.Hrm;
    public string? ExtRef { get; private set; }
    public string Title { get; private set; } = "";
    public string? Provider { get; private set; }
    public string Direction { get; private set; } = CourseDirections.Other;
    public string Format { get; private set; } = CourseFormats.Online;
    public decimal? Hours { get; private set; }
    public string? Url { get; private set; }
    public string? Description { get; private set; }
    public int? DefaultDueDays { get; private set; }
    public string Status { get; private set; } = CourseStatuses.Active;
    public DateTimeOffset? ArchivedFromSourceAt { get; private set; }
    public Guid? CreatedFromRequestId { get; private set; }
    public DateTimeOffset? SyncedAt { get; private set; }

    /// <summary>ТЗ 8: вид обов'язкового навчання (довідник видів веде адміністратор навчання, Q-290).</summary>
    public bool IsMandatory { get; private set; }

    /// <summary>Періодичність у місяцях; null — одноразово (при прийомі).</summary>
    public int? PeriodicityMonths { get; private set; }

    public decimal? DefaultDurationHours { get; private set; }

    /// <summary>Правило охоплення — лише id і коди довідників Org: посади, категорії персоналу, функції, підприємства. Порожньо — усі.</summary>
    public Guid[] CoveragePositionIds { get; private set; } = [];
    public string[] CoverageCategories { get; private set; } = [];
    public string[] CoverageFunctions { get; private set; } = [];
    public Guid[] CoverageEnterpriseIds { get; private set; } = [];

    private Course() { }

    public void SetMandatory(bool isMandatory, int? periodicityMonths, decimal? defaultDurationHours, Guid[] positionIds, string[] categories, string[] functions, Guid[] enterpriseIds)
    {
        IsMandatory = isMandatory;
        PeriodicityMonths = periodicityMonths;
        DefaultDurationHours = defaultDurationHours;
        CoveragePositionIds = positionIds;
        CoverageCategories = categories;
        CoverageFunctions = functions;
        CoverageEnterpriseIds = enterpriseIds;
    }

    public bool IsLms => CourseSources.IsLms(Source);

    public static Course NewHrm(string title, string? provider, string direction, string format, decimal? hours, string? url, string? description, int? defaultDueDays,
        Guid? fromRequest = null) =>
        new()
        {
            Source = CourseSources.Hrm, Title = title.Trim(), Provider = Clean(provider), Direction = direction, Format = format, Hours = hours, Url = Clean(url),
            Description = Clean(description), DefaultDueDays = defaultDueDays, CreatedFromRequestId = fromRequest
        };

    public static Course FromLms(string source, string extRef, string title, string direction, string format, decimal? hours, string? url, bool active, DateTimeOffset now) =>
        new()
        {
            Source = source, ExtRef = extRef, Title = title.Trim(), Direction = direction, Format = format, Hours = hours, Url = Clean(url), SyncedAt = now,
            Status = active ? CourseStatuses.Active : CourseStatuses.Archived, ArchivedFromSourceAt = active ? null : now
        };

    public void UpdateHrm(string title, string? provider, string direction, string format, decimal? hours, string? url, string? description, int? defaultDueDays)
    {
        Title = title.Trim();
        Provider = Clean(provider);
        Direction = direction;
        Format = format;
        Hours = hours;
        Url = Clean(url);
        Description = Clean(description);
        DefaultDueDays = defaultDueDays;
    }

    /// <summary>Курс LMS: лише строк за замовчуванням і напрям, якщо LMS його не дає.</summary>
    public void UpdateLocal(int? defaultDueDays, string? direction)
    {
        DefaultDueDays = defaultDueDays;
        if (direction is not null) Direction = direction;
    }

    /// <summary>Застосовує знімок LMS; повертає true, якщо щось змінилося.</summary>
    public bool ApplySnapshot(string title, string direction, string format, decimal? hours, string? url, bool keepDirection, DateTimeOffset now)
    {
        var changed = Title != title.Trim() || Format != format || Hours != hours || Url != Clean(url) || (!keepDirection && Direction != direction);
        Title = title.Trim();
        if (!keepDirection) Direction = direction;
        Format = format;
        Hours = hours;
        Url = Clean(url);
        SyncedAt = now;
        return changed;
    }

    public void Archive(DateTimeOffset? fromSourceAt = null)
    {
        Status = CourseStatuses.Archived;
        ArchivedFromSourceAt = fromSourceAt ?? ArchivedFromSourceAt;
    }

    public void Restore()
    {
        Status = CourseStatuses.Active;
        ArchivedFromSourceAt = null;
    }

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}

public sealed class Assignment : Entity
{
    public Guid CourseId { get; private set; }
    public Guid PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid? UserId { get; private set; }
    public string Kind { get; private set; } = Contracts.AssignmentKinds.Mandatory;
    public string Source { get; private set; } = AssignmentSources.Manual;
    public string? SourceRef { get; private set; }
    public Guid? AssignedByUserId { get; private set; }
    public DateTimeOffset AssignedAt { get; private set; }
    public DateOnly? DueOn { get; private set; }
    public string Status { get; private set; } = AssignmentStatuses.Assigned;

    /// <summary>Запис на програму, яким створено призначення (зріз 2); null — поза програмою.</summary>
    public Guid? ProgramEnrolmentId { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }
    public DateOnly? CompletedOn { get; private set; }
    public string? CompletionSource { get; private set; }
    public Guid? CompletionId { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public string? CancelReason { get; private set; }

    [Sensitive] public string Note { get; private set; } = "";

    public string LmsEnrolStatus { get; private set; } = EnrolStatuses.NotNeeded;
    public int LmsAttempts { get; private set; }
    public DateTimeOffset? LmsNextAttemptAt { get; private set; }
    public string? LmsLastError { get; private set; }

    private Assignment() { }

    public static Assignment Create(Guid id, Guid courseId, Guid personId, Guid? employmentId, Guid departmentId, Guid? userId, string kind, string source,
        string? sourceRef, Guid? by, DateTimeOffset now, DateOnly? dueOn, string enrolStatus, string cipherNote = "", Guid? programEnrolmentId = null) =>
        new()
        {
            Id = id, CourseId = courseId, PersonId = personId, EmploymentId = employmentId, DepartmentId = departmentId, UserId = userId, Kind = kind, Source = source,
            SourceRef = sourceRef, AssignedByUserId = by, AssignedAt = now, DueOn = dueOn, LmsEnrolStatus = enrolStatus, Note = cipherNote,
            ProgramEnrolmentId = programEnrolmentId
        };

    public bool IsActive => AssignmentStatuses.Active.Contains(Status);

    private void Move(string to)
    {
        if (!AssignmentRules.CanMove(Status, to)) throw new Hrm.Platform.Domain.AppException("invalid_status", $"Перехід «{Status}» → «{to}» неможливий.", 409);
        Status = to;
    }

    public void Start(DateTimeOffset now, bool lmsCourse, bool hasLearner)
    {
        Move(AssignmentStatuses.InProgress);
        StartedAt = now;
        if (lmsCourse && LmsEnrolStatus == EnrolStatuses.NotNeeded) LmsEnrolStatus = hasLearner ? EnrolStatuses.Pending : EnrolStatuses.NoLearner;
    }

    public void Complete(DateOnly on, string source, Guid? completionId)
    {
        Move(AssignmentStatuses.Completed);
        CompletedOn = on;
        CompletionSource = source;
        CompletionId = completionId;
        LmsEnrolStatus = LmsEnrolStatus is EnrolStatuses.Pending or EnrolStatuses.Failed or EnrolStatuses.NoLearner ? EnrolStatuses.NotNeeded : LmsEnrolStatus;
        LmsNextAttemptAt = null;
    }

    /// <summary>
    /// Факт заходу, що закрив призначення, виправлено: людина не була присутня. Призначення знову активне; якщо за час до виправлення людині вже призначили
    /// цей курс повторно, старе стає скасованим (активне на курс — одне).
    /// </summary>
    public void Reopen(bool replaced, bool lmsCourse, DateTimeOffset now)
    {
        if (Status != AssignmentStatuses.Completed) return;
        CompletedOn = null;
        CompletionSource = null;
        CompletionId = null;
        if (replaced)
        {
            Status = AssignmentStatuses.Cancelled;
            CancelledAt = now;
            CancelReason = CancelReasons.Replaced;
            return;
        }
        Status = StartedAt is null ? AssignmentStatuses.Assigned : AssignmentStatuses.InProgress;
        if (lmsCourse && LmsEnrolStatus == EnrolStatuses.NotNeeded) LmsEnrolStatus = EnrolStatuses.Pending;
    }

    public void Cancel(DateTimeOffset now, string reason)
    {
        Move(AssignmentStatuses.Cancelled);
        CancelledAt = now;
        CancelReason = reason;
        LmsEnrolStatus = LmsEnrolStatus == EnrolStatuses.Enrolled ? EnrolStatuses.UnenrolPending : EnrolStatuses.NotNeeded;
        LmsAttempts = 0;
        LmsNextAttemptAt = null;
        LmsLastError = null;
    }

    public void SetDue(DateOnly? due) => DueOn = due;

    public void SetNote(string cipherNote) => Note = cipherNote;

    public void SetPlacement(Guid? employmentId, Guid departmentId)
    {
        EmploymentId = employmentId;
        DepartmentId = departmentId;
    }

    public void SetUser(Guid? userId) => UserId = userId;

    /// <summary>Курс LMS: запис ще не внесено чи не вдалося; стан після ручного «Внесено в LMS» або успіху адаптера.</summary>
    public void Enrolled()
    {
        LmsEnrolStatus = EnrolStatuses.Enrolled;
        LmsAttempts = 0;
        LmsNextAttemptAt = null;
        LmsLastError = null;
    }

    public void Unenrolled()
    {
        LmsEnrolStatus = EnrolStatuses.Unenrolled;
        LmsAttempts = 0;
        LmsNextAttemptAt = null;
        LmsLastError = null;
    }

    public void ResetEnrol(string status) => LmsEnrolStatus = status;

    /// <summary>Невдала спроба: пауза росте (5, 15, 30, 60 хв), після <paramref name="alertAfter"/> спроб стан — <c>failed</c>.</summary>
    public void EnrolFailed(DateTimeOffset now, string errorCode, int alertAfter)
    {
        LmsAttempts++;
        LmsLastError = errorCode;
        LmsNextAttemptAt = now + EnrolBackoff(LmsAttempts);
        if (LmsAttempts >= alertAfter && LmsEnrolStatus is EnrolStatuses.Pending or EnrolStatuses.Failed) LmsEnrolStatus = EnrolStatuses.Failed;
    }

    public static TimeSpan EnrolBackoff(int attempts) => attempts switch
    {
        <= 1 => TimeSpan.FromMinutes(5),
        2 => TimeSpan.FromMinutes(15),
        3 => TimeSpan.FromMinutes(30),
        _ => TimeSpan.FromMinutes(60)
    };

    public void Purge() => Note = "";

    public void RaiseAssigned() => Raise(new Contracts.LearningAssigned(Id, Kind));

    public void RaiseDueSoon() => Raise(new Contracts.LearningDueSoon(Id));

    public void RaiseOverdue() => Raise(new Contracts.LearningOverdue(Id));

}

public sealed class AssignmentBatch : Entity
{
    public Guid CourseId { get; private set; }
    public string Kind { get; private set; } = Contracts.AssignmentKinds.Mandatory;
    public DateOnly? DueOn { get; private set; }
    public int? DueDays { get; private set; }

    /// <summary>Лише id підрозділів і посад.</summary>
    public string FilterJson { get; private set; } = "{}";

    public int Created { get; private set; }
    public int SkippedExisting { get; private set; }
    public int SkippedInactive { get; private set; }
    public Guid ByUserId { get; private set; }
    public DateTimeOffset At { get; private set; }

    private AssignmentBatch() { }

    public AssignmentBatch(Guid id, Guid courseId, string kind, DateOnly? dueOn, int? dueDays, Guid[] departmentIds, Guid[]? positionIds, Guid by, DateTimeOffset at)
    {
        Id = id;
        CourseId = courseId;
        Kind = kind;
        DueOn = dueOn;
        DueDays = dueDays;
        FilterJson = JsonSerializer.Serialize(new { departmentIds, positionIds = positionIds ?? [] }, JsonSerializerOptions.Web);
        ByUserId = by;
        At = at;
    }

    public void Count(int created, int skippedExisting, int skippedInactive)
    {
        Created += created;
        SkippedExisting += skippedExisting;
        SkippedInactive += skippedInactive;
    }
}

public sealed class Completion : Entity
{
    public Guid CourseId { get; private set; }
    public Guid PersonId { get; private set; }
    public DateOnly CompletedOn { get; private set; }

    [Sensitive] public decimal? Score { get; private set; }

    public decimal? Hours { get; private set; }
    public string Source { get; private set; } = CompletionSources.Manual;
    public string? ExtRef { get; private set; }
    public Guid? ExchangeId { get; private set; }
    public Guid? RecordedByUserId { get; private set; }

    [Sensitive] public string Note { get; private set; } = "";

    public DateTimeOffset? LmsConfirmedAt { get; private set; }

    private Completion() { }

    public Completion(Guid id, Guid courseId, Guid personId, DateOnly on, decimal? score, decimal? hours, string source, Guid? exchangeId, Guid? by, string cipherNote)
    {
        Id = id;
        CourseId = courseId;
        PersonId = personId;
        CompletedOn = on;
        Score = score;
        Hours = hours;
        Source = source;
        ExchangeId = exchangeId;
        RecordedByUserId = by;
        Note = cipherNote;
    }

    /// <summary>Проходження з факту заходу: джерело <c>event</c>, <c>ExtRef</c> — id заходу (повторна фіксація його не дублює).</summary>
    public static Completion FromEvent(Guid eventId, Guid courseId, Guid personId, DateOnly on, decimal hours, Guid by, string cipherNote) =>
        new(Guid.CreateVersion7(), courseId, personId, on, null, hours, CompletionSources.Event, null, by, cipherNote) { ExtRef = eventId.ToString() };

    public void SetHours(decimal hours) => Hours = hours;

    /// <summary>Доказ проходження — інший захід того самого курсу й дня, де людина теж була присутня.</summary>
    public void MoveToEvent(Guid eventId, decimal? hours)
    {
        ExtRef = eventId.ToString();
        Hours = hours ?? Hours;
    }

    /// <summary>На проходження з факту спирається ручне закриття призначення: далі воно ручне, і виправлення факту його не чіпає.</summary>
    public void KeepAsManual(Guid by)
    {
        if (Source != CompletionSources.Event) return;
        Source = CompletionSources.Manual;
        ExtRef = null;
        RecordedByUserId = by;
    }

    public void ConfirmByLms(DateTimeOffset now, decimal? score, decimal? hours)
    {
        LmsConfirmedAt = now;
        Score ??= score;
        Hours ??= hours;
    }
}

public sealed class ReminderStep : Entity
{
    public Guid AssignmentId { get; private set; }
    public string Step { get; private set; } = "";
    public string Status { get; private set; } = ReminderStatuses.Sent;
    public DateTimeOffset At { get; private set; }

    private ReminderStep() { }

    public ReminderStep(Guid assignmentId, string step, string status, DateTimeOffset at)
    {
        AssignmentId = assignmentId;
        Step = step;
        Status = status;
        At = at;
    }
}

public sealed class LearnerLink : Entity
{
    public Guid PersonId { get; private set; }
    public string Source { get; private set; } = "";

    [Sensitive] public string LearnerKey { get; private set; } = "";

    public string MatchedBy { get; private set; } = "";
    public DateTimeOffset MatchedAt { get; private set; }

    private LearnerLink() { }

    public LearnerLink(Guid personId, string source, string learnerKey, string matchedBy, DateTimeOffset at)
    {
        PersonId = personId;
        Source = source;
        LearnerKey = learnerKey;
        MatchedBy = matchedBy;
        MatchedAt = at;
    }

    public void Update(string key, string by, DateTimeOffset at)
    {
        LearnerKey = key;
        MatchedBy = by;
        MatchedAt = at;
    }
}

public sealed class LearningRequest : Entity
{
    public Guid HrRequestId { get; private set; }
    public string HrRequestNumber { get; private set; } = "";
    public Guid? PersonId { get; private set; }
    public Guid? EmploymentId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid InitiatorUserId { get; private set; }
    public string ProgramTitle { get; private set; } = "";
    public string? Provider { get; private set; }
    public string Format { get; private set; } = "external";
    public DateOnly? DateFrom { get; private set; }
    public DateOnly? DateTo { get; private set; }
    public string Status { get; private set; } = LearningRequestStatuses.New;
    public Guid? AssignmentId { get; private set; }
    public Guid? HandledByUserId { get; private set; }
    public DateTimeOffset? HandledAt { get; private set; }
    public DateTimeOffset? HrDoneAt { get; private set; }
    public int HrAttempts { get; private set; }
    public DateTimeOffset? HrNextAttemptAt { get; private set; }

    private LearningRequest() { }

    public LearningRequest(Guid hrRequestId, string number, Guid? personId, Guid? employmentId, Guid departmentId, Guid initiator, string program, string? provider,
        string format, DateOnly? from, DateOnly? to)
    {
        HrRequestId = hrRequestId;
        HrRequestNumber = number;
        PersonId = personId;
        EmploymentId = employmentId;
        DepartmentId = departmentId;
        InitiatorUserId = initiator;
        ProgramTitle = program.Length > 300 ? program[..300] : program;
        Provider = provider is { Length: > 200 } ? provider[..200] : provider;
        Format = format;
        DateFrom = from;
        DateTo = to;
    }

    public void RaiseReceived() => Raise(new Contracts.LearningRequestReceived(Id, DepartmentId));

    public void Assign(Guid assignmentId, Guid by, DateTimeOffset now)
    {
        if (Status != LearningRequestStatuses.New) throw new AppException("request_already_handled", "Запит уже оброблено.", 409);
        Status = LearningRequestStatuses.Assigned;
        AssignmentId = assignmentId;
        HandledByUserId = by;
        HandledAt = now;
    }

    public void Return(Guid by, DateTimeOffset now)
    {
        if (Status != LearningRequestStatuses.New) throw new AppException("request_already_handled", "Запит уже оброблено.", 409);
        Status = LearningRequestStatuses.Returned;
        HandledByUserId = by;
        HandledAt = now;
    }

    public void HrDone(DateTimeOffset now) => HrDoneAt = now;

    /// <summary>
    /// Звірка з HR Admin: запит уже не в розвитку (повернуто кадровику тоглом чи збоєм передачі, закрито або скасовано). Запис стає <c>returned</c>, HR Admin
    /// не повідомляємо (нічого повертати). Лише з <c>new</c>; false — нічого не змінено.
    /// </summary>
    public bool Withdraw(DateTimeOffset now)
    {
        if (Status != LearningRequestStatuses.New) return false;
        Status = LearningRequestStatuses.Returned;
        HandledAt = now;
        HrDoneAt = now;
        return true;
    }

    public void HrAttempt(DateTimeOffset next)
    {
        HrAttempts++;
        HrNextAttemptAt = next;
    }
}

/// <summary>Підсумок обміну: застосовано, пробний запуск (усе відкочено) чи відмова без підтвердження архівування (нічого не змінено).</summary>
public static class ExchangeStatuses
{
    public const string Done = "done";
    public const string DryRun = "dry_run";
    public const string Refused = "refused";
}

public sealed class LmsExchange : Entity
{
    public string Adapter { get; private set; } = "";
    public string Source { get; private set; } = "";
    public string Kind { get; private set; } = ExchangeKinds.Import;
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public Guid? ByUserId { get; private set; }
    public bool DryRun { get; private set; }
    public int Created { get; private set; }
    public int Updated { get; private set; }
    public int Archived { get; private set; }
    public int Restored { get; private set; }
    public int Rejected { get; private set; }

    /// <summary>Рядок і код помилки; значень немає.</summary>
    public string ErrorsJson { get; private set; } = "[]";

    public DateTimeOffset? Watermark { get; private set; }

    /// <summary>Підсумок (<see cref="ExchangeStatuses"/>): запис пишеться й для пробного запуску та відмови, поза транзакцією, яку відкочено.</summary>
    public string Status { get; private set; } = ExchangeStatuses.Done;

    /// <summary>Вивантаження «очікує запису»: id призначень у файлі. «Внесено в LMS» за цим обміном позначає саме їх, а не новіші.</summary>
    public Guid[]? AssignmentIds { get; private set; }

    private LmsExchange() { }

    public LmsExchange(string adapter, string source, string kind, DateTimeOffset at, Guid? by, bool dryRun)
    {
        Adapter = adapter;
        Source = source;
        Kind = kind;
        StartedAt = at;
        ByUserId = by;
        DryRun = dryRun;
    }

    public void Finish(DateTimeOffset at, int created, int updated, int archived, int restored, int rejected, IEnumerable<object> errors, DateTimeOffset? watermark = null)
    {
        FinishedAt = at;
        Created = created;
        Updated = updated;
        Archived = archived;
        Restored = restored;
        Rejected = rejected;
        ErrorsJson = JsonSerializer.Serialize(errors.Take(200), JsonSerializerOptions.Web);
        Watermark = watermark;
    }

    public void SetStatus(string status) => Status = status;

    public void SetAssignments(IEnumerable<Guid> ids) => AssignmentIds = ids.ToArray();
}
