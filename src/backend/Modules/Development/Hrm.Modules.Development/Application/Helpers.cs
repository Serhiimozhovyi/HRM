using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Довідкові дані Org й Access для призначень: місце роботи, обліковий запис, ключ учня LMS, імена. Прав не перевіряє.</summary>
internal sealed class LearningPeople(IEmploymentFacts facts, IAccessDirectory access, IEmployeeDirectory directory, IConfiguration configuration, TimeProvider time)
{
    /// <summary>
    /// Місце роботи осіб: основне — за правилом <see cref="MainPlacement"/> (спершу <c>EmploymentType = main</c>), тим самим, що бачить детектор тригерів.
    /// Так призначення, запис на програму й нічна звірка не перескакують на пізніше сумісництво.
    /// </summary>
    public async Task<Dictionary<Guid, PersonPlacement>> Placements(IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, PersonPlacement>();
        var today = Kyiv.Today(time);
        foreach (var chunk in personIds.Distinct().Chunk(500))
            foreach (var p in await facts.GetMainPlacements(chunk, today, ct)) result[p.PersonId] = p;
        return result;
    }

    /// <summary>Обліковий запис за особою: один запит на сторінку (а не на кожну особу).</summary>
    public async Task<Dictionary<Guid, Guid>> Users(IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var chunk in personIds.Distinct().Chunk(1000))
            foreach (var (person, user) in await access.FindUsersByEmployees(chunk, ct)) result[person] = user;
        return result;
    }

    /// <summary>Особа за обліковим записом; без зв'язку з працівником рядка немає.</summary>
    public async Task<Dictionary<Guid, Guid>> Persons(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>();
        foreach (var chunk in userIds.Distinct().Chunk(1000))
            foreach (var (user, person) in await access.GetEmployeeIds(chunk, ct)) result[user] = person;
        return result;
    }

    /// <summary>Пошук за ПІБ в області за тим самим основним місцем, за яким людину потім записують: сумісника з чужого підрозділу в результаті немає.</summary>
    public async Task<IReadOnlyList<LearningEventPersonHitDto>> Search(string? q, IReadOnlyCollection<Guid>? departmentIds, CancellationToken ct)
    {
        if (q is null || q.Trim().Length < 3) return [];
        var hits = await directory.SearchInDepartments(q.Trim(), departmentIds, Kyiv.Today(time), 20, ct);
        var placements = await Placements(hits.Select(h => h.PersonId), ct);
        return hits.Where(h => placements.GetValueOrDefault(h.PersonId)?.DepartmentId is { } d && (departmentIds is null || departmentIds.Contains(d)))
            .Select(h => new LearningEventPersonHitDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName)).ToList();
    }

    /// <summary>
    /// Кого HRM може сповістити: <c>Users</c> — люди, що працюють і мають активний обліковий запис; <c>Dismissed</c> — без чинних відносин (їх не сповіщаємо й не
    /// просимо попередити). Решта — ті, кого попереджає відповідальний (Q-296). Одне правило для джоби, повідомлень і сторінки відповідального.
    /// </summary>
    public async Task<(Dictionary<Guid, Guid> Users, HashSet<Guid> Dismissed)> Reach(IReadOnlyCollection<Guid> personIds, CancellationToken ct)
    {
        var dismissed = (await Placements(personIds, ct)).Values.Where(p => !p.Active).Select(p => p.PersonId).ToHashSet();
        var users = new Dictionary<Guid, Guid>();
        foreach (var chunk in personIds.Where(p => !dismissed.Contains(p)).Distinct().Chunk(1000))
            foreach (var (person, user) in await access.FindActiveUsersByEmployees(chunk, ct)) users[person] = user;
        return (users, dismissed);
    }

    /// <summary>Ключ учня для LMS: <c>idnumber</c> (ext_ref особи з джерела LMS-зіставлення) або робочий email; відсутній — немає запису.</summary>
    public async Task<Dictionary<Guid, string>> LearnerKeys(IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var byEmail = LmsAdapters.UserMatch(configuration) == "email";
        var source = LmsAdapters.PersonSource(configuration);
        var result = new Dictionary<Guid, string>();
        foreach (var chunk in personIds.Distinct().Chunk(500))
            foreach (var c in await directory.GetContacts(chunk, ct))
            {
                var key = byEmail ? c.Email?.Trim().ToLowerInvariant() : c.Source == source ? c.ExtRef : null;
                if (!string.IsNullOrWhiteSpace(key)) result[c.PersonId] = key;
            }
        return result;
    }

    public async Task<Dictionary<Guid, EmployeeCard>> Cards(IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, EmployeeCard>();
        foreach (var chunk in personIds.Distinct().Chunk(500))
            foreach (var c in await directory.GetCards(chunk, ct)) result[c.PersonId] = c;
        return result;
    }
}

