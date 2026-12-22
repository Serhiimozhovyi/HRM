using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;

namespace Hrm.Modules.Onboarding.Domain;

/// <summary>
/// Справа, до якої прив'язана задача обхідного листа (прийом — <see cref="OnboardingCase"/>, звільнення — <see cref="ExitCase"/>).
/// Задача звертається до справи лише через цей інтерфейс. Якір строків: дата виходу чи останній робочий день.
/// </summary>
public interface ITaskCase
{
    Guid Id { get; }
    Guid DepartmentId { get; }
    Guid? ManagerUserId { get; }
    DateOnly? AnchorDate { get; }
    bool IsActive { get; }

    /// <summary>Користувач за типом виконавця (керівник, наставник, новачок, звільнений); для ролі — null.</summary>
    Guid? ResolveAssignee(string assigneeKind);

    /// <summary>409 <c>case_closed</c>, якщо справу закрито чи скасовано.</summary>
    void EnsureActive();
}

/// <summary>
/// Спільна логіка пункту обхідного листа (статуси, <c>Complete/Skip/Approve/Reject</c>, строки, позначки нагадувань). Це не сутність EF:
/// ієрархії й TPC немає, конкретні класи — <see cref="CaseTask"/> (<c>case_task</c>) і <see cref="ExitTask"/> (<c>exit_task</c>), кожен із
/// суворим FK на свою справу.
/// </summary>
public abstract class ChecklistTask : Entity
{
    public Guid CaseId { get; protected set; }
    public Guid? ItemId { get; protected set; }
    public string Phase { get; protected set; } = "";
    public string Category { get; protected set; } = Categories.Other;
    public string Title { get; protected set; } = "";
    public string? Description { get; protected set; }
    public string AssigneeKind { get; protected set; } = AssigneeKinds.Role;
    public string? AssigneeRole { get; protected set; }
    public Guid? AssigneeUserId { get; protected set; }
    public int? OffsetDays { get; protected set; }
    public DateOnly? DueDate { get; protected set; }

    /// <summary>Строк змінено вручну (або задано датою): зміна якоря (дата виходу, останній день) його не перераховує.</summary>
    public bool DueManual { get; protected set; }
    public int? ProcessStep { get; protected set; }
    public int SortOrder { get; protected set; }
    public string Status { get; protected set; } = TaskStatuses.Open;
    public bool RequiresApproval { get; protected set; }
    public Guid? ApprovedBy { get; protected set; }
    public DateTimeOffset? ApprovedAt { get; protected set; }
    public Guid? DoneBy { get; protected set; }
    public DateTimeOffset? DoneAt { get; protected set; }
    [Sensitive] public string? Comment { get; protected set; }
    public Guid? FileId { get; protected set; }

    /// <summary>Документ особової справи (з пункту шаблону, лише категорія <c>hr_document</c>): потребує файлу або паперового оригіналу.</summary>
    public bool DocumentRequired { get; protected set; }

    /// <summary>Паперовий оригінал документа лежить у кадровій службі; файл не потрібен.</summary>
    public bool PaperOriginal { get; protected set; }
    public DateTimeOffset? RemindedAt { get; protected set; }
    public DateTimeOffset? OverdueNotifiedAt { get; protected set; }
    public DateTimeOffset? EscalatedAt { get; protected set; }

    // ---- Події конкретного процесу (прийом чи звільнення) ----

    protected abstract IIntegrationEvent AssignedEvent(ITaskCase c);
    protected abstract IIntegrationEvent ApprovalRequestedEvent(ITaskCase c, bool reminder);
    protected abstract IIntegrationEvent DueSoonEvent(ITaskCase c);
    protected abstract IIntegrationEvent OverdueEvent(ITaskCase c, bool escalate);

