using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Recruiting.Domain;

public enum ApplicationStatus { Active, Hired, Rejected, Withdrawn }

/// <summary>Контекст вакансії для події переходу: те, що не зберігається в самій заявці.</summary>
public sealed record StageChangeContext(string VacancyTitle, string DepartmentName, Guid? ManagerUserId, bool CandidateHasEmail);

/// <summary>Кандидат × вакансія.</summary>
public sealed class JobApplication : Entity
{
    public Guid CandidateId { get; private set; }
    public Guid VacancyId { get; private set; }

    /// <summary>Підрозділ вакансії на момент створення: область видимості заявки й кандидата.</summary>
    public Guid DepartmentId { get; private set; }
    public string StageCode { get; private set; } = "";
    public DateTimeOffset StageEnteredAt { get; private set; }
    public DateTimeOffset? SlaDueAt { get; private set; }
    public ApplicationStatus Status { get; private set; }
    [Sensitive] public string? RejectReason { get; private set; }
    public Guid? RecruiterId { get; private set; }

    /// <summary>Людський номер найму (<c>Н-…</c>): послідовність <c>recruit.application_number</c>, ставить БД.</summary>
    public long Number { get; private set; }

    /// <summary>
    /// Версія етапу для клієнта (<c>version</c> у <c>moveApplication</c>): росте лише при зміні етапу чи статусу (<see cref="MoveTo"/>,
    /// <see cref="Withdraw"/>). Службові записи рядка (позначка SLA, short list, AI-оцінка, злиття) її не змінюють, тож не дають хибного 409.
    /// Захист від втрачених оновлень рядка — як і раніше <c>xmin</c>.
    /// </summary>
    public int StageVersion { get; private set; }

    /// <summary>Остання зміна зроблена масовою операцією (<c>recruit.bulk_operation</c>); одиничний перехід скидає в <c>null</c>.</summary>
    public Guid? BulkOperationId { get; private set; }

    public void SetBulkOperation(Guid? bulkOperationId) => BulkOperationId = bulkOperationId;

    /// <summary>Коли рекрутера повідомили про прострочення поточного етапу; скидається при переході.</summary>
    public DateTimeOffset? SlaNotifiedAt { get; private set; }

    /// <summary>Позначка short list: ставить рекрутер (вручну чи прийнявши пропозицію AI). AI заявку не рухає й не відхиляє.</summary>
    public DateTimeOffset? ShortlistedAt { get; private set; }
    public Guid? ShortlistedBy { get; private set; }
    public string? ShortlistSource { get; private set; }
    public int? AiScore { get; private set; }
    public Guid? AiTaskId { get; private set; }

    private JobApplication() { }

    public bool IsShortlisted => ShortlistedAt is not null;

