using Hrm.Platform.Messaging;

namespace Hrm.Modules.Development.Contracts;

/// <summary>Маркер збірки контрактів: реєстрація подій (<c>AddIntegrationEvents</c>) і архітектурні тести.</summary>
public sealed class AssemblyMarker;

public static class DevelopmentFeatureKeys
{
    public const string Module = "development";
    public const string HrRequests = "development.hr-requests";
    public const string Reminders = "development.reminders";
    public const string LmsSync = "development.lms-sync";

    /// <summary>Зріз 2, PR 1: програми, правила автопризначення, події тригерів і їх застосування. Потребує <c>development</c>.</summary>
    public const string Rules = "development.rules";

    /// <summary>Зріз 2, PR 2: кадровий резерв — ключові посади, номінації наступників, перегляди готовності, вхідна дія перегляду. Подій і повідомлень немає.</summary>
    public const string Reserve = "development.reserve";

    /// <summary>Правила для резерву й наставників: пропозиції навчання координатору (БВ-4). Потребує <c>development.rules</c> і <c>development.reserve</c>.</summary>
    public const string ReserveProposals = "development.reserve-proposals";

    /// <summary>Зріз 2, PR 3: індивідуальні плани розвитку — плани, цілі й дії, ознайомлення працівника, перегляди, <c>/me/idp</c>, повідомлення й вхідні ІПР.</summary>
    public const string Idp = "development.idp";

    /// <summary>Зріз 3 (ТЗ 8): обов'язкове навчання — види й періодичність, потреба, заходи, нагадування, факт, інструктажі, звіт, дашборд. Потребує <c>development</c>.</summary>
    public const string Events = "development.events";

    /// <summary>Оцінка проведених заходів учасниками (БВ-3).</summary>
    public const string Rating = "development.rating";

    /// <summary>Зріз 4: моделі компетенцій, оціночні сесії й оцінка 360 (ADR-0029). Потребує <c>development</c>.</summary>
    public const string Assessment = "development.assessment";
}

public static class DevelopmentPermissionCodes
{
    public const string LearningSelf = "development.learning.self";
    public const string CatalogRead = "development.catalog.read";
    public const string TeamRead = "development.team.read";
    public const string AssignTeam = "development.assign.team";
    public const string CatalogManage = "development.catalog.manage";
    public const string AssignmentManage = "development.assignment.manage";
    public const string CompletionRecord = "development.completion.record";
    public const string RequestHandle = "development.request.handle";
    public const string LmsImport = "development.lms.import";

    /// <summary>Програми навчання: створення, зміна складу, архів (зріз 2).</summary>
    public const string ProgramManage = "development.program.manage";

    /// <summary>Правила автопризначення й проходи виявлення тригерів (рішення щодо проходу — лише область «все»).</summary>
    public const string RuleManage = "development.rule.manage";

    /// <summary>Кадровий резерв на читання (керівник): номінації, де резервіст або ключова посада в області, без обґрунтування й коментарів.</summary>
    public const string ReserveRead = "development.reserve.read";

    /// <summary>Ведення кадрового резерву (HRBP, адміністратор навчання): ключові посади, номінації, перегляди в області ключової посади.</summary>
    public const string ReserveManage = "development.reserve.manage";

    /// <summary>ІПР працівників області (керівник, HRBP, адміністратор навчання): створення, зміст, активація, перегляди, закриття. Власного ІПР не веде ніхто.</summary>
    public const string IdpManage = "development.idp.manage";

    /// <summary>Заходи обов'язкового навчання на читання в області (зріз 3).</summary>
    public const string EventsRead = "development.events.read";

    /// <summary>Ведення заходів: створення, зміна, перенесення, скасування, учасники; розрахунок потреби (зріз 3).</summary>
    public const string EventsManage = "development.events.manage";

    /// <summary>Фіксація факту заходу в області учасників (зріз 3).</summary>
    public const string EventsFact = "development.events.fact";

    /// <summary>Звіт і дашборд обов'язкового навчання в області (зріз 3).</summary>
    public const string EventsReport = "development.events.report";

    /// <summary>Місцевий інструктаж у своєму підрозділі й піддереві — право в ролі керівника (зріз 3, Q-292).</summary>
    public const string BriefingRecord = "development.briefing.record";

    /// <summary>Оціночні сесії: ведення в області оцінюваного (зріз 4); моделі компетенцій — лише область «все».</summary>
    public const string AssessmentManage = "development.assessment.manage";

    /// <summary>Результати завершених оцінювань працівників області без коментарів і переліку оцінювачів (зріз 4).</summary>
    public const string AssessmentRead = "development.assessment.read";
}

public static class AssignmentKinds
{
    public const string Mandatory = "mandatory";
    public const string Recommended = "recommended";
}

