using Hrm.Platform.Messaging;

namespace Hrm.Modules.Onboarding.Contracts;

/// <summary>Статуси справи новачка (<c>onboard.onboarding_case.status</c>).</summary>
public static class CaseStatuses
{
    public const string Preboarding = "preboarding";
    public const string Probation = "probation";
    public const string Extended = "extended";
    public const string Completed = "completed";
    public const string Terminated = "terminated";
    public const string Cancelled = "cancelled";

    public static readonly IReadOnlyList<string> Active = [Preboarding, Probation, Extended];
}

/// <summary>Хто виконує задачу: роль (ІТ, АГВ, кадровик), керівник справи, наставник чи новачок.</summary>
public static class AssigneeKinds
{
    public const string Role = "role";
    public const string Manager = "manager";
    public const string Mentor = "mentor";
    public const string Newcomer = "newcomer";

    /// <summary>Звільнений працівник (лише в справах звільнення).</summary>
    public const string Leaver = "leaver";

    /// <summary>Типи виконавців шаблонів і задач прийому.</summary>
    public static readonly IReadOnlyList<string> All = [Role, Manager, Mentor, Newcomer];

    /// <summary>Типи виконавців шаблонів і задач звільнення: наставника й новачка там немає.</summary>
    public static readonly IReadOnlyList<string> Exit = [Role, Manager, Leaver];
}

/// <summary>Процес шаблону: <c>checklist_template.process</c>.</summary>
public static class TemplateProcesses
{
    public const string Onboarding = "onboarding";
    public const string Offboarding = "offboarding";

    public static readonly IReadOnlyList<string> All = [Onboarding, Offboarding];
}

/// <summary>Статуси справи звільнення (<c>onboard.exit_case.status</c>).</summary>
public static class ExitStatuses
{
    public const string InProgress = "in_progress";
    public const string Separated = "separated";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    /// <summary>Справа ще веде обхідний лист: задачі виконуються й після останнього дня.</summary>
    public static readonly IReadOnlyList<string> Active = [InProgress, Separated];
}

/// <summary>Категорії звільнення (<c>exit_case.reason_category</c>): розріз «добровільна / недобровільна плинність».</summary>
public static class ExitReasonCategories
{
    public const string Voluntary = "voluntary";
    public const string Involuntary = "involuntary";
    public const string Mutual = "mutual";
    public const string FixedTermEnd = "fixed_term_end";
    public const string ProbationFailed = "probation_failed";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Voluntary, Involuntary, Mutual, FixedTermEnd, ProbationFailed, Other];
}

public static class OnboardingRoles
{
    /// <summary>Нова роль «АГВ» (адміністративно-господарський відділ): робоче місце, пропуск, спецодяг.</summary>
    public const string Facilities = "facilities";
}

public static class ProbationDecisions
{
    public const string Passed = "passed";
    public const string Extended = "extended";
    public const string TerminatedEarly = "terminated_early";
}

// ---- Події (лише id, коди й дати: без ПІБ, email, оцінок і коментарів) ----

[IntegrationEvent("onboarding.case-created")]
public sealed record OnboardingCaseCreated(Guid CaseId, Guid DepartmentId) : IIntegrationEvent;

[IntegrationEvent("onboarding.welcome-requested")]
public sealed record WelcomeRequested(Guid CaseId, int Version) : IIntegrationEvent;

[IntegrationEvent("onboarding.task-assigned")]
public sealed record OnboardingTaskAssigned(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly? DueDate)
    : IIntegrationEvent;

/// <summary>
/// Пункт чекає погодження. <see cref="ManagerUserId"/> = null — керівника не призначено: запит іде кадровикам підрозділу.
/// <see cref="Reminder"/> — повторне нагадування (наближається строк), окремий ключ дедуплікації.
/// </summary>
[IntegrationEvent("onboarding.task-approval-requested")]
public sealed record OnboardingTaskApprovalRequested(Guid TaskId, Guid CaseId, Guid DepartmentId, Guid? ManagerUserId, bool Reminder = false)
    : IIntegrationEvent;

