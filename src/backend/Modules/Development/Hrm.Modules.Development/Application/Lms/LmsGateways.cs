using System.Collections.Concurrent;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.Development.Application;

/// <summary>Ручний адаптер: нічого не тягне й не пише в LMS; каталог і проходження йдуть файлом, запис — вивантаженням і «Внесено в LMS».</summary>
internal sealed class ManualLmsGateway : ILmsGateway
{
    public string Name => LmsAdapters.Manual;
    public LmsCapabilities Capabilities => new(false, false, false);
    public Task<LmsCoursePage> ListCourses(string? cursor, CancellationToken ct) => Task.FromResult(new LmsCoursePage([], null));
    public Task<LmsCompletionPage> ListCompletions(DateTimeOffset since, string? cursor, CancellationToken ct) => Task.FromResult(new LmsCompletionPage([], null));
    public Task<LmsEnrolResult> Enrol(LmsEnrolment enrolment, CancellationToken ct) => Task.FromResult(new LmsEnrolResult(false, "not_supported"));
    public Task<LmsEnrolResult> Unenrol(LmsEnrolment enrolment, CancellationToken ct) => Task.FromResult(new LmsEnrolResult(false, "not_supported"));
}

/// <summary>Місце під майбутній адаптер Moodle (Q-99): лише ім'я, можливостей немає.</summary>
internal sealed class MoodleLmsGateway : ILmsGateway
{
    public string Name => LmsAdapters.Moodle;
    public LmsCapabilities Capabilities => new(false, false, false);
    public Task<LmsCoursePage> ListCourses(string? cursor, CancellationToken ct) => throw new NotSupportedException("Адаптер moodle ще не реалізовано.");
    public Task<LmsCompletionPage> ListCompletions(DateTimeOffset since, string? cursor, CancellationToken ct) => throw new NotSupportedException("Адаптер moodle ще не реалізовано.");
    public Task<LmsEnrolResult> Enrol(LmsEnrolment enrolment, CancellationToken ct) => throw new NotSupportedException("Адаптер moodle ще не реалізовано.");
    public Task<LmsEnrolResult> Unenrol(LmsEnrolment enrolment, CancellationToken ct) => throw new NotSupportedException("Адаптер moodle ще не реалізовано.");
}

/// <summary>Вигадані дані заглушки: 12 курсів і детерміновані проходження (FNV-1a від ключа учня) з абсолютними датами.</summary>
public static class StubLmsData
{
    public sealed record Course(string ExtRef, string Title, string Direction, string Format, decimal Hours);

    public static readonly IReadOnlyList<Course> Courses =
    [
        new("LMS-001", "Охорона праці: вступний (вигаданий)", CourseDirections.Safety, CourseFormats.Online, 2m),
        new("LMS-002", "Пожежна безпека (вигаданий)", CourseDirections.Safety, CourseFormats.Online, 1.5m),
        new("LMS-003", "Перша допомога (вигаданий)", CourseDirections.Safety, CourseFormats.Classroom, 4m),
        new("LMS-004", "Екологічна політика (вигаданий)", CourseDirections.Ecology, CourseFormats.Online, 1m),
        new("LMS-005", "Система якості: основи (вигаданий)", CourseDirections.Quality, CourseFormats.Online, 3m),
        new("LMS-006", "Ефективна комунікація (вигаданий)", CourseDirections.Soft, CourseFormats.Webinar, 2m),
        new("LMS-007", "Тайм-менеджмент (вигаданий)", CourseDirections.Soft, CourseFormats.Online, 2.5m),
        new("LMS-008", "Робота з електронними таблицями (вигаданий)", CourseDirections.Hard, CourseFormats.Online, 6m),
        new("LMS-009", "Основи аналітики даних (вигаданий)", CourseDirections.Hard, CourseFormats.Online, 8m),
        new("LMS-010", "Кібергігієна (вигаданий)", CourseDirections.Other, CourseFormats.Online, 1m),
        new("LMS-011", "Лідерство для нових керівників (вигаданий)", CourseDirections.Soft, CourseFormats.Classroom, 12m),
        new("LMS-012", "Протидія корупції (вигаданий)", CourseDirections.Other, CourseFormats.Online, 1m)
    ];

