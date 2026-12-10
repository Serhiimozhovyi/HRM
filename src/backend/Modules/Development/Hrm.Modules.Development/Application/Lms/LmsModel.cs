using System.Globalization;
using Hrm.Modules.Development.Domain;

namespace Hrm.Modules.Development.Application;

/// <summary>Коди помилок рядків файлу LMS. У звіті лише номер рядка й код: значень полів немає.</summary>
public static class LmsErrorCodes
{
    public const string CourseNotFound = "course_not_found";
    public const string LearnerNotMatched = "learner_not_matched";

    /// <summary>Ключ учня відповідає кільком особам Org, і серед них не одна з активними трудовими відносинами.</summary>
    public const string LearnerAmbiguous = "learner_ambiguous";
    public const string BadDate = "bad_date";
    public const string BadScore = "bad_score";
    public const string Duplicate = "duplicate";
    public const string BadDirection = "bad_direction";
    public const string MissingExtRef = "missing_ext_ref";
    public const string MissingTitle = "missing_title";
    public const string BadFormat = "bad_format";
    public const string BadHours = "bad_hours";
    public const string BadActive = "bad_active";
    public const string BadUrl = "bad_url";
    public const string MissingLearner = "missing_learner";
}

public sealed record LmsRowError(string Sheet, int Row, string Code);

public sealed record LmsCourseRow(int Row, string ExtRef, string Title, string Direction, string Format, bool DirectionGiven, decimal? Hours, string? Url, bool Active);

public sealed record LmsCompletionRow(int Row, string CourseExtRef, string Learner, DateOnly CompletedOn, decimal? Score, decimal? Hours);

/// <summary>
/// Розібраний файл: аркуш <c>courses</c> — повний знімок, <c>completions</c> — додаються. Null — аркуша немає. <paramref name="RejectedCourseRefs"/> — коди
/// курсів із рядків із помилкою: курс у знімку є, тому не архівується й не змінюється.
/// </summary>
public sealed record LmsBatch(
    IReadOnlyList<LmsCourseRow>? Courses, IReadOnlyList<LmsCompletionRow>? Completions, IReadOnlyList<LmsRowError> Errors, IReadOnlySet<string>? RejectedCourseRefs = null);

/// <summary>Чиста перевірка рядків файлу LMS (юніт-тести): повертає код помилки без значень.</summary>
public static class LmsRowValidator
{
    public const decimal MaxHours = 1000m;