[IntegrationEvent("onboarding.task-due-soon")]
public sealed record OnboardingTaskDueSoon(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly DueDate)
    : IIntegrationEvent;

/// <summary><see cref="Escalate"/> — прострочено понад поріг: повідомлення йде HRBP підрозділу.</summary>
[IntegrationEvent("onboarding.task-overdue")]
public sealed record OnboardingTaskOverdue(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly DueDate, bool Escalate)
    : IIntegrationEvent;

[IntegrationEvent("onboarding.newcomer-started")]
public sealed record NewcomerStarted(Guid CaseId, Guid? PersonId, Guid DepartmentId, DateOnly StartDate) : IIntegrationEvent;

[IntegrationEvent("onboarding.checkpoint-due")]
public sealed record OnboardingCheckpointDue(Guid CheckpointId, Guid CaseId, Guid DepartmentId, int Day) : IIntegrationEvent;

[IntegrationEvent("onboarding.checkpoint-missed")]
public sealed record OnboardingCheckpointMissed(Guid CheckpointId, Guid CaseId, Guid DepartmentId, int Day) : IIntegrationEvent;

/// <summary>Нагадування керівнику про рішення по ВТ (за 14 і 3 дні до кінця); за 3 дні — ще HRBP.</summary>
/// <summary>
/// Справу заведено з датою виходу в минулому: точки, строк яких минув ще до створення, позначено пропущеними без окремих
/// повідомлень HRBP; кадровикам — одне зведення (<see cref="Days"/> — дні пропущених точок).
/// </summary>
[IntegrationEvent("onboarding.checkpoints-backfilled")]
public sealed record OnboardingCheckpointsBackfilled(Guid CaseId, Guid DepartmentId, IReadOnlyList<int> Days) : IIntegrationEvent;

[IntegrationEvent("onboarding.probation-decision-due")]
public sealed record ProbationDecisionDue(Guid CaseId, Guid DepartmentId, int DaysLeft) : IIntegrationEvent;

/// <summary>
/// Скоро вихід новачка, а робоче місце ще не підготовлено: нагадування керівнику справи (без керівника — кадровикам підрозділу), один раз на
/// дату виходу (<see cref="StartDate"/> — у ключі дедуплікації).
/// </summary>
[IntegrationEvent("onboarding.workplace-due")]
public sealed record OnboardingWorkplaceDue(Guid CaseId, Guid DepartmentId, DateOnly StartDate) : IIntegrationEvent;

[IntegrationEvent("onboarding.probation-decided")]
public sealed record ProbationDecided(Guid CaseId, Guid DepartmentId, string Decision, DateOnly? NewEndDate) : IIntegrationEvent;

/// <summary>
/// Скасовану справу знеособлено (ретенція): Notifications видаляє листи й повідомлення в застосунку, що стосуються справи,
/// її задач і точок (ключі дедуплікації містять ці id). Лише id, без ПД.
/// </summary>
[IntegrationEvent("onboarding.case-purged")]
public sealed record OnboardingCasePurged(Guid CaseId, IReadOnlyList<Guid> TaskIds, IReadOnlyList<Guid> CheckpointIds) : IIntegrationEvent;

// ---- Порти для Notifications (Onboarding не посилається на Notifications) ----

/// <summary>
/// Контакти справи для сповіщень: ПІБ і email не йдуть у подіях (SDR-0001). <see cref="AutomationExcluded"/> — новачка виключено з автоматизації
/// (БВ-7): автоматичних нагадувань йому не надсилають, решті учасників — надсилають.
/// </summary>
public sealed record NewcomerContact(
    Guid CaseId, Guid DepartmentId, string FullName, string? PersonalEmail, string PositionName, string DepartmentName,
    Guid? NewcomerUserId, Guid? ManagerUserId, Guid? MentorUserId, bool AutomationExcluded)
{
    /// <summary>Особа Org, коли новачка вже зв'язано: адресат месенджера без облікового запису (ADR-0042).</summary>
    public Guid? PersonId { get; init; }
}

