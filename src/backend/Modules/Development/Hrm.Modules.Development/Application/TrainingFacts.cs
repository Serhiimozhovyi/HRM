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
/// Зріз 3 (ТЗ 8), PR 5: факт проведення заходу (БВ-16). Вносить відповідальний (свій захід) або керівник чи адміністратор навчання, в області якого <b>всі</b>
/// учасники: форма показує людей поіменно, тож часткової області замало. Присутнім записується проходження (джерело <c>event</c>) і закриваються призначення;
/// виправлення тим самим запитом відкочує зайве. Строк виправлення — кінець місяця, наступного за фактичною датою (Q-295).
/// </summary>
internal sealed class TrainingFacts(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, TrainingEvents events, ProgramProgress progress, IMetricFacts org, IAccessLog accessLog,
    ISettings settings, TimeProvider time)
{
    public const string FactDueHours = "development.events.fact-due-hours";
    public const int DefaultFactDueHours = 24;
    private const decimal MaxDurationHours = 999m;

    public async Task<LearningEventFactDto> Get(Guid id, CancellationToken ct)
    {
        var row = await db.TrainingEvents.AsNoTracking().Where(e => e.Id == id).Select(e => new { Event = e, Version = EF.Property<uint>(e, "xmin") }).FirstOrDefaultAsync(ct) ?? throw NotFound();
        var participants = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == id).ToListAsync(ct);
        await Authorize(row.Event, participants, ct);
        return await Dto(row.Event, row.Version, participants, ct);
    }

    public async Task<LearningEventFactDto> Record(Guid id, LearningEventFactBody b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.training_event where id = {id} for update").AnyAsync(ct) is false) throw NotFound();
        var e = await db.TrainingEvents.FirstAsync(x => x.Id == id, ct);
        var participants = await db.TrainingParticipants.Where(p => p.EventId == id).ToListAsync(ct);
        var allowed = await Authorize(e, participants, ct);
        if (e.Status == TrainingEventStatuses.Cancelled) throw new AppException("event_closed", "Захід скасовано: факт внести не можна.", 409);
        var today = Kyiv.Today(time);
        if (!Editable(e)) throw Locked(e);
        Validate(e, b, today);
        db.Entry(e).Property<uint>("xmin").OriginalValue = b.Version;

        var attended = (b.Attended ?? []).ToHashSet();
        var known = participants.ToDictionary(p => p.PersonId);
        if (attended.Any(p => !known.ContainsKey(p))) throw new AppException("not_participant", "Серед присутніх є людина, якої немає в заході: додайте її як незаплановану.");
        var extra = (b.Extra ?? []).ToHashSet();
        attended.UnionWith(extra.Where(known.ContainsKey));
        var now = time.GetUtcNow();
        var added = await Unplanned(e, extra.Where(p => !known.ContainsKey(p)).ToList(), allowed, now, ct);
        db.TrainingParticipants.AddRange(added);
        attended.UnionWith(added.Select(p => p.PersonId));
        if (attended.Count == 0) throw new AppException("attended_required", "Позначте хоча б одного присутнього. Якщо захід не відбувся — вилучіть факт, якщо його внесено, і скасуйте захід.");
        foreach (var p in participants)
        {
            // Незапланований, якого виправленням прибрали з присутніх, у заході не лишається.
            if (!p.Planned && !attended.Contains(p.PersonId)) db.TrainingParticipants.Remove(p);
            else p.Mark(attended.Contains(p.PersonId));
        }

        var hours = Math.Round(b.ActualDurationHours, 2);
        await MonthlyReports.Changed(db, [Counted(e), b.ActualDate], time, ct);
        e.SetFact(b.ActualDate, hours, access.Me, now);
        db.Touch(e);
        await Apply(e, e.ActualDate, attended, hours, now, ct);
        await tx.CommitAsync(ct);
        return await Dto(e, db.Entry(e).Property<uint>("xmin").CurrentValue, [.. participants.Where(p => p.Planned || attended.Contains(p.PersonId)), .. added], ct);
    }

    /// <summary>Факт внесено помилково: захід знову чекає проведення, його проходження вилучаються, закриті ними призначення відкриваються.</summary>
    public async Task<LearningEventFactDto> Withdraw(Guid id, uint version, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.training_event where id = {id} for update").AnyAsync(ct) is false) throw NotFound();
        var e = await db.TrainingEvents.FirstAsync(x => x.Id == id, ct);
        var participants = await db.TrainingParticipants.Where(p => p.EventId == id).ToListAsync(ct);
        await Authorize(e, participants, ct);
        if (e.Status != TrainingEventStatuses.Done) throw new AppException("no_fact", "Факт цього заходу ще не внесено.", 409);
        if (!Editable(e)) throw Locked(e);
        db.Entry(e).Property<uint>("xmin").OriginalValue = version;
        var now = time.GetUtcNow();
        await MonthlyReports.Changed(db, [Counted(e), Kyiv.DateOf(e.StartsAt)], time, ct);
        e.WithdrawFact(now);
        db.Touch(e);
        db.TrainingParticipants.RemoveRange(participants.Where(p => !p.Planned));
        foreach (var p in participants.Where(p => p.Planned)) p.Mark(null);
        await Apply(e, null, [], 0, now, ct);
        await tx.CommitAsync(ct);
        return await Dto(e, db.Entry(e).Property<uint>("xmin").CurrentValue, participants.Where(p => p.Planned).ToList(), ct);
    }

    /// <summary>Пошук незапланованого учасника: лише тому, хто може внести факт, і в межах тієї ж області, що й запис.</summary>
    public async Task<IReadOnlyList<LearningEventPersonHitDto>> SearchPeople(Guid id, string? q, CancellationToken ct)
    {
        var e = await db.TrainingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        var participants = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == id).ToListAsync(ct);
        var allowed = await Authorize(e, participants, ct);
        return Editable(e) ? await people.Search(q, allowed, ct) : [];
    }

    /// <summary>
    /// Хто може внести факт; повертає підрозділи, з яких можна додати незапланованих (null — будь-які). Невидимий захід — 404, видимий без права — 403.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> Authorize(TrainingEvent e, IReadOnlyCollection<TrainingParticipant> participants, CancellationToken ct)
    {
        var rights = await events.FactRights(ct);
        if (rights.Responsible(e))
            return e.EnterpriseId is { } enterprise ? (await org.ListDepartments(ct)).Where(d => d.EnterpriseId == enterprise).Select(d => d.Id).ToHashSet() : null;
        if (!access.Has(DevelopmentPermissionCodes.EventsRead) && !access.Has(DevelopmentPermissionCodes.EventsManage)) throw NotFound();
        if (!await events.InScope(e, await events.ReadScope(ct), ct)) throw NotFound();
        var departments = participants.Select(p => p.DepartmentId).Distinct().ToList();
        if (rights.AsAdmin(e, departments)) return rights.Manage!.Unrestricted ? null : rights.Manage.DepartmentIds.ToHashSet();
        if (rights.AsManager(e, departments, participants.Count(p => p.Planned))) return rights.Fact!.Unrestricted ? null : rights.Fact.DepartmentIds.ToHashSet();
        throw new ForbiddenException("Факт цього заходу вносить відповідальний або адміністратор навчання: захід ще не почався або в ньому є люди поза вашою областю.");
    }

    private static void Validate(TrainingEvent e, LearningEventFactBody b, DateOnly today)
    {
        if (b.ActualDate > today) throw new AppException("date_in_future", "Фактична дата не може бути в майбутньому.");
        var earliest = Kyiv.DateOf(e.StartsAt).AddDays(-FactRules.MaxDaysBefore);
        if (b.ActualDate < earliest) throw new AppException("date_too_early", $"Фактична дата — не раніше {earliest:dd.MM.yyyy}: перевірте рік і місяць.");
        // Виправлення не переносить факт у місяць, який уже закрито; перший факт за давній захід внести можна.
        if (e.ActualDate is { } was && was != b.ActualDate && !FactRules.Editable(b.ActualDate, today))
            throw new AppException("fact_locked", $"Місяць {b.ActualDate:MM.yyyy} уже закрито для виправлень.", 409);
        if (Math.Round(b.ActualDurationHours, 2) <= 0 || b.ActualDurationHours > MaxDurationHours) throw new AppException("duration_invalid", "Тривалість — більше 0 і не більше 999 годин.");
    }

    private async Task<List<TrainingParticipant>> Unplanned(TrainingEvent e, List<Guid> persons, IReadOnlySet<Guid>? allowed, DateTimeOffset now, CancellationToken ct)
    {
        if (persons.Count == 0) return [];
        var max = await settings.Get(TrainingEvents.ParticipantsMax, TrainingEvents.DefaultParticipantsMax, ct);
        if (persons.Count > max) throw new AppException("too_many_people", $"За раз — не більше {max} учасників: поділіть вибір.");
        var placements = await people.Placements(persons, ct);
        if (persons.Any(p => placements.GetValueOrDefault(p)?.DepartmentId is not { } d || (allowed is not null && !allowed.Contains(d)))) throw LearningAccess.PersonNotFound();
        if (persons.Any(p => !placements[p].Active)) throw new AppException("person_inactive", "Серед доданих є людина без чинних трудових відносин.");
        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var (users, _) = await people.Reach(persons, ct);
        return persons.Select(p =>
        {
            var department = placements[p].DepartmentId!.Value;
            return TrainingParticipant.Unplanned(e.Id, p, department, enterpriseOf.GetValueOrDefault(department), users.TryGetValue(p, out var u) ? u : null, access.Me, now);
        }).ToList();
    }

    /// <summary>
    /// Проходження за фактом: зайві власні (людина не була, змінилася дата або факт вилучено) прибираються, їхні призначення знову активні; присутнім без проходження
    /// на цю дату додається нове. Проходження з іншого джерела на ту саму дату не дублюється. Лишаються підтверджене LMS і те, яке доводить інший захід того
    /// самого курсу й дня. <paramref name="on"/> null — факту немає.
    /// </summary>
    private async Task Apply(TrainingEvent e, DateOnly? on, HashSet<Guid> attended, decimal hours, DateTimeOffset now, CancellationToken ct)
    {
        var extRef = e.Id.ToString();
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == e.CourseId, ct);
        var own = await db.Completions.Where(c => c.CourseId == e.CourseId && c.Source == CompletionSources.Event && c.ExtRef == extRef).ToListAsync(ct);
        foreach (var c in own.Where(c => c.Hours != hours && c.CompletedOn == on && attended.Contains(c.PersonId))) c.SetHours(hours);
        var wrong = own.Where(c => c.LmsConfirmedAt is null && (c.CompletedOn != on || !attended.Contains(c.PersonId))).ToList();
        var removed = new List<Completion>();
        if (wrong.Count > 0)
        {
            var dates = wrong.Select(c => c.CompletedOn).Distinct().ToList();
            var wrongPeople = wrong.Select(c => c.PersonId).ToList();
            var elsewhere = await db.TrainingEvents.AsNoTracking()
                .Where(x => x.CourseId == e.CourseId && x.Id != e.Id && x.Status == TrainingEventStatuses.Done && x.ActualDate != null && dates.Contains(x.ActualDate.Value))
                .Join(db.TrainingParticipants.Where(p => p.Attended == true && wrongPeople.Contains(p.PersonId)), x => x.Id, p => p.EventId, (x, p) => new { x.Id, x.ActualDate, x.ActualDurationHours, p.PersonId })
                .ToListAsync(ct);
            foreach (var c in wrong)
            {
                if (elsewhere.FirstOrDefault(x => x.PersonId == c.PersonId && x.ActualDate == c.CompletedOn) is { } other) c.MoveToEvent(other.Id, other.ActualDurationHours);
                else removed.Add(c);
            }
        }
        db.Completions.RemoveRange(removed);

        var touched = attended.Union(removed.Select(c => c.PersonId)).ToList();
        var removedIds = removed.Select(c => c.Id).ToHashSet();
        var valid = (await db.Completions.Where(c => c.CourseId == e.CourseId && touched.Contains(c.PersonId)).ToListAsync(ct)).Where(c => !removedIds.Contains(c.Id)).ToList();
        var have = valid.Where(c => c.CompletedOn == on).Select(c => c.PersonId).ToHashSet();
        if (on is { } day)
            foreach (var person in attended.Where(p => !have.Contains(p)))
            {
                var c = Completion.FromEvent(e.Id, e.CourseId, person, day, hours, access.Me, "");
                db.Completions.Add(c);
                valid.Add(c);
            }

        var assignments = await db.Assignments.Where(a => a.CourseId == e.CourseId && touched.Contains(a.PersonId)
                                                          && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress || a.CompletionId != null)).ToListAsync(ct);
        var byPerson = valid.ToLookup(c => c.PersonId);
        var active = assignments.Where(a => a.IsActive).Select(a => a.PersonId).ToHashSet();
        foreach (var a in assignments.Where(a => a.CompletionId is { } cid && removedIds.Contains(cid)).OrderByDescending(a => a.AssignedAt))
        {
            db.Touch(a);
            a.Reopen(active.Contains(a.PersonId), course.IsLms, now);
            if (!a.IsActive) continue;
            // Чинне проходження з іншого дня чи джерела закриває його знову.
            if (Closing(a, byPerson[a.PersonId]) is { } c) a.Complete(c.CompletedOn, c.Source, c.Id);
            else active.Add(a.PersonId);
        }
        foreach (var a in assignments.Where(a => a.IsActive))
        {
            if (Closing(a, byPerson[a.PersonId].Where(c => c.CompletedOn == on)) is not { } c) continue;
            a.Complete(c.CompletedOn, c.Source, c.Id);
            db.Touch(a);
        }
        await db.SaveChangesAsync(ct);
        await ReopenPrograms(e.CourseId, removed.Select(c => c.PersonId).ToList(), ct);
    }

    private static Completion? Closing(Assignment a, IEnumerable<Completion> completions) =>
        completions.Where(c => AssignmentRules.CompletionCloses(Kyiv.DateOf(a.AssignedAt), c.CompletedOn)).MinBy(c => c.CompletedOn);

    /// <summary>Програму міг завершити саме вилучений факт: якщо обов'язкові курси вже не всі пройдено, запис знову активний (крім випадку, коли людину записано ще раз).</summary>
    private async Task ReopenPrograms(Guid courseId, List<Guid> persons, CancellationToken ct)
    {
        if (persons.Count == 0) return;
        var enrolments = await db.Enrolments.Where(x => persons.Contains(x.PersonId) && x.CourseIds.Contains(courseId) && x.Status != EnrolmentStatuses.Cancelled).ToListAsync(ct);
        var finished = enrolments.Where(x => x.Status == EnrolmentStatuses.Completed).OrderByDescending(x => x.StartedOn).ToList();
        if (finished.Count == 0) return;
        var done = await progress.Done(finished, ct);
        var active = enrolments.Where(x => x.IsActive).Select(x => (x.ProgramId, x.PersonId)).ToHashSet();
        foreach (var x in finished.Where(x => !x.AllDone(done[x.Id])))
        {
            if (!active.Add((x.ProgramId, x.PersonId))) continue;
            x.Reopen();
            db.Touch(x);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>День, за яким захід зараз потрапляє в місячний звіт.</summary>
    private static DateOnly Counted(TrainingEvent e) => e.ActualDate ?? Kyiv.DateOf(e.StartsAt);

    private bool Editable(TrainingEvent e) =>
        e.Status != TrainingEventStatuses.Cancelled && (e.ActualDate is not { } on || FactRules.Editable(on, Kyiv.Today(time), e.FactAt is { } at ? Kyiv.DateOf(at) : null));

    private static AppException Locked(TrainingEvent e) => new("fact_locked", $"Факт можна було виправити до {FactRules.EditableUntil(e.ActualDate!.Value):dd.MM.yyyy}.", 409);

    private async Task<LearningEventFactDto> Dto(TrainingEvent e, uint version, IReadOnlyList<TrainingParticipant> participants, CancellationToken ct)
    {
        var ids = participants.Select(p => p.PersonId).ToList();
        var cards = await people.Cards(ids, ct);
        // Підрозділ — знімок на час запису, той самий, за яким перевіряється область: куди людину перевели потім, форма не показує.
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name);
        var items = participants.Select(p =>
            {
                cards.TryGetValue(p.PersonId, out var card);
                return new LearningEventFactPersonDto(p.PersonId, card?.FullName ?? "—", departments.GetValueOrDefault(p.DepartmentId), card?.PositionName, p.Planned, p.Attended);
            })
            .OrderBy(p => p.FullName, StringComparer.CurrentCulture).ThenBy(p => p.PersonId).ToList();
        if (ids.Count > 0) await accessLog.RecordMany("training_participant", ids, AccessActions.View, $"event={e.Id};count={ids.Count};fact", ct);
        return new LearningEventFactDto((await events.Dtos([(e, version)], ct))[0], Editable(e), e.ActualDate is { } on ? FactRules.EditableUntil(on) : null, items);
    }

    private static NotFoundException NotFound() => new("event_not_found", "Захід не знайдено.");
}

/// <summary><c>Attended</c> — присутні з наявних учасників; <c>Extra</c> — незаплановані, яких додають зараз. Повна заміна: кого немає в списках, той не був. <c>Version</c> — з GET.</summary>
public sealed record LearningEventFactBody(DateOnly ActualDate, decimal ActualDurationHours, IReadOnlyList<Guid>? Attended, IReadOnlyList<Guid>? Extra, uint Version);

public sealed record LearningEventFactPersonDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, bool Planned, bool? Attended);

/// <summary><c>EditableUntil</c> — останній день виправлення; null — факту ще немає.</summary>
public sealed record LearningEventFactDto(LearningEventDto Event, bool Editable, DateOnly? EditableUntil, IReadOnlyList<LearningEventFactPersonDto> Participants);
