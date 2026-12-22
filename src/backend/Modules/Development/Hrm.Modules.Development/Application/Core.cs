using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.DataProtection;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>Налаштування Development (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class DevelopmentSettings
{
    public const string DefaultDueDays = "development.default-due-days";
    public const int DefaultDefaultDueDays = 30;
    public const string DueSoonDays = "development.due-soon-days";
    public const int DefaultDueSoonDays = 7;
    public const string BulkMax = "development.bulk-max";
    public const int DefaultBulkMax = 2000;
    public const string TeamRecommendMax = "development.team-recommend-max";
    public const int DefaultTeamRecommendMax = 50;
    public const string RequestDays = "development.request-days";
    public const int DefaultRequestDays = 5;
    public const string ArchiveMaxRows = "development.lms.archive-max-rows";
    public const int DefaultArchiveMaxRows = 20;
    public const string ArchiveMaxPercent = "development.lms.archive-max-percent";
    public const int DefaultArchiveMaxPercent = 10;
    public const string PushAlertAfter = "development.lms.push-alert-after";
    public const int DefaultPushAlertAfter = 5;
    public const string RetentionYearsAfterExit = "development.retention-years-after-exit";
    public const int DefaultRetentionYears = 3;
    public const string CancelledRetentionDays = "development.cancelled-retention-days";
    public const int DefaultCancelledRetentionDays = 365;
    public const string ExchangeRetentionDays = "development.exchange-retention-days";
    public const int DefaultExchangeRetentionDays = 365;
    public const string RequestRetentionDays = "development.request-retention-days";
    public const int DefaultRequestRetentionDays = 1095;
    public const string ArchivedCourseRetentionDays = "development.archived-course-retention-days";
    public const int DefaultArchivedCourseRetentionDays = 1095;

    // ---- Зріз 2, PR 1: правила й тригери ----
    public const string HireLookbackDays = "development.rules.hire-lookback-days";
    public const int DefaultHireLookbackDays = 60;
    public const string ConfirmAbove = "development.rules.confirm-above";
    public const int DefaultConfirmAbove = 50;
    public const string ManagerCategories = "development.rules.manager-categories";
    public const string TriggerRetentionDays = "development.rules.trigger-retention-days";
    public const int DefaultTriggerRetentionDays = 365;
    public const int MinTriggerRetentionDays = 30;
    public const int MaxTriggerRetentionDays = 3650;

    // ---- Зріз 2, PR 2: кадровий резерв ----
    public const string ReserveMaxSuccessors = "development.reserve.max-successors";
    public const int DefaultReserveMaxSuccessors = 5;
    public const string ReserveReviewMonths = "development.reserve.review-months";
    public const int DefaultReserveReviewMonths = 12;
    public const string ReserveReviewNoticeDays = "development.reserve.review-notice-days";
    public const int DefaultReserveReviewNoticeDays = 14;

    // ---- Зріз 2, PR 3: ІПР ----
    public const string IdpReviewMonths = "development.idp.review-months";
    public const int DefaultIdpReviewMonths = 3;
    public const string IdpReviewNoticeDays = "development.idp.review-notice-days";
    public const int DefaultIdpReviewNoticeDays = 7;
    public const string IdpMaxGoals = "development.idp.max-goals";
    public const int DefaultIdpMaxGoals = 10;
    public const string IdpMaxActionsPerGoal = "development.idp.max-actions-per-goal";
    public const int DefaultIdpMaxActionsPerGoal = 10;

    // ---- Зріз 4: оціночні сесії ----
    public const string AssessmentMinGroup = "development.assessment.min-group";
    public const int DefaultAssessmentMinGroup = Domain.AssessmentLimits.MinGroupFloor;
    public const string AssessmentRemindDays = "development.assessment.remind-days";
    public const int DefaultAssessmentRemindDays = 3;
    public const string AssessmentRetentionYears = "development.assessment.retention-years";
    public const int DefaultAssessmentRetentionYears = 3;

    // ---- Оцінка навчання (БВ-3) ----
    public const string RatingWindowDays = "development.rating.window-days";
    public const int DefaultRatingWindowDays = 30;
    public const string RatingReminderDays = "development.rating.reminder-days";
    public const int DefaultRatingReminderDays = 1;
    public const string RatingMinCount = "development.rating.min-count";
    public const int DefaultRatingMinCount = Domain.RatingRules.MinCountFloor;
    public const int RatingRetentionYears = 3;

    /// <summary>Закриті номінації з переглядами зберігаються 3 роки після закриття (припущення, Q-183).</summary>
    public const int ClosedNominationRetentionYears = 3;

    /// <summary>Ціле налаштування в межах: некоректне значення (поза межами) — значення за замовчуванням і попередження в журнал (ADR-0006).</summary>
    public static async Task<int> Bounded(ISettings settings, string key, int defaultValue, int min, int max, ILogger logger, CancellationToken ct)
    {
        var value = await settings.Get(key, defaultValue, ct);
        if (value >= min && value <= max) return value;
        logger.LogWarning("Налаштування {Key} поза межами {Min}…{Max}: взято значення за замовчуванням {Default}", key, min, max, defaultValue);
        return defaultValue;
    }
}

/// <summary>Календарні дні за Києвом.</summary>
public static class Kyiv
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOf(time.GetUtcNow());

    public static DateOnly DateOf(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);

    public static DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>ISO-тиждень за Києвом: <c>yyyy-Www</c> (ключ дедуплікації дайджесту).</summary>
    public static string Week(DateOnly day) =>
        $"{System.Globalization.ISOWeek.GetYear(day.ToDateTime(TimeOnly.MinValue))}-{System.Globalization.ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue)):00}";
}

