using Hrm.Platform.Domain;
using Hrm.Platform.Security;

namespace Hrm.Modules.Psychology.Domain;

/// <summary>
/// Картка кандидата (БВ-4, БВ-18, ADR-0024): одна на заявку, з процедурами (<see cref="AssessmentProcedure"/>) — психодіагностикою
/// й співбесідою. Відкрито лише дати, коди, <c>enterprise_id</c> і автор; ідентичність (заявка, кандидат, вакансія), ПІБ і знімок —
/// шифротекст ключа Psychology (AAD <c>psych.assessment:{id}:{поле}</c>). Зв'язок із заявкою й кандидатом — лише HMAC
/// (<c>application_hash</c>, <c>candidate_hash</c>). Висновок картки — найсуворіший із переданих процедур (Q-313); його редакція зростає з
/// кожною передачею чи зміною процедури. Вид, дата, висновок і стан картки — похідні від процедур (<see cref="Recompute"/>).
/// </summary>
public sealed class Assessment : Entity
{
    private readonly List<AssessmentProcedure> _procedures = [];

    /// <summary>Код картки (показ <c>PD-0042</c>): послідовність <c>psych.assessment_code</c>, ставить БД.</summary>
    public long Code { get; private set; }

    /// <summary>HMAC <c>psych-application</c> від id заявки; null для ручної картки (кандидат поза воронкою HRM).</summary>
    public string? ApplicationHash { get; private set; }

    /// <summary>HMAC <c>psych-candidate</c>: історія кандидата між вакансіями; null для ручної картки без дати народження.</summary>
    public string? CandidateHash { get; private set; }

    [Sensitive] public string IdentityProtected { get; private set; } = "";
    [Sensitive] public string CandidateNameProtected { get; private set; } = "";
    [Sensitive] public string SnapshotProtected { get; private set; } = "";

    public Guid? EnterpriseId { get; private set; }

    /// <summary>Процедури картки: щонайбільше одна кожного виду.</summary>
    public IReadOnlyList<AssessmentProcedure> Procedures => _procedures;

    /// <summary>Вид процедури з найпізнішою датою (сумісність зі старими клієнтами, один реліз).</summary>
    public string ActivityType { get; private set; } = ActivityTypes.Diagnostics;

    /// <summary>Психолог першої процедури картки.</summary>
    public Guid StaffId { get; private set; }

    /// <summary>Найпізніша дата процедур: від неї рахується строк зберігання картки.</summary>
    public DateOnly HeldOn { get; private set; }
    public int ConsentVersion { get; private set; }
    public DateTimeOffset ConsentAt { get; private set; }
    public string ConsentSource { get; private set; } = CandidateConsentSources.Written;

    /// <summary>Найсуворіший висновок переданих процедур; поки жодну не передано — найсуворіший із чернеток.</summary>
    public string? Conclusion { get; private set; }

    /// <summary><c>final</c>, щойно передано хоч одну процедуру.</summary>
    public string Status { get; private set; } = AssessmentStatuses.Draft;
    public DateTimeOffset? FinalizedAt { get; private set; }

    /// <summary>Редакція висновку картки: +1 за кожну передачу й зміну будь-якої процедури; 0, доки нічого не передано.</summary>
    public int Revision { get; private set; }
    public DateTimeOffset? AmendedAt { get; private set; }