/// <summary>Створення призначень (одиничне, масове, команда, запит HR): одне місце для дедлайну, запису в LMS і кроку нагадування «призначено».</summary>
internal sealed class AssignmentFactory(
    DevelopmentDbContext db, LearningCrypto crypto, IFeatureToggles toggles, ISettings settings, IMessengerReach messenger, TimeProvider time)
{
    public sealed record Context(bool RemindersOn, int DefaultDueDays, DateOnly Today, DateTimeOffset Now, IReadOnlySet<Guid> Linked);

    public async Task<Context> Begin(CancellationToken ct) =>
        new(await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct), await settings.Get(DevelopmentSettings.DefaultDueDays, DevelopmentSettings.DefaultDefaultDueDays, ct),
            Kyiv.Today(time), time.GetUtcNow(), await messenger.LinkedPersons(null, ct));

    /// <summary>
    /// Додає призначення й крок «призначено» (без збереження). Подія <c>development.assigned</c> — лише з увімкненими нагадуваннями й обліковим записом або прив'язаним Telegram.
    /// Курс запису на програму (<paramref name="programEnrolmentId"/>): крок «призначено» зі статусом <c>program</c> без події — лист один на запис.
    /// </summary>
    public Assignment Add(Context cx, Course course, Guid personId, PersonPlacement placement, Guid? userId, bool hasLearnerKey, string kind, string source, string? sourceRef,
        Guid? by, DateOnly? dueOn, int? dueDays, string? note, Guid? programEnrolmentId = null)
    {
        var id = Guid.CreateVersion7();
        var due = AssignmentDeadlines.ResolveDue(kind, dueOn, dueDays, course.DefaultDueDays, cx.DefaultDueDays, cx.Today);
        var enrol = course.IsLms && kind == AssignmentKinds.Mandatory ? (hasLearnerKey ? EnrolStatuses.Pending : EnrolStatuses.NoLearner) : EnrolStatuses.NotNeeded;
        var a = Assignment.Create(id, course.Id, personId, placement.EmploymentId, placement.DepartmentId!.Value, userId, kind, source, sourceRef, by, cx.Now, due, enrol,
            crypto.ProtectAssignmentNote(id, note), programEnrolmentId);
        db.Assignments.Add(a);
        var status = programEnrolmentId is not null ? ReminderStatuses.Program
            : userId is null && !cx.Linked.Contains(personId) ? ReminderStatuses.SkippedNoUser : !cx.RemindersOn ? ReminderStatuses.SkippedToggle : ReminderStatuses.Sent;
        db.ReminderSteps.Add(new ReminderStep(id, ReminderSteps.Assigned, status, cx.Now));
        if (status == ReminderStatuses.Sent) a.RaiseAssigned();
        return a;
    }
}

internal static class CourseRules
{
    public static string? Validate(LearningCourseBody b, bool requireFormat = true)
    {
        var title = b.Title?.Trim() ?? "";
        if (title.Length == 0 || title.Length > 300) return "course_title_invalid";
        if (b.Provider is { Length: > 200 }) return "course_provider_invalid";
        if (b.Direction is not null && !CourseDirections.All.Contains(b.Direction)) return "course_direction_invalid";
        if ((b.Format is null && requireFormat) || (b.Format is not null && !CourseFormats.All.Contains(b.Format))) return "course_format_invalid";
        if (b.Hours is { } h && (h <= 0 || h > 1000)) return "course_hours_invalid";
        if (b.Url is { Length: > 0 } url && (url.Length > 500 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return "course_url_invalid";
        if (b.Description is { Length: > 2000 }) return "course_description_invalid";
        if (b.DefaultDueDays is { } d && (d < 1 || d > 365)) return "course_due_days_invalid";
        return null;
    }
}