/// <summary>Шифрування приміток (SDR-0001): контекст <c>develop.{таблиця}:{id}:note</c>. Шифр, перенесений в інший запис, не розшифровується.</summary>
internal sealed class LearningCrypto(IFieldProtector protector)
{
    public static string AssignmentContext(Guid id) => $"develop.assignment:{id}:note";
    public static string CompletionContext(Guid id) => $"develop.completion:{id}:note";

    public string ProtectAssignmentNote(Guid id, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), AssignmentContext(id));
    public string ProtectCompletionNote(Guid id, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), CompletionContext(id));
    public static string NominationContext(Guid id, string field) => $"develop.nomination:{id}:{field}";
    public static string NominationReviewContext(Guid id) => $"develop.nomination_review:{id}:comment";

    public string ProtectNomination(Guid id, string field, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), NominationContext(id, field));
    public string Nomination(Guid id, string field, string value) => string.IsNullOrEmpty(value) ? "" : protector.Unprotect(value, NominationContext(id, field));
    public string ProtectReviewComment(Guid id, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), NominationReviewContext(id));
    public string ReviewComment(Guid id, string value) => string.IsNullOrEmpty(value) ? "" : protector.Unprotect(value, NominationReviewContext(id));

    public static string RatingContext(Guid id) => $"develop.event_rating:{id}:comment";
    public string ProtectRating(Guid id, string? text) => string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), RatingContext(id));
    public string Rating(Guid id, string value) => string.IsNullOrEmpty(value) ? "" : protector.Unprotect(value, RatingContext(id));

    public static string IdpContext(string table, Guid id, string field) => $"develop.{table}:{id}:{field}";

    public string ProtectIdp(string table, Guid id, string field, string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), IdpContext(table, id, field));

    public string Idp(string table, Guid id, string field, string value) => string.IsNullOrEmpty(value) ? "" : protector.Unprotect(value, IdpContext(table, id, field));

    public static string AnswerContext(string table, Guid id) => $"develop.{table}:{id}:payload";

    public string ProtectAnswer(string table, Guid id, string json) => protector.Protect(json, AnswerContext(table, id));
    public string Answer(string table, Guid id, string value) => protector.Unprotect(value, AnswerContext(table, id));

    public static string ConclusionContext(Guid id) => $"develop.assessment_subject:{id}:conclusion";

    public string ProtectConclusion(Guid id, string text) => protector.Protect(text.Trim(), ConclusionContext(id));
    public string Conclusion(Guid id, string value) => string.IsNullOrEmpty(value) ? "" : protector.Unprotect(value, ConclusionContext(id));

    public string AssignmentNote(Assignment a) => string.IsNullOrEmpty(a.Note) ? "" : protector.Unprotect(a.Note, AssignmentContext(a.Id));
    public string CompletionNote(Completion c) => string.IsNullOrEmpty(c.Note) ? "" : protector.Unprotect(c.Note, CompletionContext(c.Id));
}

