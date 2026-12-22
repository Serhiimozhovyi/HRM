namespace Hrm.Modules.HrAdmin.Application;

// DTO кадрових подій (TDD «hr-events-orders»). Імена з префіксом HrEvent унікальні в OpenAPI. Сум немає ніде.

public sealed record HrEventItemDto(
    Guid Id, string Number, string Kind, string KindName, string Origin, string Status, string? CurrentStep, string? CurrentStepName, DateOnly? CurrentStepDueOn,
    bool Overdue, Guid? PersonId, string? PersonName, string? PositionName, Guid DepartmentId, string? DepartmentName, Guid? TargetDepartmentId,
    string? TargetDepartmentName, Guid? TargetPositionId, string? TargetPositionName, DateOnly EffectiveDate, Guid? HandlerUserId, string? HandlerName, bool Mine,
    IReadOnlyList<string> Checks, string? MismatchCode, bool Backfilled, DateTimeOffset CreatedAt, uint Version);

public sealed record HrEventPage(IReadOnlyList<HrEventItemDto> Items, string? NextCursor);

public sealed record HrEventStepDto(
    string Code, string Name, int Seq, string Status, DateTimeOffset? ActivatedAt, DateOnly? DueOn, bool Overdue, DateTimeOffset? DoneAt, Guid? DoneByUserId,
    string? DoneByName, string? DoneOrigin, string? Reference, DateOnly? ReferenceDate, string Note, string SkipReason, string? ExternalRef);

public sealed record HrEventLogDto(string Kind, string? Step, Guid? ByUserId, string? ByName, DateTimeOffset At, IReadOnlyDictionary<string, string?> Data);

/// <summary>Що можна зробити зараз: дії й вимоги до полів активного кроку. <c>CanRetry</c> — адаптер 1С/DocNet не впорався з кроком (<c>failed</c>).</summary>
public sealed record HrEventActionsDto(
    bool CanClaim, bool CanComplete, bool CanSkip, string? ReopenStep, bool CanCancel, bool ReferenceRequired, bool ReferenceDateRequired, bool NoteRequired,
    bool CanRetry);

/// <summary>
/// Картка події. <see cref="SourceStatus"/> — стан справи Onboarding (<c>active</c>, <c>finished</c>, <c>cancelled</c>, <c>missing</c>; null — джерело не
/// Onboarding); <see cref="SourceSyncedAt"/> — коли стрічка востаннє змінила подію; <see cref="SourceAttachedAt"/> — коли справу приєднано до ручної події.
/// <see cref="Request"/> — запит-джерело, лише якщо користувач може його відкрити (як <c>getHrRequest</c>); інакше null, а <see cref="RequestId"/> і
/// <see cref="SourceRef"/> запиту теж null (Q-260).
/// </summary>
public sealed record HrEventCardDto(
    HrEventItemDto Event, string? SourceRef, Guid? RequestId, Guid? EmploymentId, Guid? StaffingUnitId, DateOnly? TemporaryUntil, string Note, string CancelReason,
    DateTimeOffset? DoneAt, DateTimeOffset? CancelledAt, IReadOnlyList<HrEventStepDto> Steps, IReadOnlyList<HrEventLogDto> History, HrEventActionsDto Actions,
    uint Version, string? SourceStatus, DateTimeOffset? SourceSyncedAt, DateTimeOffset? SourceAttachedAt, HrEventSourceRequestDto? Request, HrEventAccessChangeDto? AccessChange);

/// <summary>Стан задачі ІТ «змінити доступи» в картці події: <c>open</c> або <c>done</c>.</summary>
public sealed record HrEventAccessChangeDto(string Status, DateOnly? DueOn, bool Overdue, DateTimeOffset? DoneAt, string? DoneByName);

/// <summary>Задача ІТ: кого, звідки, куди й з якої дати переводять. Окладу, номера наказу й приміток немає.</summary>
public sealed record AccessChangeItemDto(
    Guid Id, string Number, string? PersonName, string? DepartmentName, string? TargetDepartmentName, string? TargetPositionName, DateOnly EffectiveDate,
    DateOnly? TemporaryUntil, string Status, DateOnly? DueOn, bool Overdue, DateTimeOffset? DoneAt, string? DoneByName, uint Version);

public sealed record AccessChangePage(IReadOnlyList<AccessChangeItemDto> Items, string? NextCursor);

/// <summary>Запит HR, з якого відкрито подію: людський номер, статус і чи його закрито (<c>done</c>).</summary>
public sealed record HrEventSourceRequestDto(Guid Id, string Number, string Status, bool Closed);

/// <summary>Плитки БВ-6 в області користувача (лише живі події).</summary>
public sealed record HrEventsSummaryDto(int Unfinished, int OverdueSteps, int MissingDocuments, int AwaitingOneC, int Mismatches);

public sealed record HrEventCreateBody(
    string? Kind, Guid? PersonId, Guid? EmploymentId, DateOnly? EffectiveDate, Guid? TargetDepartmentId, Guid? TargetPositionId, Guid? StaffingUnitId,
    DateOnly? TemporaryUntil, string? Note, bool? Force);

public sealed record HrEventVersionBody(uint? Version);
public sealed record HrEventCompleteBody(uint? Version, string? Reference, DateOnly? ReferenceDate, string? Note);
public sealed record HrEventReasonBody(uint? Version, string? Reason);

/// <summary>«Оновити зараз»: скільки подій відкрито запуском (фази <c>requests</c> і <c>feed</c>) і коли.</summary>
public sealed record HrEventsSyncResultDto(int Opened, DateTimeOffset At);

/// <summary>Пакетна позначка «внесено в 1С» чи «підписано в DocNet»: <c>code</c> — <c>onec</c> або <c>docnet</c>, до <c>hr-events.batch-max</c> подій.</summary>
public sealed record HrEventBatchCompleteBody(string? Code, IReadOnlyList<HrEventBatchItemBody>? Items);

public sealed record HrEventBatchItemBody(Guid? Id, uint? Version, string? Reference, DateOnly? ReferenceDate, string? Note);

/// <summary>Результат елемента: <c>ok</c> з новою версією чи <c>error</c> з кодом помилки (той самий, що в одиночній дії).</summary>
public sealed record HrEventBatchItemResultDto(Guid? Id, string Status, string? Code, uint? Version);

public sealed record HrEventBatchResultDto(int Completed, int Failed, IReadOnlyList<HrEventBatchItemResultDto> Items);

/// <summary>
/// Рядок журналу обмінів з 1С і DocNet: лише коди, кількість подій і зовнішній id. <see cref="EventCount"/> пакетного рядка (пакетний експорт, позначка)
/// бачить лише його автор, іншим — null: пакет міг містити події поза їхньою областю (рев'ю PR 3). Рядок однієї події — 1.
/// </summary>
public sealed record HrEventExchangeDto(
    Guid Id, string System, string Adapter, string Operation, string? Format, string Status, string? ErrorCode, string? ExternalRef, int? EventCount,
    Guid? ByUserId, string? ByName, DateTimeOffset At);

/// <summary>Файл пакета наказу (в пам'яті, не зберігається).</summary>
public sealed record HrEventPackageFile(byte[] Content, string ContentType, string FileName, int Count, int Total);
