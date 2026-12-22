using System.Text;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Application;

public static class BulkSettings
{
    public const string Max = "recruiting.bulk-max";
    public const int DefaultMax = 500;

    /// <summary>
    /// Верхня межа <c>recruiting.bulk-max</c> (більше значення налаштування обрізається) і кількості <c>excludeIds</c>. Так відповідь на
    /// 500 записів гарантовано вміщується в 256 КБ, які зберігає <c>Idempotency-Key</c> для повтору (ADR-0019).
    /// </summary>
    public const int HardMax = 500;
}

/// <summary>
/// Вибір кандидатів: або <c>ids</c>, або умова (<c>viewId</c>, <c>q</c>, <c>filter</c>) з обов'язковою <c>expectedTotal</c> — кількістю, яку
/// бачив користувач. Не збігається з сервером — 409 <c>selection_changed</c>, і нічого не змінюється. <c>q</c> — це ПІБ чи контакти: він не
/// пишеться в журнали й <c>bulk_operation</c>.
/// </summary>
public sealed record BulkSelection(
    IReadOnlyList<Guid>? Ids, Guid? ViewId, [property: Sensitive] string? Q, CandidateFilter? Filter, int? ExpectedTotal,
    IReadOnlyList<Guid>? ExcludeIds)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Ids = ").Append(Ids?.Count).Append(", ViewId = ").Append(ViewId).Append(", ExpectedTotal = ").Append(ExpectedTotal);
        return true;
    }
}

/// <summary>
/// Параметри дії. <c>add_to_vacancy</c>: <c>vacancyId</c>. <c>move_stage</c>: <c>vacancyId</c>, <c>stage</c> (для <c>rejected</c> — <c>rejectReason</c>).
/// <c>move_to_reserve</c>: <c>reserveMode</c> — <c>close_applications</c> чи <c>keep_applications</c>; режиму за замовчуванням немає (Q-117).
/// <c>leave_reserve</c>: <c>comment</c> — необов'язкова причина, до 500 символів (Q-120).
/// </summary>
public sealed record BulkParams(
    Guid? VacancyId, string? Stage, [property: Sensitive] string? RejectReason, [property: Sensitive] string? Comment, bool? SendLetter,
    string? ReserveMode)
{
    // Причина відмови й коментар — вільний текст про людину: у ToString (журнали) не потрапляють.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("VacancyId = ").Append(VacancyId).Append(", Stage = ").Append(Stage).Append(", ReserveMode = ").Append(ReserveMode);
        return true;
    }
}

public sealed record CandidateBulkRequest(string Action, BulkSelection? Selection, BulkParams? Params);

/// <summary>Результат по кандидату: <c>code</c> — <c>ok</c> чи код помилки; без ПІБ і контактів. <c>ClosedApplications</c> — лише для резерву.</summary>
public sealed record BulkItemResultDto(Guid Id, bool Ok, string Code, int? ClosedApplications = null);

/// <summary>
/// Підсумок масової дії. <c>Messages</c> — текст для кожного коду з <c>items</c>, крім <c>ok</c> (один раз на код, а не в кожному рядку): так
/// відповідь на 500 записів не перевищує ліміт збереженої відповіді <c>Idempotency-Key</c> (256 КБ) і повтор віддає те саме.
/// </summary>
public sealed record BulkResultDto(
    Guid OperationId, int Total, int Succeeded, int Failed, IReadOnlyList<BulkItemResultDto> Items, IReadOnlyDictionary<string, string> Messages);

/// <summary>Підсумок масової операції без рядків результату.</summary>
public sealed record CandidateBulkOperationDto(
    Guid Id, string Action, string Status, string SelectionKind, bool HasQuery, int Total, int Succeeded, int Failed, Guid ByUserId,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);
