using System.Text.Json;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Processes.Domain;

public static class RunEventKinds
{
    public const string Started = "started";
    public const string Claimed = "claimed";
    public const string Decided = "decided";
    public const string Cancelled = "cancelled";
    public const string BpmsStarted = "bpms_started";
    public const string BpmsError = "bpms_error";
    public const string Callback = "callback";
    public const string FallbackManual = "fallback_manual";
    public const string Purged = "purged";
    public const string CancelError = "cancel_error";
}

/// <summary>
/// Запуск процесу (міст до рушія): хто, коли, яким рушієм, з яким результатом. Змісту процесу тут немає (RFC, розділ 6): суми й ПД
/// лишаються в модулі-власнику. Коментар рішення зберігається шифром (контекст <c>proc.process_run:{id}:decision_comment</c>).
/// </summary>
public sealed class ProcessRun : Entity
{
    public string ProcessKey { get; private set; } = "";
    public string SourceModule { get; private set; } = "";
    public Guid CorrelationId { get; private set; }
    public string Engine { get; private set; } = ProcessEngines.Manual;
    public string Status { get; private set; } = ProcessRunStatuses.Running;
    public Guid DepartmentId { get; private set; }
    public string DecidePermission { get; private set; } = "";
    public Guid InitiatorUserId { get; private set; }
    public Guid? AssigneeUserId { get; private set; }

    /// <summary>Хто, крім ініціатора, не бачить і не вирішує крок (суб'єкт запиту про себе): фільтр вхідних, 404 у Claim/Decide.</summary>
    public Guid[] ExcludedUserIds { get; private set; } = [];

    /// <summary>Власник скасував процес, а BPMS ще не підтвердив: повтор у <c>processes-sync</c> (Attempts/NextAttemptAt — спроби скасування).</summary>
    public DateTimeOffset? CancelRequestedAt { get; private set; }
    public DateTimeOffset? ClaimedAt { get; private set; }
    public string Title { get; private set; } = "";
    public string Subject { get; private set; } = "";
    public string Link { get; private set; } = "";
    public DateOnly? DueOn { get; private set; }

    /// <summary>Лише коди й id (<see cref="ProcessStartRules"/>).</summary>
    public string DataJson { get; private set; } = "{}";

    public string? ExternalId { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>Код помилки, без тексту відповіді рушія.</summary>
    public string? LastError { get; private set; }

    public string? Outcome { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    [Sensitive] public string? DecisionComment { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public DateTimeOffset? PurgedAt { get; private set; }

    private ProcessRun() { }

    public static ProcessRun Create(ProcessStart start, string engine)
    {
        var status = engine == ProcessEngines.Manual ? ProcessRunStatuses.Running : ProcessRunStatuses.Starting;
        return new ProcessRun
        {
            ProcessKey = start.ProcessKey, SourceModule = start.SourceModule, CorrelationId = start.CorrelationId, Engine = engine, Status = status,
            DepartmentId = start.DepartmentId, DecidePermission = start.DecidePermission, InitiatorUserId = start.InitiatorUserId,
            Title = start.Title, Subject = start.Subject, Link = start.Link, DueOn = start.DueOn,
            ExcludedUserIds = (start.ExcludedUserIds ?? []).Where(u => u != Guid.Empty).Distinct().ToArray(),
            DataJson = JsonSerializer.Serialize(start.Data, JsonSerializerOptions.Web)
        };
    }

    public bool IsOpen => Status is ProcessRunStatuses.Starting or ProcessRunStatuses.Running;

    public bool Excludes(Guid user) => user == InitiatorUserId || ExcludedUserIds.Contains(user);

    public void Claim(Guid user, DateTimeOffset now)
    {
        AssigneeUserId = user;
        ClaimedAt = now;
    }

    public void BpmsStarted(string externalId)
    {
        ExternalId = externalId;
        Status = ProcessRunStatuses.Running;
        NextAttemptAt = null;
        LastError = null;
    }

    public void BpmsFailed(string code, DateTimeOffset now)
    {
        Attempts++;
        LastError = code;
        // Наростаюча пауза: 2^n хвилин, не довше години.
        NextAttemptAt = now.AddMinutes(Math.Min(60, Math.Pow(2, Math.Min(Attempts, 10))));
    }

    /// <summary>BPMS не прийняв скасування: спроби рахуються заново, пауза наростає (2^n хвилин, не довше години).</summary>
    public void CancelFailed(string code, DateTimeOffset now)
    {
        if (CancelRequestedAt is null)
        {
            CancelRequestedAt = now;
            Attempts = 0;
        }
        BpmsFailed(code, now);
    }

    /// <summary>Запасний шлях ADR-0011: запуск BPMS, який BPMS ще не прийняв (<c>starting</c>), переходить на ручне погодження.</summary>
    public void FallbackToManual()
    {
        Engine = ProcessEngines.Manual;
        Status = ProcessRunStatuses.Running;
        NextAttemptAt = null;
        AssigneeUserId = null;
        ClaimedAt = null;
    }

    /// <summary>Завершує запуск і пише <see cref="ProcessCompleted"/> в outbox тією ж транзакцією. <paramref name="cipherComment"/> уже зашифровано.</summary>
    public void Complete(string outcome, Guid? decidedBy, string? cipherComment, DateTimeOffset now)
    {
        Status = outcome == ProcessOutcomes.Cancelled ? ProcessRunStatuses.Cancelled : ProcessRunStatuses.Completed;
        Outcome = outcome;
        DecidedByUserId = decidedBy;
        DecidedAt = outcome == ProcessOutcomes.Cancelled ? null : now;
        DecisionComment = string.IsNullOrEmpty(cipherComment) ? null : cipherComment;
        CompletedAt = now;
        NextAttemptAt = null;
        Raise(new ProcessCompleted(Id, SourceModule, ProcessKey, CorrelationId, outcome, decidedBy, now));
    }

    public void Purge(DateTimeOffset now)
    {
        if (PurgedAt is not null) return;
        DecisionComment = null;
        Title = "—";
        Subject = "—";
        PurgedAt = now;
    }
}

public sealed class RunEvent : Entity
{
    public Guid RunId { get; private set; }
    public string Kind { get; private set; } = "";
    public Guid? ActorUserId { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string DataJson { get; private set; } = "{}";

    private RunEvent() { }

    public RunEvent(Guid runId, string kind, Guid? actor, DateTimeOffset at, object? data = null)
    {
        RunId = runId;
        Kind = kind;
        ActorUserId = actor;
        At = at;
        DataJson = data is null ? "{}" : JsonSerializer.Serialize(data, JsonSerializerOptions.Web);
    }
}
