using System.Text;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Development.Domain;

// ---- Зріз 2, PR 3: індивідуальні плани розвитку (БВ-8). Лише id, коди, дати, назва плану (без ПД) і зашифровані тексти цілей, дій і переглядів. ----

public static class IdpStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> All = [Draft, Active, Closed, Cancelled];

    /// <summary>Відкритий план: один на особу (частковий унікальний індекс).</summary>
    public static bool IsOpen(string status) => status is Draft or Active;
}

/// <summary>Причина скасування плану: вручну (з чернетки чи з коментарем) або звільнення (<c>development-daily</c>).</summary>
public static class IdpCancelReasons
{
    public const string ByUser = "by_user";
    public const string EmploymentEnded = "employment_ended";
}

/// <summary>Стан цілі й дії: відкрита, виконана, вилучена з активного плану.</summary>
public static class IdpItemStatuses
{
    public const string Open = "open";
    public const string Done = "done";
    public const string Dropped = "dropped";
}

public static class IdpActionKinds
{
    public const string Course = "course";
    public const string Program = "program";
    public const string Task = "task";
    public const string Mentoring = "mentoring";
    public const string Project = "project";

    public static readonly IReadOnlyList<string> All = [Course, Program, Task, Mentoring, Project];

    /// <summary>Дії з навчання: закриваються автоматично проходженням (<c>done_by = learning</c>), вручну не позначаються.</summary>
    public static bool IsLearning(string kind) => kind is Course or Program;
}

/// <summary>Хто закрив дію: користувач з <c>development.idp.manage</c> чи навчання (призначення або запис на програму пройдено).</summary>
public static class IdpDoneBy
{
    public const string User = "user";
    public const string Learning = "learning";
}

/// <summary>Попередження відповіді (не блокують збереження).</summary>
public static class IdpWarnings
{
    /// <summary>Назва, ціль чи дія згадує резерв або наступника: працівник побачить цей текст (TDD «Не розкривати резерв»).</summary>
    public const string MentionsReserve = "idp_text_mentions_reserve";
}

/// <summary>Правила ІПР (TDD «ІПР (PR 3)»): межі текстів і періоду, переходи станів, строки перегляду, слова резерву, «зміст» для повторного ознайомлення. Чисті функції.</summary>
public static class IdpRules
{
    public const int MaxTitle = 200;
    public const int MaxText = 500;
    public const int MaxComment = 4000;
    public const int MaxPeriodMonths = 24;

    /// <summary>Слова, що розкривають резерв (без регістру): «резерв» покриває «кадровий резерв», «наступник» — «наступника», «наступники».</summary>
    public static readonly IReadOnlyList<string> ReserveWords = ["резерв", "наступник", "ключова посада", "ключову посаду", "ключової посади", "кадровий резерв"];

