using System.Text.Json;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Reports.Domain;

public static class AlertStatuses
{
    public const string Open = "open";
    public const string Acknowledged = "acknowledged";
    public const string Closed = "closed";

    public static readonly IReadOnlyList<string> All = [Open, Acknowledged, Closed];
}

public static class AlertCloseReasons
{
    public const string ConditionCleared = "condition_cleared";
    public const string RuleDisabled = "rule_disabled";
}

/// <summary>
/// Алерт HR-метрики (<c>reports.metric_alert</c>, БВ-14): один активний (не закритий) на (<see cref="Code"/>, <see cref="SubjectKey"/>) — частковий
/// унікальний індекс. <see cref="Details"/> — коди й числа без імен і сум. Відкриття й закриття публікують події в тій самій транзакції (outbox).
/// </summary>
public sealed class MetricAlert : Entity
{
    public string Code { get; private set; } = "";
    public string SubjectKey { get; private set; } = "";
    public Guid EnterpriseId { get; private set; }
    public Guid? DepartmentId { get; private set; }
    public DateOnly Month { get; private set; }
    public decimal Value { get; private set; }
    public decimal Threshold { get; private set; }
    public string Details { get; private set; } = "{}";
    public string Status { get; private set; } = AlertStatuses.Open;
    public string? ClosedReason { get; private set; }
    public DateOnly FirstSeenOn { get; private set; }
    public DateOnly LastSeenOn { get; private set; }
    public Guid? AcknowledgedBy { get; private set; }
    public DateTimeOffset? AcknowledgedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    private MetricAlert() { }

    public MetricAlert(AlertCandidate c, DateOnly month, DateOnly today)
    {
        Code = c.Code;
        SubjectKey = c.SubjectKey;
        EnterpriseId = c.EnterpriseId;
        DepartmentId = c.DepartmentId;
        Month = c.Month ?? month;
        Value = c.Value;
        Threshold = c.Threshold;
        Details = AlertDetails.Write(c.Details);
        FirstSeenOn = today;
        LastSeenOn = today;
        Raise(new HrMetricAlertOpened(Id, Code, EnterpriseId, DepartmentId));
    }

    public bool IsActive => Status != AlertStatuses.Closed;

    /// <summary>Умова триває: нові числа й дата, без повідомлень. Повертає true, якщо щось змінилось.</summary>
    public bool Refresh(AlertCandidate c, DateOnly month, DateOnly today)
    {
        var details = AlertDetails.Write(c.Details);
        if (Value == c.Value && Threshold == c.Threshold && Month == (c.Month ?? month) && LastSeenOn == today && Details == details) return false;
        Value = c.Value;
        Threshold = c.Threshold;
        Month = c.Month ?? month;
        Details = details;
        LastSeenOn = today;
        return true;
    }

    public void Acknowledge(Guid? by, DateTimeOffset at)
    {
        if (Status != AlertStatuses.Open) return;
        Status = AlertStatuses.Acknowledged;
        AcknowledgedBy = by;
        AcknowledgedAt = at;
    }

    public void Close(string reason, DateTimeOffset at)
    {
        if (Status == AlertStatuses.Closed) return;
        Status = AlertStatuses.Closed;
        ClosedReason = reason;
        ClosedAt = at;
        Raise(new HrMetricAlertClosed(Id));
    }
}

/// <summary>Деталі алерту: лише коди й числа (білий список ключів), JSON з упорядкованими ключами.</summary>
public static class AlertDetails
{
    /// <summary>Дозволені ключі: функція (код), когорта ранньої плинності, середня чисельність, плинність підприємства, Σ ставок.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
    {
        "function", "cohort", "avgHeadcount", "enterpriseRate", "plannedRate"
    };

    public static string Write(IReadOnlyDictionary<string, string> details)
    {
        foreach (var key in details.Keys)
            if (!Keys.Contains(key)) throw new ArgumentException($"Ключ деталей алерту поза білим списком: {key}");
        return JsonSerializer.Serialize(new SortedDictionary<string, string>(details.ToDictionary(x => x.Key, x => x.Value), StringComparer.Ordinal));
    }

    public static IReadOnlyDictionary<string, string> Read(string json)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>(); }
        catch (JsonException) { return new Dictionary<string, string>(); }
    }
}