    public static (LmsCourseRow? Row, string? Error) ParseCourse(int row, string extRef, string title, string direction, string format, string hours, string url, string active)
    {
        extRef = extRef.Trim();
        title = title.Trim();
        if (extRef.Length == 0 || extRef.Length > 200) return (null, LmsErrorCodes.MissingExtRef);
        if (title.Length == 0 || title.Length > 300) return (null, LmsErrorCodes.MissingTitle);
        var dir = direction.Trim().ToLowerInvariant();
        if (dir.Length > 0 && !CourseDirections.All.Contains(dir)) return (null, LmsErrorCodes.BadDirection);
        var fmt = format.Trim().ToLowerInvariant();
        if (fmt.Length == 0) fmt = CourseFormats.Online;
        if (!CourseFormats.All.Contains(fmt)) return (null, LmsErrorCodes.BadFormat);
        if (!TryHours(hours, out var h)) return (null, LmsErrorCodes.BadHours);
        url = url.Trim();
        if (url.Length > 0 && (url.Length > 500 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return (null, LmsErrorCodes.BadUrl);
        if (!TryYesNo(active, true, out var isActive)) return (null, LmsErrorCodes.BadActive);
        return (new LmsCourseRow(row, extRef, title, dir.Length == 0 ? CourseDirections.Other : dir, fmt, dir.Length > 0, h, url.Length == 0 ? null : url, isActive), null);
    }

    public static (LmsCompletionRow? Row, string? Error) ParseCompletion(int row, string courseExtRef, string learner, string completedOn, string score, string hours, DateOnly today)
    {
        courseExtRef = courseExtRef.Trim();
        learner = learner.Trim();
        if (courseExtRef.Length == 0) return (null, LmsErrorCodes.MissingExtRef);
        if (learner.Length == 0 || learner.Length > 320) return (null, LmsErrorCodes.MissingLearner);
        if (!TryDate(completedOn, out var date) || date is null || date > today) return (null, LmsErrorCodes.BadDate);
        decimal? s = null;
        if (score.Trim().Length > 0)
        {
            if (!decimal.TryParse(score.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var sv) || sv < 0 || sv > 100) return (null, LmsErrorCodes.BadScore);
            s = sv;
        }
        if (!TryHours(hours, out var h)) return (null, LmsErrorCodes.BadHours);
        return (new LmsCompletionRow(row, courseExtRef, learner, date.Value, s, h), null);
    }

    public static bool TryHours(string text, out decimal? hours)
    {
        hours = null;
        text = text.Trim();
        if (text.Length == 0) return true;
        if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v <= 0 || v > MaxHours) return false;
        hours = Math.Round(v, 2);
        return true;
    }

    public static bool TryYesNo(string text, bool whenEmpty, out bool value)
    {
        value = whenEmpty;
        switch (text.Trim().ToLowerInvariant())
        {
            case "": return true;
            case "так" or "yes" or "true" or "1": value = true; return true;
            case "ні" or "no" or "false" or "0": value = false; return true;
            default: return false;
        }
    }

    public static bool TryDate(string text, out DateOnly? date)
    {
        date = null;
        text = text.Trim();
        if (text.Length == 0) return false;
        string[] formats = ["yyyy-MM-dd", "dd.MM.yyyy"];
        if (!DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
        date = d;
        return true;
    }
}

public sealed record LmsCapabilities(bool PullCourses, bool PullCompletions, bool Enrol);

internal sealed record LmsCourse(string ExtRef, string Title, string? Direction, string Format, decimal? Hours, string? Url, bool Active);

internal sealed record LmsCoursePage(IReadOnlyList<LmsCourse> Items, string? NextCursor);

internal sealed record LmsCompletion(string CourseExtRef, string LearnerKey, DateOnly CompletedOn, decimal? Score, decimal? Hours);

internal sealed record LmsCompletionPage(IReadOnlyList<LmsCompletion> Items, string? NextCursor);

internal sealed record LmsEnrolment(Guid EnrolmentKey, string CourseExtRef, string LearnerKey, DateOnly? DueOn);

internal sealed record LmsEnrolResult(bool Ok, string? ErrorCode = null);

/// <summary>
/// Порт openLMS (ADR-0018). Реалізації — <c>internal</c>; змінюється лише адаптер і мапер. До LMS іде лише ключ учня й id курсу (без ПІБ,
/// підрозділу, дедлайну), відповідь LMS у журнал пишеться кодом помилки.
/// </summary>
internal interface ILmsGateway
{
    string Name { get; }

    LmsCapabilities Capabilities { get; }

    Task<LmsCoursePage> ListCourses(string? cursor, CancellationToken ct);

    Task<LmsCompletionPage> ListCompletions(DateTimeOffset since, string? cursor, CancellationToken ct);

    Task<LmsEnrolResult> Enrol(LmsEnrolment enrolment, CancellationToken ct);

    Task<LmsEnrolResult> Unenrol(LmsEnrolment enrolment, CancellationToken ct);
}

public static class LmsAdapters
{
    public const string Manual = "manual";
    public const string Stub = "stub";
    public const string Moodle = "moodle";

    public static readonly IReadOnlyList<string> StubEnvironments = ["Local", "CI", "Testing"];

    /// <summary>Середовища, де можна вмикати синхронізацію із заглушкою (Production — ні).</summary>
    public static readonly IReadOnlyList<string> SyncStubEnvironments = ["Local", "Testing"];

    public static string Adapter(IConfiguration configuration)
    {
        var v = (configuration["Development:Lms:Adapter"] ?? "").Trim().ToLowerInvariant();
        return v.Length == 0 ? Manual : v;
    }

    public static bool AllowStubFlag(IConfiguration configuration) =>
        string.Equals(configuration["Development:Lms:AllowStub"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    public static bool StubAllowed(string environment, bool allowStubFlag) =>
        allowStubFlag && StubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase);

    /// <summary>Код джерела курсів: <c>lms:&lt;код&gt;</c> (за замовчуванням <c>lms:openlms</c>).</summary>
    public static string Source(IConfiguration configuration)
    {
        var v = configuration["Development:Lms:Source"]?.Trim();
        return CourseSources.Lms(string.IsNullOrEmpty(v) ? "openlms" : v);
    }

    /// <summary>Джерело осіб Org для зіставлення за <c>ext_ref</c> (за замовчуванням <c>file:org</c>).</summary>
    public static string PersonSource(IConfiguration configuration)
    {
        var v = configuration["Development:Lms:PersonSource"]?.Trim();
        return string.IsNullOrEmpty(v) ? "file:org" : v;
    }

    /// <summary>Ключ учня: <c>idnumber</c> (ext_ref особи) або <c>email</c>.</summary>
    public static string UserMatch(IConfiguration configuration) =>
        string.Equals(configuration["Development:Lms:UserMatch"]?.Trim(), "email", StringComparison.OrdinalIgnoreCase) ? "email" : "idnumber";

    /// <summary>
    /// Перевірка конфігурації (хост не стартує з помилкою): заглушка лише в Local, CI, Testing і з <c>AllowStub=true</c>; <c>moodle</c> ще не реалізовано;
    /// невідомий адаптер — помилка.
    /// </summary>
    public static void Validate(string? adapter, string environment, bool allowStubFlag)
    {
        switch ((adapter ?? "").Trim().ToLowerInvariant())
        {
            case "" or Manual:
                break;
            case Stub:
                if (!StubAllowed(environment, allowStubFlag))
                    throw new InvalidOperationException(
                        $"Development:Lms:Adapter=stub дозволений лише в середовищах {string.Join(", ", StubEnvironments)} і з Development:Lms:AllowStub=true, а не в «{environment}»: вигадані дані не повинні потрапити в робоче середовище.");
                break;
            case Moodle:
                // Лише ім'я: адаптер не реалізовано (Q-99); хост стартує, але IFeatureGuard не дає ввімкнути синхронізацію.
                break;
            default:
                throw new InvalidOperationException($"Development:Lms:Adapter: невідомий адаптер «{adapter}» (manual, stub або moodle).");
        }
    }

    /// <summary>Чи можна вмикати <c>development.lms-sync</c> з таким адаптером (пояснення — код помилки або null).</summary>
    public static string? SyncBlockedReason(string adapter, string environment, bool allowStubFlag) => adapter switch
    {
        Manual => "lms_sync_manual",
        Moodle => "lms_sync_not_implemented",
        Stub => SyncStubEnvironments.Contains(environment, StringComparer.OrdinalIgnoreCase) && allowStubFlag ? null : "lms_sync_stub_forbidden",
        _ => "lms_sync_unknown_adapter"
    };
}