    protected void Initialize(
        ITaskCase c, Guid? itemId, string phase, string category, string title, string? description, string assigneeKind,
        string? assigneeRole, int? offsetDays, DateOnly? dueDate, bool dueManual, bool requiresApproval, int sortOrder, int? processStep,
        DateOnly today, bool documentRequired)
    {
        DocumentRequired = documentRequired && category == Categories.HrDocument;
        CaseId = c.Id;
        ItemId = itemId;
        Phase = phase;
        Category = category;
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        AssigneeKind = assigneeKind;
        AssigneeRole = assigneeKind == AssigneeKinds.Role ? assigneeRole : null;
        OffsetDays = offsetDays;
        RequiresApproval = requiresApproval;
        SortOrder = sortOrder;
        ProcessStep = processStep;
        DueManual = dueManual;
        AssigneeUserId = ResolveUser(c);
        DueDate = dueDate ?? DefaultDue(c, offsetDays, today);
        Status = requiresApproval ? TaskStatuses.PendingApproval : TaskStatuses.Open;
        Announce(c);
    }

    /// <summary>Пункт без відносного строку («одразу») — день створення справи; інакше від якоря (без нього — без строку).</summary>
    public static DateOnly? DefaultDue(ITaskCase c, int? offsetDays, DateOnly today) =>
        offsetDays is null ? today : c.AnchorDate is { } anchor ? Deadlines.TaskDue(anchor, offsetDays.Value) : null;

    public Guid? ResolveUser(ITaskCase c) => c.ResolveAssignee(AssigneeKind);

    public bool IsUnfinished => TaskStatuses.Unfinished.Contains(Status);

    private void Announce(ITaskCase c)
    {
        if (Status == TaskStatuses.PendingApproval) Raise(ApprovalRequestedEvent(c, false));
        else if (Status == TaskStatuses.Open) Raise(AssignedEvent(c));
    }

    /// <summary>Підтягує виконавця зі справи (наставника призначено, обліковий запис новачка прив'язано).</summary>
    public void SyncAssignee(ITaskCase c)
    {
        if (AssigneeKind == AssigneeKinds.Role || !IsUnfinished) return;
        var user = ResolveUser(c);
        if (user == AssigneeUserId) return;
        AssigneeUserId = user;
        if (Status == TaskStatuses.Open) Raise(AssignedEvent(c));
    }

    /// <summary>Перераховує строк від нового якоря; не чіпає виконані й змінені вручну.</summary>
    public bool Recalculate(ITaskCase c)
    {
        if (!IsUnfinished || DueManual || OffsetDays is not { } offset || c.AnchorDate is not { } anchor) return false;
        var due = Deadlines.TaskDue(anchor, offset);
        if (due == DueDate) return false;
        DueDate = due;
        // Строк змінився — нагадування починаються спочатку.
        RemindedAt = null;
        OverdueNotifiedAt = null;
        EscalatedAt = null;
        return true;
    }

    public void ClearDueWithoutStart()
    {
        if (!IsUnfinished || DueManual || OffsetDays is null) return;
        DueDate = null;
    }

    public void Edit(string title, string? description, string assigneeKind, string? assigneeRole, DateOnly? due, bool dueGiven, ITaskCase c)
    {
        if (!IsUnfinished) throw new AppException("task_closed", "Закриту задачу змінити не можна.", 409);
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (assigneeKind != AssigneeKind || assigneeRole != AssigneeRole)
        {
            AssigneeKind = assigneeKind;
            AssigneeRole = assigneeKind == AssigneeKinds.Role ? assigneeRole : null;
            AssigneeUserId = ResolveUser(c);
            if (Status == TaskStatuses.Open) Raise(AssignedEvent(c));
        }
        if (dueGiven && due != DueDate)
        {
            DueDate = due;
            DueManual = true;
            RemindedAt = null;
            OverdueNotifiedAt = null;
            EscalatedAt = null;
        }
    }

    public void Approve(Guid by, DateTimeOffset now, ITaskCase c)
    {
        if (Status != TaskStatuses.PendingApproval)
            throw new AppException("task_not_pending", "Задача не чекає погодження.", 409);
        Status = TaskStatuses.Open;
        ApprovedBy = by;
        ApprovedAt = now;
        // Нагадування погоджувачу не означає нагадування виконавцю: для відкритої задачі вони починаються спочатку.
        RemindedAt = null;
        OverdueNotifiedAt = null;
        EscalatedAt = null;
        Announce(c);
    }

