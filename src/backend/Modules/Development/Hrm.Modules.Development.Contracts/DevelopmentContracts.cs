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

[IntegrationEvent("development.purged")]
public sealed record LearningPurged(IReadOnlyList<Guid> AssignmentIds) : IIntegrationEvent;

// ---- Порти для Notifications, кабінету й Worker ----

/// <summary>Дані листа працівнику: назва курсу, дедлайн, підрозділ і користувач-адресат. Без ПІБ.</summary>
public sealed record LearningNotice(Guid AssignmentId, Guid? UserId, string CourseTitle, DateOnly? DueOn, string Kind, string Status, string DepartmentName)
{
    /// <summary>Призначення ще активне (<c>assigned</c>, <c>in_progress</c>): лише тоді нагадування має сенс. Скасоване чи пройдене до доставки події — без листа.</summary>
    public bool IsActive => Status is "assigned" or "in_progress";
}

/// <summary>Кількості для листа керівнику: лише числа, без ПІБ.</summary>
public sealed record LearningTeamDigestInfo(int Overdue, int WithoutAccount, string DepartmentName);

/// <summary>Запит на навчання для повідомлення адміністратору: номер запиту HR і підрозділ (без ПІБ).</summary>
public sealed record LearningRequestNotice(Guid LearningRequestId, string Number, string DepartmentName);

public interface ILearningNoticeDirectory
{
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

/// <summary>Службові операції Development для Worker.</summary>
public interface IDevelopmentJobs
{
    /// <summary><c>development-daily</c>: звірка призначень з Org, кроки нагадувань.</summary>
    Task<int> RunDaily(CancellationToken ct = default);

    /// <summary><c>development-sync</c>: запис на курси в LMS, довершення передачі запитів HR.</summary>
    Task<int> RunSync(CancellationToken ct = default);

    /// <summary><c>development-lms-pull</c>: знімок каталогу й проходження через адаптер (заглушка, пізніше openLMS).</summary>
    Task<int> RunLmsPull(CancellationToken ct = default);

    /// <summary><c>development-weekly</c>: дайджест керівникам.</summary>
    Task<int> RunWeekly(CancellationToken ct = default);

    /// <summary><c>development-retention</c>: видалення старих даних.</summary>
    Task<int> RunRetention(CancellationToken ct = default);
}