    public static bool MentionsReserve(IEnumerable<string?> texts) =>
        texts.Any(t => !string.IsNullOrWhiteSpace(t) && ReserveWords.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)));

    public static IReadOnlyList<string> Warnings(IEnumerable<string?> texts) => MentionsReserve(texts) ? [IdpWarnings.MentionsReserve] : [];

    /// <summary>Період: від ≤ до, не довше <see cref="MaxPeriodMonths"/> місяців.</summary>
    public static bool PeriodValid(DateOnly from, DateOnly to) => from <= to && to <= from.AddMonths(MaxPeriodMonths);

    /// <summary>Наступний перегляд: явна дата — від завтра до +12 міс., інакше сьогодні + <paramref name="months"/>; некоректна явна — null.</summary>
    public static DateOnly? NextReview(DateOnly today, int months, DateOnly? requested) =>
        requested is { } r ? (r > today && r <= today.AddMonths(12) ? r : null) : today.AddMonths(months);

    /// <summary>Нагадування власнику: з дня <c>next_review_on − notice</c> і раз на дату перегляду (<paramref name="notifiedFor"/> — дата, про яку вже нагадали).</summary>
    public static bool ReviewNoticeDue(DateOnly? nextReviewOn, DateOnly today, int noticeDays, DateOnly? notifiedFor) =>
        nextReviewOn is { } next && today >= next.AddDays(-noticeDays) && notifiedFor != next;

    /// <summary>Перегляд у вікні нагадування (список <c>reviewDue</c>, вхідні).</summary>
    public static bool ReviewDue(DateOnly? nextReviewOn, DateOnly today, int noticeDays) => nextReviewOn is { } next && next <= today.AddDays(noticeDays);

    /// <summary>Строк призначення дії «курс»: строк дії або кінець періоду плану.</summary>
    public static DateOnly CourseDue(DateOnly? actionDue, DateOnly periodTo) => actionDue ?? periodTo;

    /// <summary>
    /// Строк дії: у межах періоду плану; для нової дії (<paramref name="isNew"/>) — ще й не в минулому. Без строку — коректно (діє кінець періоду).
    /// </summary>
    public static bool ActionDueValid(DateOnly? due, DateOnly from, DateOnly to, DateOnly today, bool isNew) =>
        due is not { } d || (d >= from && d <= to && (!isNew || d >= today));

    /// <summary>
    /// Дія з навчання заблокована: відкрита, а пов'язане призначення чи запис скасовано, або курс чи програму архівовано до проходження. Сама не закриється —
    /// її треба вилучити й додати нову (показується як <c>blocked</c> у картці й у <c>/me/idp</c>, обчислюється під час читання).
    /// </summary>
    public static bool Blocked(string actionStatus, string kind, string? assignmentStatus, string? enrolmentStatus, string? courseStatus, string? programStatus) =>
        actionStatus == IdpItemStatuses.Open && IdpActionKinds.IsLearning(kind)
        && (assignmentStatus == AssignmentStatuses.Cancelled || enrolmentStatus == EnrolmentStatuses.Cancelled
            || (kind == IdpActionKinds.Course && courseStatus == CourseStatuses.Archived && assignmentStatus != AssignmentStatuses.Completed)
            || (kind == IdpActionKinds.Program && programStatus == ProgramStatuses.Archived && enrolmentStatus != EnrolmentStatuses.Completed));

    /// <summary>
    /// Відбиток змісту, який бачить працівник (назва, період, цілі й дії з текстами, строками, видом і ціллю навчання, вилучені): зміна відбитка в активному плані
    /// скидає ознайомлення. Стан виконання (<c>done</c>, <c>reopen</c>) змістом не є.
    /// </summary>
    public static string Fingerprint(string title, DateOnly from, DateOnly to, IEnumerable<IdpContentGoal> goals)
    {
        var sb = new StringBuilder();
        sb.Append(title).Append('|').Append(from.ToString("O")).Append('|').Append(to.ToString("O"));
        foreach (var g in goals.OrderBy(g => g.Id))
        {
            sb.Append("|g:").Append(g.Id).Append(':').Append(g.Title).Append(':').Append(g.DueOn?.ToString("O")).Append(':').Append(g.Dropped);
            foreach (var a in g.Actions.OrderBy(a => a.Id))
                sb.Append("|a:").Append(a.Id).Append(':').Append(a.Kind).Append(':').Append(a.Title).Append(':').Append(a.CourseId).Append(':').Append(a.ProgramId).Append(':')
                    .Append(a.DueOn?.ToString("O")).Append(':').Append(a.Dropped);
        }
        return sb.ToString();
    }

    /// <summary>Прогрес: виконано / усього дій без вилучених.</summary>
    public static (int Done, int Total) Progress(IEnumerable<string> actionStatuses)
    {
        var list = actionStatuses.Where(s => s != IdpItemStatuses.Dropped).ToList();
        return (list.Count(s => s == IdpItemStatuses.Done), list.Count);
    }

    /// <summary>Стан цілі з її дій: усі невилучені виконано (і хоч одна є) — <c>done</c>, інакше <c>open</c>; вилучену ціль не чіпаємо.</summary>
    public static string GoalStatus(string current, IReadOnlyCollection<string> actionStatuses)
    {
        if (current == IdpItemStatuses.Dropped) return current;
        var (done, total) = Progress(actionStatuses);
        return total > 0 && done == total ? IdpItemStatuses.Done : IdpItemStatuses.Open;
    }
}

/// <summary>Зміст цілі для відбитка (<see cref="IdpRules.Fingerprint"/>): тексти — відкриті, у пам'яті.</summary>
public sealed record IdpContentGoal(Guid Id, string Title, DateOnly? DueOn, bool Dropped, IReadOnlyList<IdpContentAction> Actions);

public sealed record IdpContentAction(Guid Id, string Kind, string? Title, Guid? CourseId, Guid? ProgramId, DateOnly? DueOn, bool Dropped);