/// <summary>Області користувача й типові 404.</summary>
internal sealed class LearningAccess(IDataScope scope, ICurrentUser user, IEmployeeDirectory directory)
{
    public static NotFoundException AssignmentNotFound() => new("assignment_not_found", "Призначення не знайдено.");
    public static NotFoundException PersonNotFound() => new("person_not_found", "Працівника не знайдено.");
    public static NotFoundException CourseNotFound() => new("course_not_found", "Курс не знайдено.");
    public static NotFoundException RequestNotFound() => new("request_not_found", "Запит не знайдено.");
    public static NotFoundException ProgramNotFound() => new("program_not_found", "Програму не знайдено.");
    public static NotFoundException EnrolmentNotFound() => new("program_not_found", "Запис на програму не знайдено.");
    public static NotFoundException RuleNotFound() => new("rule_not_found", "Правило не знайдено.");
    public static NotFoundException RunNotFound() => new("trigger_run_not_found", "Прохід не знайдено.");
    public static NotFoundException DepartmentNotFound() => new("department_not_found", "Підрозділ не знайдено.");
    public static NotFoundException KeyPositionNotFound() => new("key_position_not_found", "Ключову посаду не знайдено.");
    public static NotFoundException NominationNotFound() => new("nomination_not_found", "Номінацію не знайдено.");
    public static NotFoundException IdpNotFound() => new("idp_not_found", "План розвитку не знайдено.");

    public static NotFoundException ModelNotFound() => new("model_not_found", "Модель компетенцій не знайдено.");
    public static NotFoundException SessionNotFound() => new("assessment_session_not_found", "Оціночну сесію не знайдено.");
    public static NotFoundException AssessmentNotFound() => new("assessment_not_found", "Оцінювання не знайдено.");

    public Guid Me => user.UserId ?? throw new ForbiddenException();
    public Guid? Employee => user.EmployeeId;

    /// <summary>
    /// Особи, якими є користувач (для правила «власний план не веде ніхто»): зв'язок з особою; без нього — особи Org з робочим email, що збігається
    /// з email токена, лише підтвердженим Keycloak (<c>email_verified</c>). Без обох ознак — порожньо (ризик Q-311).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> Selves(CancellationToken ct)
    {
        if (user.EmployeeId is { } me) return new HashSet<Guid> { me };
        if (user.VerifiedEmail is not { } email) return new HashSet<Guid>();
        return (await directory.FindPersonsByEmail([email.Trim().ToLowerInvariant()], ct)).Select(p => p.PersonId).ToHashSet();
    }
    public bool Has(string permission) => user.Has(permission);

    public Task<DepartmentScope> Manage(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.AssignmentManage, ct);
    public Task<DepartmentScope> Team(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.TeamRead, ct);
    public Task<DepartmentScope> AssignTeam(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.AssignTeam, ct);
    public Task<DepartmentScope> Requests(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.RequestHandle, ct);
    public Task<DepartmentScope> Completions(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.CompletionRecord, ct);
    public Task<DepartmentScope> Rules(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.RuleManage, ct);
    public Task<DepartmentScope> ReserveManage(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.ReserveManage, ct);
    public Task<DepartmentScope> ReserveRead(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.ReserveRead, ct);
    public Task<DepartmentScope> EventsManage(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.EventsManage, ct);
    public Task<DepartmentScope> EventsRead(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.EventsRead, ct);
    public Task<DepartmentScope> EventsFact(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.EventsFact, ct);
    public Task<DepartmentScope> EventsReport(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.EventsReport, ct);
    public Task<DepartmentScope> AssessmentManage(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.AssessmentManage, ct);
    public Task<DepartmentScope> AssessmentRead(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.AssessmentRead, ct);
    public Task<DepartmentScope> Idp(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.IdpManage, ct);

    /// <summary>Проходи виявлення й рішення щодо них — лише область «все» (як імпорт LMS): інакше 403.</summary>
    public async Task EnsureRulesAll(CancellationToken ct)
    {
        if (!(await Rules(ct)).Unrestricted) throw new ForbiddenException();
    }

    /// <summary>Імпорт LMS і вивантаження — лише область «все» (повний знімок каталогу): інакше 403.</summary>
    public Task<DepartmentScope> LmsScope(CancellationToken ct) => scope.DepartmentIds(DevelopmentPermissionCodes.LmsImport, ct);

