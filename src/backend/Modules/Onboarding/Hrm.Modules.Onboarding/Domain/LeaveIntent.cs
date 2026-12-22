using Hrm.Platform.Domain;

namespace Hrm.Modules.Onboarding.Domain;

public static class LeaveIntentStatuses
{
    public const string New = "new";
    public const string InWork = "in_work";
    public const string Closed = "closed";
    public const string Withdrawn = "withdrawn";
}

public static class LeaveIntentOutcomes
{
    public const string Stayed = "stayed";
    public const string Leaving = "leaving";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Stayed, Leaving, Other];
}

/// <summary>
/// Повідомлення працівника «маю намір звільнитися» (БВ-8, ADR-0041): не заява і не справа звільнення. Текст і нотатка HRBP зашифровані; рядок не йде в
/// <c>audit.change_log</c>. Підрозділ фіксується при надсиланні: коло читачів — те, яке працівник бачив у формі.
/// </summary>
public sealed class LeaveIntent : Entity
{
    public const int MessageMax = 2000;
    public const int NoteMax = 2000;

    private LeaveIntent() { }

    public LeaveIntent(Guid personId, Guid userId, Guid departmentId, IEnumerable<Guid> hiddenFrom, DateOnly? plannedOn, DateTimeOffset now)
    {
        (PersonId, UserId, DepartmentId, PlannedOn, SubmittedAt) = (personId, userId, departmentId, plannedOn, now);
        HiddenFrom = hiddenFrom.Distinct().ToList();
        Raise(new Contracts.LeaveIntentSubmitted(Id));
    }

    public Guid PersonId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid DepartmentId { get; private set; }
    /// <summary>Керівники автора на час надсилання: не читають, навіть якщо мають роль HRBP.</summary>
    public List<Guid> HiddenFrom { get; private set; } = [];

    [Sensitive] public string Message { get; private set; } = "";
    [Sensitive] public DateOnly? PlannedOn { get; private set; }
    [Sensitive] public string Note { get; private set; } = "";

    public string Status { get; private set; } = LeaveIntentStatuses.New;
    public DateTimeOffset SubmittedAt { get; private set; }
    public Guid? TakenBy { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public string? Outcome { get; private set; }

    public bool Open => Status is LeaveIntentStatuses.New or LeaveIntentStatuses.InWork;

    public void SetMessage(string encrypted) => Message = encrypted;

    private void EnsureOpen()
    {
        if (!Open) throw new AppException("leave_intent_closed", "Звернення вже закрито.", 409);
    }

    public void Take(Guid by)
    {
        EnsureOpen();
        (Status, TakenBy) = (LeaveIntentStatuses.InWork, by);
    }

    public void Close(Guid by, string outcome, string encryptedNote, DateTimeOffset now)
    {
        EnsureOpen();
        (Status, TakenBy, Outcome, Note, ClosedAt) = (LeaveIntentStatuses.Closed, TakenBy ?? by, outcome, encryptedNote, now);
    }

    /// <summary>Працівник передумав: текст і дата стираються одразу.</summary>
    public void Withdraw(DateTimeOffset now)
    {
        EnsureOpen();
        (Status, Message, PlannedOn, Note, ClosedAt) = (LeaveIntentStatuses.Withdrawn, "", null, "", now);
    }
}
