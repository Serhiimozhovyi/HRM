using Hrm.Platform.Messaging;

namespace Hrm.Modules.Recruiting.Contracts;

[IntegrationEvent("recruiting.requisition-submitted")]
public sealed record RequisitionSubmitted(
    Guid RequisitionId, Guid DepartmentId, string DepartmentName, string PositionName, Guid? RequestedBy, int Round = 1)
    : IIntegrationEvent;

public static class RequisitionOutcomes
{
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Returned = "returned";
}

/// <summary>Рішення за заявкою на підбір — для сповіщення автора; коментаря в події немає.</summary>
[IntegrationEvent("recruiting.requisition-decided")]
public sealed record RequisitionDecided(
    Guid RequisitionId, Guid DepartmentId, string PositionName, Guid? AuthorUserId, string Outcome, int Round)
    : IIntegrationEvent;

[IntegrationEvent("recruiting.requisition-approved")]
public sealed record RequisitionApproved(Guid RequisitionId, Guid VacancyId, Guid DepartmentId, string PositionName)
    : IIntegrationEvent;

/// <summary>
/// Заявку переведено на етап (або створено на першому етапі, тоді <see cref="FromStage"/> порожній). Подія без ПІБ і email
/// кандидата: Notifications бере їх через <see cref="ICandidateContactDirectory"/>.
/// </summary>
[IntegrationEvent("recruiting.application-stage-changed")]
public sealed record ApplicationStageChanged(
    Guid ApplicationId, Guid TransitionId, Guid CandidateId, Guid VacancyId, Guid DepartmentId,
    string VacancyTitle, string DepartmentName, string? FromStage, string ToStage, string ToStageName,
    string? CandidateTemplate, bool SendLetter, bool NotifyManager, Guid? ManagerUserId, Guid? RecruiterId)
    : IIntegrationEvent;

/// <summary>Заявка прострочила SLA етапу; одна подія на етап.</summary>
[IntegrationEvent("recruiting.application-sla-overdue")]
public sealed record ApplicationSlaOverdue(
    Guid ApplicationId, Guid CandidateId, Guid VacancyId, Guid DepartmentId, Guid? RecruiterId,
    string VacancyTitle, string StageCode, string StageName, DateTimeOffset DueAt)
    : IIntegrationEvent;

/// <summary>Вакансія відкрита щонайменше <see cref="Days"/> днів (поріг із Settings); одна подія на поріг.</summary>
[IntegrationEvent("recruiting.vacancy-age-threshold")]
public sealed record VacancyAgeThresholdReached(
    Guid VacancyId, Guid DepartmentId, string VacancyTitle, string DepartmentName, int Days)
    : IIntegrationEvent;

// ---- Офер кандидату (TDD offer-approval): лише id — без сум, умов, коментарів і ПІБ ----