    public async Task EnsureLmsAll(CancellationToken ct)
    {
        if (!(await LmsScope(ct)).Unrestricted) throw new ForbiddenException();
    }
}

internal static class ScopeFilter
{
    public static IQueryable<Assignment> InScope(this IQueryable<Assignment> q, DepartmentScope s)
    {
        if (s.Unrestricted) return q;
        var ids = s.DepartmentIds.ToList();
        return q.Where(a => ids.Contains(a.DepartmentId));
    }
}

/// <summary>Захищені курсори (як у кабінеті керівника): строк дії, непідробні.</summary>
internal sealed class CursorProtector(IDataProtectionProvider provider, ICurrentUser user)
{
    private ITimeLimitedDataProtector? _p;

    private ITimeLimitedDataProtector P => _p ??= provider.CreateProtector("develop.cursor", (user.UserId ?? Guid.Empty).ToString("N")).ToTimeLimitedDataProtector();

    public string Protect<T>(T value) => P.Protect(JsonSerializer.Serialize(value, JsonSerializerOptions.Web), TimeSpan.FromHours(2));

    public T? Unprotect<T>(string? cursor) where T : class
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try { return JsonSerializer.Deserialize<T>(P.Unprotect(cursor), JsonSerializerOptions.Web); }
        catch (Exception) { throw new AppException("invalid_cursor", "Курсор недійсний або застарів.", 400); }
    }
}

// ---- DTO (усі з префіксом Learning: імена OpenAPI унікальні) ----

public sealed record LearningCourseDto(
    Guid Id, string Source, bool FromLms, string? ExtRef, string Title, string? Provider, string Direction, string Format, decimal? Hours, string? Url, string? Description,
    int? DefaultDueDays, string Status, DateTimeOffset? ArchivedFromSourceAt, uint Version);

public sealed record LearningCoursePageDto(IReadOnlyList<LearningCourseDto> Items, string? NextCursor);

public sealed record LearningAssignmentDto(
    Guid Id, Guid CourseId, string CourseTitle, string Source, bool FromLms, string? CourseUrl, string Direction, string Format, decimal? Hours, string Kind,
    string AssignmentSource, string Status, string DisplayStatus, DateOnly AssignedOn, DateOnly? DueOn, DateOnly? CompletedOn, string? CompletionSource, string LmsEnrolStatus,
    bool HasAccount, uint Version);

public sealed record LearningCompletionDto(
    Guid Id, Guid CourseId, string CourseTitle, DateOnly CompletedOn, decimal? Hours, decimal? Score, string Source, bool LmsConfirmed);

public sealed record LearningMineDto(
    bool Linked, string? Name, string? Position, IReadOnlyList<LearningAssignmentDto> Mandatory, IReadOnlyList<LearningAssignmentDto> Recommended,
    IReadOnlyList<LearningCompletionDto> Completed, int OverdueCount, IReadOnlyList<MyLearningProgramDto> Programs,
    IReadOnlyList<LearningMyMandatoryDto> MandatoryTypes, LearningMyNextEventDto? NextEvent);

public sealed record LearningAdminRowDto(
    Guid Id, Guid PersonId, string PersonName, string? DepartmentName, Guid CourseId, string CourseTitle, string Kind, string Status, string DisplayStatus, DateOnly? DueOn,
    string LmsEnrolStatus, bool HasAccount, uint Version);

public sealed record LearningAdminPageDto(IReadOnlyList<LearningAdminRowDto> Items, string? NextCursor, int WithoutAccount);

public sealed record LearningTeamRowDto(Guid PersonId, string FullName, string? PositionName, int Assigned, int InProgress, int CompletedYear, int Overdue);

public sealed record LearningTeamPageDto(IReadOnlyList<LearningTeamRowDto> Items, string? NextCursor);

public sealed record LearningTeamSummaryDto(int Employees, int Assigned, int InProgress, int Completed, int Overdue, int InLearningPercent, int MandatoryCompletionPercent);

public sealed record LearningPersonDto(
    Guid PersonId, string FullName, string? DepartmentName, string? PositionName, IReadOnlyList<LearningAssignmentDto> Assignments, IReadOnlyList<LearningCompletionDto> Completions);

public sealed record LearningBulkPreviewDto(int WillReceive, int AlreadyHave, int Inactive, IReadOnlyList<string> Names);