    /// <summary>Керівника справи змінено (або призначено): запит на погодження йде новому погоджувачу.</summary>
    public void ReannounceApproval(ITaskCase c)
    {
        if (Status == TaskStatuses.PendingApproval) Announce(c);
    }

    /// <summary>Строк пункту, що чекає погодження, наближається або минув: одне нагадування погоджувачу.</summary>
    public void RaiseApprovalReminder(ITaskCase c, DateTimeOffset now)
    {
        RemindedAt = now;
        Raise(ApprovalRequestedEvent(c, true));
    }

    public void Reject(Guid by, DateTimeOffset now, string comment)
    {
        if (Status != TaskStatuses.PendingApproval)
            throw new AppException("task_not_pending", "Задача не чекає погодження.", 409);
        Status = TaskStatuses.Rejected;
        ApprovedBy = by;
        ApprovedAt = now;
        Comment = comment.Trim();
    }

    public void Complete(Guid by, DateTimeOffset now, string? comment)
    {
        if (Status != TaskStatuses.Open)
            throw new AppException("task_not_open", Status == TaskStatuses.PendingApproval
                ? "Задача чекає погодження керівника."
                : "Задачу вже закрито або вона недоступна для виконання.", 409);
        Status = TaskStatuses.Done;
        DoneBy = by;
        DoneAt = now;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }

    /// <summary>
    /// Системне закриття з кадрової події (наказ внесено в 1С чи підписано в DocNet): лише відкритий пункт чи пункт на погодженні, без виконавця. Інакше false.
    /// </summary>
    public bool CompleteBySystem(DateTimeOffset now, string comment)
    {
        if (Status is not (TaskStatuses.Open or TaskStatuses.PendingApproval)) return false;
        Status = TaskStatuses.Done;
        DoneBy = null;
        DoneAt = now;
        Comment = comment;
        return true;
    }

    /// <summary>Системний пропуск (крок DocNet події пропущено): лише відкритий пункт чи пункт на погодженні. Інакше false.</summary>
    public bool SkipBySystem(DateTimeOffset now)
    {
        if (Status is not (TaskStatuses.Open or TaskStatuses.PendingApproval)) return false;
        Status = TaskStatuses.NotNeeded;
        DoneBy = null;
        DoneAt = now;
        return true;
    }

    public void Skip(Guid by, DateTimeOffset now)
    {
        if (!IsUnfinished) throw new AppException("task_closed", "Закриту задачу змінити не можна.", 409);
        Status = TaskStatuses.NotNeeded;
        DoneBy = by;
        DoneAt = now;
    }

    /// <summary>Скасовує незавершену задачу; повертає статус до скасування (null — задача вже була закрита).</summary>
    public string? Cancel()
    {
        if (!IsUnfinished) return null;
        var previous = Status;
        Status = TaskStatuses.Cancelled;
        return previous;
    }

    /// <summary>Повертає задачу, скасовану рішенням по ВТ, у попередній незавершений статус (скидання рішення кадровиком).</summary>
    public void Restore(string status)
    {
        if (Status == TaskStatuses.Cancelled && TaskStatuses.Unfinished.Contains(status)) Status = status;
    }

    /// <summary>
    /// Пункт-документ виконано людиною, а документа немає: ні файлу, ні паперового оригіналу. Системне закриття з кадрової події
    /// (<see cref="DoneBy"/> порожній) документа не потребує: наказ лежить у події.
    /// </summary>
    public bool DocumentMissing => DocumentRequired && Status == TaskStatuses.Done && DoneBy is not null && FileId is null && !PaperOriginal;

    /// <summary>Позначка «паперовий оригінал у кадровій службі»: лише для пункту-документа.</summary>
    public void MarkPaperOriginal()
    {
        if (!DocumentRequired) throw new AppException("paper_original_not_applicable", "Паперовий оригінал позначають лише в пункті-документі.");
        PaperOriginal = true;
    }

    public void AttachFile(Guid fileId) => FileId = fileId;

    public void ClearFile() => FileId = null;

    public void WipeComment() => Comment = null;

    public void MarkReminded(DateTimeOffset now) => RemindedAt = now;
    public void MarkOverdue(DateTimeOffset now) => OverdueNotifiedAt = now;
    public void MarkEscalated(DateTimeOffset now) => EscalatedAt = now;