/// <summary>
/// Індивідуальний план розвитку. <see cref="DepartmentId"/> — знімок підрозділу особи (область), нічна звірка його оновлює. <see cref="NominationId"/> працівнику
/// не віддається ніде. Не пишеться в <c>audit.change_log</c> (див. <c>DevelopmentDbContext.ShouldAudit</c>): слід — <c>created_by</c>/<c>updated_by</c>, поля плану
/// й рядки <c>idp_review</c>.
/// </summary>
public sealed class Idp : Entity
{
    public Guid PersonId { get; private set; }
    public Guid DepartmentId { get; private set; }
    public Guid? NominationId { get; private set; }
    public string Title { get; private set; } = "";
    public DateOnly PeriodFrom { get; private set; }
    public DateOnly PeriodTo { get; private set; }
    public string Status { get; private set; } = IdpStatuses.Draft;
    public Guid OwnerUserId { get; private set; }
    public DateTimeOffset? ActivatedAt { get; private set; }
    public DateTimeOffset? ContentChangedAt { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public DateOnly? NextReviewOn { get; private set; }

    /// <summary>Дата перегляду, про яку вже надіслано <c>development.idp-review-due</c> (раз на дату).</summary>
    public DateOnly? ReviewNotifiedFor { get; private set; }

    /// <summary>День (Київ) останньої події <c>development.idp-updated</c>: не частіше разу на день.</summary>
    public DateOnly? UpdateNotifiedOn { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }
    public Guid? ClosedByUserId { get; private set; }
    public string? CancelReason { get; private set; }

    private Idp() { }

    public Idp(Guid id, Guid personId, Guid departmentId, Guid? nominationId, string title, DateOnly from, DateOnly to, Guid owner)
    {
        Id = id;
        PersonId = personId;
        DepartmentId = departmentId;
        NominationId = nominationId;
        Title = title.Trim();
        PeriodFrom = from;
        PeriodTo = to;
        OwnerUserId = owner;
    }

    public bool IsActive => Status == IdpStatuses.Active;
    public bool IsOpen => IdpStatuses.IsOpen(Status);

    /// <summary>Працівник ще не підтвердив поточний зміст активного плану.</summary>
    public bool ChangedSinceAcknowledged => IsActive && AcknowledgedAt is null;

    private static AppException StatusInvalid(string message) => new("idp_status_invalid", message, 409);

    public void EnsureOpen()
    {
        if (!IsOpen) throw StatusInvalid("План закрито або скасовано: змінювати його не можна.");
    }

    public void EnsureActive()
    {
        if (!IsActive) throw StatusInvalid("Дія можлива лише для активного плану.");
    }

    public void Update(string title, DateOnly from, DateOnly to)
    {
        EnsureOpen();
        Title = title.Trim();
        PeriodFrom = from;
        PeriodTo = to;
    }

    public void Activate(DateTimeOffset now, DateOnly nextReviewOn)
    {
        if (Status != IdpStatuses.Draft) throw StatusInvalid("Активувати можна лише чернетку.");
        Status = IdpStatuses.Active;
        ActivatedAt = now;
        NextReviewOn = nextReviewOn;
        Raise(new Contracts.DevelopmentPlanActivated(Id));
    }

    /// <summary>Зміст активного плану змінився: ознайомлення скидається; подія <c>development.idp-updated</c> (лише в застосунку) — не частіше разу на день.</summary>
    public void ContentChanged(DateTimeOffset now, DateOnly today)
    {
        if (!IsActive) return;
        ContentChangedAt = now;
        AcknowledgedAt = null;
        if (UpdateNotifiedOn == today) return;
        UpdateNotifiedOn = today;
        Raise(new Contracts.DevelopmentPlanUpdated(Id, today));
    }

    public void Acknowledge(DateTimeOffset now)
    {
        EnsureActive();
        AcknowledgedAt = now;
    }

    /// <summary>Перегляд: хто провів, стає власником і отримує наступні нагадування.</summary>
    public void Review(Guid by, DateOnly nextReviewOn)
    {
        EnsureActive();
        OwnerUserId = by;
        NextReviewOn = nextReviewOn;
    }

    public void Close(DateTimeOffset now, Guid by)
    {
        EnsureActive();
        Status = IdpStatuses.Closed;
        ClosedAt = now;
        ClosedByUserId = by;
    }

    /// <summary>Скасування: вручну (чернетка або активний з коментарем) чи звільнення особи (<paramref name="by"/> null).</summary>
    public void Cancel(DateTimeOffset now, Guid? by, string reason)
    {
        EnsureOpen();
        Status = IdpStatuses.Cancelled;
        ClosedAt = now;
        ClosedByUserId = by;
        CancelReason = reason;
    }

    public void SetDepartment(Guid departmentId) => DepartmentId = departmentId;

    public void ReviewNotified(Guid ownerUserId, DateOnly nextReviewOn)
    {
        ReviewNotifiedFor = nextReviewOn;
        Raise(new Contracts.DevelopmentPlanReviewDue(Id, ownerUserId, nextReviewOn));
    }
}

/// <summary>Ціль плану. Назва — шифр (<c>develop.idp_goal:{id}:title</c>).</summary>
public sealed class IdpGoal : Entity
{
    public Guid IdpId { get; private set; }
    public int Position { get; private set; }
    [Sensitive] public string Title { get; private set; } = "";
    public DateOnly? DueOn { get; private set; }
    public string Status { get; private set; } = IdpItemStatuses.Open;

    private IdpGoal() { }

    public IdpGoal(Guid id, Guid idpId, int position, string protectedTitle, DateOnly? dueOn)
    {
        Id = id;
        IdpId = idpId;
        Position = position;
        Title = protectedTitle;
        DueOn = dueOn;
    }

