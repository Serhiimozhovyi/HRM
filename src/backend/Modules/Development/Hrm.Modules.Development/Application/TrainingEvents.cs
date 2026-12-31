using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8), PR 3: заходи (навчальні групи) й учасники. Створення й зміна — <c>development.events.manage</c>; читання, календар і наповнення —
/// <c>development.events.read</c>; запис учасників — <c>manage</c> в області або керівник (<c>development.events.fact</c>) — людей свого піддерева в межах
/// вільних місць (Q-293). PR 4: перенесення й скасування з повідомленнями. Поіменні списки — лише в області читача й з записом у журнал доступу. ПІБ у <c>develop</c> не зберігаються.
/// </summary>
internal sealed class TrainingEvents(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, IOrgDirectory orgDir, IMetricFacts org, IEmploymentFacts facts, IAccessLog accessLog,
    ISettings settings, CursorProtector cursors, TrainingEventWorker worker, TimeProvider time, ILogger<TrainingEvents> logger)
{
    public const string ParticipantsMax = "development.events.participants-max";
    public const int DefaultParticipantsMax = 500;
    private const decimal MaxDurationHours = 999m;
    private const int MaxRangeDays = 400;
    private const int MaxListItems = 500;

    private sealed record ParticipantsCursor(Guid PersonId);

    // ---- Читання ----

    /// <summary>Заходи в діапазоні дат (календар і список). Область вужча за «все» — заходи без підприємства або підприємств області.</summary>
    public async Task<LearningEventListDto> List(DateOnly? from, DateOnly? to, Guid? courseId, string? status, CancellationToken ct)
    {
        var scope = await ReadScope(ct);
        var today = Kyiv.Today(time);
        var start = from ?? today.AddDays(-31);
        var end = to ?? start.AddDays(120);
        if (end < start || end.DayNumber - start.DayNumber > MaxRangeDays)
            throw new AppException("range_invalid", $"Період — до {MaxRangeDays} днів, кінець не раніше початку.");
        var fromAt = Kyiv.StartOf(start);
        var toAt = Kyiv.StartOf(end.AddDays(1));
        var query = db.TrainingEvents.AsNoTracking().Where(e => e.StartsAt < toAt && e.EndsAt > fromAt);
        if (courseId is { } c) query = query.Where(e => e.CourseId == c);
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(e => e.Status == status);
        var enterprises = await VisibleEnterprises(scope, ct);
        if (enterprises is not null)
        {
            var ids = enterprises.ToList();
            query = query.Where(e => e.EnterpriseId == null || ids.Contains(e.EnterpriseId.Value));
        }
        var rows = await query.OrderBy(e => e.StartsAt).ThenBy(e => e.Id).Take(MaxListItems + 1)
            .Select(e => new { Event = e, Version = EF.Property<uint>(e, "xmin") }).ToListAsync(ct);
        var page = rows.Take(MaxListItems).ToList();
        var dtos = await Dtos(page.Select(r => (r.Event, r.Version)).ToList(), ct);
        return new LearningEventListDto(dtos, rows.Count > MaxListItems);
    }

    public async Task<LearningEventDto> Get(Guid id, CancellationToken ct)
    {
        var (e, version) = await Visible(id, await ReadScope(ct), ct);
        return (await Dtos([(e, version)], ct))[0];
    }

    // ---- Створення й зміна ----

    public async Task<LearningEventDto> Create(LearningEventBody body, CancellationToken ct)
    {
        var scope = await access.EventsManage(ct);
        var course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == body.CourseId, ct) ?? throw LearningAccess.CourseNotFound();
        if (course.Status != CourseStatuses.Active) throw new AppException("course_archived", "Захід можна створити лише для активного курсу.", 409);
        var fields = await Fields(body, course.DefaultDurationHours, scope, ct);
        var e = TrainingEvent.Create(course.Id, fields);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Захід можна завести й заднім числом: закритий місяць отримає нову версію звіту.
        await MonthlyReports.Changed(db, [Kyiv.DateOf(e.StartsAt)], time, ct);
        db.TrainingEvents.Add(e);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await Dtos([(e, db.Entry(e).Property<uint>("xmin").CurrentValue)], ct))[0];
    }

    public async Task<LearningEventDto> Update(Guid id, LearningEventBody body, CancellationToken ct)
    {
        var scope = await access.EventsManage(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Той самий замок, що й при записі учасників: паралельний запис не обійде перевірку місткості.
        if (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.training_event where id = {id} for update").AnyAsync(ct) is false) throw NotFound();
        var e = await db.TrainingEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        if (!await InScope(e, scope, ct)) throw NotFound();
        if (!e.Open) throw Closed(e);
        var count = await db.TrainingParticipants.CountAsync(p => p.EventId == id, ct);
        decimal? defaultDuration = null;
        if (body.CourseId != e.CourseId)
        {
            if (count > 0) throw new AppException("course_locked", "Курс заходу з учасниками змінити не можна: створіть новий захід.", 409);
            var course = await db.Courses.AsNoTracking().FirstOrDefaultAsync(c => c.Id == body.CourseId, ct) ?? throw LearningAccess.CourseNotFound();
            if (course.Status != CourseStatuses.Active) throw new AppException("course_archived", "Захід можна створити лише для активного курсу.", 409);
            defaultDuration = course.DefaultDurationHours;
            db.Entry(e).Property(nameof(TrainingEvent.CourseId)).CurrentValue = course.Id;
        }
        var fields = await Fields(body, defaultDuration, scope, ct);
        if (fields.Capacity < count)
            throw new AppException("capacity_below_participants", $"Учасників уже {count}: місць не може бути менше.", 422, new Dictionary<string, object?> { ["participants"] = count });
        // Люди вже знають дату (записані або отримали нагадування) — дату змінює лише перенесення, з повідомленням кожному.
        if ((fields.StartsAt != e.StartsAt || fields.EndsAt != e.EndsAt) && (count > 0 || await db.EventReminders.AnyAsync(r => r.EventId == id, ct)))
            throw new AppException("dates_locked", "Люди вже знають дату заходу: змініть її через «Перенести», щоб усі отримали повідомлення.", 409);
        if (body.Version is { } v) db.Entry(e).Property<uint>("xmin").OriginalValue = v;
        await MonthlyReports.Changed(db, [Kyiv.DateOf(e.StartsAt), Kyiv.DateOf(fields.StartsAt)], time, ct);
        e.Apply(fields);
        db.Touch(e);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await Dtos([(e, db.Entry(e).Property<uint>("xmin").CurrentValue)], ct))[0];
    }

    /// <summary>Перенесення запланованого заходу: нові дати в майбутньому, запис в історію, нова версія нагадувань і повідомлення учасникам та відповідальному.</summary>
    public async Task<LearningEventDto> Reschedule(Guid id, LearningEventRescheduleBody body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await LockManaged(id, body.Version, ct);
        if (!e.Open) throw Closed(e);
        ValidateDates(body.StartsAt, body.EndsAt);
        if (body.StartsAt <= time.GetUtcNow()) throw new AppException("reschedule_in_past", "Нова дата має бути в майбутньому.");
        if (body.StartsAt == e.StartsAt && body.EndsAt == e.EndsAt) throw new AppException("reschedule_same_dates", "Дата й час не змінилися.");
        var reason = Trim(body.Reason, 500, "reason_too_long", "Причина — до 500 символів.");
        // Тривалість у годинах: задана явно; інакше та сама, якщо захід не став довшим чи коротшим; інакше — з нових дат.
        var duration = body.DurationHours ?? (body.EndsAt - body.StartsAt == e.EndsAt - e.StartsAt ? e.DurationHours : (decimal)Math.Round((body.EndsAt - body.StartsAt).TotalHours, 2));
        ValidateDuration(duration);
        await MonthlyReports.Changed(db, [Kyiv.DateOf(e.StartsAt)], time, ct);
        db.TrainingEventReschedules.Add(e.Reschedule(body.StartsAt, body.EndsAt, Math.Round(duration, 2), reason, access.Me, time.GetUtcNow())!);
        await worker.Announce(e, EventReminderSteps.Rescheduled, EventReminderRules.Parse(await settings.Get(TrainingEventWorker.ReminderSteps, EventReminderRules.DefaultSteps, ct)), ct);
        db.Publish(new TrainingEventRescheduled(e.Id, e.RescheduleCount), time);
        return await SaveManaged(e, tx, ct);
    }

    /// <summary>Скасування запланованого заходу або того, що триває, з причиною; учасники й відповідальний отримують повідомлення (без причини).</summary>
    public async Task<LearningEventDto> Cancel(Guid id, LearningEventCancelBody body, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await LockManaged(id, body.Version, ct);
        if (!e.Active) throw Closed(e);
        var reason = Trim(body.Reason, 500, "reason_too_long", "Причина — до 500 символів.") ?? throw new AppException("reason_required", "Вкажіть причину скасування.");
        e.Cancel(reason);
        await worker.Announce(e, EventReminderSteps.Cancelled, [], ct);
        db.Publish(new TrainingEventCancelled(e.Id, e.RescheduleCount), time);
        await MonthlyReports.Changed(db, [Kyiv.DateOf(e.StartsAt)], time, ct);
        return await SaveManaged(e, tx, ct);
    }

    /// <summary>Історія перенесень, від останнього.</summary>
    public async Task<IReadOnlyList<LearningEventRescheduleDto>> Reschedules(Guid id, CancellationToken ct)
    {
        var (e, _) = await Visible(id, await ReadScope(ct), ct);
        return await db.TrainingEventReschedules.AsNoTracking().Where(r => r.EventId == e.Id).OrderByDescending(r => r.At).ThenByDescending(r => r.Id)
            .Select(r => new LearningEventRescheduleDto(r.OldStartsAt, r.OldEndsAt, r.NewStartsAt, r.NewEndsAt, r.Reason, r.At)).ToListAsync(ct);
    }

    /// <summary>Захід під замком рядка (<c>for update</c>, як запис учасників) в області <c>development.events.manage</c>; версія з GET — 409 на розбіжність.</summary>
    private async Task<TrainingEvent> LockManaged(Guid id, uint? version, CancellationToken ct)
    {
        var scope = await access.EventsManage(ct);
        if (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.training_event where id = {id} for update").AnyAsync(ct) is false) throw NotFound();
        var e = await db.TrainingEvents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        if (!await InScope(e, scope, ct)) throw NotFound();
        // Захід усієї компанії бачать усі, але сповістити всю компанію може лише той, хто міг би такий захід створити (див. enterprise_required).
        if (e.EnterpriseId is null && !scope.Unrestricted) throw new ForbiddenException("Це захід усієї компанії: перенести чи скасувати його може адміністратор з областю «вся компанія».");
        if (version is { } v) db.Entry(e).Property<uint>("xmin").OriginalValue = v;
        return e;
    }

    private async Task<LearningEventDto> SaveManaged(TrainingEvent e, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx, CancellationToken ct)
    {
        db.Touch(e);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await Dtos([(e, db.Entry(e).Property<uint>("xmin").CurrentValue)], ct))[0];
    }

    private static void ValidateDates(DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        if (endsAt <= startsAt) throw new AppException("dates_invalid", "Кінець заходу має бути пізніше початку.");
        if (endsAt - startsAt > TimeSpan.FromDays(31)) throw new AppException("dates_invalid", "Захід триває не довше 31 дня.");
    }

    private static void ValidateDuration(decimal duration)
    {
        if (duration <= 0 || duration > MaxDurationHours) throw new AppException("duration_invalid", "Тривалість — більше 0 і не більше 999 годин.");
    }

    private async Task<TrainingEventFields> Fields(LearningEventBody b, decimal? courseDuration, DepartmentScope scope, CancellationToken ct)
    {
        ValidateDates(b.StartsAt, b.EndsAt);
        var duration = b.DurationHours ?? courseDuration ?? (decimal)Math.Round((b.EndsAt - b.StartsAt).TotalHours, 2);
        ValidateDuration(duration);
        var max = await settings.Get(ParticipantsMax, DefaultParticipantsMax, ct);
        if (b.Capacity < 1 || b.Capacity > max) throw new AppException("capacity_invalid", $"Кількість місць — від 1 до {max}.");
        var title = Trim(b.Title, 300, "title_too_long", "Назва — до 300 символів.");
        var location = Trim(b.Location, 300, "location_too_long", "Місце — до 300 символів.");
        var link = Trim(b.OnlineLinkText, 500, "link_too_long", "Посилання — до 500 символів.");
        if (!(await people.Cards([b.ResponsiblePersonId], ct)).ContainsKey(b.ResponsiblePersonId))
            throw new AppException("responsible_not_found", "Відповідального не знайдено в оргструктурі.");
        var user = (await people.Reach([b.ResponsiblePersonId], ct)).Users.TryGetValue(b.ResponsiblePersonId, out var u) ? u : (Guid?)null;
        if (b.EnterpriseId is { } enterprise)
        {
            var all = await org.ListEnterprises(ct);
            if (all.All(x => x.Id != enterprise)) throw new AppException("enterprise_not_found", "Підприємство не знайдено.");
            if (await VisibleEnterprises(scope, ct) is { } allowed && !allowed.Contains(enterprise)) throw new AppException("enterprise_not_found", "Підприємство не знайдено.");
        }
        else if (!scope.Unrestricted)
            throw new AppException("enterprise_required", "Оберіть підприємство заходу: ваша область — не вся компанія.");
        return new TrainingEventFields(title, b.StartsAt, b.EndsAt, Math.Round(duration, 2), location, link, b.ResponsiblePersonId, user, b.Capacity, b.EnterpriseId);
    }

    private static string? Trim(string? value, int max, string code, string message)
    {
        var v = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        if (v is { Length: var l } && l > max) throw new AppException(code, message);
        return v;
    }

    // ---- Учасники ----

    /// <summary>Поіменний список учасників у межах області читача; кожен перегляд — у журнал доступу (без ПІБ).</summary>
    public async Task<LearningEventParticipantPageDto> Participants(Guid id, string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await ReadScope(ct);
        var (e, _) = await Visible(id, scope, ct);
        var take = Math.Clamp(limit ?? 100, 1, 200);
        var query = db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == e.Id);
        if (!scope.Unrestricted)
        {
            var ids = scope.DepartmentIds.ToList();
            query = query.Where(p => ids.Contains(p.DepartmentId));
        }
        if (cursors.Unprotect<ParticipantsCursor>(cursor) is { } cur) query = query.Where(p => p.PersonId.CompareTo(cur.PersonId) > 0);
        var rows = await query.OrderBy(p => p.PersonId).Take(take + 1).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = await people.Cards(page.Select(p => p.PersonId), ct);
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name);
        var enroll = await EnrollScope(ct);
        var me = access.Me;
        var items = page.Select(p =>
        {
            cards.TryGetValue(p.PersonId, out var card);
            var removable = e.Open && enroll is { } s && s.Allows(p.DepartmentId);
            return new LearningEventParticipantDto(p.PersonId, card?.FullName ?? "—", departments.GetValueOrDefault(p.DepartmentId), card?.PositionName, p.AddedAt,
                p.AddedByUserId == me, removable, p.Planned, p.Attended);
        }).ToList();
        if (items.Count > 0)
            await accessLog.RecordMany("training_participant", items.Select(i => i.PersonId).ToArray(), AccessActions.View, $"event={e.Id};count={items.Count}", ct);
        return new LearningEventParticipantPageDto(items, rows.Count > take ? cursors.Protect(new ParticipantsCursor(page[^1].PersonId)) : null);
    }

    /// <summary>
    /// Масовий запис: підрозділи з піддеревом (і посади як фільтр), окремі особи, потреба року. Усе або нічого: якщо нових більше за вільні місця — 409
    /// <c>capacity_exceeded</c> з кількістю вільних. Людина вже в заході пропускається (одна особа — один раз). Рядок заходу блокується на час запису.
    /// </summary>
    public async Task<LearningEventAddResultDto> AddParticipants(Guid id, LearningEventParticipantsBody b, CancellationToken ct)
    {
        var manage = access.Has(DevelopmentPermissionCodes.EventsManage);
        var scope = await EnrollScope(ct) ?? throw new ForbiddenException();
        var (e, _) = await Visible(id, await ReadScope(ct), ct);
        if (!e.Open) throw Closed(e);
        if (b.FromNeed is not null && !manage) throw new ForbiddenException("Записувати з потреби може лише адміністратор навчання.");
        if (b.DepartmentIds is not { Count: > 0 } && b.PersonIds is not { Count: > 0 } && b.FromNeed is null)
            throw new AppException("participants_required", "Оберіть підрозділи, людей або потребу.");
        var max = await settings.Get(ParticipantsMax, DefaultParticipantsMax, ct);

        var candidates = new HashSet<Guid>();
        if (b.DepartmentIds is { Count: > 0 })
        {
            var departments = new HashSet<Guid>();
            foreach (var d in b.DepartmentIds.Distinct())
            {
                if (!scope.Allows(d)) throw LearningAccess.DepartmentNotFound();
                foreach (var sub in await orgDir.GetSubtree(d, ct))
                    if (scope.Allows(sub)) departments.Add(sub);
            }
            Guid? after = null;
            while (true)
            {
                var page = await facts.ListActiveEmployments(departments.ToList(), b.PositionIds is { Count: > 0 } ? b.PositionIds : null, after, 500, ct);
                foreach (var x in page) candidates.Add(x.PersonId);
                if (candidates.Count > max * 4) throw TooMany(max);
                if (page.Count < 500) break;
                after = page[^1].EmploymentId;
            }
        }
        if (b.PersonIds is { Count: > 0 })
        {
            if (b.PersonIds.Count > max) throw TooMany(max);
            foreach (var p in b.PersonIds) candidates.Add(p);
        }
        if (b.FromNeed is { } need)
        {
            var calc = await db.NeedCalcs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == need.CalcId, ct) ?? throw new NotFoundException("need_calc_not_found", "Розрахунок потреби не знайдено.");
            if (calc.Status != NeedCalcStatuses.Done) throw new AppException("need_not_ready", "Розрахунок потреби ще не завершено.", 409);
            var q = db.NeedPeople.AsNoTracking().Where(p => p.CalcId == calc.Id && p.CourseId == e.CourseId);
            if (need.EnterpriseId is { } ent) q = q.Where(p => p.EnterpriseId == ent);
            if (!scope.Unrestricted)
            {
                var ids = scope.DepartmentIds.ToList();
                q = q.Where(p => ids.Contains(p.DepartmentId));
            }
            foreach (var p in await q.Select(p => p.PersonId).Distinct().OrderBy(x => x).Take(max * 4 + 1).ToListAsync(ct)) candidates.Add(p);
            if (candidates.Count > max * 4) throw TooMany(max);
        }

        // Основне чинне місце: поза областю — 404 для явно вказаних осіб, без чинних відносин — пропуск.
        var placements = await people.Placements(candidates, ct);
        var explicitIds = (b.PersonIds ?? []).ToHashSet();
        var eligible = new List<PersonPlacement>();
        var inactive = 0;
        foreach (var personId in candidates)
        {
            placements.TryGetValue(personId, out var pl);
            var inScope = pl?.DepartmentId is { } dep && scope.Allows(dep);
            if (!inScope)
            {
                if (explicitIds.Contains(personId)) throw LearningAccess.PersonNotFound();
                inactive++;
                continue;
            }
            if (!pl!.Active) { inactive++; continue; }
            eligible.Add(pl);
        }

        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var (users, _) = await people.Reach(eligible.Select(p => p.PersonId).ToList(), ct);
        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Блокування рядка заходу: паралельні записи не перевищать місткість.
        var locked = await LockOpen(e.Id, ct);
        var capacity = locked.Capacity;
        var existing = (await db.TrainingParticipants.Where(p => p.EventId == e.Id).Select(p => p.PersonId).ToListAsync(ct)).ToHashSet();
        var fresh = eligible.Where(p => !existing.Contains(p.PersonId)).ToList();
        var free = Math.Max(0, capacity - existing.Count);
        // BRD, БВ-11: перевищення місткості — попередження. Адміністратор навчання підтверджує його явно; керівник — лише в межах вільних місць (Q-293).
        if (fresh.Count > free && !(manage && b.AllowOver == true))
            throw new AppException("capacity_exceeded", $"Вільних місць {free}, а нових учасників {fresh.Count}. Зменште вибір або збільште кількість місць.", 409,
                new Dictionary<string, object?> { ["free"] = free, ["requested"] = fresh.Count });
        if (fresh.Count > 0) await MonthlyReports.Changed(db, [Kyiv.DateOf(locked.StartsAt)], time, ct);
        foreach (var p in fresh)
            db.TrainingParticipants.Add(new TrainingParticipant(e.Id, p.PersonId, p.DepartmentId!.Value, enterpriseOf.GetValueOrDefault(p.DepartmentId!.Value),
                users.TryGetValue(p.PersonId, out var u) ? u : null, access.Me, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Захід {EventId}: записано {Added}, уже були {Existing}", e.Id, fresh.Count, eligible.Count - fresh.Count);
        return new LearningEventAddResultDto(fresh.Count, eligible.Count - fresh.Count, inactive, Math.Max(0, free - fresh.Count));
    }

    public async Task RemoveParticipant(Guid id, Guid personId, CancellationToken ct)
    {
        var scope = await EnrollScope(ct) ?? throw new ForbiddenException();
        var (e, _) = await Visible(id, await ReadScope(ct), ct);
        if (!e.Open) throw Closed(e);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = await LockOpen(e.Id, ct);
        var p = await db.TrainingParticipants.FirstOrDefaultAsync(x => x.EventId == e.Id && x.PersonId == personId, ct);
        if (p is null || !scope.Allows(p.DepartmentId)) throw new NotFoundException("participant_not_found", "Учасника не знайдено.");
        await MonthlyReports.Changed(db, [Kyiv.DateOf(locked.StartsAt)], time, ct);
        db.TrainingParticipants.Remove(p);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Замок рядка заходу для зміни складу учасників: статус читається вже під замком, бо захід могли щойно скасувати або він почався.</summary>
    private async Task<TrainingEvent> LockOpen(Guid id, CancellationToken ct)
    {
        if (await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.training_event where id = {id} for update").AnyAsync(ct) is false) throw NotFound();
        var e = await db.TrainingEvents.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        return e.Open ? e : throw Closed(e);
    }

    /// <summary>Наповнення за підрозділами: підрозділи області з назвами, решта — одним числом «інші». Одна особа — один рядок (унікальний ключ).</summary>
    public async Task<LearningEventFillDto> Fill(Guid id, CancellationToken ct)
    {
        var scope = await ReadScope(ct);
        var (e, _) = await Visible(id, scope, ct);
        var groups = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == e.Id && p.Planned)
            .GroupBy(p => p.DepartmentId).Select(g => new { DepartmentId = g.Key, Count = g.Count() }).ToListAsync(ct);
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id);
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(x => x.Id, x => x.Name);
        var rows = groups.Where(g => scope.Allows(g.DepartmentId)).Select(g =>
        {
            departments.TryGetValue(g.DepartmentId, out var d);
            return new LearningEventFillRowDto(g.DepartmentId, d?.Name ?? "—", d is null ? null : enterprises.GetValueOrDefault(d.EnterpriseId), g.Count);
        }).OrderByDescending(r => r.Count).ThenBy(r => r.DepartmentName, StringComparer.CurrentCulture).ToList();
        var total = groups.Sum(g => g.Count);
        return new LearningEventFillDto(e.Id, e.Capacity, total, Math.Max(0, e.Capacity - total), rows, total - rows.Sum(r => r.Count));
    }

    /// <summary>Підрозділи для вибору піддерева при записі: лише область запису користувача (адміністратор — <c>manage</c>, керівник — своє піддерево).</summary>
    public async Task<IReadOnlyList<LearningEventDepartmentDto>> Departments(CancellationToken ct)
    {
        var scope = await EnrollScope(ct) ?? throw new ForbiddenException();
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(x => x.Id, x => x.Name);
        return (await org.ListDepartments(ct)).Where(d => scope.Allows(d.Id)).OrderBy(d => d.Path, StringComparer.Ordinal)
            .Select(d => new LearningEventDepartmentDto(d.Id, d.ParentId, d.Name, Math.Max(0, d.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Length - 1), enterprises.GetValueOrDefault(d.EnterpriseId))).ToList();
    }

    /// <summary>Пошук людей за ПІБ в області запису (від 3 символів): для відповідального й окремих учасників.</summary>
    public async Task<IReadOnlyList<LearningEventPersonHitDto>> SearchPeople(string? q, CancellationToken ct)
    {
        var scope = await EnrollScope(ct) ?? throw new ForbiddenException();
        return await people.Search(q, scope.Unrestricted ? null : scope.DepartmentIds.ToHashSet(), ct);
    }

    // ---- Допоміжне ----

    internal async Task<DepartmentScope> ReadScope(CancellationToken ct) =>
        access.Has(DevelopmentPermissionCodes.EventsManage) ? Union(await access.EventsRead(ct), await access.EventsManage(ct)) : await access.EventsRead(ct);

    /// <summary>Область запису учасників: адміністратор — <c>manage</c>; керівник — <c>fact</c> (своє піддерево, Q-293); інакше null.</summary>
    private async Task<DepartmentScope?> EnrollScope(CancellationToken ct)
    {
        if (access.Has(DevelopmentPermissionCodes.EventsManage)) return await access.EventsManage(ct);
        if (access.Has(DevelopmentPermissionCodes.EventsFact)) return await access.EventsFact(ct);
        return null;
    }

    private static DepartmentScope Union(DepartmentScope a, DepartmentScope b) =>
        a.Unrestricted || b.Unrestricted ? new DepartmentScope(true, new HashSet<Guid>(), false) : new DepartmentScope(false, a.DepartmentIds.Union(b.DepartmentIds).ToHashSet(), a.Own || b.Own);

    /// <summary>Підприємства області; null — без обмеження.</summary>
    internal async Task<HashSet<Guid>?> VisibleEnterprises(DepartmentScope scope, CancellationToken ct)
    {
        if (scope.Unrestricted) return null;
        return (await org.ListDepartments(ct)).Where(d => scope.DepartmentIds.Contains(d.Id)).Select(d => d.EnterpriseId).ToHashSet();
    }

    internal async Task<bool> InScope(TrainingEvent e, DepartmentScope scope, CancellationToken ct) =>
        e.EnterpriseId is not { } ent || await VisibleEnterprises(scope, ct) is not { } allowed || allowed.Contains(ent);

    private async Task<(TrainingEvent Event, uint Version)> Visible(Guid id, DepartmentScope scope, CancellationToken ct)
    {
        var row = await db.TrainingEvents.AsNoTracking().Where(x => x.Id == id).Select(x => new { Event = x, Version = EF.Property<uint>(x, "xmin") }).FirstOrDefaultAsync(ct)
                  ?? throw NotFound();
        if (!await InScope(row.Event, scope, ct)) throw NotFound();
        return (row.Event, row.Version);
    }

    /// <summary>Права поточного користувача на факт — одні для картки, вхідних дій і самого запису.</summary>
    internal async Task<TrainingFactRights> FactRights(CancellationToken ct)
    {
        var manage = access.Has(DevelopmentPermissionCodes.EventsManage) ? await access.EventsManage(ct) : null;
        return new TrainingFactRights(access.Me, access.Employee, manage, manage is null ? null : await VisibleEnterprises(manage, ct),
            access.Has(DevelopmentPermissionCodes.EventsFact) ? await access.EventsFact(ct) : null, time.GetUtcNow());
    }

    internal async Task<List<LearningEventDto>> Dtos(IReadOnlyList<(TrainingEvent Event, uint Version)> events, CancellationToken ct)
    {
        if (events.Count == 0) return [];
        var ids = events.Select(x => x.Event.Id).ToList();
        // Заплановані й фактичні рахуються окремо (БВ-17): незаплановані учасники місць не займають.
        var groups = (await db.TrainingParticipants.AsNoTracking().Where(p => ids.Contains(p.EventId)).GroupBy(p => new { p.EventId, p.DepartmentId })
            .Select(g => new { g.Key.EventId, g.Key.DepartmentId, Planned = g.Count(p => p.Planned), Attended = g.Count(p => p.Attended == true) }).ToListAsync(ct)).ToLookup(g => g.EventId);
        var rights = await FactRights(ct);
        var courseIds = events.Select(x => x.Event.CourseId).Distinct().ToList();
        var titles = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Title, ct);
        var cards = await people.Cards(events.Select(x => x.Event.ResponsiblePersonId), ct);
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(x => x.Id, x => x.Name);
        var reminded = (await db.EventReminders.AsNoTracking().Where(r => ids.Contains(r.EventId)).Select(r => r.EventId).Distinct().ToListAsync(ct)).ToHashSet();
        var canManage = access.Has(DevelopmentPermissionCodes.EventsManage);
        var managed = canManage ? await VisibleEnterprises(await access.EventsManage(ct), ct) : [];
        return events.Select(x =>
        {
            var e = x.Event;
            var n = groups[e.Id].Sum(g => g.Planned);
            return new LearningEventDto(e.Id, e.CourseId, titles.GetValueOrDefault(e.CourseId, "—"), e.Title, e.StartsAt, e.EndsAt, e.DurationHours, e.Location, e.OnlineLinkText,
                e.ResponsiblePersonId, cards.TryGetValue(e.ResponsiblePersonId, out var c) ? c.FullName : "—", e.Capacity, n, Math.Max(0, e.Capacity - n), e.Status,
                e.RescheduleCount, e.EnterpriseId, e.EnterpriseId is { } ent ? enterprises.GetValueOrDefault(ent) : null, x.Version, e.CancelReason,
                n > 0 || reminded.Contains(e.Id), canManage && (managed is null || (e.EnterpriseId is { } own && managed.Contains(own))),
                e.ActualDate, e.ActualDurationHours, groups[e.Id].Sum(g => g.Attended),
                e.Status != TrainingEventStatuses.Cancelled && rights.Allows(e, groups[e.Id].Select(g => g.DepartmentId).ToList(), n));
        }).ToList();
    }

    private static AppException TooMany(int max) => new("too_many_people", $"За раз — не більше {max} учасників: поділіть вибір.");

    private static NotFoundException NotFound() => new("event_not_found", "Захід не знайдено.");

    private static AppException Closed(TrainingEvent e) => new("event_closed", e.Status switch
    {
        TrainingEventStatuses.InProgress => "Захід уже триває: змінити чи перенести його не можна.",
        TrainingEventStatuses.Cancelled => "Захід скасовано: змінювати його не можна.",
        _ => "Захід уже проведено: змінювати його не можна."
    }, 409);
}

