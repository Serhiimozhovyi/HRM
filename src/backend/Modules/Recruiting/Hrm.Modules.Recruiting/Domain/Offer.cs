using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Recruiting.Domain;

/// <summary>Стани оферу (TDD offer-approval): чернетка → погодження → погоджено чи повернуто; → надіслано → відповідь кандидата чи сплив строку.</summary>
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

/// <summary>Види причин відмови кандидата (Q-342). Особистих обставин окремо не розрізняємо: звіту вони не потрібні.</summary>
public static class OfferDeclineKinds
{
    public const string Salary = "salary";
    public const string OtherOffer = "other_offer";
    public const string CounterOffer = "counter_offer";
    public const string Conditions = "conditions";
    public const string Location = "location";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Salary, OtherOffer, CounterOffer, Conditions, Location, Other];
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
    public const int DeclineReasonMax = 1000;

    public Guid ApplicationId { get; private set; }
    public int Version { get; private set; }
    public string Status { get; private set; } = OfferStatuses.Draft;
    public string PositionName { get; private set; } = "";
    public Guid DepartmentId { get; private set; }
    public DateOnly? StartDate { get; private set; }
    [Sensitive] public decimal? SalaryAmount { get; private set; }
    public string SalaryCurrency { get; private set; } = "UAH";

    /// <summary>Хто й коли вніс чинну суму (Q-340): він не погоджує її сам, якщо в області є інший C&amp;B. Без самої суми, тож не чутливе.</summary>
    public Guid? SalarySetBy { get; private set; }
    public DateTimeOffset? SalarySetAt { get; private set; }

    /// <summary>Випробувальний строк, місяців 0–6 (Q-301, рішення Сергія 2026-12-14).</summary>
    public int? ProbationMonths { get; private set; }

    /// <summary>Графік та інші умови — вільний текст; може містити домовленості про оплату, тож у журнал не йде.</summary>
    [Sensitive] public string? Conditions { get; private set; }
    public DateOnly? RespondBy { get; private set; }
    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>Хто й коли подав версію на погодження; він же не погоджує її сам (<c>self_approval</c>).</summary>
    public DateTimeOffset? SubmittedAt { get; private set; }
    public Guid? SubmittedBy { get; private set; }

    /// <summary>Коли погодження завершилося (погоджено чи повернуто).</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }
    public Guid? SentBy { get; private set; }

    /// <summary>Скільки разів ставили лист кандидату (повтор — після зміни адреси чи збою); 0 — рекрутер передав умови сам, система лише відлічує строк.</summary>
    public int LetterNumber { get; private set; }

    /// <summary>Коли рекрутер вніс відповідь кандидата (БВ-ОФ-6).</summary>
    public DateTimeOffset? RespondedAt { get; private set; }

    /// <summary>Причина відмови словами кандидата; може містити особисте, тож у журнал не йде.</summary>
    [Sensitive] public string? DeclineReason { get; private set; }

    /// <summary>Вид причини відмови (<see cref="OfferDeclineKinds"/>) для звіту «Офери» (Q-342); <c>null</c> — внесено без виду.</summary>
    public string? DeclineKind { get; private set; }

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

    /// <summary>Та сама сума вдруге автора не змінює: збереження інших умов не робить людину автором окладу.</summary>
    public void SetSalary(decimal? amount, string currency, Guid? by, DateTimeOffset at)
    {
        EnsureDraft();
        if (SalaryAmount == amount && SalaryCurrency == currency) return;
        SalaryAmount = amount;
        SalaryCurrency = currency;
        SalarySetBy = amount is null ? null : by;
        SalarySetAt = amount is null ? null : at;
    }

    /// <summary>Копіює умови попередньої версії (у тому числі оклад: його не бачить той, хто редагує без права, але він не губиться).</summary>
    public void CopyFrom(Offer previous)
    {
        PositionName = previous.PositionName;
        StartDate = previous.StartDate;
        SalaryAmount = previous.SalaryAmount;
        SalaryCurrency = previous.SalaryCurrency;
        SalarySetBy = previous.SalarySetBy;
        SalarySetAt = previous.SalarySetAt;
        ProbationMonths = previous.ProbationMonths;
        Conditions = previous.Conditions;
        RespondBy = previous.RespondBy;
    }

    /// <summary>Нова чернетка без окладу: C&amp;B дізнається, що його треба внести (Q-340).</summary>
    public void RequestSalary()
    {
        if (SalaryAmount is null) Raise(new OfferSalaryNeeded(Id, ApplicationId, DepartmentId));
    }

    /// <summary>
    /// Подає чернетку на погодження й повертає кроки раунду. Умови мають бути повними: погоджувачі й кандидат бачать саме цю версію, а офер без
    /// окладу обійшов би C&amp;B (Q-300).
    /// </summary>
    public IReadOnlyList<OfferApprovalStep> Submit(IEnumerable<string> kinds, Guid by, DateTimeOffset now, DateOnly today)
    {
        EnsureDraft();
        var missing = new List<string>();
        if (PositionName.Length == 0) missing.Add("посада");
        if (StartDate is null) missing.Add("дата виходу");
        if (SalaryAmount is null) missing.Add("оклад (його вносить C&B)");
        if (RespondBy is null) missing.Add("строк відповіді кандидата");
        if (missing.Count > 0)
            throw new AppException("offer_incomplete", $"Перед погодженням заповніть умови: {string.Join(", ", missing)}.");
        if (RespondBy < today) throw new AppException("offer_respond_by_passed", "Строк відповіді кандидата вже минув: змініть його перед погодженням.");
        Status = OfferStatuses.OnApproval;
        SubmittedAt = now;
        SubmittedBy = by;
        Raise(new OfferSubmitted(Id, ApplicationId, DepartmentId));
        return kinds.Select(k => new OfferApprovalStep(Id, k)).ToList();
    }

    /// <summary>
    /// Застосовує рішення за кроком: усі погодили — офер погоджено; будь-яке повернення закриває решту кроків раунду. <c>false</c> — крок чи
    /// офер уже закрито (повтор події, скасований офер): нічого не змінено.
    /// </summary>
    public bool ApplyDecision(IReadOnlyCollection<OfferApprovalStep> steps, OfferApprovalStep step, bool approved, Guid? by, DateTimeOffset at)
    {
        if (Status != OfferStatuses.OnApproval || step.OfferId != Id || !step.IsPending) return false;
        step.Decide(approved, by, at);
        if (!approved)
        {
            foreach (var other in steps) other.Cancel();
            Finish(OfferStatuses.Returned, at);
        }
        else if (steps.All(s => s.Status == OfferStepStatuses.Approved)) Finish(OfferStatuses.Approved, at);
        return true;
    }

    private void Finish(string status, DateTimeOffset at)
    {
        Status = status;
        DecidedAt = at;
        Raise(new OfferDecided(Id, ApplicationId, DepartmentId, status == OfferStatuses.Approved));
    }

    /// <summary>Фіксує передачу умов кандидату: лише погоджена версія (БВ-ОФ-2) і поки строк відповіді не минув.</summary>
    public void Send(bool letter, Guid? by, DateTimeOffset now, DateOnly today)
    {
        // Ту саму погоджену версію можна надіслати ще раз: лист не дійшов, адресу виправлено.
        var again = letter && Status == OfferStatuses.Sent;
        if (Status != OfferStatuses.Approved && !again)
            throw new AppException("offer_not_approved", "Надіслати можна лише погоджений офер.", 409);
        if (RespondBy < today)
            throw new AppException("offer_respond_by_passed", "Строк відповіді кандидата вже минув: скасуйте офер і погодьте нову версію з новим строком.");
        Status = OfferStatuses.Sent;
        SentAt = now;
        SentBy = by;
        if (letter) LetterNumber++;
        Raise(new OfferSent(Id, ApplicationId, DepartmentId, letter ? LetterNumber : 0));
    }

    /// <summary>
    /// Відповідь кандидата. Після спливу строку теж приймається: кандидат міг відповісти вчасно, а рекрутер внести пізніше. Внесену відповідь можна
    /// змінити на протилежну (помилка чи кандидат передумав), доки заявка відкрита.
    /// </summary>
    public void Respond(bool accepted, string? reason, DateTimeOffset now, string? kind = null)
    {
        if (Status is not (OfferStatuses.Sent or OfferStatuses.Expired) && Status != (accepted ? OfferStatuses.Declined : OfferStatuses.Accepted))
            throw new AppException("offer_not_sent", "Відповідь можна внести лише на надісланий офер.", 409);
        if (!accepted && string.IsNullOrWhiteSpace(reason))
            throw new AppException("offer_decline_reason_required", "Вкажіть причину відмови кандидата.");
        Status = accepted ? OfferStatuses.Accepted : OfferStatuses.Declined;
        RespondedAt = now;
        DeclineReason = accepted ? null : reason!.Trim();
        DeclineKind = accepted ? null : kind;
        Raise(new OfferResponded(Id, ApplicationId, DepartmentId, Status));
    }

    /// <summary>Строк відповіді минув (останній день — включно). <c>false</c> — ще не час або відповідь уже є.</summary>
    public bool Expire(DateOnly today)
    {
        if (Status != OfferStatuses.Sent || RespondBy is not { } due || due >= today) return false;
        Status = OfferStatuses.Expired;
        Raise(new OfferResponded(Id, ApplicationId, DepartmentId, OfferStatuses.Expired));
        return true;
    }

    /// <summary>Скасовує офер разом із незавершеними кроками погодження (запуски процесів закриває обробник <see cref="OfferCancelled"/>).</summary>
    public void Cancel(DateTimeOffset now, IEnumerable<OfferApprovalStep> steps)
    {
        Cancel(now);
        foreach (var step in steps) step.Cancel();
        Raise(new OfferCancelled(Id, ApplicationId, DepartmentId));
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

/// <summary>Кроки погодження (Q-300): керівник найму й C&amp;B — завжди, HRBP — за налаштуванням підрозділу. Паралельно (Q-304).</summary>
public static class OfferStepKinds
{
    public const string Manager = "manager";
    public const string Salary = "salary";
    public const string Hrbp = "hrbp";

    public static readonly IReadOnlyList<string> All = [Manager, Salary, Hrbp];
}

public static class OfferStepStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";
}