    public bool IsDropped => Status == IdpItemStatuses.Dropped;

    public void Edit(int position, string protectedTitle, DateOnly? dueOn)
    {
        Position = position;
        Title = protectedTitle;
        DueOn = dueOn;
    }

    public void Drop() => Status = IdpItemStatuses.Dropped;

    public void SetStatus(string status) => Status = status;
}

/// <summary>
/// Дія цілі: курс чи програма (через призначення й запис PR 1), завдання, наставництво, проєкт. Назва — шифр (<c>develop.idp_action:{id}:title</c>), для курсу
/// й програми необов'язкова.
/// </summary>
public sealed class IdpAction : Entity
{
    public Guid IdpId { get; private set; }
    public Guid GoalId { get; private set; }
    public int Position { get; private set; }
    public string Kind { get; private set; } = IdpActionKinds.Task;
    [Sensitive] public string Title { get; private set; } = "";
    public Guid? CourseId { get; private set; }
    public Guid? ProgramId { get; private set; }
    public Guid? AssignmentId { get; private set; }
    public Guid? ProgramEnrolmentId { get; private set; }
    public DateOnly? DueOn { get; private set; }
    public string Status { get; private set; } = IdpItemStatuses.Open;
    public DateOnly? DoneOn { get; private set; }
    public string? DoneBy { get; private set; }
    public Guid? DoneByUserId { get; private set; }

    private IdpAction() { }

    public IdpAction(Guid id, Guid idpId, Guid goalId, int position, string kind, string protectedTitle, Guid? courseId, Guid? programId, DateOnly? dueOn)
    {
        Id = id;
        IdpId = idpId;
        GoalId = goalId;
        Position = position;
        Kind = kind;
        Title = protectedTitle;
        CourseId = courseId;
        ProgramId = programId;
        DueOn = dueOn;
    }

    public bool IsDropped => Status == IdpItemStatuses.Dropped;
    public bool IsOpen => Status == IdpItemStatuses.Open;

    public void Edit(int position, string protectedTitle, DateOnly? dueOn)
    {
        Position = position;
        Title = protectedTitle;
        DueOn = dueOn;
    }

    public void Drop() => Status = IdpItemStatuses.Dropped;

    public void LinkAssignment(Guid assignmentId) => AssignmentId = assignmentId;

    public void LinkEnrolment(Guid enrolmentId) => ProgramEnrolmentId = enrolmentId;

    /// <summary>Завдання, наставництво, проєкт позначає користувач; курс і програму — лише навчання (409 <c>idp_action_not_completable</c>).</summary>
    public void CompleteByUser(Guid by, DateOnly today)
    {
        if (IdpActionKinds.IsLearning(Kind) || !IsOpen)
            throw new AppException("idp_action_not_completable", "Цю дію не можна позначити виконаною вручну: курс і програму закриває проходження, а вилучену чи виконану дію — ні.", 409);
        Status = IdpItemStatuses.Done;
        DoneOn = today;
        DoneBy = IdpDoneBy.User;
        DoneByUserId = by;
    }

    public void CompleteByLearning(DateOnly on)
    {
        if (!IsOpen) return;
        Status = IdpItemStatuses.Done;
        DoneOn = on;
        DoneBy = IdpDoneBy.Learning;
        DoneByUserId = null;
    }

    /// <summary>Повернути помилково позначену дію: лише позначену користувачем (409 <c>idp_action_not_reopenable</c>).</summary>
    public void Reopen()
    {
        if (Status != IdpItemStatuses.Done || DoneBy != IdpDoneBy.User)
            throw new AppException("idp_action_not_reopenable", "Повернути можна лише дію, позначену виконаною вручну.", 409);
        Status = IdpItemStatuses.Open;
        DoneOn = null;
        DoneBy = null;
        DoneByUserId = null;
    }
}

/// <summary>Перегляд плану або підсумковий запис закриття чи скасування (<see cref="Closing"/>). Коментар — шифр (<c>develop.idp_review:{id}:comment</c>).</summary>
public sealed class IdpReview : Entity
{
    public Guid IdpId { get; private set; }
    public DateOnly ReviewedOn { get; private set; }
    public bool Closing { get; private set; }
    [Sensitive] public string Comment { get; private set; } = "";
    public int DoneActions { get; private set; }
    public int TotalActions { get; private set; }
    public Guid ByUserId { get; private set; }

    private IdpReview() { }

    public IdpReview(Guid id, Guid idpId, DateOnly reviewedOn, bool closing, string protectedComment, int done, int total, Guid by)
    {
        Id = id;
        IdpId = idpId;
        ReviewedOn = reviewedOn;
        Closing = closing;
        Comment = protectedComment;
        DoneActions = done;
        TotalActions = total;
        ByUserId = by;
    }
}
