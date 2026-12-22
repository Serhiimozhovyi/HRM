using Hrm.Platform.Domain;

namespace Hrm.Modules.Onboarding.Domain;

public static class ProposalStatuses
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
    public static readonly IReadOnlyList<string> All = [Pending, Accepted, Rejected, Withdrawn];
}

/// <summary>
/// Пропозиція керівника до шаблону адаптації (БВ-3, Q-370). Завжди про один підрозділ (і за бажанням посаду): затвердження міняє шаблон саме цього підрозділу, а спільні
/// шаблони й шаблони інших підрозділів лишаються як були. Сам шаблон керівник не змінює. Пункти — знімок у <c>jsonb</c>.
/// </summary>
public sealed class TemplateProposal : Entity
{
    public Guid DepartmentId { get; private set; }
    public Guid? PositionId { get; private set; }
    public string? PositionName { get; private set; }

    /// <summary>Шаблон, з якого керівник почав: лише для довідки.</summary>
    public Guid BaseTemplateId { get; private set; }
    public string ItemsJson { get; private set; } = "[]";
    public string Comment { get; private set; } = "";
    public string Status { get; private set; } = ProposalStatuses.Pending;
    public Guid ProposedBy { get; private set; }
    public DateTimeOffset ProposedAt { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }
    public string? DecisionComment { get; private set; }

    /// <summary>Шаблон, який змінило чи створило затвердження.</summary>
    public Guid? TemplateId { get; private set; }

    private TemplateProposal() { }

    public TemplateProposal(Guid departmentId, Guid? positionId, string? positionName, Guid baseTemplateId, string itemsJson, string comment, Guid by, DateTimeOffset now)
    {
        DepartmentId = departmentId;
        PositionId = positionId;
        PositionName = positionId is null ? null : positionName?.Trim();
        BaseTemplateId = baseTemplateId;
        ItemsJson = itemsJson;
        Comment = comment.Trim();
        ProposedBy = by;
        ProposedAt = now;
    }

    public void Accept(Guid by, Guid templateId, string? comment, DateTimeOffset now)
    {
        Decide(ProposalStatuses.Accepted, by, comment, now);
        TemplateId = templateId;
    }

    public void Reject(Guid by, string comment, DateTimeOffset now) => Decide(ProposalStatuses.Rejected, by, comment, now);

    public void Withdraw(DateTimeOffset now)
    {
        EnsurePending();
        Status = ProposalStatuses.Withdrawn;
        DecidedAt = now;
    }

    private void Decide(string status, Guid by, string? comment, DateTimeOffset now)
    {
        EnsurePending();
        if (by == ProposedBy) throw new AppException("proposal_own", "Власну пропозицію має розглянути інша людина.", 409);
        Status = status;
        DecidedBy = by;
        DecidedAt = now;
        DecisionComment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }

    public void EnsurePending()
    {
        if (Status != ProposalStatuses.Pending) throw new AppException("proposal_decided", "Пропозицію вже розглянуто або відкликано.", 409);
    }
}
