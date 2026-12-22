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
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, TrainingEvents events, IEmployeeDirectory directory, IMetricFacts org, IAccessLog accessLog,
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
        if (e.ActualDate is { } was && !FactRules.Editable(was, today))
            throw new AppException("fact_locked", $"Факт можна було виправити до {FactRules.EditableUntil(was):dd.MM.yyyy}.", 409);
        Validate(e, b, today);
        db.Entry(e).Property<uint>("xmin").OriginalValue = b.Version;

        var attended = b.Attended.ToHashSet();
        var known = participants.ToDictionary(p => p.PersonId);
        if (attended.Any(p => !known.ContainsKey(p))) throw new AppException("not_participant", "Серед присутніх є людина, якої немає в заході: додайте її як незаплановану.");
        var extra = (b.Extra ?? []).ToHashSet();
        attended.UnionWith(extra.Where(known.ContainsKey));
        var now = time.GetUtcNow();
        var added = await Unplanned(e, extra.Where(p => !known.ContainsKey(p)).ToList(), allowed, now, ct);
        db.TrainingParticipants.AddRange(added);
        attended.UnionWith(added.Select(p => p.PersonId));
        if (attended.Count == 0) throw new AppException("attended_required", "Позначте хоча б одного присутнього. Якщо захід не відбувся — скасуйте його.");
        foreach (var p in participants)
        {
            // Незапланований, якого виправленням прибрали з присутніх, у заході не лишається.
            if (!p.Planned && !attended.Contains(p.PersonId)) db.TrainingParticipants.Remove(p);
            else p.Mark(attended.Contains(p.PersonId));
        }

        var hours = Math.Round(b.ActualDurationHours, 2);
        e.SetFact(b.ActualDate, hours, access.Me, now);
        db.Touch(e);
        await Completions(e, attended, hours, now, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Dto(e, db.Entry(e).Property<uint>("xmin").CurrentValue, [.. participants.Where(p => p.Planned || attended.Contains(p.PersonId)), .. added], ct);
    }

    /// <summary>Пошук незапланованого учасника: лише тому, хто може внести факт, і в межах тієї ж області, що й запис.</summary>
    public async Task<IReadOnlyList<LearningEventPersonHitDto>> SearchPeople(Guid id, string? q, CancellationToken ct)
    {
        var e = await db.TrainingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        var participants = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == id).ToListAsync(ct);
        var allowed = await Authorize(e, participants, ct);
        if (q is null || q.Trim().Length < 3 || !Editable(e)) return [];
        var hits = await directory.SearchInDepartments(q.Trim(), allowed?.ToList(), Kyiv.Today(time), 20, ct);
        return hits.Where(h => h.DepartmentId is not null).Select(h => new LearningEventPersonHitDto(h.PersonId, h.FullName, h.DepartmentName, h.PositionName)).ToList();
    }

    /// <summary>
    /// Хто може внести факт; повертає підрозділи, з яких можна додати незапланованих (null — будь-які). Невидимий захід — 404, видимий без права — 403.
    /// </summary>
    private async Task<IReadOnlySet<Guid>?> Authorize(TrainingEvent e, IReadOnlyCollection<TrainingParticipant> participants, CancellationToken ct)
    {
        if (e.ResponsibleUserId == access.Me || (access.Employee is { } person && e.ResponsiblePersonId == person))
            return e.EnterpriseId is { } enterprise ? (await org.ListDepartments(ct)).Where(d => d.EnterpriseId == enterprise).Select(d => d.Id).ToHashSet() : null;
        if (!access.Has(DevelopmentPermissionCodes.EventsRead) && !access.Has(DevelopmentPermissionCodes.EventsManage)) throw NotFound();
        if (!await events.InScope(e, await events.ReadScope(ct), ct)) throw NotFound();
        if (access.Has(DevelopmentPermissionCodes.EventsManage))
        {
            var manage = await access.EventsManage(ct);
            if (manage.Unrestricted) return null;
            if (e.EnterpriseId is not null && await events.InScope(e, manage, ct) && participants.All(p => manage.Allows(p.DepartmentId))) return manage.DepartmentIds.ToHashSet();
        }
        if (access.Has(DevelopmentPermissionCodes.EventsFact))
        {
            var fact = await access.EventsFact(ct);
            if (fact.Unrestricted) return null;
            // Захід без людей керівник не «проводить»: інакше він закрив би чужий захід, вписавши лише своїх.
            if (participants.Any(p => p.Planned) && participants.All(p => fact.Allows(p.DepartmentId))) return fact.DepartmentIds.ToHashSet();
        }
        throw new ForbiddenException("Факт цього заходу вносить відповідальний або адміністратор навчання: у ньому є люди поза вашою областю.");
    }

    private static void Validate(TrainingEvent e, LearningEventFactBody b, DateOnly today)
    {
        if (b.ActualDate > today) throw new AppException("date_in_future", "Фактична дата не може бути в майбутньому.");
        var earliest = Kyiv.DateOf(e.StartsAt).AddDays(-FactRules.MaxDaysBefore);
        if (b.ActualDate < earliest) throw new AppException("date_too_early", $"Фактична дата — не раніше {earliest:dd.MM.yyyy}: перевірте рік і місяць.");
        // Виправлення не переносить факт у місяць, який уже закрито; перший факт за давній захід внести можна.
        if (e.ActualDate is { } was && was != b.ActualDate && !FactRules.Editable(b.ActualDate, today))
            throw new AppException("fact_locked", $"Місяць {b.ActualDate:MM.yyyy} уже закрито для виправлень.", 409);
        if (b.ActualDurationHours <= 0 || b.ActualDurationHours > MaxDurationHours) throw new AppException("duration_invalid", "Тривалість — більше 0 і не більше 999 годин.");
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
    /// Проходження за фактом: зайві власні (людина не була або змінилася дата) вилучаються, їхні призначення знову активні; присутнім без проходження на цю дату
    /// додається нове. Проходження з іншого джерела на ту саму дату не дублюється. Підтверджене LMS лишається: це окремий доказ.
    /// </summary>
    private async Task Completions(TrainingEvent e, HashSet<Guid> attended, decimal hours, DateTimeOffset now, CancellationToken ct)
    {
        var on = e.ActualDate!.Value;
        var extRef = e.Id.ToString();
        var course = await db.Courses.AsNoTracking().FirstAsync(c => c.Id == e.CourseId, ct);
        var own = await db.Completions.Where(c => c.CourseId == e.CourseId && c.Source == CompletionSources.Event && c.ExtRef == extRef).ToListAsync(ct);
        var removed = own.Where(c => c.LmsConfirmedAt is null && (c.CompletedOn != on || !attended.Contains(c.PersonId))).ToList();
        db.Completions.RemoveRange(removed);
        foreach (var c in own.Except(removed).Where(c => c.Hours != hours && c.CompletedOn == on)) c.SetHours(hours);

        var touched = attended.Union(removed.Select(c => c.PersonId)).ToList();
        var removedIds = removed.Select(c => c.Id).ToHashSet();
        var valid = (await db.Completions.Where(c => c.CourseId == e.CourseId && touched.Contains(c.PersonId)).ToListAsync(ct)).Where(c => !removedIds.Contains(c.Id)).ToList();
        var have = valid.Where(c => c.CompletedOn == on).Select(c => c.PersonId).ToHashSet();
        foreach (var person in attended.Where(p => !have.Contains(p)))
        {
            var c = Completion.FromEvent(e.Id, e.CourseId, person, on, hours, access.Me, "");
            db.Completions.Add(c);
            valid.Add(c);
        }

        var assignments = await db.Assignments.Where(a => a.CourseId == e.CourseId && touched.Contains(a.PersonId)
                                                          && (a.Status == AssignmentStatuses.Assigned || a.Status == AssignmentStatuses.InProgress || a.CompletionId != null)).ToListAsync(ct);
        var active = assignments.Where(a => a.IsActive).Select(a => a.PersonId).ToHashSet();
        foreach (var a in assignments.Where(a => a.CompletionId is { } cid && removedIds.Contains(cid)))
        {
            a.Reopen(active.Contains(a.PersonId), course.IsLms, now);
            db.Touch(a);
        }
        var byPerson = valid.ToLookup(c => c.PersonId);
        foreach (var a in assignments.Where(a => a.IsActive))
        {
            var assignedOn = Kyiv.DateOf(a.AssignedAt);
            // Для знову відкритого призначення годиться будь-яке чинне проходження, для інших — лише цей факт.
            var closes = byPerson[a.PersonId].Where(c => AssignmentRules.CompletionCloses(assignedOn, c.CompletedOn) && (c.CompletedOn == on || removed.Any(r => r.PersonId == a.PersonId)))
                .OrderBy(c => c.CompletedOn).FirstOrDefault();
            if (closes is null) continue;
            a.Complete(closes.CompletedOn, closes.Source, closes.Id);
            db.Touch(a);
        }
    }

    private bool Editable(TrainingEvent e) => e.Status != TrainingEventStatuses.Cancelled && (e.ActualDate is not { } on || FactRules.Editable(on, Kyiv.Today(time)));

    private async Task<LearningEventFactDto> Dto(TrainingEvent e, uint version, IReadOnlyList<TrainingParticipant> participants, CancellationToken ct)
    {
        var ids = participants.Select(p => p.PersonId).ToList();
        var cards = await people.Cards(ids, ct);
        var items = participants.Select(p =>
            {
                cards.TryGetValue(p.PersonId, out var card);
                return new LearningEventFactPersonDto(p.PersonId, card?.FullName ?? "—", card?.DepartmentName, card?.PositionName, p.Planned, p.Attended);
            })
            .OrderBy(p => p.FullName, StringComparer.CurrentCulture).ThenBy(p => p.PersonId).ToList();
        if (ids.Count > 0) await accessLog.RecordMany("training_participant", ids, AccessActions.View, $"event={e.Id};count={ids.Count};fact", ct);
        return new LearningEventFactDto((await events.Dtos([(e, version)], ct))[0], Editable(e), e.ActualDate is { } on ? FactRules.EditableUntil(on) : null, items);
    }

    private static NotFoundException NotFound() => new("event_not_found", "Захід не знайдено.");
}

/// <summary><c>Attended</c> — присутні з наявних учасників; <c>Extra</c> — незаплановані, яких додають зараз. Повна заміна: кого немає в списках, той не був. <c>Version</c> — з GET.</summary>
public sealed record LearningEventFactBody(DateOnly ActualDate, decimal ActualDurationHours, IReadOnlyList<Guid> Attended, IReadOnlyList<Guid>? Extra, uint Version);

public sealed record LearningEventFactPersonDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, bool Planned, bool? Attended);

/// <summary><c>EditableUntil</c> — останній день виправлення; null — факту ще немає.</summary>
public sealed record LearningEventFactDto(LearningEventDto Event, bool Editable, DateOnly? EditableUntil, IReadOnlyList<LearningEventFactPersonDto> Participants);
