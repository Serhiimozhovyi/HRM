using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public static class BulkActions
{
    public const string AddToVacancy = "add_to_vacancy";
    public const string MoveStage = "move_stage";
    public const string MoveToReserve = "move_to_reserve";

    public const string LeaveReserve = "leave_reserve";

    public static readonly IReadOnlyList<string> All = [AddToVacancy, MoveStage, MoveToReserve, LeaveReserve];
}

public static class BulkStatuses
{
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
}

public static class BulkSelectionKinds
{
    public const string Ids = "ids";
    public const string Filter = "filter";
}

/// <summary>
/// Журнал масової дії над кандидатами. Рядок пишеться до обробки (<c>running</c>) й оновлюється в кінці (<c>done</c>). Без пошукового
/// тексту, коментаря й причини відмови: вони зберігаються в переходах. Автор — <see cref="ByUserId"/>, час початку — <c>CreatedAt</c>.
/// </summary>
public sealed class BulkOperation : Entity
{
    public string Action { get; private set; } = "";
    public Guid ByUserId { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string SelectionKind { get; private set; } = BulkSelectionKinds.Ids;

    /// <summary>Серіалізований <c>CandidateFilter</c> без <c>q</c>; для вибірки за id — <c>{}</c>.</summary>
    public string FilterJson { get; private set; } = "{}";
    public bool HasQuery { get; private set; }

    /// <summary>Параметри дії без <c>comment</c> і <c>rejectReason</c>.</summary>
    public string ParamsJson { get; private set; } = "{}";
    public int Total { get; private set; }
    public int Succeeded { get; private set; }
    public int Failed { get; private set; }
    public string Status { get; private set; } = BulkStatuses.Running;

    private BulkOperation() { }

    public BulkOperation(string action, Guid byUserId, string selectionKind, string filterJson, bool hasQuery, string paramsJson, int total)
    {
        Action = action;
        ByUserId = byUserId;
        SelectionKind = selectionKind;
        FilterJson = filterJson;
        HasQuery = hasQuery;
        ParamsJson = paramsJson;
        Total = total;
    }

    public void Finish(int succeeded, int failed, string status, DateTimeOffset now)
    {
        Succeeded = succeeded;
        Failed = failed;
        Status = status;
        FinishedAt = now;
    }
}
