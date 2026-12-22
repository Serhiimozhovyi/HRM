namespace Hrm.Modules.HrAdmin.Application;

// DTO зрізу «строки, військовий облік і перевірка даних». Імена унікальні в OpenAPI (префікси HrControl і Military).

public sealed record HrControlStepDto(int Threshold, string Status, IReadOnlyList<string> Audiences, DateTimeOffset At);

public sealed record HrControlDeadlineDto(
    Guid Id, string Kind, string KindName, DateOnly DueOn, int DaysLeft, string Status, Guid? DepartmentId, string? DepartmentName, Guid PersonId, string? PersonName,
    string? PositionName, bool ManagerNotified, IReadOnlyList<HrControlStepDto> Steps, Guid? TaskId, string? TaskStatus);

public sealed record HrControlDeadlinePage(IReadOnlyList<HrControlDeadlineDto> Items, string? NextCursor);

public sealed record HrControlTaskItemDto(
    Guid Id, string Area, string Kind, string KindName, string Status, string? Stage, string? Resolution, Guid? DepartmentId, string? DepartmentName, Guid? PersonId,
    string? PersonName, string? PositionName, DateOnly? DueOn, DateOnly FirstSeenOn, DateOnly LastSeenOn, Guid? AssigneeUserId, string? AssigneeName, bool Mine);

public sealed record HrControlTaskPage(IReadOnlyList<HrControlTaskItemDto> Items, string? NextCursor);

public sealed record HrControlTaskEventDto(string Kind, string? Code, Guid? ActorUserId, string? ActorName, DateTimeOffset At);

public sealed record HrControlTaskActionsDto(bool CanClaim, bool CanResolve, bool CanDismiss, bool CanReopen, bool CanStage, IReadOnlyList<string> Resolutions, IReadOnlyList<string> DismissReasons);

public sealed record HrControlTaskCardDto(
    HrControlTaskItemDto Task, string? Rule, DateOnly? DeadlineDueOn, bool? ManagerNotified, IReadOnlyList<HrControlStepDto> Steps, string Note,
    IReadOnlyList<HrControlTaskEventDto> History, HrControlTaskActionsDto Actions, uint Version);

public sealed record HrControlResolveBody(string? Resolution, string? Note, uint? Version);
public sealed record HrControlDismissBody(string? Reason, string? Note, uint? Version);
public sealed record HrControlVersionBody(uint? Version);
public sealed record HrControlStageBody(string? Stage, uint? Version);

public sealed record HrControlKindCountDto(string Kind, string Name, int Count, int Overdue);

public sealed record HrControlRunInfoDto(string Job, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, int Found, int Opened, int Closed, int Failed, string? ErrorCode, bool Manual);

/// <summary>
/// Плитки «Строки і контроль даних». <c>OverdueRequests</c> — прострочені запити HR без переданих у кадрову подію (поки ввімкнено <c>hr-events</c>).
/// <c>UnfinishedProcesses</c> (БВ-6 «незавершені процеси») — живі кадрові події + відкриті задачі контролю + погоджені й не виконані запити HR без
/// передачі в подію; <c>OverdueProcesses</c> — події з простроченим кроком + прострочені задачі + <c>OverdueRequests</c>. Кожен процес — один раз.
/// </summary>
public sealed record HrControlSummaryDto(
    bool DeadlinesEnabled, bool DataCheckEnabled, IReadOnlyList<HrControlKindCountDto> Deadlines, IReadOnlyList<HrControlKindCountDto> DataTasks, int OverdueRequests,
    HrControlRunInfoDto? LastDataCheck, HrControlRunInfoDto? LastDeadlines, int UnfinishedProcesses, int OverdueProcesses);

public sealed record HrControlRunResultDto(int Changes, DateTimeOffset At);

/// <summary>Картка для керівника: ПІБ, посада, підрозділ, вид, дата. Для військового строку — лише підказка звернутися до військово-облікового столу.</summary>
public sealed record HrControlNoticeDto(
    Guid DeadlineId, string Area, string Kind, string KindName, DateOnly DueOn, int DaysLeft, string PersonName, string? PositionName, string? DepartmentName, string? Hint);

public sealed record MilitaryStepDto(int Threshold, string Status, IReadOnlyList<string> Audiences, DateTimeOffset At);

public sealed record MilitaryRecordItemDto(
    Guid Id, Guid PersonId, string? PersonName, string? PositionName, Guid? DepartmentId, string? DepartmentName, string RegistrationStatus, string ServiceStatus, bool Reserved,
    DateOnly? ReservedUntil, int? DaysLeft, bool Removed, IReadOnlyList<MilitaryStepDto> Steps, Guid? TaskId, string? TaskStage,
    bool Deferred, DateOnly? DeferredUntil);

public sealed record MilitaryRecordPage(IReadOnlyList<MilitaryRecordItemDto> Items, string? NextCursor);

public sealed record MilitaryChangeDto(Guid Id, Guid RecordId, string? PersonName, DateTimeOffset At, string Kind, IReadOnlyList<string> Fields, IReadOnlyDictionary<string, MilitaryChangeValue> Values);

public sealed record MilitaryChangePage(IReadOnlyList<MilitaryChangeDto> Items, string? NextCursor);

public sealed record MilitaryRecordCardDto(
    MilitaryRecordItemDto Record, DateOnly? ReservedFrom, DateOnly? MobilizedOn, DateOnly? DemobilizedOn, string Tcc, string ReservationRef, string Source,
    IReadOnlyList<MilitaryChangeDto> Changes, IReadOnlyList<HrControlTaskItemDto> Tasks);

public sealed record MilitaryKindCountDto(string Kind, int Count);

public sealed record MilitarySummaryDto(
    int Liable, int Reserved, decimal ReservedPercent, int ReservationDueSoon, int Mobilized, int Demobilized, int DetailsChanged,
    IReadOnlyList<MilitaryKindCountDto> ChangesLast7Days, HrControlRunInfoDto? LastDeadlines, HrControlRunInfoDto? LastDataCheck, int Total, int Deferred);

public sealed record MilitaryImportItemDto(
    Guid Id, string Adapter, string Source, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, Guid? ByUserId, string? ByName, bool DryRun, int Created, int Updated,
    int Removed, int Rejected, IReadOnlyList<MilitaryError> Errors);

public sealed record MilitaryImportPage(IReadOnlyList<MilitaryImportItemDto> Items);