/// <summary>
/// Крок погодження версії оферу. Id кроку — кореляція запуску в Processes, тож повторний запуск ідемпотентний. Коментар рішення живе
/// зашифрованим лише в запуску (<c>ProcessRunInfo.DecisionComment</c>).
/// </summary>
public sealed class OfferApprovalStep : Entity
{
    public Guid OfferId { get; private set; }
    public string Kind { get; private set; } = "";
    public string Status { get; private set; } = OfferStepStatuses.Pending;
    public Guid? ProcessRunId { get; private set; }
    public Guid? DecidedBy { get; private set; }
    public DateTimeOffset? DecidedAt { get; private set; }

    private OfferApprovalStep() { }

    public OfferApprovalStep(Guid offerId, string kind)
    {
        OfferId = offerId;
        Kind = kind;
    }

    public bool IsPending => Status == OfferStepStatuses.Pending;

    public void Started(Guid runId) => ProcessRunId = runId;

    internal void Decide(bool approved, Guid? by, DateTimeOffset at)
    {
        Status = approved ? OfferStepStatuses.Approved : OfferStepStatuses.Rejected;
        DecidedBy = by;
        DecidedAt = at;
    }

    internal void Cancel()
    {
        if (IsPending) Status = OfferStepStatuses.Cancelled;
    }
}

/// <summary>Правила оферу підрозділу (Q-300): чинне — найближче вгору по дереву підрозділів; без запису HRBP не погоджує.</summary>
public sealed class OfferDepartmentRule : Entity
{
    public Guid DepartmentId { get; private set; }
    public bool HrbpApproval { get; private set; }

    private OfferDepartmentRule() { }

    public OfferDepartmentRule(Guid departmentId, bool hrbpApproval)
    {
        DepartmentId = departmentId;
        HrbpApproval = hrbpApproval;
    }

    public void Set(bool hrbpApproval) => HrbpApproval = hrbpApproval;
}
