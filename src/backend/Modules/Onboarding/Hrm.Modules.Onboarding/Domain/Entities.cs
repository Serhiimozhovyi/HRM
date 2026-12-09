using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Onboarding.Domain;

// ---- Довідники (шаблони, точки, анкети) ----

/// <summary>Шаблон плану адаптації (БВ-3). Посада й підрозділ порожні лише в шаблону «за замовчуванням».</summary>
public sealed class ChecklistTemplate : Entity
{
    public string Name { get; private set; } = "";
    public Guid? PositionId { get; private set; }
    public string? PositionName { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public bool IsDefault { get; private set; }
    public bool Active { get; private set; } = true;

    private ChecklistTemplate() { }

    public ChecklistTemplate(string name, Guid? positionId, string? positionName, Guid? departmentId, bool isDefault)
    {
        Update(name, positionId, positionName, departmentId);
        IsDefault = isDefault;
    }

    public void Update(string name, Guid? positionId, string? positionName, Guid? departmentId)
    {
        Name = name.Trim();
        PositionId = positionId;
        PositionName = positionId is null ? null : positionName?.Trim();
        DepartmentId = departmentId;
    }

    public void Archive()
    {
        if (IsDefault) throw new AppException("template_default", "Шаблон за замовчуванням не можна архівувати.", 409);
        Active = false;
    }
}

/// <summary>Пункт шаблону; <see cref="OffsetDays"/> — днів від дати виходу (−5 — за 5 днів до виходу), null — «одразу».</summary>
public sealed class ChecklistItem : Entity
{
    public Guid TemplateId { get; private set; }
    public string Phase { get; private set; } = Phases.Preboarding;
    public string Category { get; private set; } = Categories.Other;
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string AssigneeKind { get; private set; } = AssigneeKinds.Role;
    public string? AssigneeRole { get; private set; }
    public int? OffsetDays { get; private set; }
    public bool RequiresApproval { get; private set; }
    public int SortOrder { get; private set; }

    /// <summary>Крок процесу прийому на екрані «Справа новачка» (4–7), якщо пункт належить кроку.</summary>
    public int? ProcessStep { get; private set; }

    private ChecklistItem() { }

    public ChecklistItem(
        Guid templateId, string phase, string category, string title, string? description, string assigneeKind, string? assigneeRole,
        int? offsetDays, bool requiresApproval, int sortOrder, int? processStep)
    {
        TemplateId = templateId;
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
    }
}

/// <summary>Довідник контрольних точок (БВ-4), сідиться міграцією.</summary>
public sealed class CheckpointDefinition : Entity
{
    public int Day { get; private set; }
    public string Title { get; private set; } = "";
    public string? MeetingWith { get; private set; }
    public List<string> Forms { get; private set; } = [];
    public bool Active { get; private set; } = true;

    private CheckpointDefinition() { }
}

/// <summary>Анкета (БВ-6): питання — довідник міграцією; зміна питань — нова версія.</summary>
public sealed class FormTemplate : Entity
{
    public string Code { get; private set; } = "";
    public int Version { get; private set; }
    public string Title { get; private set; } = "";
    public string Respondent { get; private set; } = Respondents.Employee;
    public string QuestionsJson { get; private set; } = "[]";
    public bool Active { get; private set; } = true;

    private FormTemplate() { }

    public IReadOnlyList<FormQuestion> Questions() =>
        JsonSerializer.Deserialize<List<FormQuestion>>(QuestionsJson, JsonSerializerOptions.Web) ?? [];
}

public sealed record FormQuestion(string Key, string Text, string Type, bool Required = true);

// ---- Справа ----

public sealed class OnboardingCase : Entity
{
    public string Source { get; private set; } = CaseSources.Manual;
    public Guid? ApplicationId { get; private set; }
    public Guid? CandidateId { get; private set; }
    public Guid? PersonId { get; private set; }

    [Sensitive] public string NewcomerName { get; private set; } = "";
    [Sensitive] public string? PersonalEmail { get; private set; }
    [Sensitive] public string? WorkEmail { get; private set; }
    [Sensitive] public string? WorkEmailNorm { get; private set; }
    public Guid? NewcomerUserId { get; private set; }

