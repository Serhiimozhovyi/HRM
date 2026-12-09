using Hrm.Platform.Messaging;

namespace Hrm.Modules.Recruiting.Contracts;

[IntegrationEvent("recruiting.requisition-submitted")]
public sealed record RequisitionSubmitted(
    Guid RequisitionId, Guid DepartmentId, string DepartmentName, string PositionName, Guid? RequestedBy)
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

public sealed record CandidateContact(string FullName, string? Email);

/// <summary>Контакти кандидата для листів: ПІБ і email не передаються в подіях outbox.</summary>
public interface ICandidateContactDirectory
{
    Task<CandidateContact?> Get(Guid candidateId, CancellationToken ct = default);
}

/// <summary>Щоденні задачі Worker (джоби recruiting-sla і vacancy-age).</summary>
public interface IRecruitingJobs
{
    /// <summary>Публікує події про заявки з простроченим SLA (по одній на етап). Повертає кількість.</summary>
    Task<int> NotifyOverdueApplications(CancellationToken ct = default);

    /// <summary>Публікує події про вакансії, відкриті довше за пороги Settings (по одній на поріг). Повертає кількість.</summary>
    Task<int> NotifyAgedVacancies(CancellationToken ct = default);
}

/// <summary>Коди етапів воронки, на які реагують інші модулі (довідник сідиться міграцією Recruiting).</summary>
public static class RecruitingStages
{
    public const string SecurityCheck = "security_check";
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