/// <summary>Назва й строк задачі для тексту повідомлення (без коментарів і вкладень).</summary>
public sealed record NewcomerTaskInfo(Guid TaskId, Guid CaseId, string Title, string Category, DateOnly? DueDate);

public interface INewcomerContactDirectory
{
    /// <summary>Без перевірки прав: викликає лише підписник подій (Notifications).</summary>
    Task<NewcomerContact?> Get(Guid caseId, CancellationToken ct = default);

    Task<NewcomerTaskInfo?> GetTask(Guid taskId, CancellationToken ct = default);
}

/// <summary>
/// Дані welcome-листа (шаблон <c>onboarding.welcome</c> рендерить Notifications). <see cref="Version"/> — остання надіслана
/// версія: подія з меншою версією застаріла; <see cref="CaseActive"/> = false — справу закрито, лист не потрібен.
/// </summary>
public sealed record WelcomeLetter(
    Guid CaseId, int Version, bool IsComplete, string NewcomerName, string? PersonalEmail, string PositionName, string DepartmentName,
    DateOnly? StartDate, string? StartTime, string? Address, string? MeetBy, string? ContactName, string? ContactEmail,
    IReadOnlyList<string> Bring, bool CaseActive = true);

public interface IWelcomeLetterSource
{
    /// <summary>Для обробника події (без користувача й області).</summary>
    Task<WelcomeLetter?> Get(Guid caseId, CancellationToken ct = default);

    /// <summary>Для перегляду кадровиком: лише справа в області <c>onboarding.case.write</c>, інакше null (404).</summary>
    Task<WelcomeLetter?> GetVisible(Guid caseId, CancellationToken ct = default);
}

/// <summary>Щоденні задачі Worker (джоби onboarding-daily, onboarding-reminders, onboarding-retention).</summary>
public interface IOnboardingJobs
{
    /// <summary>
    /// Справи з початком не пізніше сьогодні переходять у випробувальний термін; точки scheduled → due → missed;
    /// <c>person_id</c> для справ без нього. Повертає кількість змін.
    /// </summary>
    Task<int> RunDaily(CancellationToken ct = default);

    /// <summary>Нагадування й ескалації задач, нагадування про рішення по ВТ (по одному на поріг). Повертає кількість подій.</summary>
    Task<int> SendReminders(CancellationToken ct = default);

    /// <summary>Знеособлює скасовані справи старші за <c>onboarding.retention-days</c>, видаляє файли задач. Повертає кількість.</summary>
    Task<int> PurgeCancelled(CancellationToken ct = default);

    /// <summary>Видаляє звернення про намір звільнитися за строком (ADR-0041). Без перевірки тоглів: вимкнений модуль не скасовує строку зберігання.</summary>
    Task<int> PurgeLeaveIntents(CancellationToken ct = default);

    /// <summary>
    /// Звільнення (джоба <c>offboarding-daily</c>, 00:15 за Києвом): <c>in_progress</c> → <c>separated</c> наступного дня після останнього
    /// дня, вимкнення облікового запису HRM (тогл), перепризначення пунктів працівника на керівника, звірка з Org, нагадування
    /// «завтра останній день». Ідемпотентно. Повертає кількість змін.
    /// </summary>
    Task<int> RunOffboardingDaily(CancellationToken ct = default);
}

/// <summary>Шаблони листів Onboarding у Notifications (сідяться міграцією Notifications).</summary>
public static class OnboardingTemplateCodes
{
    public const string Welcome = "onboarding.welcome";
}

/// <summary>Маркер збірки для тестів меж модулів.</summary>
public static class AssemblyMarker;

/// <summary>Ключі тоглів Onboarding для споживачів Contracts (кабінет керівника не показує розділ вимкненого модуля).</summary>
public static class OnboardingFeatureKeys
{
    public const string Module = "onboarding";
    public const string Probation = "onboarding.probation";

