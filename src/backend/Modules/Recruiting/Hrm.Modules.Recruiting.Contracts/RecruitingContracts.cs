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

    /// <summary>«Перевірка психолога»: заявки на цьому етапі — черга психологів служби (<see cref="IPsychCheckDirectory"/>).</summary>
    public const string PsychCheck = "psych_check";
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

/// <summary>Ключі тоглів Recruiting, потрібні споживачам Contracts (кабінет керівника не показує розділ вимкненого модуля).</summary>
public static class RecruitingFeatureKeys
{
    public const string Requisitions = "recruiting.requisitions";
    public const string Candidates = "recruiting.candidates";
}

// ---- Огляд для кабінету керівника (TDD «Кабінет керівника, зріз 1»): без зарплати, ПІБ і контактів кандидатів ----

/// <summary>Кількість заявок кандидатів на етапі воронки (етапи — довідник Recruiting, за <see cref="SortOrder"/>).</summary>
public sealed record VacancyStageCount(string Code, string Name, int SortOrder, int Count);

/// <summary>
/// Відкрита вакансія з воронкою. <see cref="Applications"/> — усього заявок кандидатів (відгуків), <see cref="Finalists"/> —
/// активні заявки на етапах від «співбесіда з керівником» (крім термінальних), <see cref="SlaOverdue"/> — активні заявки з простроченим SLA.
/// <see cref="RequisitionCreatedBy"/> — автор заявки на підбір (керівник вакансії).
/// </summary>
public sealed record VacancyOverview(
    Guid VacancyId, string Title, Guid DepartmentId, string DepartmentName, int Openings, int Hired, DateTimeOffset OpenedAt,
    Guid? RequisitionCreatedBy, IReadOnlyList<VacancyStageCount> Stages, int Applications, int Finalists, int SlaOverdue);

/// <summary>Закриті вакансії за період: кількість і середній час закриття (різниця київських календарних дат закриття й відкриття, як вік вакансії) у днях, один знак; null без закритих.</summary>
public sealed record VacancyStats(int Closed, decimal? AverageClosingDays);

/// <summary>
/// Читання Recruiting для кабінету керівника. Без перевірки прав: викликач передає вже перевірені <c>departmentIds</c>
/// (перетин областей кабінету й <c>recruiting.vacancy.read</c>).
/// </summary>
public interface IRecruitingOverview
{
    /// <summary>Лише відкриті вакансії; <paramref name="requestedBy"/> — лише вакансії за заявками на підбір цього користувача.</summary>
    Task<IReadOnlyList<VacancyOverview>> ListVacancies(IReadOnlyCollection<Guid> departmentIds, Guid? requestedBy, CancellationToken ct = default);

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