    public static uint Hash(string text)
    {
        var h = 2166136261u;
        foreach (var c in text) { h ^= c; h *= 16777619u; }
        return h;
    }

    /// <summary>Проходження ключа учня: приблизно кожен четвертий курс, дати від 2026-01-01 до 2026-11-30 (відсікаються датою «сьогодні»).</summary>
    public static IReadOnlyList<(string CourseExtRef, DateOnly CompletedOn, decimal Score, decimal Hours)> CompletionsOf(string learnerKey, DateOnly today)
    {
        var result = new List<(string, DateOnly, decimal, decimal)>();
        foreach (var course in Courses)
        {
            var h = Hash(learnerKey + "|" + course.ExtRef);
            if (h % 4 != 0) continue;
            var date = new DateOnly(2026, 1, 1).AddDays((int)(h / 4 % 334));
            if (date > today) continue;
            result.Add((course.ExtRef, date, 60 + h % 41, course.Hours));
        }
        return result;
    }
}

/// <summary>Заглушка LMS (лише Local, CI, Testing): «записує» без мережі; <c>Development:Lms:StubFailures</c> = <c>always</c> чи число перших невдалих спроб на ключ запису.</summary>
internal sealed class StubLmsGateway(IConfiguration configuration, IEmployeeDirectory people, TimeProvider time) : ILmsGateway
{
    private const int PageSize = 200;
    private static readonly ConcurrentDictionary<Guid, int> Attempts = new();

    public string Name => LmsAdapters.Stub;
    public LmsCapabilities Capabilities => new(true, true, true);

    public Task<LmsCoursePage> ListCourses(string? cursor, CancellationToken ct) =>
        Task.FromResult(new LmsCoursePage(StubLmsData.Courses.Select(c => new LmsCourse(c.ExtRef, c.Title, c.Direction, c.Format, c.Hours, $"https://lms.example.invalid/course/{c.ExtRef}", true)).ToList(), null));

    public async Task<LmsCompletionPage> ListCompletions(DateTimeOffset since, string? cursor, CancellationToken ct)
    {
        var source = LmsAdapters.PersonSource(configuration);
        var byEmail = LmsAdapters.UserMatch(configuration) == "email";
        Guid? after = Guid.TryParse(cursor, out var g) ? g : null;
        var page = await people.ListPersonRefs(source, after, PageSize, ct);
        var keys = new Dictionary<Guid, string>();
        if (byEmail)
            foreach (var c in await people.GetContacts(page.Select(p => p.PersonId).ToList(), ct))
                if (!string.IsNullOrWhiteSpace(c.Email)) keys[c.PersonId] = c.Email.Trim().ToLowerInvariant();
        var today = Kyiv.Today(time);
        var items = new List<LmsCompletion>();
        foreach (var p in page)
        {
            var key = byEmail ? keys.GetValueOrDefault(p.PersonId) : p.ExtRef;
            if (string.IsNullOrEmpty(key)) continue;
            foreach (var (course, date, score, hours) in StubLmsData.CompletionsOf(p.ExtRef, today))
                if (Kyiv.StartOf(date) >= since) items.Add(new LmsCompletion(course, key, date, score, hours));
        }
        return new LmsCompletionPage(items, page.Count < PageSize ? null : page[^1].PersonId.ToString());
    }

    public Task<LmsEnrolResult> Enrol(LmsEnrolment enrolment, CancellationToken ct) => Task.FromResult(Result(enrolment));

    public Task<LmsEnrolResult> Unenrol(LmsEnrolment enrolment, CancellationToken ct) => Task.FromResult(Result(enrolment));

    private LmsEnrolResult Result(LmsEnrolment e)
    {
        var setting = configuration["Development:Lms:StubFailures"]?.Trim();
        if (string.IsNullOrEmpty(setting)) return new LmsEnrolResult(true);
        if (setting.Equals("always", StringComparison.OrdinalIgnoreCase)) return new LmsEnrolResult(false, "stub_unavailable");
        if (int.TryParse(setting, out var n) && n > 0)
        {
            var attempt = Attempts.AddOrUpdate(e.EnrolmentKey, 1, (_, v) => v + 1);
            if (attempt <= n) return new LmsEnrolResult(false, "stub_unavailable");
        }
        return new LmsEnrolResult(true);
    }
}