/// <summary>
/// Хто вносить факт (БВ-16): відповідальний; адміністратор навчання й керівник — якщо підрозділи <b>всіх</b> учасників (знімок на час запису) в їхній області.
/// Керівник — лише коли захід уже почався й у ньому є заплановані: інакше він міг би закрити чужий майбутній захід, вписавши туди свою людину.
/// </summary>
internal sealed record TrainingFactRights(Guid Me, Guid? Person, DepartmentScope? Manage, HashSet<Guid>? ManageEnterprises, DepartmentScope? Fact, DateTimeOffset Now)
{
    public bool Responsible(TrainingEvent e) => e.ResponsibleUserId == Me || (Person is { } p && e.ResponsiblePersonId == p);

    public bool AsAdmin(TrainingEvent e, IReadOnlyCollection<Guid> departments) =>
        Manage is { } m && (m.Unrestricted || (e.EnterpriseId is { } own && ManageEnterprises?.Contains(own) == true && departments.All(m.Allows)));

    public bool AsManager(TrainingEvent e, IReadOnlyCollection<Guid> departments, int planned) =>
        Fact is { } f && e.StartsAt <= Now && planned > 0 && departments.All(f.Allows);

    public bool Allows(TrainingEvent e, IReadOnlyCollection<Guid> departments, int planned) => Responsible(e) || AsAdmin(e, departments) || AsManager(e, departments, planned);
}