    public void RaiseDueSoon(ITaskCase c, DateTimeOffset now)
    {
        RemindedAt = now;
        Raise(DueSoonEvent(c));
    }

    public void RaiseOverdue(ITaskCase c, DateTimeOffset now, bool escalate)
    {
        if (escalate) EscalatedAt = now; else OverdueNotifiedAt = now;
        Raise(OverdueEvent(c, escalate));
    }
}

/// <summary>Пункт плану адаптації (<c>onboard.case_task</c>): поведінка не змінилася після виділення <see cref="ChecklistTask"/>.</summary>
public sealed class CaseTask : ChecklistTask
{
    private CaseTask() { }

    /// <summary>Задача з пункту шаблону або додана вручну (<paramref name="itemId"/> = null).</summary>
    public static CaseTask Create(
        OnboardingCase onboardingCase, Guid? itemId, string phase, string category, string title, string? description,
        string assigneeKind, string? assigneeRole, int? offsetDays, DateOnly? dueDate, bool dueManual, bool requiresApproval,
        int sortOrder, int? processStep, DateOnly today, bool documentRequired = false)
    {
        var task = new CaseTask();
        task.Initialize(onboardingCase, itemId, phase, category, title, description, assigneeKind, assigneeRole, offsetDays, dueDate,
            dueManual, requiresApproval, sortOrder, processStep, today, documentRequired);
        return task;
    }

    protected override IIntegrationEvent AssignedEvent(ITaskCase c) =>
        new OnboardingTaskAssigned(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate);

    protected override IIntegrationEvent ApprovalRequestedEvent(ITaskCase c, bool reminder) =>
        new OnboardingTaskApprovalRequested(Id, CaseId, c.DepartmentId, c.ManagerUserId, reminder);

    protected override IIntegrationEvent DueSoonEvent(ITaskCase c) =>
        new OnboardingTaskDueSoon(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value);

    protected override IIntegrationEvent OverdueEvent(ITaskCase c, bool escalate) =>
        new OnboardingTaskOverdue(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value, escalate);
}

/// <summary>Пункт обхідного листа звільнення (<c>onboard.exit_task</c>); якір строків — останній робочий день.</summary>
public sealed class ExitTask : ChecklistTask
{
    private ExitTask() { }

    public static ExitTask Create(
        ExitCase exitCase, Guid? itemId, string phase, string category, string title, string? description, string assigneeKind,
        string? assigneeRole, int? offsetDays, DateOnly? dueDate, bool dueManual, bool requiresApproval, int sortOrder, int? processStep,
        DateOnly today, bool documentRequired = false)
    {
        var task = new ExitTask();
        task.Initialize(exitCase, itemId, phase, category, title, description, assigneeKind, assigneeRole, offsetDays, dueDate,
            dueManual, requiresApproval, sortOrder, processStep, today, documentRequired);
        return task;
    }

    /// <summary>Остання доба: відкриті пункти працівника переходять до керівника (його вже не буде в HRM).</summary>
    public void ReassignLeaverToManager(ITaskCase c)
    {
        if (AssigneeKind != AssigneeKinds.Leaver || !IsUnfinished) return;
        AssigneeKind = AssigneeKinds.Manager;
        AssigneeUserId = ResolveUser(c);
        if (Status == TaskStatuses.Open) Raise(AssignedEvent(c));
    }

    protected override IIntegrationEvent AssignedEvent(ITaskCase c) =>
        new OffboardingTaskAssigned(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate);

    protected override IIntegrationEvent ApprovalRequestedEvent(ITaskCase c, bool reminder) =>
        new OffboardingTaskApprovalRequested(Id, CaseId, c.DepartmentId, c.ManagerUserId, reminder);

    protected override IIntegrationEvent DueSoonEvent(ITaskCase c) =>
        new OffboardingTaskDueSoon(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value);

    protected override IIntegrationEvent OverdueEvent(ITaskCase c, bool escalate) =>
        new OffboardingTaskOverdue(Id, CaseId, c.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value, escalate);
}
