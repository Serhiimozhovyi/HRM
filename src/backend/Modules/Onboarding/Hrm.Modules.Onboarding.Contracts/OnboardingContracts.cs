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

    public static readonly IReadOnlyList<string> All = [Role, Manager, Mentor, Newcomer];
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

[IntegrationEvent("onboarding.probation-decided")]
public sealed record ProbationDecided(Guid CaseId, Guid DepartmentId, string Decision, DateOnly? NewEndDate) : IIntegrationEvent;

/// <summary>
/// Скасовану справу знеособлено (ретенція): Notifications видаляє листи й повідомлення в застосунку, що стосуються справи,
/// її задач і точок (ключі дедуплікації містять ці id). Лише id, без ПД.
/// </summary>
[IntegrationEvent("onboarding.case-purged")]
public sealed record OnboardingCasePurged(Guid CaseId, IReadOnlyList<Guid> TaskIds, IReadOnlyList<Guid> CheckpointIds) : IIntegrationEvent;

// ---- Порти для Notifications (Onboarding не посилається на Notifications) ----

/// <summary>Контакти справи для сповіщень: ПІБ і email не йдуть у подіях (SDR-0001).</summary>
public sealed record NewcomerContact(
    Guid CaseId, Guid DepartmentId, string FullName, string? PersonalEmail, string PositionName, string DepartmentName,
    Guid? NewcomerUserId, Guid? ManagerUserId, Guid? MentorUserId);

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
}
