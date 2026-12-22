using System.Text.Json;

namespace Hrm.Modules.Onboarding.Application;

public sealed record ExitListItemDto(
    Guid Id, string LeaverName, string PositionName, Guid DepartmentId, string DepartmentName, DateOnly LastDay, string Status,
    string? ReasonCategory, int TasksDone, int TasksTotal, bool Overdue, Guid? ManagerUserId, bool ManagerMissing, bool OrgDateDiffers, string Source);

/// <summary>Стан анкети без відповідей: заповнено, відмова, режим. Відповіді віддає лише журнальований перегляд для HRBP.</summary>
public sealed record ExitInterviewStatusDto(string FormCode, string Respondent, bool Submitted, bool Declined, string? Mode, DateTimeOffset? SubmittedAt);

/// <summary>
/// Картка справи звільнення. Категорія причини видна всім, хто бачить справу; код, підстава, коментар і рекомендація щодо повторного найму —
/// лише з <c>offboarding.reason.read</c> (керівнику — його власна рекомендація). <see cref="LeaverUserId"/> — обліковий запис HRM працівника
/// (null — не знайдено, кадровик вибирає вручну); <see cref="AccountIssue"/> — чому автоматичне вимкнення неможливе.
/// </summary>
public sealed record ExitCardDto(
    Guid Id, string Source, Guid? OnboardingCaseId, Guid? PersonId, string LeaverName, string PositionName, Guid DepartmentId,
    string DepartmentName, Guid? ManagerUserId, string? ManagerName, DateOnly LastDay, DateOnly? NoticeDate, string Status, string? ReasonCategory,
    string? ReasonCode, string? LegalBasis, string? ReasonComment, string? Rehire, string? RehireComment, DateTimeOffset? ManagerConfirmedAt,
    DateTimeOffset? OrderAckAt, DateTimeOffset? SettlementAckAt, DateTimeOffset? AccountDeactivatedAt, DateOnly? OrgEndDate, bool OrgDateDiffers,
    Guid TemplateId, int TasksDone, int TasksTotal, IReadOnlyList<ProcessStepDto> Steps, IReadOnlyList<TaskDto> Tasks,
    IReadOnlyList<ExitInterviewStatusDto> Interviews, uint Version, bool ManagerMissing, bool CanManage, bool CanEditPlan, bool CanApprove,
    bool CanReadReason, bool CanReadInterview, DateTimeOffset? ClosedAt, Guid? LeaverUserId, string? LeaverUserName, string? AccountIssue)
{
    /// <summary>Кадрова подія звільнення (HR Admin), що веде наказ і дату з Org для справи; null — немає (TDD «hr-events-orders», PR 4).</summary>
    public OnboardingHrEventDto? HrEvent { get; init; }

    /// <summary>Дата виплати й номер відомості: лише кадровику справи. Підтвердження ручне, зв'язку з 1С немає.</summary>
    public DateOnly? SettledOn { get; init; }
    public string? SettlementRef { get; init; }
    public string? SettlementAckByName { get; init; }

    /// <summary>Документи передано в особову справу; <see cref="DocumentsMissing"/> — скільки пунктів-документів без файлу й паперового оригіналу.</summary>
    public DateTimeOffset? ArchiveAckAt { get; init; }
    public string? ArchiveAckByName { get; init; }
    public string? ArchiveRef { get; init; }
    public int DocumentsMissing { get; init; }

    /// <summary>«Наказ оформлено» поставила кадрова подія з цим номером (<c>HE-…</c>), а не кадровик вручну; інакше null.</summary>
    public string? OrderAckFromHrEventNumber { get; init; }
}

public sealed record ExitReasonDto(string Code, string Category, string Title);
public sealed record ExitLegalBasisDto(string Code, string Title);
public sealed record ExitReferenceDto(
    IReadOnlyList<string> Statuses, IReadOnlyList<string> Categories, IReadOnlyList<ExitReasonDto> Reasons, IReadOnlyList<ExitLegalBasisDto> LegalBases,
    IReadOnlyList<string> Phases, IReadOnlyList<string> TaskCategories, IReadOnlyList<string> AssigneeKinds, IReadOnlyList<string> InterviewModes);

public sealed record ExitEmploymentDto(
    Guid EmploymentId, Guid PersonId, string DepartmentName, string PositionName, DateOnly StartDate, DateOnly? EndDate, bool HasActiveCase);

public sealed record ExitPersonHitDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName);

/// <summary>«Мій вихід»: працівник бачить лише власні дати, власні пункти й стан власної анкети; не причину, не рекомендацію, не чужі пункти.</summary>
public sealed record MyExitDto(
    Guid CaseId, DateOnly LastDay, string Status, string PositionName, string DepartmentName, IReadOnlyList<TaskDto> Tasks,
    IReadOnlyList<ExitInterviewStatusDto> Interviews, bool InterviewOpen, IReadOnlyList<ExitReasonDto> Reasons);

public sealed record ExitInterviewAnswerDto(
    Guid Id, string FormCode, int FormVersion, string Respondent, string Mode, bool Declined, Guid? AuthorUserId, string? AuthorName,
    Guid? EnteredByUserId, JsonElement Answers, string? Comment, DateTimeOffset SubmittedAt, bool Purged);

public sealed record ExitInterviewsDto(IReadOnlyList<ExitInterviewAnswerDto> Interviews);

public sealed record ExitAnalyticsCell(int? Value, bool Suppressed);

public sealed record ExitScoreDto(string Key, string Text, decimal? Average, bool Suppressed);

public sealed record ExitAnalyticsDto(
    string Period, DateOnly From, DateOnly To, int MinGroup, bool Suppressed, int? Total, IReadOnlyDictionary<string, ExitAnalyticsCell>? ByCategory,
    IReadOnlyDictionary<string, ExitAnalyticsCell>? ByReason, ExitAnalyticsCell? Interviews, IReadOnlyList<ExitScoreDto>? Scores);

/// <summary>Виконавець у результаті нагадування: роль (тоді <c>Recipients</c> — кількість користувачів ролі в підрозділі без працівника) чи користувач.</summary>
public sealed record ExitReminderAssigneeDto(string Kind, string? Role, Guid? UserId, string? UserName, int Tasks, int Recipients);

/// <summary>
/// Результат «Нагадати виконавцям». <c>Recipients</c> — скільки людей отримають повідомлення (оцінка на момент запиту); пункти без
/// виконавця (немає керівника, облікового запису працівника чи користувачів ролі) рахуються в <c>SkippedNoRecipient</c>, не відкриті — в <c>SkippedNotOpen</c>.
/// </summary>
public sealed record ExitReminderResultDto(
    Guid ReminderId, DateTimeOffset SentAt, DateTimeOffset NextAllowedAt, int TasksReminded, int AssigneesReminded, int Recipients,
    int SkippedNotOpen, int SkippedNoRecipient, IReadOnlyList<ExitReminderAssigneeDto> Assignees);
