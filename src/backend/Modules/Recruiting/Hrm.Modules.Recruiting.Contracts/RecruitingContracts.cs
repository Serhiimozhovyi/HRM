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