public sealed record LearningBulkResultDto(Guid BatchId, int Created, int SkippedExisting, int SkippedInactive);

public sealed record LearningRequestDto(
    Guid Id, string HrRequestNumber, Guid HrRequestId, Guid DepartmentId, string DepartmentName, string ProgramTitle, string? Provider, string Format, DateOnly? DateFrom,
    DateOnly? DateTo, string Status, Guid? AssignmentId, DateOnly CreatedOn, DateOnly DueOn, bool Overdue, string? PersonName);

public sealed record LearningRequestPageDto(IReadOnlyList<LearningRequestDto> Items);

public sealed record LearningLmsStatusDto(
    string Adapter, bool PullCourses, bool PullCompletions, bool Enrol, bool SyncOn, int Pending, int Failed, int NoLearner, int UnenrolPending,
    IReadOnlyList<LearningExchangeDto> Recent);

/// <summary>Рядок журналу обмінів; <c>Status</c>: <c>done</c>, <c>dry_run</c> (пробний запуск, нічого не змінено), <c>refused</c> (чекає підтвердження архівування).</summary>
public sealed record LearningExchangeDto(
    Guid Id, string Adapter, string Source, string Kind, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, bool DryRun, int Created, int Updated, int Archived,
    int Restored, int Rejected, string Status);

public sealed record LearningExchangePageDto(IReadOnlyList<LearningExchangeDto> Items, string? NextCursor);

public sealed record LearningRowErrorDto(string Sheet, int Row, string Code);

/// <summary>Рядок «очікує запису в LMS» для вибору на екрані (без ключа учня).</summary>
public sealed record LearningPendingEnrolmentDto(
    Guid AssignmentId, Guid CourseId, string CourseTitle, string? CourseExtRef, Guid PersonId, string PersonName, string? DepartmentName, DateOnly? DueOn);

public sealed record LearningPendingEnrolmentPageDto(IReadOnlyList<LearningPendingEnrolmentDto> Items, string? NextCursor, int Total);

/// <summary>Посада в підрозділах області (для масового призначення за посадами): id, назва, кількість працівників.</summary>
public sealed record LearningPositionDto(Guid Id, string Name, int People);

public sealed record LearningImportReportDto(
    Guid ExchangeId, string Source, string Adapter, bool DryRun, int Created, int Updated, int Archived, int Restored, int Rejected, int Unchanged,
    bool ConfirmationRequired, IReadOnlyList<LearningRowErrorDto> Errors);

public sealed record LearningRecommendResultDto(int Created, int Skipped, IReadOnlyList<Guid> AssignmentIds);

// ---- Тіла запитів ----

public sealed record LearningCourseBody(
    string? Title, string? Provider, string? Direction, string? Format, decimal? Hours, string? Url, string? Description, int? DefaultDueDays, uint? Version);

public sealed record LearningAssignBody(Guid CourseId, Guid PersonId, string? Kind, DateOnly? DueOn, int? DueDays, string? Note);

public sealed record LearningBulkBody(Guid CourseId, IReadOnlyList<Guid>? DepartmentIds, IReadOnlyList<Guid>? PositionIds, string? Kind, DateOnly? DueOn, int? DueDays);

public sealed record LearningRecommendBody(Guid CourseId, IReadOnlyList<Guid>? PersonIds, DateOnly? DueOn);

public sealed record LearningCancelBody(uint? Version, string? Note);

public sealed record LearningCompleteBody(DateOnly CompletedOn, decimal? Hours, decimal? Score, string? Note, uint? Version);

public sealed record LearningCompletionBody(Guid CourseId, Guid PersonId, DateOnly CompletedOn, decimal? Hours, decimal? Score, string? Note);

public sealed record LearningDueBody(DateOnly? DueOn, uint? Version);

public sealed record LearningRequestAssignBody(Guid? CourseId, LearningCourseBody? NewCourse, DateOnly? DueOn);

/// <summary>«Внесено в LMS»: <c>ExchangeId</c> вивантаження (лише рядки файлу; <c>Ids</c> тоді звужує вибір) або явні <c>Ids</c> з <c>Kind</c> (<c>enrol</c>/<c>unenrol</c>).</summary>
public sealed record LearningMarkDoneBody(IReadOnlyList<Guid>? Ids, string? Kind, Guid? ExchangeId = null);