[IntegrationEvent("recruiting.offer-submitted")]
public sealed record OfferSubmitted(Guid OfferId, Guid ApplicationId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Погодження завершено: погоджено всіма або повернуто.</summary>
[IntegrationEvent("recruiting.offer-decided")]
public sealed record OfferDecided(Guid OfferId, Guid ApplicationId, Guid DepartmentId, bool Approved) : IIntegrationEvent;

[IntegrationEvent("recruiting.offer-cancelled")]
public sealed record OfferCancelled(Guid OfferId, Guid ApplicationId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Умови передано кандидату; <see cref="LetterNumber"/> — порядковий номер листа (0 — без листа). Умови лист бере через <see cref="IOfferLetterDirectory"/>, у події їх немає.</summary>
[IntegrationEvent("recruiting.offer-sent")]
public sealed record OfferSent(Guid OfferId, Guid ApplicationId, Guid DepartmentId, int LetterNumber) : IIntegrationEvent;

/// <summary>Відповідь кандидата: <see cref="Response"/> — <c>accepted</c>, <c>declined</c> або <c>expired</c> (без відповіді у строк). Причини відмови в події немає.</summary>
[IntegrationEvent("recruiting.offer-responded")]
public sealed record OfferResponded(Guid OfferId, Guid ApplicationId, Guid DepartmentId, string Response) : IIntegrationEvent;

// ---- Співбесіди (БВ-14): лише id — без ПІБ, часу й місця; їх Notifications бере через IInterviewNoticeDirectory ----

public static class InterviewChanges
{
    public const string Scheduled = "scheduled";
    public const string Moved = "moved";
    public const string Cancelled = "cancelled";
}

[IntegrationEvent("recruiting.interview-changed")]
public sealed record InterviewChanged(Guid InterviewId, Guid ApplicationId, string Change, int Sequence, IReadOnlyList<Guid> RemovedUserIds) : IIntegrationEvent;

/// <summary>Співбесіду треба передати в календар; після відповіді календаря (чи збою) виходить <see cref="InterviewChanged"/>.</summary>
[IntegrationEvent("recruiting.interview-calendar-requested")]
public sealed record InterviewCalendarRequested(Guid InterviewId, string Change, int Sequence, IReadOnlyList<Guid> RemovedUserIds) : IIntegrationEvent;

[IntegrationEvent("recruiting.interview-reminder")]
public sealed record InterviewReminder(Guid InterviewId, Guid ApplicationId, int Sequence) : IIntegrationEvent;

/// <summary>Вміст запису співбесіди треба стерти (відкликана згода, строк, рішення рекрутера); доступ уже закрито.</summary>
[IntegrationEvent("recruiting.interview-recording-erase")]
public sealed record InterviewRecordingEraseRequested(Guid InterviewId) : IIntegrationEvent;

// ---- Оголошення на сайтах вакансій (БВ-6, ADR-0038) ----

/// <summary>Оголошення чекає на дію сайту: опублікувати або зняти.</summary>
[IntegrationEvent("recruiting.publication-requested")]
public sealed record VacancyPublicationRequested(Guid PublicationId) : IIntegrationEvent;

/// <summary>Сайт остаточно не прийняв або зняв оголошення: рекрутеру потрібно втрутитися. <see cref="RequestedBy"/> порожнє — публікувала система;
/// <see cref="NoticeId"/> — свій на кожен випадок: повторна доставка не дублює повідомлення, а нова невдача дає нове.</summary>
[IntegrationEvent("recruiting.publication-failed")]
public sealed record VacancyPublicationFailed(Guid NoticeId, Guid PublicationId, Guid VacancyId, Guid DepartmentId, string VacancyTitle, string Site, Guid? RequestedBy)
    : IIntegrationEvent;

/// <summary>Дані сповіщень про співбесіду. <see cref="When"/> — дата й час за Києвом текстом; <see cref="UserIds"/> — учасники й організатор.</summary>
public sealed record InterviewNotice(
    Guid InterviewId, Guid ApplicationId, string CandidateName, string? CandidateEmail, string VacancyTitle, string DepartmentName,
    string Format, string? Place, string When, string Status, int Sequence, bool NotifyCandidate, IReadOnlyList<Guid> UserIds);

public interface IInterviewNoticeDirectory
{
    Task<InterviewNotice?> Get(Guid interviewId, CancellationToken ct = default);
}

/// <summary>Готовий до підстановки лист кандидату з умовами оферу. <see cref="Model"/> містить оклад: лише для шифрованого листа, не для журналів.</summary>
public sealed record OfferLetter(string Email, IReadOnlyDictionary<string, string> Model)
{
    public const string Template = "recruiting.offer.candidate";

    /// <summary>Ключ листа в черзі email; за ним же видно, чи дійшов лист.</summary>
    public static string Key(Guid offerId, int number) => $"{Template}:{offerId}:{number}";
}

/// <summary>Єдине місце, де сума окладу виходить з Recruiting (Q-302): сервер підставляє її в лист кандидату.</summary>
public interface IOfferLetterDirectory
{
    /// <summary><c>null</c> — лист уже не потрібен: офер скасовано, є відповідь або в кандидата немає email.</summary>
    Task<OfferLetter?> Get(Guid offerId, CancellationToken ct = default);
}

/// <summary>
/// Дані сповіщень про офер: посада, підрозділ і адресати. Без ПІБ кандидата, суми й коментарів. <see cref="Approvers"/> — ті, хто може вирішити
/// ще не вирішені кроки; <see cref="Recruiters"/> — хто подав офер і рекрутер заявки; <see cref="Managers"/> — керівники вакансії.
/// </summary>
public sealed record OfferNotice(
    Guid OfferId, Guid ApplicationId, string PositionName, string DepartmentName, string Status,
    IReadOnlyList<Guid> Approvers, IReadOnlyList<Guid> Recruiters, IReadOnlyList<Guid> Managers);

public interface IOfferNoticeDirectory
{
    Task<OfferNotice?> Get(Guid offerId, CancellationToken ct = default);
}

/// <summary>Умови прийнятого оферу, з яких починається адаптація. Без суми окладу. <c>null</c> у полі — в офері не вказано.</summary>
public sealed record AcceptedOfferTerms(DateOnly? StartDate, int? ProbationMonths);

public interface IAcceptedOfferDirectory
{
    /// <summary><c>null</c> — прийнятого оферу за заявкою немає (тогл вимкнено або найняли без оферу).</summary>
    Task<AcceptedOfferTerms?> Get(Guid applicationId, CancellationToken ct = default);
}

public sealed record CandidateContact(string FullName, string? Email);

/// <summary>Керівник вніс рішення за кандидатом. Без ПІБ і коментаря; адресатів дає <see cref="IApplicationNoticeDirectory"/>.</summary>
[IntegrationEvent("recruiting.application-decided")]
public sealed record ApplicationDecided(Guid DecisionId, Guid ApplicationId, string Decision, Guid? ByUserId) : IIntegrationEvent;

/// <summary>Служба безпеки внесла висновок. Самого висновку в події немає: його бачать на картці за правами.</summary>
[IntegrationEvent("recruiting.security-check-recorded")]
public sealed record SecurityCheckRecorded(Guid CheckId, Guid ApplicationId, Guid? ByUserId) : IIntegrationEvent;

/// <summary>Чернетку оферу створено без окладу: його має внести C&amp;B (Q-340).</summary>
[IntegrationEvent("recruiting.offer-salary-needed")]
public sealed record OfferSalaryNeeded(Guid OfferId, Guid ApplicationId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Дані найму для сповіщення працівників: без ПІБ кандидата. Рекрутери — відповідальний за наймом, керівники — як у праві на рішення.</summary>
public sealed record ApplicationNotice(
    Guid ApplicationId, Guid DepartmentId, string VacancyTitle, string DepartmentName, IReadOnlyList<Guid> Recruiters, IReadOnlyList<Guid> Managers);

public interface IApplicationNoticeDirectory
{
    Task<ApplicationNotice?> Get(Guid applicationId, CancellationToken ct = default);
}

/// <summary>Контакти кандидата для листів: ПІБ і email не передаються в подіях outbox.</summary>
public interface ICandidateContactDirectory
{
    Task<CandidateContact?> Get(Guid candidateId, CancellationToken ct = default);

    /// <summary>ПІБ кандидатів для списків працівників; доступ до самого списку перевіряє викликач.</summary>
    Task<IReadOnlyDictionary<Guid, string>> Names(IReadOnlyCollection<Guid> candidateIds, CancellationToken ct = default);
}

/// <summary>Щоденні задачі Worker (джоби recruiting-sla і vacancy-age).</summary>
public interface IRecruitingJobs
{
    /// <summary>Публікує події про заявки з простроченим SLA (по одній на етап). Повертає кількість.</summary>
    Task<int> NotifyOverdueApplications(CancellationToken ct = default);

    /// <summary>Публікує події про вакансії, відкриті довше за пороги Settings (по одній на поріг). Повертає кількість.</summary>
    Task<int> NotifyAgedVacancies(CancellationToken ct = default);

    /// <summary>Нагадування про співбесіди, що починаються протягом <c>recruiting.interview-reminder-hours</c> годин (одне на призначений час). Повертає кількість.</summary>
    Task<int> RemindInterviews(CancellationToken ct = default);

    /// <summary>Надіслані офери без відповіді після строку → «Строк минув». Повертає кількість.</summary>
    Task<int> ExpireOffers(CancellationToken ct = default);
}

/// <summary>Джоба <c>recruiting-recordings</c>.</summary>
public interface IRecordingJobs
{
    /// <summary>Стирає записи після строку зберігання й повторює невдалі стирання. Працює незалежно від тоглу. Повертає кількість.</summary>
    Task<int> EraseExpired(CancellationToken ct = default);

    /// <summary>Забирає записи онлайн-зустрічей, що завершилися за останні три дні, де є згода кандидата. Повертає кількість.</summary>
    Task<int> FetchFromMeetings(CancellationToken ct = default);
}

/// <summary>Джоба <c>recruiting-job-boards</c>.</summary>
public interface IJobBoardJobs
{
    /// <summary>Повторює невдалі дії, знімає оголошення закритих вакансій, оновлює статуси. Повертає кількість змінених оголошень.</summary>
    Task<int> Sync(CancellationToken ct = default);
}

/// <summary>Коди етапів воронки, на які реагують інші модулі (довідник сідиться міграцією Recruiting).</summary>
public static class RecruitingStages
{
    public const string SecurityCheck = "security_check";

    /// <summary>«Перевірка психолога»: заявки на цьому етапі — черга психологів служби (<see cref="IPsychCheckDirectory"/>).</summary>
    public const string PsychCheck = "psych_check";

    /// <summary>«Офер»: перехід сюди (і на <see cref="Hired"/>) заявки з переданою карткою психолога перевіряє висновок (ADR-0024).</summary>
    public const string Offer = "offer";
    public const string Hired = "hired";
    public const string Rejected = "rejected";

    /// <summary>
    /// Не етап воронки, а службовий код події: заявку знято, бо вакансію закрито (статус заявки withdrawn). Подія без листа
    /// й без сповіщення керівника.
    /// </summary>
    public const string Withdrawn = "withdrawn";
}

/// <summary>Значення <see cref="ApplicationRef.Status"/>.</summary>
public static class ApplicationStatuses
{
    public const string Active = "active";
    public const string Hired = "hired";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

/// <summary>
/// Заявка кандидата на вакансію без персональних даних: достатньо, щоб прив'язати до неї форму. <see cref="CreatedBy"/> —
/// автор заявки (область видимості own), <see cref="Status"/> — значення <see cref="ApplicationStatuses"/>,
/// <see cref="StaffingUnitId"/> — штатна одиниця заявки на підбір (null, якщо заявку не знайдено).
/// </summary>
public sealed record ApplicationRef(
    Guid ApplicationId, Guid CandidateId, Guid VacancyId, Guid DepartmentId, string VacancyTitle, string DepartmentName,
    string StageCode, string Status, Guid? CreatedBy = null, Guid? StaffingUnitId = null);

/// <summary>
/// Пошук заявки за id без перевірки прав: викликач (інший модуль) сам перевіряє дозвіл і область підрозділу
/// за <see cref="ApplicationRef.DepartmentId"/> і відповідає 404 для чужого.
/// </summary>
public interface IApplicationDirectory
{
    Task<ApplicationRef?> Get(Guid applicationId, CancellationToken ct = default);
}

/// <summary>Статус анкети кандидата без змісту: рекрутер і керівник бачать лише його (карта найму).</summary>
public sealed record QuestionnaireStatusInfo(
    Guid Id, string Status, DateTimeOffset SentAt, DateTimeOffset? OpenedAt, DateTimeOffset? SubmittedAt, DateTimeOffset? VerifiedAt);

/// <summary>
/// Порт, який реалізує Candidate Portal: Recruiting показує статус анкети в карті найму, не посилаючись на Portal
/// (залежність інвертована, граф модулів лишається ациклічним: Portal → Recruiting). Повертає null, якщо анкети немає
/// або поточний користувач не має права бачити її статус.
/// </summary>
public interface IQuestionnaireStatusSource
{
    Task<QuestionnaireStatusInfo?> Get(Guid applicationId, CancellationToken ct = default);
}

/// <summary>
/// Заявка в черзі психологів служби (етап <see cref="RecruitingStages.PsychCheck"/>): ПІБ кандидата, вакансія, підрозділ, рекрутер і SLA етапу.
/// <see cref="Status"/> — значення <see cref="ApplicationStatuses"/>. <see cref="ReachedPsychCheck"/> — заявка зараз на етапі
/// <see cref="RecruitingStages.PsychCheck"/> чи пройшла через нього (історія етапів). Без контактів, резюме й інших даних кандидата.
/// </summary>
public sealed record PsychCheckCandidate(
    Guid ApplicationId, Guid CandidateId, string CandidateFullName, Guid VacancyId, string VacancyTitle, Guid DepartmentId,
    string DepartmentName, Guid? RecruiterId, DateTimeOffset StageEnteredAt, DateTimeOffset? SlaDueAt, string Status, bool ReachedPsychCheck)
{
    // ToString не друкує ПІБ кандидата (логи, винятки).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(nameof(ApplicationId)).Append(" = ").Append(ApplicationId).Append(", ")
            .Append(nameof(Status)).Append(" = ").Append(Status);
        return true;
    }
}

/// <summary>
/// Черга психологів служби (ADR-0024, TDD «Психологія, зріз 2»), реалізує Recruiting. Прав не перевіряє: доступ дає викликач
/// (Psychology — дозвіл <c>psych.workspace</c> і рядок складу служби). Психологія нічого з цього не копіює в Recruiting і не пише назад.
/// </summary>
public interface IPsychCheckDirectory
{
    /// <summary>Активні заявки на етапі <paramref name="stageCode"/>, від найстаріших за входом на етап, не більше <paramref name="take"/>.</summary>
    Task<IReadOnlyList<PsychCheckCandidate>> ListAtStage(string stageCode, int take, CancellationToken ct = default);

    /// <summary>Одна заявка будь-якого етапу й статусу; null, якщо її немає.</summary>
    Task<PsychCheckCandidate?> Get(Guid applicationId, CancellationToken ct = default);
}

// ---- Висновок психолога в карті найму (ADR-0024, TDD «Психологія, зріз 2», PR 2) ----

/// <summary>
/// Передана картка кандидата за заявкою: id картки, код найсуворішого висновку її процедур (<see cref="PsychConclusionCodes"/>), вид і дата
/// процедури, що його визначила, редакція
/// й прийняття відповідальності. <see cref="ResponsibilityRequired"/> — перехід потребує прийняття (одна з процедур «умовно»), навіть коли
/// висновок суворіший. <see cref="AdaptationNotes"/> — рекомендації для адаптації, лише з тоглом <c>psych.assessments.adaptation-notes</c>;
/// єдиний вільний текст. Коментаря психолога тут немає ніколи.
/// </summary>
public sealed record PsychConclusionInfo(
    Guid AssessmentId, string Conclusion, string ActivityType, DateOnly HeldOn, DateTimeOffset FinalizedAt, int Revision, DateTimeOffset? AmendedAt,
    Guid? ResponsibilityBy, DateTimeOffset? ResponsibilityAt, int? ResponsibilityRevision, bool ResponsibilityCurrent, bool ResponsibilityRequired,
    [property: Hrm.Platform.Domain.Sensitive] string? AdaptationNotes)
{
    // ToString не друкує висновок і рекомендації (логи, винятки).
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(nameof(AssessmentId)).Append(" = ").Append(AssessmentId).Append(", ").Append(nameof(Revision)).Append(" = ").Append(Revision);
        return true;
    }
}

/// <summary>
/// Висновок психолога для карти найму: <see cref="State"/> — <see cref="PsychConclusionStates"/>; <see cref="Items"/> — передана картка заявки
/// (щонайбільше одна: діагностика й співбесіда — її процедури); порожній для <c>none</c> і <c>unavailable</c>.
/// </summary>
public sealed record PsychHiringConclusion(string State, IReadOnlyList<PsychConclusionInfo> Items)
{
    public static PsychHiringConclusion None { get; } = new(PsychConclusionStates.None, []);
    public static PsychHiringConclusion Unavailable { get; } = new(PsychConclusionStates.Unavailable, []);
}

/// <summary>Значення <see cref="PsychHiringConclusion.State"/>.</summary>
public static class PsychConclusionStates
{
    public const string None = "none";
    public const string Final = "final";
    public const string Unavailable = "unavailable";
}

/// <summary>Коди висновку (<see cref="PsychConclusionInfo.Conclusion"/>).</summary>
public static class PsychConclusionCodes
{
    public const string Recommended = "recommended";

    /// <summary>«Умовно рекомендовано під відповідальність керівника»: перехід на офер чи найм — лише з прийнятою відповідальністю за поточну редакцію.</summary>
    public const string Conditional = "conditional";
    public const string NotRecommended = "not_recommended";
}

/// <summary>Чи є в заявки передана картка — без висновку (для 403 і масової дії).</summary>
public enum PsychFinalPresence { None, Present, Unavailable }

/// <summary>Результат перевірки окремого переходу на офер чи найм, що залежить від висновку.</summary>
public enum PsychTransitionVerdict { Allowed, ResponsibilityRequired, Unavailable }

/// <summary>
/// Порт висновку психолога (ADR-0024), реалізує Psychology: Recruiting читає висновок наживо, без копії в <c>recruit</c>. Прав не перевіряє — викликач
/// (Recruiting) сам перевіряє дозвіл <c>recruiting.psych-conclusion.read</c> і область заявки, як і для <see cref="IApplicationDirectory"/>.
/// Тогли <c>psych</c> і <c>psych.assessments</c> порт не вимикають: уже передані висновки й перевірка «умовно» діють далі.
/// <c>null</c> — Psychology у цьому середовищі не розгорнуто (немає <c>ConnectionStrings:HrmPsych</c>). Споживають порт лише карта найму, перехід
/// заявки й прийняття відповідальності (архітектурний тест).
/// </summary>
public interface IPsychAssessmentStatusSource
{
    /// <summary>Показ у карті найму: рядок <c>view_status</c> у журналі психолога до розшифрування рекомендацій; збій журналу — <c>unavailable</c>.</summary>
    Task<PsychHiringConclusion?> Get(Guid applicationId, CancellationToken ct = default);

    /// <summary>Лише «чи є передана картка», без висновку й без журналу.</summary>
    Task<PsychFinalPresence?> HasFinal(Guid applicationId, CancellationToken ct = default);

    /// <summary>Перевірка переходу, що залежить від висновку: рядок <c>transition_check</c> до відповіді, збій журналу — <c>Unavailable</c>.</summary>
    Task<PsychTransitionVerdict?> CheckTransition(Guid applicationId, CancellationToken ct = default);

    /// <summary>
    /// Прийняття відповідальності за «умовно» картки <paramref name="assessmentId"/> заявки за її редакцією <paramref name="revision"/>. Картки немає, вона
    /// чернетка, ручна чи іншої заявки — 404 <c>not_found</c>; не «умовно» — 422 <c>psych_conclusion_not_conditional</c>; редакція не поточна (зокрема
    /// паралельна зміна висновку) — 409 <c>psych_conclusion_changed</c> з <c>currentRevision</c>; модуль недоступний — 503 <c>psych_status_unavailable</c>.
    /// Повтор з тією самою парою нічого не змінює.
    /// </summary>
    Task<PsychHiringConclusion> AcceptResponsibility(Guid applicationId, Guid assessmentId, int revision, CancellationToken ct = default);
}

/// <summary>Коди помилок висновку психолога, спільні для Recruiting і реалізації порту.</summary>
public static class PsychConclusionErrors
{
    public const string StatusUnavailable = "psych_status_unavailable";
    public const string Changed = "psych_conclusion_changed";
    public const string NotConditional = "psych_conclusion_not_conditional";
    public const string PermissionRequired = "psych_conclusion_permission_required";
    public const string ResponsibilityRequired = "psych_responsibility_required";
    public const string SingleMoveRequired = "psych_single_move_required";
}

/// <summary>Ключі тоглів Recruiting, потрібні споживачам Contracts (кабінет керівника не показує розділ вимкненого модуля).</summary>
public static class RecruitingFeatureKeys
{
    public const string Requisitions = "recruiting.requisitions";
    public const string Candidates = "recruiting.candidates";

    /// <summary>Співбесіди (БВ-14): планування, вільні слоти, нагадування.</summary>
    public const string Interviews = "recruiting.interviews";

    /// <summary>Календар Outlook для співбесід (ADR-0036): зайнятість учасників, зустріч і посилання.</summary>
    public const string Outlook = "recruiting.outlook";

    /// <summary>Згода кандидата й запис співбесіди (ADR-0037).</summary>
    public const string InterviewRecording = "recruiting.interview-recording";

    /// <summary>Автоматична публікація вакансій на сайтах (ADR-0038).</summary>
    public const string JobBoards = "recruiting.job-boards";

    /// <summary>Позначка «раніше працював у компанії» в картці кандидата (Q-72).</summary>
    public const string FormerEmployee = "recruiting.former-employee";

    /// <summary>Офер кандидату (TDD offer-approval); вимкнено за замовчуванням, Local вмикає LocalSeeder.</summary>
    public const string Offer = "recruiting.offer";

    /// <summary>Тогл модуля Psychology (картки кандидатів): вимкнений — перехід на <see cref="RecruitingStages.PsychCheck"/> дає 422 (список етапів не змінюється).</summary>
    public const string PsychAssessments = "psych.assessments";
}

// ---- Огляд для кабінету керівника (TDD «Кабінет керівника, зріз 1»): без зарплати, ПІБ і контактів кандидатів ----

/// <summary>Кількість заявок кандидатів на етапі воронки (етапи — довідник Recruiting, за <see cref="SortOrder"/>).</summary>
public sealed record VacancyStageCount(string Code, string Name, int SortOrder, int Count);

/// <summary>
/// Відкрита вакансія з воронкою. <see cref="Applications"/> — усього заявок кандидатів (відгуків), <see cref="Finalists"/> —
/// активні заявки на етапах від «співбесіда з керівником» (крім термінальних), <see cref="SlaOverdue"/> — активні заявки з простроченим SLA.
/// <see cref="RequisitionCreatedBy"/> — автор заявки на підбір або керівник штатної одиниці
/// (<see cref="ManagerPersonId"/>, особа Org) — керівники вакансії.
/// </summary>
public sealed record VacancyOverview(
    Guid VacancyId, string Title, Guid DepartmentId, string DepartmentName, int Openings, int Hired, DateTimeOffset OpenedAt,
    Guid? RequisitionCreatedBy, IReadOnlyList<VacancyStageCount> Stages, int Applications, int Finalists, int SlaOverdue,
    Guid? ManagerPersonId = null);

/// <summary>Закриті вакансії за період: кількість і середній час закриття (різниця київських календарних дат закриття й відкриття, як вік вакансії) у днях, один знак; null без закритих.</summary>
public sealed record VacancyStats(int Closed, decimal? AverageClosingDays);

/// <summary>
/// Читання Recruiting для кабінету керівника. Без перевірки прав: викликач передає вже перевірені <c>departmentIds</c>
/// (перетин областей кабінету й <c>recruiting.vacancy.read</c>).
/// </summary>
public interface IRecruitingOverview
{
    /// <summary>Лише відкриті вакансії; <paramref name="requestedBy"/> — лише вакансії за заявками на підбір цього користувача або де керівник штатної одиниці — <paramref name="managerPersonId"/>.</summary>
    Task<IReadOnlyList<VacancyOverview>> ListVacancies(IReadOnlyCollection<Guid> departmentIds, Guid? requestedBy, Guid? managerPersonId = null, CancellationToken ct = default);

    /// <summary>Вакансії, закриті в [from, to] (за <c>closed_at</c>).</summary>
    Task<VacancyStats> GetVacancyStats(IReadOnlyCollection<Guid> departmentIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>Пороги віку вакансії, дні (Settings <c>recruiting.vacancy-age-days</c>, за замовчуванням 60 і 90).</summary>
    Task<IReadOnlyList<int>> VacancyAgeThresholds(CancellationToken ct = default);
}

/// <summary>
/// Вакансія для знімків HR-метрик (Reports): підрозділ, кількість місць, найнято (поточний лічильник), дати відкриття й закриття за Києвом. Окладу (<c>Salary</c>)
/// і назви тут немає навмисно (контрактний тест).
/// </summary>
public sealed record VacancyFact(Guid VacancyId, Guid DepartmentId, int Openings, int Hired, DateOnly OpenedOn, DateOnly? ClosedOn);

/// <summary>Факти вакансій Recruiting для Reports. Прав не перевіряє: викликач — джоба знімків.</summary>
public interface IVacancyFacts
{
    /// <summary>Вакансії, відкриті хоч один день у [<paramref name="from"/>, <paramref name="to"/>] (дати за Києвом).</summary>
    Task<IReadOnlyList<VacancyFact>> List(DateOnly from, DateOnly to, CancellationToken ct = default);
}

/// <summary>
/// Порт до справ звільнення (Q-72), який реалізує Onboarding: пряме ребро Recruiting → Onboarding дало б цикл. Віддає лише id справи, без дати,
/// причини й рекомендації, і сам перевіряє права поточного користувача: недоступна справа не відрізняється від відсутньої.
/// </summary>
public interface IExitCaseLinks
{
    /// <summary>Дозвіл, за яким HRBP відрізняється від керівника: він бачить позначку «раніше працював у компанії» і без права рекрутера.</summary>
    string ReaderPermission { get; }

    /// <summary>Остання нескасована справа осіб, яку поточний користувач може відкрити; <c>null</c> — немає, недоступна або звільнення вимкнено.</summary>
    Task<Guid?> FindReadable(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default);
}