// ---- Події (лише id і коди: без назв курсів, ПІБ, оцінок) ----

[IntegrationEvent("development.assigned")]
public sealed record LearningAssigned(Guid AssignmentId, string Kind) : IIntegrationEvent;

[IntegrationEvent("development.due-soon")]
public sealed record LearningDueSoon(Guid AssignmentId) : IIntegrationEvent;

[IntegrationEvent("development.overdue")]
public sealed record LearningOverdue(Guid AssignmentId) : IIntegrationEvent;

[IntegrationEvent("development.team-digest")]
public sealed record LearningTeamDigest(Guid UserId, string Week) : IIntegrationEvent;

[IntegrationEvent("development.request-received")]
public sealed record LearningRequestReceived(Guid LearningRequestId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Працівника записано на програму: один лист і одне повідомлення на запис замість <c>development.assigned</c> на кожен курс.</summary>
[IntegrationEvent("development.program-assigned")]
public sealed record LearningProgramAssigned(Guid ProgramEnrolmentId) : IIntegrationEvent;

/// <summary>ІПР активовано: працівнику — лист і повідомлення в застосунку.</summary>
[IntegrationEvent("development.idp-activated")]
public sealed record DevelopmentPlanActivated(Guid IdpId) : IIntegrationEvent;

/// <summary>Зміст активного ІПР змінився (потрібне повторне ознайомлення): лише повідомлення в застосунку, не частіше разу на день (<paramref name="Day"/> — день за Києвом).</summary>
[IntegrationEvent("development.idp-updated")]
public sealed record DevelopmentPlanUpdated(Guid IdpId, DateOnly Day) : IIntegrationEvent;

/// <summary>Наближається перегляд ІПР: власнику плану — лист і повідомлення (раз на дату перегляду).</summary>
[IntegrationEvent("development.idp-review-due")]
public sealed record DevelopmentPlanReviewDue(Guid IdpId, Guid UserId, DateOnly NextReviewOn) : IIntegrationEvent;

/// <summary>Ретенція видалила ІПР: Notifications видаляє повідомлення й листи про них.</summary>
[IntegrationEvent("development.plans-purged")]
public sealed record DevelopmentPlansPurged(IReadOnlyList<Guid> IdpIds) : IIntegrationEvent;

/// <summary>Користувача просять оцінити людей у сесії: одне повідомлення на сесію, без ПІБ.</summary>
[IntegrationEvent("development.assessment-requested")]
public sealed record AssessmentRequested(Guid SessionId, Guid UserId) : IIntegrationEvent;

/// <summary>Збір відповідей скоро завершиться, а користувач ще не відповів (раз на дату завершення).</summary>
[IntegrationEvent("development.assessment-due")]
public sealed record AssessmentDue(Guid SessionId, Guid UserId, DateOnly EndsOn) : IIntegrationEvent;

/// <summary>Результат оцінювання відкрито працівнику.</summary>
[IntegrationEvent("development.assessment-released")]
public sealed record AssessmentReleased(Guid SubjectId) : IIntegrationEvent;

/// <summary>Ретенція чи HR видалили оцінювання: Notifications видаляє повідомлення про них.</summary>
[IntegrationEvent("development.assessments-purged")]
public sealed record AssessmentsPurged(IReadOnlyList<Guid> SessionIds, IReadOnlyList<Guid> SubjectIds) : IIntegrationEvent;

/// <summary>Крок нагадування про захід (<c>d7</c>, <c>d1</c>, <c>h1</c>) учаснику або відповідальному. <paramref name="Version"/> — кількість перенесень на момент кроку.</summary>
[IntegrationEvent("development.event-reminder")]
public sealed record TrainingEventReminder(Guid EventId, Guid PersonId, string Step, int Version) : IIntegrationEvent
{
    /// <summary>Кроки, які йдуть і в месенджер (ADR-0040): за день і за годину.</summary>
    public static readonly IReadOnlyList<string> MessengerSteps = ["d1", "h1"];
}

/// <summary>Просять оцінити проведений захід (БВ-3): присутньому учаснику, один раз.</summary>
[IntegrationEvent("development.rating-requested")]
public sealed record TrainingRatingRequested(Guid EventId, Guid PersonId) : IIntegrationEvent;

/// <summary>Захід перенесено: учасникам і відповідальному — нові дата й час.</summary>
[IntegrationEvent("development.event-rescheduled")]
public sealed record TrainingEventRescheduled(Guid EventId, int Version) : IIntegrationEvent;

/// <summary>Захід скасовано: учасникам і відповідальному.</summary>
[IntegrationEvent("development.event-cancelled")]
public sealed record TrainingEventCancelled(Guid EventId, int Version) : IIntegrationEvent;

/// <summary>Місячний звіт обов'язкового навчання сформовано джобою. <paramref name="Month"/> — <c>yyyy-MM</c>; <paramref name="Corrected"/> — дані змінилися після попередньої версії.</summary>
[IntegrationEvent("development.monthly-report-ready")]
public sealed record TrainingMonthlyReportReady(string Month, int Version, bool Corrected) : IIntegrationEvent;

[IntegrationEvent("development.purged")]
public sealed record LearningPurged(IReadOnlyList<Guid> AssignmentIds) : IIntegrationEvent;

// ---- Порти для Notifications, кабінету й Worker ----

/// <summary>Дані листа працівнику: назва курсу, дедлайн, підрозділ і користувач-адресат. Без ПІБ.</summary>
public sealed record LearningNotice(Guid AssignmentId, Guid? UserId, string CourseTitle, DateOnly? DueOn, string Kind, string Status, string DepartmentName)
{
    /// <summary>Призначення ще активне (<c>assigned</c>, <c>in_progress</c>): лише тоді нагадування має сенс. Скасоване чи пройдене до доставки події — без листа.</summary>
    public bool IsActive => Status is "assigned" or "in_progress";

    /// <summary>Особа Org: адресат месенджера, коли облікового запису немає (ADR-0040).</summary>
    public Guid? PersonId { get; init; }
}

/// <summary>Кількості для листа керівнику: лише числа, без ПІБ.</summary>
public sealed record LearningTeamDigestInfo(int Overdue, int WithoutAccount, string DepartmentName);

/// <summary>Запит на навчання для повідомлення адміністратору: номер запиту HR і підрозділ (без ПІБ).</summary>
public sealed record LearningRequestNotice(Guid LearningRequestId, string Number, string DepartmentName);

/// <summary>
/// Дані листа про запис на програму: назва програми, дата старту, кількість курсів, найпізніший строк обов'язкових, підрозділ і користувач-адресат.
/// Без ПІБ і зв'язку з резервом.
/// </summary>
public sealed record LearningProgramNotice(Guid EnrolmentId, Guid? UserId, string ProgramTitle, DateOnly StartedOn, int Courses, DateOnly? DueOn, string Status, string DepartmentName)
{
    public bool IsActive => Status == "active";
}

/// <summary>
/// Дані повідомлень ІПР: період, наступний перегляд, підрозділ (id і назва), користувач-працівник і власник. Без назви плану (вільний текст — після рев'ю PR 3),
/// цілей, дій, ПІБ і зв'язку з резервом.
/// </summary>
public sealed record LearningPlanNotice(
    Guid IdpId, Guid? PersonUserId, Guid OwnerUserId, DateOnly PeriodFrom, DateOnly PeriodTo, DateOnly? NextReviewOn, string Status, Guid DepartmentId, string DepartmentName)
{
    public bool IsActive => Status == "active";
}

/// <summary>Запрошення оцінити: скільки анкет ще не заповнено і до якої дати. Без ПІБ і назви сесії.</summary>
public sealed record AssessmentInvitationNotice(Guid SessionId, int Pending, DateOnly EndsOn);

/// <summary>
/// Дані повідомлень про захід: вид навчання, час, місце, текст посилання, кількості. Без ПІБ, назви групи й причини скасування (вільний текст).
/// </summary>
public sealed record TrainingEventNotice(
    Guid EventId, string CourseTitle, DateTimeOffset StartsAt, string? Location, string? OnlineLinkText, string Status, int Version, int Participants, int WithoutAccount);

/// <summary>Адресати повідомлення про захід: облікові записи учасників і відповідального (відповідальний серед учасників не повторюється).</summary>
public sealed record TrainingEventAudience(TrainingEventNotice Event, IReadOnlyList<Guid> ParticipantUserIds, Guid? ResponsibleUserId);

/// <summary>Один адресат нагадування: учасник або відповідальний (<paramref name="Lead"/>); <paramref name="UserId"/> null — облікового запису немає.</summary>
public sealed record TrainingEventRecipient(TrainingEventNotice Event, Guid? UserId, bool Lead);

public interface ILearningNoticeDirectory
{
    /// <summary>Незаповнені анкети користувача в активній сесії; null — сесія не активна або анкет немає.</summary>
    Task<AssessmentInvitationNotice?> AssessmentInvitation(Guid sessionId, Guid userId, CancellationToken ct = default);

    /// <summary>Користувач, якому відкрито результат; null — результат не відкрито або облікового запису немає.</summary>
    Task<Guid?> AssessmentResultUser(Guid subjectId, CancellationToken ct = default);

    /// <summary>Захід з усіма адресатами для <c>development.event-rescheduled</c> і <c>development.event-cancelled</c>; null — заходу немає.</summary>
    Task<TrainingEventAudience?> TrainingAudience(Guid eventId, CancellationToken ct = default);

    /// <summary>Адресат нагадування; null — заходу немає або особа вже не учасник і не відповідальний.</summary>
    Task<TrainingEventRecipient?> TrainingRecipient(Guid eventId, Guid personId, CancellationToken ct = default);

    /// <summary>ІПР для листів <c>development.idp-*</c>; null — плану немає.</summary>
    Task<LearningPlanNotice?> Plan(Guid idpId, CancellationToken ct = default);

    /// <summary>Запис на програму для листа <c>development.program-assigned</c>; null — запису немає.</summary>
    Task<LearningProgramNotice?> Program(Guid enrolmentId, CancellationToken ct = default);

    Task<LearningNotice?> Get(Guid assignmentId, CancellationToken ct = default);

    /// <summary>Кількості прострочених обов'язкових в області користувача (<c>development.team.read</c>); null, якщо прострочених немає.</summary>
    Task<LearningTeamDigestInfo?> TeamDigest(Guid userId, CancellationToken ct = default);

    Task<LearningRequestNotice?> Request(Guid learningRequestId, CancellationToken ct = default);
}

/// <summary>Плитка «Навчання команди» для кабінету керівника (лише кількості).</summary>
public sealed record LearningTeamSummary(int Employees, int Assigned, int InProgress, int Completed, int Overdue, int MandatoryCompletionPercent);

public interface ILearningOverview
{
    Task<LearningTeamSummary> GetTeamSummary(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default);
}

/// <summary>Ключова посада для кабінету керівника: скільки наступників і наскільки готові. Без імен наступників і наставників.</summary>
public sealed record ReservePositionOverview(
    Guid KeyPositionId, string PositionName, Guid DepartmentId, string DepartmentName, int Successors, int ReadyNow, int InOneYear, int Later);

/// <summary><see cref="Items"/> — лише ключові посади, які поточний користувач і так бачить у резерві.</summary>
public sealed record ReserveOverview(int KeyPositions, int Covered, int ReadyNow, IReadOnlyList<ReservePositionOverview> Items);

/// <summary>
/// Наступники на ключові посади для кабінету. На відміну від решти портів читання, видимість перевіряє сам Development (правила резерву залежать від
/// особи: ніхто не бачить посаду, яку обіймає, і посаду, куди номінований сам). <c>null</c> — тогл або дозвіл резерву відсутній.
/// </summary>
public interface IReserveOverview
{
    /// <param name="departmentIds">Вибрані підрозділи кабінету: лише звужують область резерву користувача.</param>
    Task<ReserveOverview?> ForCurrentUser(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default);
}

/// <summary>Службові операції Development для Worker.</summary>
public interface IDevelopmentJobs
{
    /// <summary><c>development-daily</c>: звірка призначень з Org, кроки нагадувань.</summary>
    Task<int> RunDaily(CancellationToken ct = default);

    /// <summary><c>development-triggers</c> (07:00): прохід виявлення тригерів (ADR-0023). Повертає кількість записаних подій; замок зайнятий — 0.</summary>
    Task<int> RunTriggers(CancellationToken ct = default);

    /// <summary><c>development-sync</c>: запис на курси в LMS, довершення передачі запитів HR, застосування подій тригерів правилами.</summary>
    Task<int> RunSync(CancellationToken ct = default);

    /// <summary><c>development-lms-pull</c>: знімок каталогу й проходження через адаптер (заглушка, пізніше openLMS).</summary>
    Task<int> RunLmsPull(CancellationToken ct = default);

    /// <summary><c>development-weekly</c>: дайджест керівникам.</summary>
    Task<int> RunWeekly(CancellationToken ct = default);

    /// <summary><c>development-retention</c>: видалення старих даних.</summary>
    Task<int> RunRetention(CancellationToken ct = default);

    /// <summary><c>development-need</c> (ТЗ 8, PR 2): розрахунок річної потреби для запитів у черзі (<c>need_calc.status = running</c>). Повертає кількість оброблених розрахунків; тогл <c>development.events</c> вимкнено — 0.</summary>
    Task<int> RunNeed(CancellationToken ct = default);

    /// <summary><c>development-events</c> (ТЗ 8, PR 4): «заплановано» → «триває» в час початку й нагадування за 7 днів, 1 день, 1 годину. Тогл <c>development.events</c> вимкнено — 0.</summary>
    Task<int> RunEvents(CancellationToken ct = default);

    /// <summary>
    /// <c>development-monthly-report</c> (ТЗ 8, PR 6): 1-го числа звіт за попередній місяць (пропущений — наступної години), раз на день — виправлені версії
    /// місяців, дані яких змінилися. Тогл <c>development.events</c> вимкнено — 0.
    /// </summary>
    Task<int> RunMonthlyReport(CancellationToken ct = default);
}
