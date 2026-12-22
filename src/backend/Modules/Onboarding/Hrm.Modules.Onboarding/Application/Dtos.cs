using System.Text.Json;
using Hrm.Modules.Onboarding.Domain;

namespace Hrm.Modules.Onboarding.Application;

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

public sealed record CaseListItemDto(
    Guid Id, string NewcomerName, string PositionName, Guid DepartmentId, string DepartmentName, DateOnly? StartDate, string Status,
    int TasksDone, int TasksTotal, bool Overdue, bool PositionCheck, string Source, Guid? ManagerUserId, bool ManagerMissing);

public sealed record TaskDto(
    Guid Id, string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole,
    Guid? AssigneeUserId, string? AssigneeName, DateOnly? DueDate, bool Overdue, string Status, bool RequiresApproval, int? ProcessStep,
    Guid? ApprovedBy, DateTimeOffset? ApprovedAt, Guid? DoneBy, string? DoneByName, DateTimeOffset? DoneAt, string? Comment, Guid? FileId, bool Manual)
{
    /// <summary>Документ особової справи: потребує файлу або позначки «паперовий оригінал».</summary>
    public bool DocumentRequired { get; init; }
    public bool PaperOriginal { get; init; }

    /// <summary>Пункт виконано, а документа немає (ні файлу, ні паперового оригіналу).</summary>
    public bool DocumentMissing { get; init; }
}

public sealed record CheckpointDto(
    Guid Id, int Day, string Title, string? MeetingWith, IReadOnlyList<string> Forms, IReadOnlyList<string> SubmittedForms, DateOnly DueDate,
    string Status, DateTimeOffset? MeetingHeldAt);

public sealed record ProcessStepDto(int Number, string Title, string Status);

/// <summary>Підсумок рішення без оцінки й коментаря (їх віддає лише журнальований перегляд відповідей).</summary>
public sealed record DecisionSummaryDto(Guid Id, string Decision, DateOnly? NewEndDate, DateTimeOffset DecidedAt, bool Acknowledged, Guid? OrderTaskId);

public sealed record CaseCardDto(
    Guid Id, string Source, string NewcomerName, string? PersonalEmail, string? WorkEmail, Guid? NewcomerUserId, string PositionName,
    Guid DepartmentId, string DepartmentName, DateOnly? StartDate, string? FirstDayTime, string? WorkAddress, string? MeetBy,
    DateOnly? ProbationEndDate, string Status, bool PaperMode, bool PositionCheck, Guid? ManagerUserId, string? ManagerName,
    Guid? MentorUserId, string? MentorName, Guid TemplateId, string? TemplateName, DateTimeOffset? WelcomeSentAt, int WelcomeVersion,
    bool WelcomeOutdated, bool WelcomeReady, int? DayNumber, int ProbationDays, int TasksDone, int TasksTotal, string? CancelReason,
    IReadOnlyList<ProcessStepDto> Steps, IReadOnlyList<TaskDto> Tasks, IReadOnlyList<CheckpointDto> Checkpoints,
    DecisionSummaryDto? Decision, bool CanSeeFeedback, uint Version, bool ManagerMissing, bool CanManage, bool CanEditPlan, bool CanApprove)
{
    /// <summary>Кадрова подія прийому (HR Admin), що веде наказ справи; null — немає (TDD «hr-events-orders», PR 4).</summary>
    public OnboardingHrEventDto? HrEvent { get; init; }

    /// <summary>Чинне виключення з автоматизації (БВ-7); null — автоматизація працює.</summary>
    public AutomationExclusionDto? AutomationExclusion { get; init; }

    /// <summary>Кадровик справи може виключити людину з автоматизації чи повернути (тогл <c>onboarding.automation-exclusion</c>, справа активна).</summary>
    public bool CanExcludeFromAutomation { get; init; }
}

/// <summary><c>Reason</c> — лише кадровику й керівнику справи. <c>LearningLinked</c> = false: картки працівника в Org ще немає, тож навчання не зупинено.</summary>
public sealed record AutomationExclusionDto(string? Reason, DateTimeOffset ExcludedAt, bool LearningLinked);

public sealed record HistoryItemDto(Guid Id, string Kind, Guid? ActorUserId, string? ActorName, DateTimeOffset At, JsonElement Data);

public sealed record FormQuestionDto(string Key, string Text, string Type, bool Required);
public sealed record FormDto(string Code, int Version, string Title, string Respondent, IReadOnlyList<FormQuestionDto> Questions);

public sealed record ResponseDto(
    Guid Id, Guid CheckpointId, int Day, string FormCode, int FormVersion, string Respondent, Guid AuthorUserId, string? AuthorName,
    bool OnPaper, Guid? EnteredByUserId, JsonElement Answers, string? Comment, DateTimeOffset SubmittedAt);

