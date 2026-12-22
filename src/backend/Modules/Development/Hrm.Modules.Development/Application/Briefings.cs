using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8), PR 5: місцеві інструктажі (БВ-18). Записує <c>development.briefing.record</c> у своєму підрозділі й піддереві: працівники поіменно, кількістю — лише
/// люди, яких немає в системі (Q-294). Інструктаж — окремий запис: проходження (<c>completion</c>) він не створює, тож у статистиці рахується один раз.
/// </summary>
internal sealed class Briefings(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, IEmploymentFacts facts, IMetricFacts org, IDataScope dataScope,
    IAccessLog accessLog, ISettings settings, CursorProtector cursors, TimeProvider time)
{
    private const int MaxRangeDays = 400;
    private const int DefaultRangeDays = 92;
    private const int MaxOutside = 500;

    private sealed record Cursor(DateOnly HeldOn, Guid Id);

    private Task<DepartmentScope> Scope(CancellationToken ct) => dataScope.DepartmentIds(DevelopmentPermissionCodes.BriefingRecord, ct);

    public async Task<LearningBriefingPageDto> List(DateOnly? from, DateOnly? to, Guid? departmentId, string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await Scope(ct);
        var end = to ?? Kyiv.Today(time);
        var start = from ?? end.AddDays(-DefaultRangeDays);
        if (end < start || end.DayNumber - start.DayNumber > MaxRangeDays) throw new AppException("range_invalid", $"Період — до {MaxRangeDays} днів, кінець не раніше початку.");
        var q = db.Briefings.AsNoTracking().Where(b => b.HeldOn >= start && b.HeldOn <= end);
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            q = q.Where(b => ids.Contains(b.DepartmentId));
        }
        if (departmentId is { } dep)
        {
            if (!scope.Allows(dep)) throw LearningAccess.DepartmentNotFound();
            q = q.Where(b => b.DepartmentId == dep);
        }
        var take = Math.Clamp(limit ?? 50, 1, 200);
        if (cursors.Unprotect<Cursor>(cursor) is { } cur) q = q.Where(b => b.HeldOn < cur.HeldOn || (b.HeldOn == cur.HeldOn && b.Id.CompareTo(cur.Id) < 0));
        var rows = await q.OrderByDescending(b => b.HeldOn).ThenByDescending(b => b.Id).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        return new LearningBriefingPageDto(await Dtos(page, ct), rows.Count > take ? cursors.Protect(new Cursor(page[^1].HeldOn, page[^1].Id)) : null);
    }

    public async Task<LearningBriefingDto> Create(LearningBriefingBody b, CancellationToken ct)
    {
        var scope = await Scope(ct);
        if (!scope.Allows(b.DepartmentId) || (await org.ListDepartments(ct)).All(d => d.Id != b.DepartmentId)) throw LearningAccess.DepartmentNotFound();
        Course? course = null;
        if (b.CourseId is { } courseId)
            course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == courseId && c.IsMandatory && c.Status == CourseStatuses.Active, ct) ?? throw LearningAccess.CourseNotFound();
        var topic = string.IsNullOrWhiteSpace(b.Topic) ? course?.Title : b.Topic.Trim();
        if (topic is null) throw new AppException("topic_required", "Вкажіть тему або оберіть вид навчання.");
        if (topic.Length > 300) throw new AppException("topic_too_long", "Тема — до 300 символів.");
        var today = Kyiv.Today(time);
        if (b.HeldOn > today) throw new AppException("date_in_future", "Дата інструктажу не може бути в майбутньому.");
        if (!FactRules.Editable(b.HeldOn, today)) throw new AppException("date_too_early", $"Місяць {b.HeldOn:MM.yyyy} уже закрито: записати можна поточний або попередній місяць.");
        var hours = Math.Round(b.DurationHours, 2);
        if (hours <= 0 || hours > 24) throw new AppException("duration_invalid", "Тривалість — більше 0 і не більше 24 годин.");
        if (b.OutsideCount is < 0 or > MaxOutside) throw new AppException("outside_count_invalid", $"Людей, яких немає в системі, — від 0 до {MaxOutside}.");
        var persons = (b.PersonIds ?? []).Distinct().ToList();
        if (persons.Count + b.OutsideCount == 0) throw new AppException("participants_required", "Позначте учасників інструктажу.");
        var max = await settings.Get(TrainingEvents.ParticipantsMax, TrainingEvents.DefaultParticipantsMax, ct);
        if (persons.Count > max) throw new AppException("too_many_people", $"За раз — не більше {max} учасників: поділіть вибір.");
        var placements = await people.Placements(persons, ct);
        if (persons.Any(p => placements.GetValueOrDefault(p)?.DepartmentId is not { } d || !scope.Allows(d))) throw LearningAccess.PersonNotFound();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Подвійне натискання: той самий інструктаж (підрозділ, день, тема, люди) не записується двічі, навіть паралельно.
        var key = $"development.briefing:{b.DepartmentId}:{b.HeldOn:yyyy-MM-dd}";
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
        var total = persons.Count + b.OutsideCount;
        var same = await db.Briefings.AsNoTracking().Where(x => x.DepartmentId == b.DepartmentId && x.HeldOn == b.HeldOn && x.Topic == topic && x.DurationHours == hours && x.ParticipantsCount == total)
            .Select(x => x.Id).ToListAsync(ct);
        foreach (var id in same)
        {
            var there = await db.BriefingParticipants.AsNoTracking().Where(p => p.BriefingId == id).Select(p => p.PersonId).ToListAsync(ct);
            if (there.Count == persons.Count && !there.Except(persons).Any()) throw new AppException("briefing_duplicate", "Такий інструктаж уже записано: той самий підрозділ, день, тема й учасники.", 409);
        }
        var briefing = Briefing.Create(b.DepartmentId, b.CourseId, topic, b.HeldOn, hours, total, access.Me);
        db.Briefings.Add(briefing);
        await MonthlyReports.Changed(db, [b.HeldOn], time, ct);
        db.BriefingParticipants.AddRange(persons.Select(p => new BriefingParticipant(briefing.Id, p)));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await Dtos([briefing], ct))[0];
    }

    public async Task Delete(Guid id, CancellationToken ct)
    {
        var b = await Find(id, ct);
        if (!FactRules.Editable(b.HeldOn, Kyiv.Today(time))) throw new AppException("briefing_locked", $"Запис можна було вилучити до {FactRules.EditableUntil(b.HeldOn):dd.MM.yyyy}.", 409);
        // Рядки учасників зникають каскадом і в журнал змін не пишуться: хто був у вилученому записі, лишається в журналі доступу.
        var persons = await db.BriefingParticipants.AsNoTracking().Where(p => p.BriefingId == id).Select(p => p.PersonId).ToListAsync(ct);
        if (persons.Count > 0) await accessLog.RecordMany("training_participant", persons, AccessActions.View, $"briefing={id};count={persons.Count};deleted", ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await MonthlyReports.Changed(db, [b.HeldOn], time, ct);
        db.Briefings.Remove(b);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Поіменно: підрозділ інструктажу в області, а людину показуємо, лише якщо вона теж в області (могла перейти).</summary>
    public async Task<LearningBriefingPeopleDto> People(Guid id, CancellationToken ct)
    {
        var b = await Find(id, ct);
        var scope = await Scope(ct);
        var ids = await db.BriefingParticipants.AsNoTracking().Where(p => p.BriefingId == id).Select(p => p.PersonId).ToListAsync(ct);
        var placements = await people.Placements(ids, ct);
        var visible = ids.Where(p => placements.GetValueOrDefault(p)?.DepartmentId is { } d && scope.Allows(d)).ToList();
        var items = await Hits(visible, ct);
        if (visible.Count > 0) await accessLog.RecordMany("training_participant", visible, AccessActions.View, $"briefing={id};count={visible.Count}", ct);
        return new LearningBriefingPeopleDto(items, ids.Count - visible.Count, Math.Max(0, b.ParticipantsCount - ids.Count));
    }

    public async Task<LearningBriefingOptionsDto> Options(CancellationToken ct)
    {
        var scope = await Scope(ct);
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(x => x.Id, x => x.Name);
        var departments = (await org.ListDepartments(ct)).Where(d => scope.Allows(d.Id)).OrderBy(d => d.Path, StringComparer.Ordinal)
            .Select(d => new LearningEventDepartmentDto(d.Id, d.ParentId, d.Name, Math.Max(0, d.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Length - 1), enterprises.GetValueOrDefault(d.EnterpriseId))).ToList();
        var courses = await db.Courses.AsNoTracking().Where(c => c.IsMandatory && c.Status == CourseStatuses.Active).OrderBy(c => c.Title).Take(500)
            .Select(c => new LearningBriefingCourseDto(c.Id, c.Title)).ToListAsync(ct);
        return new LearningBriefingOptionsDto(departments, courses);
    }

    public async Task<IReadOnlyList<LearningEventPersonHitDto>> Candidates(Guid? departmentId, string? q, CancellationToken ct)
    {
        var scope = await Scope(ct);
        if (departmentId is { } dep)
        {
            if (!scope.Allows(dep)) throw LearningAccess.DepartmentNotFound();
            var rows = await facts.ListActiveEmployments([dep], null, null, 200, ct);
            // Лише за основним місцем: сумісника записує його основний підрозділ, і область перевіряється за ним само.
            var placements = await people.Placements(rows.Select(r => r.PersonId), ct);
            return await Hits(placements.Values.Where(p => p.Active && p.DepartmentId == dep).Select(p => p.PersonId).ToList(), ct);
        }
        return await people.Search(q, scope.Unrestricted ? null : scope.DepartmentIds.ToHashSet(), ct);
    }

    private async Task<List<LearningEventPersonHitDto>> Hits(IReadOnlyCollection<Guid> persons, CancellationToken ct) =>
        (await people.Cards(persons, ct)).Values.OrderBy(c => c.FullName, StringComparer.CurrentCulture).ThenBy(c => c.PersonId)
        .Select(c => new LearningEventPersonHitDto(c.PersonId, c.FullName, c.DepartmentName, c.PositionName)).ToList();

    private async Task<Briefing> Find(Guid id, CancellationToken ct)
    {
        var b = await db.Briefings.FirstOrDefaultAsync(x => x.Id == id, ct);
        return b is not null && (await Scope(ct)).Allows(b.DepartmentId) ? b : throw new NotFoundException("briefing_not_found", "Інструктаж не знайдено.");
    }

    private async Task<List<LearningBriefingDto>> Dtos(IReadOnlyList<Briefing> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return [];
        var ids = rows.Select(r => r.Id).ToList();
        var named = await db.BriefingParticipants.AsNoTracking().Where(p => ids.Contains(p.BriefingId)).GroupBy(p => p.BriefingId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var courseIds = rows.Where(r => r.CourseId != null).Select(r => r.CourseId!.Value).Distinct().ToList();
        var titles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name);
        var today = Kyiv.Today(time);
        return rows.Select(r => new LearningBriefingDto(r.Id, r.DepartmentId, departments.GetValueOrDefault(r.DepartmentId, "—"), r.CourseId, r.CourseId is { } c ? titles.GetValueOrDefault(c) : null,
            r.Topic, r.HeldOn, r.DurationHours, r.ParticipantsCount, named.GetValueOrDefault(r.Id), Math.Max(0, r.ParticipantsCount - named.GetValueOrDefault(r.Id)),
            FactRules.Editable(r.HeldOn, today))).ToList();
    }
}

/// <summary><c>Topic</c> порожня — назва обраного виду. <c>PersonIds</c> — працівники поіменно; <c>OutsideCount</c> — лише люди, яких немає в системі (Q-294).</summary>
public sealed record LearningBriefingBody(Guid DepartmentId, Guid? CourseId, string? Topic, DateOnly HeldOn, decimal DurationHours, IReadOnlyList<Guid>? PersonIds, int OutsideCount);

/// <summary><c>ParticipantsCount</c> = <c>NamedCount</c> + <c>OutsideCount</c>; <c>Deletable</c> — строк виправлення ще не минув.</summary>
public sealed record LearningBriefingDto(
    Guid Id, Guid DepartmentId, string DepartmentName, Guid? CourseId, string? CourseTitle, string Topic, DateOnly HeldOn, decimal DurationHours,
    int ParticipantsCount, int NamedCount, int OutsideCount, bool Deletable);

public sealed record LearningBriefingPageDto(IReadOnlyList<LearningBriefingDto> Items, string? NextCursor);

/// <summary><c>HiddenCount</c> — записані поіменно, але зараз поза областю читача; <c>OutsideCount</c> — без ПІБ.</summary>
public sealed record LearningBriefingPeopleDto(IReadOnlyList<LearningEventPersonHitDto> Items, int HiddenCount, int OutsideCount);

public sealed record LearningBriefingCourseDto(Guid Id, string Title);

public sealed record LearningBriefingOptionsDto(IReadOnlyList<LearningEventDepartmentDto> Departments, IReadOnlyList<LearningBriefingCourseDto> Courses);