    public Guid DepartmentId { get; private set; }
    public string DepartmentName { get; private set; } = "";
    public Guid? StaffingUnitId { get; private set; }
    public Guid? PositionId { get; private set; }
    public string PositionName { get; private set; } = "";

    /// <summary>
    /// Автор заявки на підбір (або обраний кадровиком); null, якщо автора не визначено: справа позначається «призначте
    /// керівника», погодження йдуть кадровику. Рекрутер керівником автоматично не стає.
    /// </summary>
    public Guid? ManagerUserId { get; private set; }
    public Guid? MentorUserId { get; private set; }
    public Guid TemplateId { get; private set; }

    public DateOnly? StartDate { get; private set; }
    public TimeOnly? FirstDayTime { get; private set; }
    public string? WorkAddress { get; private set; }
    public string? MeetBy { get; private set; }
    public DateOnly? ProbationEndDate { get; private set; }

    public string Status { get; private set; } = CaseStatuses.Preboarding;
    public bool PaperMode { get; private set; }

    /// <summary>Посаду не вдалося визначити за штатною одиницею: застосовано шаблон «за замовчуванням» («перевірте посаду»).</summary>
    public bool PositionCheck { get; private set; }

    public DateTimeOffset? WelcomeSentAt { get; private set; }
    public int WelcomeVersion { get; private set; }
    public string? WelcomeFingerprint { get; private set; }