    /// <summary>Процес звільнення (другий вид справи модуля).</summary>
    public const string Offboarding = "offboarding";
    public const string ExitInterview = "offboarding.exit-interview";
    public const string DeactivateAccount = "offboarding.deactivate-account";
    public const string OrgReconcile = "offboarding.org-reconcile";

    /// <summary>Конфіденційне звернення «маю намір звільнитися» до HRBP (ADR-0041).</summary>
    public const string LeaveIntent = "offboarding.leave-intent";
}

/// <summary>Дозволи звільнення для споживачів Contracts (кабінет керівника перетинає свою область з <c>offboarding.case.read</c>).</summary>
public static class OffboardingPermissionCodes
{
    public const string CaseRead = "offboarding.case.read";
}

// ---- Огляд для кабінету керівника (TDD «Кабінет керівника, зріз 1»): без відповідей анкет, оцінок і коментарів ----

/// <summary>
/// Новачок на адаптації (справа в статусі preboarding, probation чи extended). План: <see cref="TasksDone"/> з <see cref="TasksTotal"/>
/// (відкриті, на погодженні й виконані задачі); <see cref="TasksOverdue"/> — незавершені задачі після строку;
/// <see cref="NextCheckpointDay"/> / <see cref="NextCheckpointDue"/> — найближча точка (scheduled чи due), <see cref="MissedCheckpoints"/> —
/// пропущені точки; <see cref="DecisionDue"/> — до кінця ВТ лишилося не більше найбільшого порогу нагадування, а чинного остаточного
/// рішення немає (те саме визначення, що й у вхідній дії «Рішення по випробувальному терміну»).
/// Відповіді анкет, оцінки й коментарі видно лише в картці справи за правами Onboarding.
/// </summary>
public sealed record NewcomerOverview(
    Guid CaseId, string NewcomerName, string PositionName, Guid DepartmentId, string DepartmentName, string Status, DateOnly? StartDate,
    DateOnly? ProbationEndDate, Guid? MentorUserId, int TasksDone, int TasksTotal, int TasksOverdue, int? NextCheckpointDay,
    DateOnly? NextCheckpointDue, int MissedCheckpoints, bool DecisionDue)
{
    /// <summary>Особа Org (після виходу й синхронізації); за нею «Команда» позначає працівників на адаптації. Додано з <c>init</c> до TDD-запису.</summary>
    public Guid? PersonId { get; init; }
}

/// <summary>
/// Читання Onboarding для кабінету керівника. Без перевірки прав: викликач передає вже перевірені <c>departmentIds</c>
/// (перетин областей кабінету й <c>onboarding.case.read</c>); <paramref name="managerUserId"/> — лише справи цього керівника
/// (область <c>own</c>).
/// </summary>
public interface IOnboardingOverview
{
    Task<IReadOnlyList<NewcomerOverview>> ListActiveCases(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, CancellationToken ct = default);

    /// <summary>
    /// Лише id осіб Org, що зараз на адаптації (активні справи в підрозділах; <paramref name="managerUserId"/> — лише справи цього
    /// керівника), серед <paramref name="personIds"/>. Для позначки «на адаптації» в «Команді», без плану, задач і точок справ.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListAdaptationPersonIds(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, IReadOnlyCollection<Guid> personIds, CancellationToken ct = default);

    /// <summary>
    /// Справи звільнення в статусі <c>in_progress</c> з останнім робочим днем у <c>[from, to]</c>: лише факт і дата, без категорії, причин,
    /// рекомендацій і анкет. <paramref name="managerUserId"/> — лише справи цього керівника (область <c>own</c>).
    /// </summary>
    Task<IReadOnlyList<UpcomingExit>> ListUpcomingExits(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, DateOnly from, DateOnly to, CancellationToken ct = default);
}