/// <summary>Захід. <c>DurationHours</c> пропущено — з виду навчання, інакше з дат. <c>EnterpriseId</c> обов'язкове, якщо область — не вся компанія. <c>Version</c> — xmin з GET.</summary>
public sealed record LearningEventBody(
    Guid CourseId, string? Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal? DurationHours, string? Location, string? OnlineLinkText,
    Guid ResponsiblePersonId, int Capacity, Guid? EnterpriseId, uint? Version);

/// <summary><c>Status</c>: planned, in_progress, done, cancelled. <c>FreeSeats</c> = місця − учасники (усі, не лише в області).
/// <c>ParticipantsCount</c> — заплановані; <c>AttendedCount</c> — присутні за фактом, разом із незапланованими.
/// <c>CanRecordFact</c> — користувач може внести чи виправити факт (строк перевіряє форма факту).
/// <c>DatesLocked</c> — дати змінює лише перенесення; <c>Manageable</c> — користувач може змінити, перенести чи скасувати захід.</summary>
public sealed record LearningEventDto(
    Guid Id, Guid CourseId, string CourseTitle, string? Title, DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal DurationHours, string? Location,
    string? OnlineLinkText, Guid ResponsiblePersonId, string ResponsibleName, int Capacity, int ParticipantsCount, int FreeSeats, string Status, int RescheduleCount,
    Guid? EnterpriseId, string? EnterpriseName, uint Version, string? CancelReason, bool DatesLocked, bool Manageable,
    DateOnly? ActualDate, decimal? ActualDurationHours, int AttendedCount, bool CanRecordFact);