    /// <summary>
    /// Прийняття відповідальності керівника за «умовно рекомендовано»: відкритий id користувача Access (рекрутер чи керівник, не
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
        ConsentVersion = consentVersion;
        ConsentAt = consentAt;
        ConsentSource = consentSource;
        // Перша процедура має id картки: шифротекст процедур прив'язано до їхнього id, і картка з однією процедурою рівна картці до БВ-18.
        _procedures.Add(new AssessmentProcedure(Id, Id, activityType, staffId, heldOn, consentVersion, consentAt, consentSource));
        Recompute();
    }

    public bool IsFinal => Status == AssessmentStatuses.Final;

    /// <summary>Ручна картка: висновок такої картки нікуди не виходить.</summary>
    public bool IsManual => ApplicationHash is null;

    /// <summary>Психолог веде хоч одну процедуру картки (бачить ПІБ кандидата).</summary>
    public bool IsAuthor(Guid staffId) => _procedures.Any(p => p.StaffId == staffId);

    public void SetProtected(string identity, string candidateName, string snapshot)
    {
        IdentityProtected = identity;
        CandidateNameProtected = candidateName;
        SnapshotProtected = snapshot;
    }

    public AssessmentProcedure AddProcedure(string activityType, Guid staffId, DateOnly heldOn, int consentVersion, DateTimeOffset consentAt, string consentSource)
    {
        if (_procedures.Any(p => p.ActivityType == activityType)) throw new InvalidOperationException("Процедура цього виду в картці вже є.");
        var procedure = new AssessmentProcedure(Guid.CreateVersion7(), Id, activityType, staffId, heldOn, consentVersion, consentAt, consentSource);
        _procedures.Add(procedure);
        Recompute();
        return procedure;
    }

    /// <summary>Прибрати чернетку процедури; остання процедура картки не прибирається (видаляють картку).</summary>
    public void RemoveProcedure(AssessmentProcedure procedure)
    {
        procedure.EnsureDraft();
        if (_procedures.Count == 1) throw new InvalidOperationException("Остання процедура видаляється разом із карткою.");
        _procedures.Remove(procedure);
        (ConsentVersion, ConsentAt, ConsentSource) = (_procedures[0].ConsentVersion, _procedures[0].ConsentAt, _procedures[0].ConsentSource);
        Recompute();
    }

    public void UpdateMeta(AssessmentProcedure procedure, string activityType, DateOnly heldOn, string? conclusion)
    {
        procedure.Update(activityType, heldOn, conclusion);
        Recompute();
    }

    /// <summary>Передача висновку процедури: висновок картки отримує нову редакцію.</summary>
    public void Finalize(AssessmentProcedure procedure, DateTimeOffset now)
    {
        procedure.Finalize(now);
        FinalizedAt = now;
        Revision++;
        Recompute();
    }

    /// <summary>
    /// Зміна переданого висновку процедури: нова редакція процедури й картки. Прийнята за попередньою редакцією відповідальність втрачає
    /// силу (вона прив'язана до <see cref="ResponsibilityRevision"/>). <paramref name="adaptationNotes"/> = null лишає рекомендації без змін.
    /// </summary>
    public void Amend(AssessmentProcedure procedure, string conclusion, string? adaptationNotes, DateTimeOffset now)
    {
        procedure.Amend(conclusion, adaptationNotes, now);
        AmendedAt = now;
        Revision++;
        Recompute();
    }

    /// <summary>
    /// Прийняття відповідальності керівника за «умовно рекомендовано» поточної редакції (порт Recruiting). Викликач уже перевірив, що картка
    /// передана, має «умовно» і <paramref name="revision"/> — поточна; тут — лише захист інваріанта.
    /// </summary>
    public void AcceptResponsibility(Guid userId, int revision, DateTimeOffset now)
    {
        if (!NeedsResponsibility || revision != Revision)
            throw new InvalidOperationException("Відповідальність приймається лише за поточну редакцію переданого висновку «умовно».");
        ResponsibilityBy = userId;
        ResponsibilityAt = now;
        ResponsibilityRevision = revision;
    }

    /// <summary>
    /// Перехід потребує прийнятої відповідальності: «умовно» має хоч одна передана процедура. Суворіший висновок другої процедури цієї вимоги
    /// не знімає (Q-327), інакше «не рекомендовано» відкривало б заблокований офер.
    /// </summary>
    public bool NeedsResponsibility => _procedures.Any(p => p.IsFinal && p.Conclusion == AssessmentConclusions.Conditional);

    /// <summary>Відповідальність прийнято саме за поточну редакцію.</summary>
    public bool ResponsibilityCurrent => ResponsibilityRevision is { } r && r == Revision && IsFinal;

    /// <summary>Передана процедура, що визначає висновок картки: найсуворіша, з рівних — найпізніша.</summary>
    public AssessmentProcedure Deciding() =>
        _procedures.Where(p => p.IsFinal).OrderByDescending(p => AssessmentConclusions.Severity(p.Conclusion))
            .ThenByDescending(p => p.HeldOn).ThenByDescending(p => p.ActivityType, StringComparer.Ordinal).First();

    private void Recompute()
    {
        var latest = _procedures.OrderByDescending(p => p.HeldOn).ThenByDescending(p => p.ActivityType, StringComparer.Ordinal).First();
        ActivityType = latest.ActivityType;
        HeldOn = latest.HeldOn;
        // Чернетка іншої процедури не змінює переданого висновку й не видна поза службою.
        var final = _procedures.Where(p => p.IsFinal).ToList();
        Status = final.Count > 0 ? AssessmentStatuses.Final : AssessmentStatuses.Draft;
        Conclusion = (final.Count > 0 ? final : _procedures).Select(p => p.Conclusion).MaxBy(AssessmentConclusions.Severity);
        if (_procedures.All(p => p.StaffId != StaffId)) StaffId = _procedures[0].StaffId;
    }
}

