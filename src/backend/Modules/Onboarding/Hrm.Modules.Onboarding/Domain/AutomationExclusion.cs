using Hrm.Platform.Domain;

namespace Hrm.Modules.Onboarding.Domain;

/// <summary>
/// Період, коли новачка виключено з автоматизації навчання й адаптації (БВ-7): хто, коли й чому виключив, хто й коли повернув. Рядки не
/// видаляються (історія), діючий на справу щонайбільше один. Причина — вільний текст, тому вона тут, а не в <see cref="CaseEvent"/>.
/// </summary>
public sealed class AutomationExclusion : Entity
{
    public const int MaxReason = 500;

    public Guid CaseId { get; private set; }
    [Sensitive] public string? Reason { get; private set; }
    public Guid? ExcludedBy { get; private set; }
    public DateTimeOffset ExcludedAt { get; private set; }
    public Guid? ResumedBy { get; private set; }
    public DateTimeOffset? ResumedAt { get; private set; }

    private AutomationExclusion() { }

    public AutomationExclusion(Guid caseId, string reason, Guid? by, DateTimeOffset at) =>
        (CaseId, Reason, ExcludedBy, ExcludedAt) = (caseId, reason.Trim(), by, at);

    public void Resume(Guid? by, DateTimeOffset at) => (ResumedBy, ResumedAt) = (by, at);

    /// <summary>Знеособлення справи: причина могла містити персональні дані.</summary>
    public void Wipe() => Reason = null;
}
