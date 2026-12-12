namespace Hrm.Modules.HrAdmin.Application;

// DTO кадрових подій (TDD «hr-events-orders»). Імена з префіксом HrEvent унікальні в OpenAPI. Сум немає ніде.

public sealed record HrEventItemDto(
    Guid Id, string Number, string Kind, string KindName, string Origin, string Status, string? CurrentStep, string? CurrentStepName, DateOnly? CurrentStepDueOn,
    bool Overdue, Guid? PersonId, string? PersonName, string? PositionName, Guid DepartmentId, string? DepartmentName, Guid? TargetDepartmentId,
    string? TargetDepartmentName, Guid? TargetPositionId, string? TargetPositionName, DateOnly EffectiveDate, Guid? HandlerUserId, string? HandlerName, bool Mine,
    IReadOnlyList<string> Checks, string? MismatchCode, bool Backfilled, DateTimeOffset CreatedAt);

public sealed record HrEventPage(IReadOnlyList<HrEventItemDto> Items, string? NextCursor);

public sealed record HrEventStepDto(
    string Code, string Name, int Seq, string Status, DateTimeOffset? ActivatedAt, DateOnly? DueOn, bool Overdue, DateTimeOffset? DoneAt, Guid? DoneByUserId,
    string? DoneByName, string? DoneOrigin, string? Reference, DateOnly? ReferenceDate, string Note, string SkipReason);

public sealed record HrEventLogDto(string Kind, string? Step, Guid? ByUserId, string? ByName, DateTimeOffset At, IReadOnlyDictionary<string, string?> Data);

/// <summary>Що можна зробити зараз: дії й вимоги до полів активного кроку.</summary>
public sealed record HrEventActionsDto(
    bool CanClaim, bool CanComplete, bool CanSkip, string? ReopenStep, bool CanCancel, bool ReferenceRequired, bool ReferenceDateRequired, bool NoteRequired);

public sealed record HrEventCardDto(
    HrEventItemDto Event, string? SourceRef, Guid? RequestId, Guid? EmploymentId, Guid? StaffingUnitId, DateOnly? TemporaryUntil, string Note, string CancelReason,
    DateTimeOffset? DoneAt, DateTimeOffset? CancelledAt, IReadOnlyList<HrEventStepDto> Steps, IReadOnlyList<HrEventLogDto> History, HrEventActionsDto Actions,
    uint Version);

/// <summary>Плитки БВ-6 в області користувача (лише живі події).</summary>
public sealed record HrEventsSummaryDto(int Unfinished, int OverdueSteps, int MissingDocuments, int AwaitingOneC, int Mismatches);

public sealed record HrEventCreateBody(
    string? Kind, Guid? PersonId, Guid? EmploymentId, DateOnly? EffectiveDate, Guid? TargetDepartmentId, Guid? TargetPositionId, Guid? StaffingUnitId,
    DateOnly? TemporaryUntil, string? Note, bool? Force);

public sealed record HrEventVersionBody(uint? Version);
public sealed record HrEventCompleteBody(uint? Version, string? Reference, DateOnly? ReferenceDate, string? Note);
public sealed record HrEventReasonBody(uint? Version, string? Reason);

/// <summary>«Оновити зараз»: скільки подій відкрито запуском (фаза <c>requests</c>) і коли.</summary>
public sealed record HrEventsSyncResultDto(int Opened, DateTimeOffset At);