/// <summary><c>DurationHours</c> пропущено — як було, а якщо захід став довшим чи коротшим — з нових дат. <c>Version</c> — xmin з GET.</summary>
public sealed record LearningEventRescheduleBody(DateTimeOffset StartsAt, DateTimeOffset EndsAt, decimal? DurationHours, string? Reason, uint? Version);

public sealed record LearningEventCancelBody(string Reason, uint? Version);

public sealed record LearningEventRescheduleDto(DateTimeOffset OldStartsAt, DateTimeOffset OldEndsAt, DateTimeOffset NewStartsAt, DateTimeOffset NewEndsAt, string? Reason, DateTimeOffset At);

/// <summary><c>Truncated</c> — у періоді понад 500 заходів: звузьте період.</summary>
public sealed record LearningEventListDto(IReadOnlyList<LearningEventDto> Items, bool Truncated);

public sealed record LearningEventNeedSource(Guid CalcId, Guid? EnterpriseId);

/// <summary>Джерела запису: <c>DepartmentIds</c> — з піддеревом (<c>PositionIds</c> — фільтр), <c>PersonIds</c> — окремі особи, <c>FromNeed</c> — потреба року за курсом заходу,
/// <c>AllowOver</c> — записати понад кількість місць (лише <c>development.events.manage</c>).</summary>
public sealed record LearningEventParticipantsBody(
    IReadOnlyList<Guid>? DepartmentIds, IReadOnlyList<Guid>? PositionIds, IReadOnlyList<Guid>? PersonIds, LearningEventNeedSource? FromNeed,
    bool? AllowOver = null);

/// <summary><c>SkippedExisting</c> — уже в заході; <c>SkippedInactive</c> — без чинних трудових відносин або поза областю; <c>FreeSeats</c> — після запису.</summary>
public sealed record LearningEventAddResultDto(int Added, int SkippedExisting, int SkippedInactive, int FreeSeats);

public sealed record LearningEventParticipantDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName, DateTimeOffset AddedAt, bool AddedByMe, bool Removable, bool Planned, bool? Attended);

public sealed record LearningEventParticipantPageDto(IReadOnlyList<LearningEventParticipantDto> Items, string? NextCursor);

public sealed record LearningEventFillRowDto(Guid DepartmentId, string DepartmentName, string? EnterpriseName, int Count);

/// <summary><c>OtherCount</c> — учасники з підрозділів поза областю читача (без назв).</summary>
public sealed record LearningEventFillDto(Guid EventId, int Capacity, int ParticipantsCount, int FreeSeats, IReadOnlyList<LearningEventFillRowDto> Rows, int OtherCount);

public sealed record LearningEventDepartmentDto(Guid Id, Guid? ParentId, string Name, int Depth, string? EnterpriseName);

public sealed record LearningEventPersonHitDto(Guid PersonId, string FullName, string? DepartmentName, string? PositionName);