/// <summary>
/// Процедура картки кандидата (БВ-18): вид, психолог, дата, згода, висновок і тексти. Коментар і рекомендації — шифротекст із AAD
/// <c>psych.assessment:{id процедури}:{поле}</c>. Чернетку веде її автор; після передачі змінити висновок можна лише новою редакцією.
/// </summary>
public sealed class AssessmentProcedure : Entity
{
    public Guid AssessmentId { get; private set; }
    public string ActivityType { get; private set; } = ActivityTypes.Diagnostics;
    public Guid StaffId { get; private set; }
    public DateOnly HeldOn { get; private set; }
    public int ConsentVersion { get; private set; }
    public DateTimeOffset ConsentAt { get; private set; }
    public string ConsentSource { get; private set; } = CandidateConsentSources.Written;
    public string? Conclusion { get; private set; }
    public string Status { get; private set; } = AssessmentStatuses.Draft;
    public DateTimeOffset? FinalizedAt { get; private set; }

    /// <summary>Редакція висновку процедури: 1 при передачі, +1 за кожну зміну; 0 у чернетки.</summary>
    public int Revision { get; private set; }
    public DateTimeOffset? AmendedAt { get; private set; }
    [Sensitive] public string? CommentProtected { get; private set; }
    [Sensitive] public string? AdaptationNotesProtected { get; private set; }

    private AssessmentProcedure() { }

    internal AssessmentProcedure(Guid id, Guid assessmentId, string activityType, Guid staffId, DateOnly heldOn, int consentVersion,
        DateTimeOffset consentAt, string consentSource)
    {
        Id = id;
        AssessmentId = assessmentId;
        ActivityType = activityType;
        StaffId = staffId;
        HeldOn = heldOn;
        ConsentVersion = consentVersion;
        ConsentAt = consentAt;
        ConsentSource = consentSource;
    }

    public bool IsFinal => Status == AssessmentStatuses.Final;

    public void EnsureDraft()
    {
        if (IsFinal) throw new AppException("assessment_final", "Висновок уже передано: картку не редагують, зміна — лише через «Змінити висновок».", StatusCodes.Status409Conflict);
    }

    internal void Update(string activityType, DateOnly heldOn, string? conclusion)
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
    internal void Finalize(DateTimeOffset now)
    {
        EnsureDraft();
        if (Conclusion is null) throw new AppException("conclusion_required", "Оберіть висновок перед передачею.");
        if (AssessmentConclusions.RequiresComment(Conclusion) && string.IsNullOrEmpty(CommentProtected))
            throw new AppException("comment_required", "Для висновку «умовно рекомендовано» чи «не рекомендовано» потрібен коментар психолога.");
        Status = AssessmentStatuses.Final;
        Revision = 1;
        FinalizedAt = now;
    }

    internal void Amend(string conclusion, string? adaptationNotes, DateTimeOffset now)
    {
        if (!IsFinal) throw new AppException("assessment_not_final", "Висновок ще не передано: змініть чернетку.", StatusCodes.Status409Conflict);
        Conclusion = conclusion;
        if (adaptationNotes is not null) AdaptationNotesProtected = adaptationNotes.Length == 0 ? null : adaptationNotes;
        Revision++;
        AmendedAt = now;
    }
}