    public void Shortlist(DateTimeOffset now, Guid? by, string source, int? aiScore, Guid? aiTaskId)
    {
        if (Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: до short list додати не можна.", 409);
        ShortlistedAt = now;
        ShortlistedBy = by;
        ShortlistSource = source;
        AiScore = aiScore;
        AiTaskId = aiTaskId;
    }

    public void RemoveFromShortlist()
    {
        ShortlistedAt = null;
        ShortlistedBy = null;
        ShortlistSource = null;
        AiScore = null;
        AiTaskId = null;
    }

    public static JobApplication Start(Guid candidateId, Vacancy vacancy, Guid? recruiterId) => new()
    {
        CandidateId = candidateId,
        VacancyId = vacancy.Id,
        DepartmentId = vacancy.DepartmentId,
        RecruiterId = recruiterId,
        Status = ApplicationStatus.Active
    };

    public void ReassignTo(Guid candidateId) => CandidateId = candidateId;

    /// <summary>
    /// Переводить заявку на етап: оновлює етап, SLA, статус, повертає запис історії й піднімає подію
    /// <see cref="ApplicationStageChanged"/> (outbox у тій самій транзакції).
    /// </summary>
    public StageTransition MoveTo(
        PipelineStage target, string? fromStage, DateTimeOffset now, Guid? by, string? comment, bool sendLetter,
        string? rejectReason, StageChangeContext context)
    {
        if (fromStage is not null)
        {
            if (Status != ApplicationStatus.Active)
                throw new AppException("application_not_active", "Заявка вже закрита: етап змінити не можна.", 409);
            if (fromStage == target.Code)
                throw new AppException("application_same_stage", "Заявка вже на цьому етапі.", 409);
        }
        if (target.Code == StageCodes.Rejected && string.IsNullOrWhiteSpace(rejectReason))
            throw new AppException("reject_reason_required", "Вкажіть причину відмови.", 400);

        StageCode = target.Code;
        StageEnteredAt = now;
        StageVersion++;
        SlaNotifiedAt = null;
        if (target.IsTerminal)
        {
            SlaDueAt = null;
            Status = target.Code == StageCodes.Hired ? ApplicationStatus.Hired : ApplicationStatus.Rejected;
            RejectReason = target.Code == StageCodes.Rejected ? rejectReason!.Trim() : null;
        }
        else
        {
            SlaDueAt = SlaCalculator.DueAt(now, target.SlaDays);
            Status = ApplicationStatus.Active;
            RejectReason = null;
        }

        var letter = sendLetter && target.CandidateTemplate is not null && context.CandidateHasEmail;
        var transition = new StageTransition(Id, fromStage, target.Code, now, by, comment, letter);
        Raise(new ApplicationStageChanged(
            Id, transition.Id, CandidateId, VacancyId, DepartmentId, context.VacancyTitle, context.DepartmentName,
            fromStage, target.Code, target.Name, target.CandidateTemplate, letter, target.NotifyManager,
            context.ManagerUserId, RecruiterId));
        return transition;
    }

    /// <summary>
    /// Знімає активну заявку, коли вакансію закрито: статус <see cref="ApplicationStatus.Withdrawn"/>, причина в
    /// <see cref="RejectReason"/> й історії, без листа кандидату й сповіщення керівника (етап заявки лишається тим, на якому
    /// вона була). Подія <see cref="ApplicationStageChanged"/> зі службовим кодом <see cref="RecruitingStages.Withdrawn"/>
    /// потрібна іншим модулям (Candidate Portal закриває посилання анкети й починає рахувати строк зберігання).
    /// </summary>
    public StageTransition Withdraw(DateTimeOffset now, Guid? by, string reason, StageChangeContext context)
    {
        if (Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: етап змінити не можна.", 409);
        var from = StageCode;
        Status = ApplicationStatus.Withdrawn;
        StageVersion++;
        SlaDueAt = null;
        SlaNotifiedAt = null;
        RejectReason = reason;
        var transition = new StageTransition(Id, from, StageCodes.Withdrawn, now, by, reason, false);
        Raise(new ApplicationStageChanged(
            Id, transition.Id, CandidateId, VacancyId, DepartmentId, context.VacancyTitle, context.DepartmentName,
            from, RecruitingStages.Withdrawn, "Знято", null, false, false, null, RecruiterId));
        return transition;
    }

    public void MarkSlaOverdueNotified(DateTimeOffset now, string vacancyTitle, string stageName)
    {
        if (SlaNotifiedAt is not null || SlaDueAt is not { } due) return;
        SlaNotifiedAt = now;
        Raise(new ApplicationSlaOverdue(Id, CandidateId, VacancyId, DepartmentId, RecruiterId, vacancyTitle, StageCode, stageName, due));
    }
}

/// <summary>Історія етапів (БВ-11): хто й коли перевів заявку.</summary>
public sealed class StageTransition : Entity
{
    public Guid ApplicationId { get; private set; }
    public string? FromStage { get; private set; }
    public string ToStage { get; private set; } = "";
    public DateTimeOffset ChangedAt { get; private set; }
    public Guid? ChangedBy { get; private set; }
    [Sensitive] public string? Comment { get; private set; }

    /// <summary>true, якщо за цим переходом кандидату поставлено лист.</summary>
    public bool LetterSent { get; private set; }

    /// <summary>Масова операція, у межах якої зроблено перехід (<c>null</c> — одиничний).</summary>
    public Guid? BulkOperationId { get; private set; }

    public void SetBulkOperation(Guid? bulkOperationId) => BulkOperationId = bulkOperationId;

    private StageTransition() { }

    public StageTransition(Guid applicationId, string? from, string to, DateTimeOffset changedAt, Guid? changedBy, string? comment, bool letterSent)
    {
        ApplicationId = applicationId;
        FromStage = from;
        ToStage = to;
        ChangedAt = changedAt;
        ChangedBy = changedBy;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        LetterSent = letterSent;
    }
}

public static class Recommendations
{
    public static readonly IReadOnlyList<string> All = ["strong_yes", "yes", "no", "strong_no"];
}

/// <summary>Оцінка інтерв'юера за критеріями (БВ-18); автор — CreatedBy.</summary>
public sealed class Scorecard : Entity
{
    public Guid ApplicationId { get; private set; }
    public string StageCode { get; private set; } = "";
    public string ScoresJson { get; private set; } = "{}";
    public string Recommendation { get; private set; } = "";
    [Sensitive] public string? Comment { get; private set; }

    private Scorecard() { }

    public Scorecard(Guid applicationId, string stageCode, string scoresJson, string recommendation, string? comment)
    {
        ApplicationId = applicationId;
        StageCode = stageCode;
        ScoresJson = scoresJson;
        Recommendation = recommendation;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }
}

public sealed class ApplicationComment : Entity
{
    public Guid ApplicationId { get; private set; }
    [Sensitive] public string Text { get; private set; } = "";

    private ApplicationComment() { }

    public ApplicationComment(Guid applicationId, string text)
    {
        ApplicationId = applicationId;
        Text = text.Trim();
    }
}

public static class DecisionKind
{
    public const string Approve = "approve";
    public const string Reject = "reject";
}

/// <summary>Рішення керівника за кандидатом; автор і час — CreatedBy / CreatedAt.</summary>
public sealed class ManagerDecision : Entity
{
    public Guid ApplicationId { get; private set; }
    public string Decision { get; private set; } = "";
    [Sensitive] public string? Comment { get; private set; }

    private ManagerDecision() { }

    public ManagerDecision(Guid applicationId, string decision, string? comment)
    {
        ApplicationId = applicationId;
        Decision = decision;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }
}

/// <summary>Ручна фіксація публікації вакансії на сайті (БВ-6, ADR-0011); автор — CreatedBy.</summary>
public sealed class VacancyPublication : Entity
{
    public Guid VacancyId { get; private set; }
    public string Site { get; private set; } = "";
    public string Url { get; private set; } = "";
    public DateOnly PublishedOn { get; private set; }

    private VacancyPublication() { }

    public VacancyPublication(Guid vacancyId, string site, string url, DateOnly publishedOn)
    {
        VacancyId = vacancyId;
        Site = site.Trim();
        Url = url.Trim();
        PublishedOn = publishedOn;
    }
}

public static class SecurityConclusions
{
    public const string Recommended = "recommended";
    public const string NotRecommended = "not_recommended";
    public const string Conditional = "conditional";

    public static readonly IReadOnlyList<string> All = [Recommended, NotRecommended, Conditional];
}

/// <summary>
/// Висновок служби безпеки за заявкою (БВ-21 рекрутингу). Записи не змінюються: новий висновок — новий запис, чинний —
/// останній. Коментар — лише для ролі security; автор і час — CreatedBy / CreatedAt.
/// </summary>
public sealed class SecurityCheck : Entity
{
    public Guid ApplicationId { get; private set; }
    public string Conclusion { get; private set; } = "";
    [Sensitive] public string? Comment { get; private set; }

    private SecurityCheck() { }

    public SecurityCheck(Guid applicationId, string conclusion, string? comment)
    {
        ApplicationId = applicationId;
        Conclusion = conclusion;
        Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
    }
}