public sealed record ProbationDecisionDto(
    Guid Id, string Decision, DateOnly? PreviousEndDate, DateOnly? NewEndDate, int? Readiness, string? Comment, Guid DecidedBy,
    string? DecidedByName, DateTimeOffset DecidedAt, bool Acknowledged, DateTimeOffset? HrAckAt, Guid? HrAckFileId, Guid? OrderTaskId,
    DateTimeOffset? RevokedAt);

public sealed record FeedbackDto(IReadOnlyList<ResponseDto> Responses, IReadOnlyList<ProbationDecisionDto> Decisions);

/// <summary>Рядок черги «Мої задачі»: мінімум даних виконавцю (без особистого email, анкет і чужих коментарів).</summary>
public sealed record QueueTaskDto(
    Guid TaskId, Guid CaseId, string Title, string? Description, string Category, string Phase, DateOnly? DueDate, bool Overdue,
    string Status, string NewcomerName, string PositionName, string DepartmentName, DateOnly? StartDate, string? WorkEmail,
    string? AssigneeRole, bool RequiresApproval, Guid? FileId, string? Comment)
{
    /// <summary>Процес задачі: <c>onboarding</c> чи <c>offboarding</c>.</summary>
    public string Process { get; init; } = "onboarding";

    public bool DocumentRequired { get; init; }

    /// <summary>Пункт виконано без документа, і його ще можна додати (справу не скасовано).</summary>
    public bool DocumentMissing { get; init; }

    /// <summary>Останній робочий день (лише пункти звільнення).</summary>
    public DateOnly? LastDay { get; init; }
}

public sealed record ContactDto(string Role, string Name, string? Email);

public sealed record MyFormTodoDto(Guid CheckpointId, string FormCode, string Title, int Day, DateOnly DueDate, bool Submitted);

public sealed record MyPlanDto(
    bool HasPlan, Guid? CaseId, string? PositionName, string? DepartmentName, DateOnly? StartDate, string? FirstDayTime, string? WorkAddress,
    string? MeetBy, string? Status, DateOnly? ProbationEndDate, int? DayNumber, bool PaperMode, IReadOnlyList<QueueTaskDto> Tasks,
    IReadOnlyList<CheckpointDto> Checkpoints, IReadOnlyList<MyFormTodoDto> Forms, IReadOnlyList<ContactDto> Contacts,
    string? DecisionResult, DateOnly? NewEndDate);

public sealed record MenteeDto(
    Guid CaseId, string NewcomerName, string PositionName, string DepartmentName, DateOnly? StartDate, string Status, int? DayNumber,
    string? WorkEmail, int TasksDone, int TasksTotal, IReadOnlyList<QueueTaskDto> MyTasks, IReadOnlyList<CheckpointDto> Checkpoints,
    IReadOnlyList<MyFormTodoDto> Forms);

public sealed record TemplateItemDto(
    Guid Id, string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole,
    int? OffsetDays, bool RequiresApproval, int SortOrder, int? ProcessStep, bool DocumentRequired);

public sealed record TemplateDto(
    Guid Id, string Name, Guid? PositionId, string? PositionName, Guid? DepartmentId, bool IsDefault, bool Active, int ItemCount,
    IReadOnlyList<TemplateItemDto> Items)
{
    /// <summary>Процес шаблону: <c>onboarding</c> чи <c>offboarding</c>.</summary>
    public string Process { get; init; } = "onboarding";
}

public sealed record MatrixPositionDto(Guid TemplateId, string TemplateName, Guid? PositionId, string? PositionName, Guid? DepartmentId, bool IsDefault);
public sealed record MatrixCellDto(Guid TemplateId, bool Present, bool RequiresApproval, string? AssigneeRole);
public sealed record MatrixRowDto(string Category, string Title, IReadOnlyList<MatrixCellDto> Cells);
public sealed record AccessMatrixDto(IReadOnlyList<MatrixPositionDto> Columns, IReadOnlyList<MatrixRowDto> Rows);

public sealed record ReferenceCheckpointDto(int Day, string Title, string? MeetingWith, IReadOnlyList<string> Forms);
public sealed record ReferenceDto(
    IReadOnlyList<string> Phases, IReadOnlyList<string> Categories, IReadOnlyList<string> AssigneeKinds, IReadOnlyList<string> AssigneeRoles,
    IReadOnlyList<string> Decisions, IReadOnlyList<ReferenceCheckpointDto> Checkpoints, int ProbationDays, int ProbationMaxDays,
    bool ProbationEnabled, bool CabinetEnabled, bool WelcomeAutoSend)
{
    /// <summary>Керівник може пропонувати зміни до шаблонів (Q-370).</summary>
    public bool TemplateProposals { get; init; }
}

