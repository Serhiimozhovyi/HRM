using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Recruiting.Domain;

/// <summary>Стани оферу (TDD offer-approval). PR 1 використовує лише <see cref="Draft"/> і <see cref="Cancelled"/>; решту вводять PR 2–3.</summary>
public static class OfferStatuses
{
    public const string Draft = "draft";
    public const string OnApproval = "on_approval";
    public const string Approved = "approved";
    public const string Returned = "returned";
    public const string Sent = "sent";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";

    /// <summary>Версії в цих станах більше не змінюються; наступне редагування створює нову версію.</summary>
    public static readonly IReadOnlyList<string> Closed = [Returned, Cancelled, Declined, Expired];
}

/// <summary>
/// Версія умов оферу за заявкою кандидата (БВ-ОФ-1). Кожна версія — окремий рядок; чинна — остання за <see cref="Version"/>.
/// Чернетка редагується на місці; закрита версія (скасована, повернута) лишається read-only, нова — <c>Version + 1</c>.
/// Оклад — <see cref="SensitiveAttribute"/>: у журнал аудиту потрапляє лише факт зміни, без суми; читають його лише власники
/// <c>org.salary.read</c> на підрозділ заявки (як оклад заявки на підбір, PR #100).
/// </summary>
public sealed class Offer : Entity
{
    public const int ConditionsMax = 2000;
    public const int MaxProbationMonths = 6;

    public Guid ApplicationId { get; private set; }
    public int Version { get; private set; }
    public string Status { get; private set; } = OfferStatuses.Draft;
    public string PositionName { get; private set; } = "";
    public Guid DepartmentId { get; private set; }
    public DateOnly? StartDate { get; private set; }
    [Sensitive] public decimal? SalaryAmount { get; private set; }
    public string SalaryCurrency { get; private set; } = "UAH";

    /// <summary>Випробувальний строк, місяців 0–6 (Q-301, рішення Сергія 2026-12-14).</summary>
    public int? ProbationMonths { get; private set; }

    /// <summary>Графік та інші умови — вільний текст; може містити домовленості про оплату, тож у журнал не йде.</summary>
    [Sensitive] public string? Conditions { get; private set; }
    public DateOnly? RespondBy { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    private Offer() { }

    public Offer(Guid applicationId, int version, Guid departmentId)
    {
        ApplicationId = applicationId;
        Version = version;
        DepartmentId = departmentId;
    }

    public bool IsDraft => Status == OfferStatuses.Draft;

    /// <summary>Умови без окладу; оклад змінює лише <see cref="SetSalary"/> (перевірка права — у застосунку).</summary>
    public void SetTerms(string positionName, DateOnly? startDate, int? probationMonths, string? conditions, DateOnly? respondBy)
    {
        EnsureDraft();
        PositionName = positionName.Trim();
        StartDate = startDate;
        ProbationMonths = probationMonths;
        Conditions = string.IsNullOrWhiteSpace(conditions) ? null : conditions.Trim();
        RespondBy = respondBy;
    }

    public void SetSalary(decimal? amount, string currency)
    {
        EnsureDraft();
        SalaryAmount = amount;
        SalaryCurrency = currency;
    }

    /// <summary>Копіює умови попередньої версії (у тому числі оклад: його не бачить той, хто редагує без права, але він не губиться).</summary>
    public void CopyFrom(Offer previous)
    {
        PositionName = previous.PositionName;
        StartDate = previous.StartDate;
        SalaryAmount = previous.SalaryAmount;
        SalaryCurrency = previous.SalaryCurrency;
        ProbationMonths = previous.ProbationMonths;
        Conditions = previous.Conditions;
        RespondBy = previous.RespondBy;
    }

    public void Cancel(DateTimeOffset now)
    {
        if (OfferStatuses.Closed.Contains(Status) || Status is OfferStatuses.Accepted)
            throw new AppException("offer_closed", "Офер уже закрито.", 409);
        Status = OfferStatuses.Cancelled;
        CancelledAt = now;
    }

    private void EnsureDraft()
    {
        if (!IsDraft) throw new AppException("offer_not_draft", "Змінювати можна лише чернетку оферу.", 409);
    }
}
