using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>
/// Картка психодіагностики чи співбесіди кандидата (БВ-4, TDD «Психологія, зріз 2», ADR-0024). Відкрито лише дати, коди, <c>enterprise_id</c>
/// і автор; ідентичність (заявка, кандидат, вакансія), ПІБ, знімок, коментар і рекомендації — шифротекст ключа Psychology
/// (AAD <c>psych.assessment:{id}:{поле}</c>). Зв'язок із заявкою й кандидатом — лише HMAC (<c>application_hash</c>, <c>candidate_hash</c>).
/// Після передачі (<see cref="Finalize"/>) картку не редагують; змінити висновок можна лише <see cref="Amend"/> з новою редакцією.
/// </summary>
public sealed class Assessment : Entity
{
    /// <summary>Код картки (показ <c>PD-0042</c>): послідовність <c>psych.assessment_code</c>, ставить БД.</summary>
    public long Code { get; private set; }

    /// <summary>HMAC <c>psych-application</c> від id заявки; null для ручної картки (кандидат поза воронкою HRM).</summary>
    public string? ApplicationHash { get; private set; }

    /// <summary>HMAC <c>psych-candidate</c>: історія кандидата між вакансіями; null для ручної картки без дати народження.</summary>
    public string? CandidateHash { get; private set; }

    [Sensitive] public string IdentityProtected { get; private set; } = "";
    [Sensitive] public string CandidateNameProtected { get; private set; } = "";
    [Sensitive] public string SnapshotProtected { get; private set; } = "";
    [Sensitive] public string? CommentProtected { get; private set; }
    [Sensitive] public string? AdaptationNotesProtected { get; private set; }

    public Guid? EnterpriseId { get; private set; }
    public string ActivityType { get; private set; } = ActivityTypes.Diagnostics;
    public Guid StaffId { get; private set; }
    public DateOnly HeldOn { get; private set; }
    public int ConsentVersion { get; private set; }
    public DateTimeOffset ConsentAt { get; private set; }
    public string ConsentSource { get; private set; } = CandidateConsentSources.Written;
    public string? Conclusion { get; private set; }
    public string Status { get; private set; } = AssessmentStatuses.Draft;
    public DateTimeOffset? FinalizedAt { get; private set; }

    /// <summary>Редакція переданого висновку: 1 при передачі, +1 за кожну <see cref="Amend"/>; 0 у чернетки.</summary>
    public int Revision { get; private set; }
    public DateTimeOffset? AmendedAt { get; private set; }

    /// <summary>
    /// Прийняття відповідальності керівника за «умовно рекомендовано» (PR 2): відкритий id користувача Access (рекрутер чи керівник, не
    /// кандидат і не клієнт служби) і редакція, за якою прийнято. Нова редакція робить прийняття неактуальним.
    /// </summary>
    public Guid? ResponsibilityBy { get; private set; }
    public DateTimeOffset? ResponsibilityAt { get; private set; }
    public int? ResponsibilityRevision { get; private set; }

    private Assessment() { }

    public Assessment(string? applicationHash, string? candidateHash, Guid? enterpriseId, string activityType, Guid staffId, DateOnly heldOn,
        int consentVersion, DateTimeOffset consentAt, string consentSource)
    {
        ApplicationHash = applicationHash;
        CandidateHash = candidateHash;
        EnterpriseId = enterpriseId;
        ActivityType = activityType;
        StaffId = staffId;
        HeldOn = heldOn;
        ConsentVersion = consentVersion;
        ConsentAt = consentAt;
        ConsentSource = consentSource;
    }

    public bool IsFinal => Status == AssessmentStatuses.Final;

    /// <summary>Ручна картка: висновок такої картки нікуди не виходить.</summary>
    public bool IsManual => ApplicationHash is null;

    public void SetProtected(string identity, string candidateName, string snapshot)
    {
        IdentityProtected = identity;
        CandidateNameProtected = candidateName;
        SnapshotProtected = snapshot;
    }

    public void EnsureDraft()
    {
        if (IsFinal) throw new AppException("assessment_final", "Висновок уже передано: картку не редагують, зміна — лише через «Змінити висновок».", StatusCodes.Status409Conflict);
    }

    public void UpdateMeta(string activityType, DateOnly heldOn, string? conclusion)
    {
        EnsureDraft();
        ActivityType = activityType;
        HeldOn = heldOn;
        Conclusion = conclusion;
    }

    public void SetComment(string? comment, string? adaptationNotes)
    {
        EnsureDraft();
        CommentProtected = comment;
        AdaptationNotesProtected = adaptationNotes;
    }

    /// <summary>Передача висновку: потрібен висновок, а для «умовно» й «не рекомендовано» — коментар психолога.</summary>
    public void Finalize(DateTimeOffset now)
    {
        EnsureDraft();
        if (Conclusion is null) throw new AppException("conclusion_required", "Оберіть висновок перед передачею.");
        if (AssessmentConclusions.RequiresComment(Conclusion) && string.IsNullOrEmpty(CommentProtected))
            throw new AppException("comment_required", "Для висновку «умовно рекомендовано» чи «не рекомендовано» потрібен коментар психолога.");
        Status = AssessmentStatuses.Final;
        Revision = 1;
        FinalizedAt = now;
    }

    /// <summary>
    /// Зміна переданого висновку: нова редакція. Прийнята за попередньою редакцією відповідальність втрачає силу (вона прив'язана до
    /// <see cref="ResponsibilityRevision"/>). <paramref name="adaptationNotes"/> = null лишає рекомендації без змін.
    /// </summary>
    public void Amend(string conclusion, string? adaptationNotes, DateTimeOffset now)
    {
        if (!IsFinal) throw new AppException("assessment_not_final", "Висновок ще не передано: змініть чернетку.", StatusCodes.Status409Conflict);
        Conclusion = conclusion;
        if (adaptationNotes is not null) AdaptationNotesProtected = adaptationNotes.Length == 0 ? null : adaptationNotes;
        Revision++;
        AmendedAt = now;
    }

    /// <summary>
    /// Прийняття відповідальності керівника за «умовно рекомендовано» поточної редакції (порт Recruiting, PR 2). Викликач уже перевірив, що картка
    /// передана, «умовно» і <paramref name="revision"/> — поточна; тут — лише захист інваріанта.
    /// </summary>
    public void AcceptResponsibility(Guid userId, int revision, DateTimeOffset now)
    {
        if (!IsFinal || Conclusion != AssessmentConclusions.Conditional || revision != Revision)
            throw new InvalidOperationException("Відповідальність приймається лише за поточну редакцію переданого висновку «умовно».");
        ResponsibilityBy = userId;
        ResponsibilityAt = now;
        ResponsibilityRevision = revision;
    }

    /// <summary>Відповідальність прийнято саме за поточну редакцію.</summary>
    public bool ResponsibilityCurrent => ResponsibilityRevision is { } r && r == Revision && IsFinal;
}