    [Sensitive] public string? CancelReason { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    /// <summary>Найвищий поріг «до кінця ВТ N днів», про який уже нагадано (сума з порогів Settings), по одному на поріг.</summary>
    public string DecisionRemindedDays { get; private set; } = "";

    private OnboardingCase() { }

    public static OnboardingCase Create(
        string source, Guid? applicationId, Guid? candidateId, Guid? personId, string name, string? personalEmail,
        Guid departmentId, string departmentName, Guid? staffingUnitId, Guid? positionId, string positionName,
        Guid? managerUserId, Guid templateId, bool positionCheck)
    {
        var c = new OnboardingCase
        {
            Source = source, ApplicationId = applicationId, CandidateId = candidateId, PersonId = personId,
            NewcomerName = name.Trim(), PersonalEmail = string.IsNullOrWhiteSpace(personalEmail) ? null : personalEmail.Trim(),
            DepartmentId = departmentId, DepartmentName = departmentName, StaffingUnitId = staffingUnitId, PositionId = positionId,
            PositionName = positionName, ManagerUserId = managerUserId, TemplateId = templateId, PositionCheck = positionCheck
        };
        c.Raise(new OnboardingCaseCreated(c.Id, c.DepartmentId));
        return c;
    }

    public bool IsActive => CaseStatuses.Active.Contains(Status);

    public void EnsureActive()
    {
        if (!IsActive) throw new AppException("case_closed", "Справу закрито: зміни неможливі.", 409);
    }

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    public bool ManagerMissing => ManagerUserId is null;

    /// <summary>Повертає true, якщо змінилася дата виходу (потрібен перерахунок строків).</summary>
    public bool SetSchedule(DateOnly? start, TimeOnly? time, string? address, string? meetBy)
    {
        var startChanged = StartDate != start;
        StartDate = start;
        FirstDayTime = time;
        WorkAddress = string.IsNullOrWhiteSpace(address) ? null : address.Trim();
        MeetBy = string.IsNullOrWhiteSpace(meetBy) ? null : meetBy.Trim();
        return startChanged;
    }

    /// <summary>Кінець ВТ; змінився — нагадування про рішення (пороги 14/3 дні) починаються спочатку.</summary>
    public bool SetProbationEnd(DateOnly? end)
    {
        if (ProbationEndDate == end) return false;
        ProbationEndDate = end;
        DecisionRemindedDays = "";
        return true;
    }

    public void SetPersonalEmail(string email) => PersonalEmail = email.Trim();

    public void SetPaperMode(bool paper) => PaperMode = paper;

    public void SetManager(Guid? userId) => ManagerUserId = userId;

    public void SetMentor(Guid? userId) => MentorUserId = userId;

    public void SetTemplate(Guid templateId) => TemplateId = templateId;

    public void SetWorkEmail(string email)
    {
        WorkEmail = email.Trim();
        WorkEmailNorm = NormalizeEmail(email);
    }

    public void LinkUser(Guid userId) => NewcomerUserId = userId;

    public void Unlink() => NewcomerUserId = null;

    public void SetPerson(Guid personId) => PersonId ??= personId;

    /// <summary>
    /// Контрольна сума даних листа (дата, час, адреса, «хто зустріне», особистий email, контакт): повторна відправка потрібна
    /// лише після їх зміни. Зберігається SHA-256, бо до складу входить email (ПД не лягають у незахищену колонку).
    /// </summary>
    public string WelcomeContentFingerprint()
    {
        var raw = $"{StartDate:yyyy-MM-dd}|{FirstDayTime:HH\\:mm}|{WorkAddress}|{MeetBy}|{PersonalEmail?.ToLowerInvariant()}|{MentorUserId ?? ManagerUserId}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    public bool WelcomeDataComplete =>
        StartDate is not null && FirstDayTime is not null && !string.IsNullOrWhiteSpace(WorkAddress)
        && !string.IsNullOrWhiteSpace(MeetBy) && !string.IsNullOrWhiteSpace(PersonalEmail);

    public int MarkWelcomeSent(DateTimeOffset now)
    {
        WelcomeVersion++;
        WelcomeSentAt = now;
        WelcomeFingerprint = WelcomeContentFingerprint();
        Raise(new WelcomeRequested(Id, WelcomeVersion));
        return WelcomeVersion;
    }

    public void StartProbation()
    {
        if (Status != CaseStatuses.Preboarding || StartDate is null) return;
        Status = CaseStatuses.Probation;
        Raise(new NewcomerStarted(Id, PersonId, DepartmentId, StartDate.Value));
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        if (Status != CaseStatuses.Preboarding)
            throw new AppException("case_not_cancellable", "Скасувати можна лише справу до дати виходу.", 409);
        Status = CaseStatuses.Cancelled;
        CancelReason = reason.Trim();
        CancelledAt = now;
    }

    /// <summary>Застосовує рішення по ВТ (див. <see cref="ProbationDecision"/>); допустимо з ВТ, продовження й свого ж рішення до наказу.</summary>
    public void ApplyDecision(string decision, DateOnly? newEnd)
    {
        if (Status is not (CaseStatuses.Probation or CaseStatuses.Extended or CaseStatuses.Completed or CaseStatuses.Terminated))
            throw new AppException("case_not_in_probation", "Рішення по випробувальному терміну ухвалюється після виходу.", 409);
        switch (decision)
        {
            case ProbationDecisions.Passed: Status = CaseStatuses.Completed; break;
            case ProbationDecisions.TerminatedEarly: Status = CaseStatuses.Terminated; break;
            case ProbationDecisions.Extended:
                Status = CaseStatuses.Extended;
                SetProbationEnd(newEnd);
                break;
        }
        Raise(new ProbationDecided(Id, DepartmentId, decision, newEnd));
    }

    /// <summary>Кадровик скасовує ще не оформлене рішення: статус і кінець ВТ повертаються до стану перед рішенням.</summary>
    public void RevertDecision(string previousStatus, DateOnly? previousEnd)
    {
        Status = previousStatus;
        SetProbationEnd(previousEnd);
    }

    public void Purge(DateTimeOffset now, IReadOnlyList<Guid> taskIds, IReadOnlyList<Guid> checkpointIds)
    {
        NewcomerName = "—";
        PersonalEmail = null;
        WorkEmail = null;
        WorkEmailNorm = null;
        CancelReason = null;
        NewcomerUserId = null;
        PurgedAt = now;
        Raise(new OnboardingCasePurged(Id, taskIds, checkpointIds));
    }

    public void MarkDecisionReminded(int days) =>
        DecisionRemindedDays = string.Join(',', DecisionRemindedDays.Split(',', StringSplitOptions.RemoveEmptyEntries).Append(days.ToString()).Distinct());

    public void RaiseDecisionDue(int daysLeft) => Raise(new ProbationDecisionDue(Id, DepartmentId, daysLeft));

    public void RaiseCheckpointsBackfilled(IReadOnlyList<int> days) => Raise(new OnboardingCheckpointsBackfilled(Id, DepartmentId, days));

    public bool WasDecisionReminded(int days) => DecisionRemindedDays.Split(',', StringSplitOptions.RemoveEmptyEntries).Contains(days.ToString());
}

// ---- Задачі ----

public sealed class CaseTask : Entity
{
    public Guid CaseId { get; private set; }
    public Guid? ItemId { get; private set; }
    public string Phase { get; private set; } = Phases.Preboarding;
    public string Category { get; private set; } = Categories.Other;
    public string Title { get; private set; } = "";
    public string? Description { get; private set; }
    public string AssigneeKind { get; private set; } = AssigneeKinds.Role;
    public string? AssigneeRole { get; private set; }
    public Guid? AssigneeUserId { get; private set; }
    public int? OffsetDays { get; private set; }
    public DateOnly? DueDate { get; private set; }

    /// <summary>Строк змінено вручну (або задано датою): зміна дати виходу його не перераховує.</summary>
    public bool DueManual { get; private set; }
    public int? ProcessStep { get; private set; }
    public int SortOrder { get; private set; }
    public string Status { get; private set; } = TaskStatuses.Open;
    public bool RequiresApproval { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTimeOffset? ApprovedAt { get; private set; }
    public Guid? DoneBy { get; private set; }
    public DateTimeOffset? DoneAt { get; private set; }
    [Sensitive] public string? Comment { get; private set; }
    public Guid? FileId { get; private set; }
    public DateTimeOffset? RemindedAt { get; private set; }
    public DateTimeOffset? OverdueNotifiedAt { get; private set; }
    public DateTimeOffset? EscalatedAt { get; private set; }

    private CaseTask() { }

    /// <summary>Задача з пункту шаблону або додана вручну (<paramref name="itemId"/> = null).</summary>
    public static CaseTask Create(
        OnboardingCase onboardingCase, Guid? itemId, string phase, string category, string title, string? description,
        string assigneeKind, string? assigneeRole, int? offsetDays, DateOnly? dueDate, bool dueManual, bool requiresApproval,
        int sortOrder, int? processStep, DateOnly today)
    {
        var task = new CaseTask
        {
            CaseId = onboardingCase.Id, ItemId = itemId, Phase = phase, Category = category, Title = title.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(), AssigneeKind = assigneeKind,
            AssigneeRole = assigneeKind == AssigneeKinds.Role ? assigneeRole : null, OffsetDays = offsetDays,
            RequiresApproval = requiresApproval, SortOrder = sortOrder, ProcessStep = processStep, DueManual = dueManual
        };
        task.AssigneeUserId = task.ResolveUser(onboardingCase);
        task.DueDate = dueDate ?? DefaultDue(onboardingCase, offsetDays, today);
        task.Status = requiresApproval ? TaskStatuses.PendingApproval : TaskStatuses.Open;
        task.Announce(onboardingCase);
        return task;
    }

    /// <summary>Пункт без відносного строку («одразу») — день створення справи; інакше від дати виходу (без неї — без строку).</summary>
    public static DateOnly? DefaultDue(OnboardingCase onboardingCase, int? offsetDays, DateOnly today) =>
        offsetDays is null ? today : onboardingCase.StartDate is { } start ? Deadlines.TaskDue(start, offsetDays.Value) : null;

    public Guid? ResolveUser(OnboardingCase onboardingCase) => AssigneeKind switch
    {
        AssigneeKinds.Manager => onboardingCase.ManagerUserId,
        AssigneeKinds.Mentor => onboardingCase.MentorUserId,
        AssigneeKinds.Newcomer => onboardingCase.NewcomerUserId,
        _ => null
    };

    public bool IsUnfinished => TaskStatuses.Unfinished.Contains(Status);

    private void Announce(OnboardingCase onboardingCase)
    {
        if (Status == TaskStatuses.PendingApproval)
            Raise(new OnboardingTaskApprovalRequested(Id, CaseId, onboardingCase.DepartmentId, onboardingCase.ManagerUserId));
        else if (Status == TaskStatuses.Open)
            Raise(new OnboardingTaskAssigned(Id, CaseId, onboardingCase.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate));
    }

    /// <summary>Підтягує виконавця зі справи (наставника призначено, обліковий запис новачка прив'язано).</summary>
    public void SyncAssignee(OnboardingCase onboardingCase)
    {
        if (AssigneeKind == AssigneeKinds.Role || !IsUnfinished) return;
        var user = ResolveUser(onboardingCase);
        if (user == AssigneeUserId) return;
        AssigneeUserId = user;
        if (Status == TaskStatuses.Open)
            Raise(new OnboardingTaskAssigned(Id, CaseId, onboardingCase.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate));
    }

    /// <summary>Перераховує строк від нової дати виходу; не чіпає виконані й змінені вручну.</summary>
    public bool Recalculate(OnboardingCase onboardingCase)
    {
        if (!IsUnfinished || DueManual || OffsetDays is not { } offset || onboardingCase.StartDate is not { } start) return false;
        var due = Deadlines.TaskDue(start, offset);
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

    public void Edit(string title, string? description, string assigneeKind, string? assigneeRole, DateOnly? due, bool dueGiven, OnboardingCase onboardingCase)
    {
        if (!IsUnfinished) throw new AppException("task_closed", "Закриту задачу змінити не можна.", 409);
        Title = title.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (assigneeKind != AssigneeKind || assigneeRole != AssigneeRole)
        {
            AssigneeKind = assigneeKind;
            AssigneeRole = assigneeKind == AssigneeKinds.Role ? assigneeRole : null;
            AssigneeUserId = ResolveUser(onboardingCase);
            if (Status == TaskStatuses.Open)
                Raise(new OnboardingTaskAssigned(Id, CaseId, onboardingCase.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate));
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

    public void Approve(Guid by, DateTimeOffset now, OnboardingCase onboardingCase)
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
        Announce(onboardingCase);
    }

    /// <summary>Керівника справи змінено (або призначено): запит на погодження йде новому погоджувачу.</summary>
    public void ReannounceApproval(OnboardingCase onboardingCase)
    {
        if (Status == TaskStatuses.PendingApproval) Announce(onboardingCase);
    }

    /// <summary>Строк пункту, що чекає погодження, наближається або минув: одне нагадування погоджувачу.</summary>
    public void RaiseApprovalReminder(OnboardingCase onboardingCase, DateTimeOffset now)
    {
        RemindedAt = now;
        Raise(new OnboardingTaskApprovalRequested(Id, CaseId, onboardingCase.DepartmentId, onboardingCase.ManagerUserId, Reminder: true));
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

    public void AttachFile(Guid fileId) => FileId = fileId;

    public void ClearFile() => FileId = null;

    public void WipeComment() => Comment = null;

    public void MarkReminded(DateTimeOffset now) => RemindedAt = now;
    public void MarkOverdue(DateTimeOffset now) => OverdueNotifiedAt = now;
    public void MarkEscalated(DateTimeOffset now) => EscalatedAt = now;

    public void RaiseDueSoon(OnboardingCase onboardingCase, DateTimeOffset now)
    {
        RemindedAt = now;
        Raise(new OnboardingTaskDueSoon(Id, CaseId, onboardingCase.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value));
    }

    public void RaiseOverdue(OnboardingCase onboardingCase, DateTimeOffset now, bool escalate)
    {
        if (escalate) EscalatedAt = now; else OverdueNotifiedAt = now;
        Raise(new OnboardingTaskOverdue(Id, CaseId, onboardingCase.DepartmentId, AssigneeKind, AssigneeRole, AssigneeUserId, DueDate!.Value, escalate));
    }
}

// ---- Точки, анкети, рішення, історія ----

public sealed class Checkpoint : Entity
{
    public Guid CaseId { get; private set; }
    public Guid DefinitionId { get; private set; }
    public int Day { get; private set; }
    public string Title { get; private set; } = "";
    public string? MeetingWith { get; private set; }
    public List<string> Forms { get; private set; } = [];
    public DateOnly DueDate { get; private set; }
    public string Status { get; private set; } = CheckpointStatuses.Scheduled;
    public DateTimeOffset? MeetingHeldAt { get; private set; }
    public Guid? MeetingMarkedBy { get; private set; }
    [Sensitive] public string? MeetingComment { get; private set; }
    public DateTimeOffset? DueNotifiedAt { get; private set; }
    public DateTimeOffset? MissedNotifiedAt { get; private set; }

    private Checkpoint() { }

    public Checkpoint(Guid caseId, CheckpointDefinition definition, int day, DateOnly due, string status)
    {
        CaseId = caseId;
        DefinitionId = definition.Id;
        Day = day;
        Title = definition.Title;
        MeetingWith = definition.MeetingWith;
        Forms = [.. definition.Forms];
        DueDate = due;
        Status = status;
    }

    public void Reschedule(DateOnly due, int day, string status)
    {
        DueDate = due;
        Day = day;
        Status = status;
        DueNotifiedAt = null;
        MissedNotifiedAt = null;
    }

    public void SetStatus(string status) => Status = status;

    /// <summary>Скидання рішення по ВТ: точка повертається на дату й день до перенесення (позначки повідомлень не скидаються).</summary>
    public void RestoreSchedule(DateOnly due, int day, string status)
    {
        DueDate = due;
        Day = day;
        if (Status != CheckpointStatuses.Done) Status = status;
    }

    public void HoldMeeting(DateTimeOffset when, Guid by, string? comment)
    {
        MeetingHeldAt = when;
        MeetingMarkedBy = by;
        MeetingComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }

    public void MarkDueNotified(DateTimeOffset now, OnboardingCase onboardingCase)
    {
        DueNotifiedAt = now;
        Raise(new OnboardingCheckpointDue(Id, CaseId, onboardingCase.DepartmentId, Day));
    }

    /// <summary>Строк минув ще до заведення справи (дата виходу в минулому): пропущена без окремого повідомлення HRBP.</summary>
    public void MarkMissedSilently(DateTimeOffset now)
    {
        Status = CheckpointStatuses.Missed;
        MissedNotifiedAt = now;
    }

    public void MarkMissed(DateTimeOffset now, OnboardingCase onboardingCase)
    {
        Status = CheckpointStatuses.Missed;
        MissedNotifiedAt = now;
        Raise(new OnboardingCheckpointMissed(Id, CaseId, onboardingCase.DepartmentId, Day));
    }
}

public sealed class FormResponse : Entity
{
    public Guid CaseId { get; private set; }
    public Guid CheckpointId { get; private set; }
    public string FormCode { get; private set; } = "";
    public int FormVersion { get; private set; }
    public string Respondent { get; private set; } = Respondents.Employee;
    public Guid AuthorUserId { get; private set; }
    public Guid? EnteredByUserId { get; private set; }
    public bool OnPaper { get; private set; }
    [Sensitive] public string AnswersJson { get; private set; } = "{}";
    [Sensitive] public string? Comment { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }

    private FormResponse() { }

    public FormResponse(
        Guid caseId, Guid checkpointId, FormTemplate form, Guid author, Guid? enteredBy, bool onPaper, string answersJson,
        string? comment, DateTimeOffset now)
    {
        CaseId = caseId;
        CheckpointId = checkpointId;
        FormCode = form.Code;
        FormVersion = form.Version;
        Respondent = form.Respondent;
        AuthorUserId = author;
        EnteredByUserId = enteredBy;
        OnPaper = onPaper;
        Replace(answersJson, comment, now);
    }

    public void Replace(string answersJson, string? comment, DateTimeOffset now)
    {
        AnswersJson = answersJson;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        SubmittedAt = now;
    }

    public void Wipe()
    {
        AnswersJson = "{}";
        Comment = null;
    }
}

public sealed class ProbationDecision : Entity
{
    public Guid CaseId { get; private set; }
    /// <summary>Рішення й готовність — оцінка працівника (SDR-0001): значення не йдуть у журнал змін.</summary>
    [Sensitive] public string Decision { get; private set; } = "";
    public DateOnly? PreviousEndDate { get; private set; }
    public DateOnly? NewEndDate { get; private set; }
    [Sensitive] public int? Readiness { get; private set; }
    [Sensitive] public string? Comment { get; private set; }
    public Guid DecidedBy { get; private set; }
    public DateTimeOffset DecidedAt { get; private set; }
    public Guid? OrderTaskId { get; private set; }
    public Guid? HrAckBy { get; private set; }
    public DateTimeOffset? HrAckAt { get; private set; }
    public Guid? HrAckFileId { get; private set; }

    /// <summary>Наслідки рішення для скидання (статус справи до рішення, скасовані задачі, перенесена точка): лише id, коди й дати.</summary>
    public string EffectsJson { get; private set; } = "{}";

    /// <summary>Кадровик скинув рішення до оформлення наказу (наслідки відкочено); таке рішення більше не діє.</summary>
    public DateTimeOffset? RevokedAt { get; private set; }
    public Guid? RevokedBy { get; private set; }

    private ProbationDecision() { }

    public ProbationDecision(
        Guid caseId, string decision, DateOnly? previousEnd, DateOnly? newEnd, int? readiness, string? comment, Guid by, DateTimeOffset now)
    {
        CaseId = caseId;
        Change(decision, previousEnd, newEnd, readiness, comment, by, now);
    }

    public bool Acknowledged => HrAckAt is not null;

    public DecisionEffects Effects() =>
        JsonSerializer.Deserialize<DecisionEffects>(EffectsJson, JsonSerializerOptions.Web) ?? new DecisionEffects(CaseStatuses.Probation, null, [], null);

    public void SetEffects(DecisionEffects effects) => EffectsJson = JsonSerializer.Serialize(effects, JsonSerializerOptions.Web);

    public void Revoke(Guid by, DateTimeOffset now)
    {
        if (Acknowledged) throw new AppException("decision_acknowledged", "Наказ за рішенням уже оформлено: скинути рішення не можна.", 409);
        RevokedAt = now;
        RevokedBy = by;
    }

    public void Change(string decision, DateOnly? previousEnd, DateOnly? newEnd, int? readiness, string? comment, Guid by, DateTimeOffset now)
    {
        if (Acknowledged) throw new AppException("decision_acknowledged", "Наказ за рішенням уже оформлено: змінити рішення не можна.", 409);
        Decision = decision;
        PreviousEndDate = previousEnd;
        NewEndDate = newEnd;
        Readiness = readiness;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        DecidedBy = by;
        DecidedAt = now;
    }

    public void SetOrderTask(Guid taskId) => OrderTaskId = taskId;

    public void Acknowledge(Guid by, DateTimeOffset now, Guid? fileId)
    {
        if (Acknowledged) throw new AppException("decision_acknowledged", "Наказ за цим рішенням уже оформлено.", 409);
        HrAckBy = by;
        HrAckAt = now;
        HrAckFileId = fileId;
    }

    public void WipeComment() => Comment = null;
}

/// <summary>Що змінило рішення по ВТ: для скидання кадровиком (повернення стану справи, задач і підсумкової точки).</summary>
public sealed record DecisionEffects(
    string PreviousStatus, DateOnly? PreviousEndDate, IReadOnlyList<CancelledTaskEffect> CancelledTasks, CheckpointEffect? Checkpoint);

public sealed record CancelledTaskEffect(Guid TaskId, string PreviousStatus);

/// <summary>Підсумкову точку перенесено (<see cref="Added"/> = false — з цих дати, дня й статусу) або додано нову.</summary>
public sealed record CheckpointEffect(Guid CheckpointId, bool Added, DateOnly PreviousDue, int PreviousDay, string PreviousStatus);

/// <summary>Історія справи (БВ-10, частково): лише id, коди й дати; без ПД, оцінок і коментарів.</summary>
public sealed class CaseEvent : Entity
{
    public Guid CaseId { get; private set; }
    public string Kind { get; private set; } = "";
    public Guid? ActorUserId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private CaseEvent() { }

    public CaseEvent(Guid caseId, string kind, Guid? actor, DateTimeOffset at, object? data = null)
    {
        CaseId = caseId;
        Kind = kind;
        ActorUserId = actor;
        At = at;
        DataJson = data is null ? "{}" : JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
    }
}