/// <summary>
/// Справа звільнення для «Найближчих строків». ПІБ і назва підрозділу — знімок справи (як <see cref="NewcomerOverview.NewcomerName"/>);
/// <see cref="PersonId"/> порожній, якщо справу заведено без особи Org.
/// </summary>
public sealed record UpcomingExit(
    Guid CaseId, Guid? PersonId, string PositionName, Guid DepartmentId, DateOnly LastDay, string FullName, string DepartmentName);


// ---- Звільнення: події (лише id, коди й дати: без ПІБ, причин, рекомендацій і відповідей анкет) ----

[IntegrationEvent("offboarding.case-created")]
public sealed record OffboardingCaseCreated(Guid CaseId, Guid DepartmentId, DateOnly LastDay) : IIntegrationEvent;

[IntegrationEvent("offboarding.task-assigned")]
public sealed record OffboardingTaskAssigned(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly? DueDate)
    : IIntegrationEvent;

[IntegrationEvent("offboarding.task-approval-requested")]
public sealed record OffboardingTaskApprovalRequested(Guid TaskId, Guid CaseId, Guid DepartmentId, Guid? ManagerUserId, bool Reminder = false)
    : IIntegrationEvent;

[IntegrationEvent("offboarding.task-due-soon")]
public sealed record OffboardingTaskDueSoon(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly DueDate)
    : IIntegrationEvent;

[IntegrationEvent("offboarding.task-overdue")]
public sealed record OffboardingTaskOverdue(
    Guid TaskId, Guid CaseId, Guid DepartmentId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId, DateOnly DueDate, bool Escalate)
    : IIntegrationEvent;

/// <summary>Пункт HRBP «exit interview» відкрито: працівник отримує запрошення заповнити анкету.</summary>
[IntegrationEvent("offboarding.interview-invited")]
public sealed record OffboardingInterviewInvited(Guid CaseId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Завтра останній день: ІТ і АГВ підрозділу, яким призначено відкриті пункти, отримують нагадування.</summary>
[IntegrationEvent("offboarding.last-day-tomorrow")]
public sealed record OffboardingLastDayTomorrow(Guid CaseId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Один пункт ручного нагадування виконавцям: лише id й тип виконавця (без назв, ПІБ і причин).</summary>
public sealed record OffboardingReminderTarget(Guid TaskId, string AssigneeKind, string? AssigneeRole, Guid? AssigneeUserId);

/// <summary>
/// Кадровик натиснув «Нагадати виконавцям»: Notifications надсилає кожному виконавцю одне повідомлення зі своїми відкритими пунктами.
/// <paramref name="ReminderId"/> — ключ дедуплікації (повтор доставки події не дублює повідомлення).
/// </summary>
[IntegrationEvent("offboarding.assignees-reminded")]
public sealed record OffboardingAssigneesReminded(Guid CaseId, Guid DepartmentId, Guid ReminderId, IReadOnlyList<OffboardingReminderTarget> Targets)
    : IIntegrationEvent;

[IntegrationEvent("offboarding.separated")]
public sealed record OffboardingSeparated(Guid CaseId, Guid? PersonId, Guid DepartmentId, DateOnly LastDay, int OpenTasks) : IIntegrationEvent;

[IntegrationEvent("offboarding.case-closed")]
public sealed record OffboardingCaseClosed(Guid CaseId, Guid DepartmentId) : IIntegrationEvent;

[IntegrationEvent("offboarding.case-cancelled")]
public sealed record OffboardingCaseCancelled(Guid CaseId, Guid DepartmentId) : IIntegrationEvent;

/// <summary>Скасовану справу знеособлено (ретенція): Notifications видаляє її листи й повідомлення (ключі містять id справи й задач).</summary>
[IntegrationEvent("offboarding.case-purged")]
public sealed record OffboardingCasePurged(Guid CaseId, IReadOnlyList<Guid> TaskIds) : IIntegrationEvent;

/// <summary>Працівник повідомив про намір звільнитися (ADR-0041): лише id звернення. Адресатів дає <see cref="ILeaveIntentAudience"/> у момент обробки.</summary>
[IntegrationEvent("offboarding.intent-submitted")]
public sealed record LeaveIntentSubmitted(Guid IntentId) : IIntegrationEvent;

/// <summary>Хто має отримати сповіщення про звернення; порожньо, якщо його відкликано чи вже взято в роботу. Без імен, тексту й підрозділу.</summary>
public interface ILeaveIntentAudience
{
    Task<IReadOnlyList<Guid>> Readers(Guid intentId, CancellationToken ct = default);
}

// ---- Звільнення: порт для Notifications ----

/// <summary>Контакти справи звільнення для сповіщень: ПІБ не йде в подіях (SDR-0001); причин і відповідей тут немає.</summary>
public sealed record LeaverContact(
    Guid CaseId, Guid DepartmentId, string FullName, string PositionName, string DepartmentName, DateOnly LastDay, Guid? LeaverUserId,
    Guid? ManagerUserId);

/// <param name="FromTemplate">Пункт із шаблону обхідного листа; <c>false</c> — доданий кадровиком вручну (назва — вільний текст, у листи не йде).</param>
public sealed record LeaverTaskInfo(Guid TaskId, Guid CaseId, string Title, string Category, DateOnly? DueDate, bool FromTemplate = true);

/// <summary>Виконавець відкритого пункту: <see cref="Kind"/> — <c>role</c> (тоді <see cref="Role"/>), <c>manager</c> чи <c>leaver</c>.</summary>
public sealed record LeaverTaskAssignee(string Kind, string? Role, Guid? UserId);

public interface ILeaverContactDirectory
{
    /// <summary>Без перевірки прав: викликає лише підписник подій (Notifications).</summary>
    Task<LeaverContact?> Get(Guid caseId, CancellationToken ct = default);

    Task<LeaverTaskInfo?> GetTask(Guid taskId, CancellationToken ct = default);

    /// <summary>Серед <paramref name="taskIds"/> лише відкриті пункти справи (закриті чи скасовані після запиту нагадування пропускаються).</summary>
    Task<IReadOnlyList<LeaverTaskInfo>> OpenTasks(Guid caseId, IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default);

    /// <summary>Хто має відкриті пункти справи (роль чи користувач): «завтра останній день» отримують лише вони.</summary>
    Task<IReadOnlyList<LeaverTaskAssignee>> OpenAssignees(Guid caseId, CancellationToken ct = default);
}

/// <summary>
/// Звільнення для знімків HR-метрик (Reports, TDD «HR-метрики й ФОП»): справа звільнення (крім скасованих) з останнім днем у вікні. Категорія — розріз
/// «добровільна / недобровільна»; <see cref="ReasonCode"/> і <see cref="LegalBasis"/> чутливі: Reports зберігає код причини як <c>[Sensitive]</c> і показує
/// лише агрегати з порогом малих груп. Без ПІБ, коментарів і відповідей анкет.
/// </summary>
public sealed record SeparationFact(
    Guid? EmploymentId, Guid? PersonId, DateOnly LastDay, string? Category,
    [property: Hrm.Platform.Domain.Sensitive] string? ReasonCode, [property: Hrm.Platform.Domain.Sensitive] string? LegalBasis);

/// <summary>Факти звільнень Onboarding для Reports. Прав не перевіряє: викликач — джоба знімків.</summary>
public interface IExitFacts
{
    /// <summary>Справи звільнення (не скасовані) з останнім днем у [<paramref name="from"/>, <paramref name="to"/>].</summary>
    Task<IReadOnlyList<SeparationFact>> ListSeparations(DateOnly from, DateOnly to, CancellationToken ct = default);

    /// <summary>Код → назва причин звільнення, разом із неактивними: вони є в історії.</summary>
    Task<IReadOnlyDictionary<string, string>> ListReasonLabels(CancellationToken ct = default);
}
