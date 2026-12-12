using Microsoft.Extensions.Logging;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

public sealed record RetentionResult(
    int Consultations, int Bookings, int Slots, int Clients, int Logs, int NoShows = 0, int Messages = 0, int Assessments = 0, int AssessmentDrafts = 0,
    int GroupEvents = 0, int GroupParticipants = 0, int GroupDrafts = 0);

/// <summary>
/// Запис, який буде знищено протягом вікна попередження. <c>Kind</c> — <c>consultation</c> чи <c>assessment</c> (картка кандидата:
/// <c>Code</c> — її код, без імені й висновку).
/// </summary>
public sealed record PendingRetentionDto(
    Guid Id, Guid StaffId, DateOnly HeldOn, DateOnly PurgeOn, string Status, string? TopicCode, bool IsMine, string Kind = "consultation", long? Code = null);

/// <summary>Рядок розкладу на сьогодні на головній: лише час, формат і стан — без імен клієнтів (журнал доступу не потрібен).</summary>
public sealed record TodayItemDto(Guid SlotId, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Format, string State);

/// <summary><c>Assessments</c> — лічильники карток кандидатів; null, коли тогл <c>psych.assessments</c> вимкнено.</summary>
public sealed record DashboardDto(
    int TodayBookings, int UpcomingBookings, int DraftConsultations, int FreeSlots, DateTimeOffset? NextStartsAt, IReadOnlyList<TodayItemDto> Today,
    PsychAssessmentCountsDto? Assessments = null, GroupDashboardDto? Groups = null);

/// <summary>Рядок журналу доступу. <c>UserName</c> — ім'я зовнішнього читача (<c>staff_kind = recruiting</c>: рекрутер чи керівник), інакше null.</summary>
public sealed record AccessLogDto(
    Guid Id, Guid? UserId, string StaffKind, string Action, string EntityType, IReadOnlyList<Guid> EntityIds, string? Reason, DateTimeOffset OccurredAt,
    string? UserName = null);

/// <summary>Джоби Worker: нагадування й нічна ретенція. Жодних імен і змісту в логах; тоглі перевіряє реєстратор джоб.</summary>
public interface IPsychJobs
{
    Task<int> RunReminders(CancellationToken ct);

    /// <summary>Нагадування учасникам заходів за день і за 2 години (PR 4; ті самі зміщення, що й для консультацій).</summary>
    Task<int> RunGroupReminders(CancellationToken ct);

    /// <summary>Прострочені пропозиції місця → наступному в листі очікування (PR 4).</summary>
    Task<int> RunGroupOffers(CancellationToken ct);
    Task<RetentionResult> RunRetention(CancellationToken ct);

    /// <summary>Кількість карток, строк зберігання яких минув (для попередження, коли ретенцію вимкнено).</summary>
    Task<int> CountExpired(CancellationToken ct);
}

public sealed class PsychJobs(PsychDbContext db, PsychSettings settings, TimeProvider time, ILogger<PsychJobs> log, GroupWaitlist waitlist) : IPsychJobs
{
    private const int Batch = 200;

    public Task<int> RunGroupOffers(CancellationToken ct) => waitlist.ExpireOffers(ct);

    public async Task<int> RunGroupReminders(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (day, two) = await settings.Offsets(ct);
        var marked = 0;
        foreach (var (kind, minutes) in new[] { ("day", day), ("2h", two) })
        {
            var offset = TimeSpan.FromMinutes(minutes);
            var horizon = now + offset;
            var query = from p in db.GroupParticipants
                        join e in db.GroupEvents on p.EventId equals e.Id
                        where p.Status == GroupParticipantStatuses.Registered && e.Status == GroupStatuses.Announced
                              && e.StartsAt > now && e.StartsAt <= horizon
                        select new { p, e.StartsAt };
            query = kind == "day" ? query.Where(x => x.p.RemindedDayAt == null) : query.Where(x => x.p.Reminded2hAt == null);
            var due = await query.OrderBy(x => x.StartsAt).Take(Batch).ToListAsync(ct);
            foreach (var x in due)
            {
                // Учасник, зареєстрований уже у вікні нагадування, його не отримує: підтвердження вже було.
                if (x.p.UpdatedAt is { } changed ? changed >= x.StartsAt - offset : x.p.CreatedAt >= x.StartsAt - offset) continue;
                if (kind == "day" && x.StartsAt - now <= TimeSpan.FromMinutes(two)) continue;
                if (x.p.MarkReminded(kind, now)) marked++;
            }
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { db.ChangeTracker.Clear(); }
        }
        return marked;
    }

    public async Task<int> RunReminders(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var (day, two) = await settings.Offsets(ct);
        var marked = 0;
        foreach (var (kind, minutes) in new[] { ("day", day), ("2h", two) })
        {
            var offset = TimeSpan.FromMinutes(minutes);
            var horizon = now + offset;
            var query = db.Bookings.Where(b => b.Status == BookingStatuses.Booked && b.StartsAt > now && b.StartsAt <= horizon);
            // Умови пропуску — у SQL: пропущені записи не позначаються, тож у вибірку з Take(Batch) вони не мають потрапляти,
            // інакше щохвилини повертаються ті самі й витісняють пізніші консультації.
            // Запис, створений уже після початку вікна нагадування, його не отримує: підтвердження вже було.
            query = query.Where(b => b.CreatedAt < b.StartsAt - offset);
            // «За день» не надсилаємо, коли до візиту не більше за друге зміщення: нагадування запізніле.
            if (kind == "day") query = query.Where(b => b.RemindedDayAt == null && b.StartsAt > now + TimeSpan.FromMinutes(two));
            else query = query.Where(b => b.Reminded2hAt == null);
            var due = await query.OrderBy(b => b.StartsAt).Take(Batch).ToListAsync(ct);
            foreach (var booking in due)
                if (booking.MarkReminded(kind, now)) marked++;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                // Паралельний прогін уже позначив ці записи: подія створена ним.
                db.ChangeTracker.Clear();
            }
        }
        return marked;
    }

    public async Task<int> CountExpired(CancellationToken ct)
    {
        var cutoff = BookingRules.KyivDate(time.GetUtcNow()).AddYears(-await settings.Years(ct));
        var groupCutoff = time.GetUtcNow().AddYears(-await settings.GroupsRetentionYears(ct));
        return await db.Consultations.CountAsync(c => c.HeldOn < cutoff, ct) + await db.Assessments.CountAsync(a => a.HeldOn < cutoff, ct)
               + await db.GroupEvents.CountAsync(e => e.EndsAt < groupCutoff && db.GroupParticipants.Any(p => p.EventId == e.Id), ct);
    }

    public async Task<RetentionResult> RunRetention(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var years = await settings.Years(ct);
        var cancelledDays = await settings.CancelledDays(ct);
        var cutoff = BookingRules.KyivDate(now).AddYears(-years);

        // Запис, що лишився «booked» через N днів після початку без картки, — «не прийшов»: інакше він ніколи не підпаде під
        // ретенцію (вона не чіпає активні записи) і зберігатиметься безстроково.
        var noShowBefore = now.AddDays(-await settings.AutoNoShowDays(ct));
        var noShows = 0;
        while (true)
        {
            var stale = await db.Bookings.Where(b => b.Status == BookingStatuses.Booked && b.StartsAt < noShowBefore)
                .Where(b => !db.Consultations.Any(c => c.BookingId == b.Id)).OrderBy(b => b.Id).Take(500).ToListAsync(ct);
            if (stale.Count == 0) break;
            foreach (var b in stale) b.MarkNoShow();
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            noShows += stale.Count;
        }

        // Видалення через відстеження EF (не ExecuteDelete): кожне видалення проходить інтерцептор і потрапляє в psych.change_log.
        var consultationIds = new List<Guid>();
        var consultations = await Purge(db.Consultations.Where(c => c.HeldOn < cutoff), consultationIds, ct);

        var cancelledBefore = now.AddDays(-cancelledDays);
        var cutoffInstant = new DateTimeOffset(cutoff.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var bookings = await Purge(db.Bookings
            .Where(b => b.Status != BookingStatuses.Booked
                        && ((b.CancelledAt != null && b.CancelledAt < cancelledBefore) || b.StartsAt < cutoffInstant))
            .Where(b => !db.Consultations.Any(c => c.BookingId == b.Id)), null, ct);
        var slots = await Purge(db.Slots.Where(s => s.StartsAt < cutoffInstant && !db.Bookings.Any(b => b.SlotId == s.Id)), null, ct);
        // Групові заходи (TDD group-events, «Ретенція»): учасники й зміст — до клієнтів, щоб клієнт лише заходів теж став «без записів».
        var (groupEvents, groupParticipants, groupDrafts, groupIds) = await PurgeGroups(now, ct);

        // Клієнт без консультацій і записів (перший день — на випадок запису, що саме створюється) більше не потрібен.
        var fresh = now.AddDays(-1);
        var clients = await Purge(db.Clients
            .Where(c => c.CreatedAt < fresh && !db.Consultations.Any(x => x.ClientId == c.Id) && !db.Bookings.Any(b => b.ClientId == c.Id)
                        && !db.GroupParticipants.Any(p => p.ClientId == c.Id)), null, ct);
        // Картки кандидатів: 3 роки від дати проведення (разом із полями відповідальності керівника) і покинуті чернетки.
        var assessmentIds = new List<Guid>();
        var assessments = await Purge(db.Assessments.Where(a => a.HeldOn < cutoff), assessmentIds, ct);
        var draftsBefore = now.AddDays(-await settings.DraftRetentionDays(ct));
        var drafts = await PurgeDrafts(draftsBefore, assessmentIds, ct);
        var logs = (int)await PurgeLogs(years, ct);
        var messages = await PurgeMessages(now.AddDays(-MessageRetentionDays), ct);

        db.AccessLog.Add(new PsychAccessLogEntry
        {
            UserId = null, StaffKind = PsychAccessLogger.SystemKind, Action = AccessActions.Purge, EntityType = AccessEntityTypes.Consultation,
            EntityIds = consultationIds.Take(1000).ToArray(),
            Reason = $"retention: consultations={consultations}, bookings={bookings}, slots={slots}, clients={clients}, logs={logs}, no_shows={noShows}, messages={messages}",
            OccurredAt = now
        });
        if (assessments + drafts > 0)
            db.AccessLog.Add(new PsychAccessLogEntry
            {
                UserId = null, StaffKind = PsychAccessLogger.SystemKind, Action = AccessActions.Purge, EntityType = AccessEntityTypes.Assessment,
                EntityIds = assessmentIds.Take(1000).ToArray(), Reason = $"retention: assessments={assessments}, drafts={drafts}", OccurredAt = now
            });
        if (groupEvents + groupParticipants + groupDrafts > 0)
            db.AccessLog.Add(new PsychAccessLogEntry
            {
                UserId = null, StaffKind = PsychAccessLogger.SystemKind, Action = AccessActions.Purge, EntityType = AccessEntityTypes.GroupEvent,
                EntityIds = groupIds.Take(1000).ToArray(),
                Reason = $"retention: group_events={groupEvents}, group_participants={groupParticipants}, group_drafts={groupDrafts}", OccurredAt = now
            });
        await db.SaveChangesAsync(ct);
        log.LogInformation("Ретенція Psychology: консультацій {Consultations}, записів {Bookings}, слотів {Slots}, клієнтів {Clients}, рядків журналів {Logs}",
            consultations, bookings, slots, clients, logs);
        return new RetentionResult(consultations, bookings, slots, clients, logs, noShows, messages, assessments, drafts,
            groupEvents, groupParticipants, groupDrafts);
    }

    /// <summary>
    /// Заходи: через <c>psych.groups.retention-years</c> після <c>ends_at</c> видаляються учасники й зміст картки (нотатка, посилання,
    /// причина, опис, мета, місце); лишаються вид, назва, дати, аудиторія, <c>held_count</c> і агрегати опитування. Скасовані заходи й
    /// непроведені чернетки — повністю через <c>psych.groups.draft-retention-days</c> (від скасування / кінця). Через відстеження EF:
    /// кожна зміна потрапляє в psych.change_log (лише назви полів).
    /// </summary>
    private async Task<(int Events, int Participants, int Drafts, List<Guid> Ids)> PurgeGroups(DateTimeOffset now, CancellationToken ct)
    {
        var ids = new List<Guid>();
        var cutoff = now.AddYears(-await settings.GroupsRetentionYears(ct));
        var participants = 0;
        var events = 0;
        while (true)
        {
            var batch = await db.GroupEvents
                .Where(e => e.EndsAt < cutoff && (e.SummaryProtected != null || e.MeetingLinkProtected != null || e.CancelledReasonProtected != null
                    || e.Description != null || e.Goal != null || e.Location != null || e.HostExternal != null
                    || db.GroupParticipants.Any(p => p.EventId == e.Id)))
                .OrderBy(e => e.Id).Take(100).ToListAsync(ct);
            if (batch.Count == 0) break;
            var batchIds = batch.Select(e => e.Id).ToList();
            var rows = await db.GroupParticipants.Where(p => batchIds.Contains(p.EventId)).ToListAsync(ct);
            db.GroupParticipants.RemoveRange(rows);
            foreach (var e in batch) e.PurgeContent();
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            participants += rows.Count;
            events += batch.Count;
            ids.AddRange(batchIds);
        }

        var draftsBefore = now.AddDays(-await settings.GroupsDraftRetentionDays(ct));
        var drafts = 0;
        while (true)
        {
            var batch = await db.GroupEvents
                .Where(e => (e.Status == GroupStatuses.Cancelled && e.CancelledAt != null && e.CancelledAt < draftsBefore)
                            || (e.Status == GroupStatuses.Draft && e.EndsAt < draftsBefore))
                .OrderBy(e => e.Id).Take(100).ToListAsync(ct);
            if (batch.Count == 0) break;
            var batchIds = batch.Select(e => e.Id).ToList();
            var rows = await db.GroupParticipants.Where(p => batchIds.Contains(p.EventId)).ToListAsync(ct);
            db.GroupParticipants.RemoveRange(rows);
            db.GroupEvents.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            participants += rows.Count;
            drafts += batch.Count;
            ids.AddRange(batchIds);
        }
        return (events, participants, drafts, ids);
    }

    private async Task<int> Purge<T>(IQueryable<T> query, List<Guid>? ids, CancellationToken ct) where T : Entity
    {
        var total = 0;
        while (true)
        {
            var batch = await query.OrderBy(e => e.Id).Take(500).ToListAsync(ct);
            if (batch.Count == 0) return total;
            ids?.AddRange(batch.Select(e => e.Id));
            db.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += batch.Count;
        }
    }

    /// <summary>
    /// Покинуті чернетки карток кандидатів. Психолог може саме цієї миті змінити, передати чи видалити чернетку, тож кожна видаляється
    /// окремо з перевіркою <c>xmin</c>: конфлікт означає, що картку змінено чи вже видалено, — її пропускаємо, і джоба не падає без
    /// підсумкового рядка purge. Видалення через відстеження EF: проходить інтерцептор і потрапляє в psych.change_log.
    /// </summary>
    private async Task<int> PurgeDrafts(DateTimeOffset before, List<Guid> ids, CancellationToken ct)
    {
        var total = 0;
        var after = Guid.Empty;
        while (true)
        {
            var batch = await db.Assessments
                .Where(a => a.Status == AssessmentStatuses.Draft && (a.UpdatedAt ?? a.CreatedAt) < before && a.Id.CompareTo(after) > 0)
                .OrderBy(a => a.Id).Take(500).ToListAsync(ct);
            if (batch.Count == 0) return total;
            after = batch[^1].Id;
            foreach (var card in batch)
            {
                db.Assessments.Remove(card);
                try
                {
                    await db.SaveChangesAsync(ct);
                    ids.Add(card.Id);
                    total++;
                }
                catch (DbUpdateConcurrencyException)
                {
                    // Паралельна зміна, передача чи видалення між вибіркою й записом: картка вже не покинута чернетка.
                }
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>Доставлені події psych.outbox_message і рядки psych.inbox_message зберігаються 30 днів (у payload — id записів).</summary>
    public const int MessageRetentionDays = 30;

    private async Task<int> PurgeMessages(DateTimeOffset before, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var outbox = await db.OutboxMessages.Where(m => m.Status == Hrm.Platform.Messaging.OutboxStatus.Processed && m.ProcessedAt != null && m.ProcessedAt < before)
                .OrderBy(m => m.Id).Take(500).ToListAsync(ct);
            var inbox = await db.InboxMessages.Where(m => m.ProcessedAt < before).OrderBy(m => m.MessageId).Take(500).ToListAsync(ct);
            if (outbox.Count + inbox.Count == 0) return total;
            db.OutboxMessages.RemoveRange(outbox);
            db.InboxMessages.RemoveRange(inbox);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            total += outbox.Count + inbox.Count;
        }
    }

    private async Task<long> PurgeLogs(int years, CancellationToken ct) =>
        await db.Database.SqlQuery<long>($"select psych.purge_logs({years}) as \"Value\"").SingleAsync(ct);
}

/// <summary>Читання для кабінету: панель дня, перелік консультацій на знищення, журнал доступу.</summary>
public sealed class PsychReadService(
    PsychDbContext db, PsychGate gate, PsychSettings settings, PsychAccessLogger log, AssessmentService assessments,
    Hrm.Modules.Access.Contracts.IAccessDirectory access, GroupService groups, Hrm.Platform.Features.IFeatureToggles toggles, TimeProvider time)
{
    public async Task<DashboardDto> Dashboard(CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var now = time.GetUtcNow();
        var today = BookingRules.KyivDate(now);
        var dayStart = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(today.ToDateTime(TimeOnly.MinValue), BookingRules.Kyiv), TimeSpan.Zero);
        var dayEnd = dayStart.AddDays(1);
        var week = now.AddDays(7);
        var mine = db.Bookings.AsNoTracking().Where(b => b.StaffId == me.Id && b.Status == BookingStatuses.Booked);
        var todayCount = await mine.CountAsync(b => b.StartsAt >= dayStart && b.StartsAt < dayEnd, ct);
        var upcoming = await mine.CountAsync(b => b.StartsAt >= now && b.StartsAt < week, ct);
        var drafts = await db.Consultations.AsNoTracking().CountAsync(c => c.StaffId == me.Id && c.Status == ConsultationStatuses.Draft, ct);
        var free = await db.Slots.AsNoTracking().CountAsync(s => s.StaffId == me.Id && s.Status == SlotStatuses.Open && s.StartsAt >= now && s.StartsAt < week
            && !db.Bookings.Any(b => b.SlotId == s.Id && b.Status == BookingStatuses.Booked), ct);
        var next = await mine.Where(b => b.StartsAt >= now).OrderBy(b => b.StartsAt).Select(b => (DateTimeOffset?)b.StartsAt).FirstOrDefaultAsync(ct);

        // Розклад на сьогодні (TDD «Головна»): слоти з записами без імен — стан booked/held/no_show або free.
        var slots = await db.Slots.AsNoTracking().Where(s => s.StaffId == me.Id && s.Status == SlotStatuses.Open && s.StartsAt >= dayStart && s.StartsAt < dayEnd)
            .OrderBy(s => s.StartsAt).ToListAsync(ct);
        var slotIds = slots.Select(s => s.Id).ToList();
        var bookings = await db.Bookings.AsNoTracking()
            .Where(b => slotIds.Contains(b.SlotId) && (b.Status == BookingStatuses.Booked || b.Status == BookingStatuses.Held || b.Status == BookingStatuses.NoShow))
            .Select(b => new { b.SlotId, b.Status, b.Format }).ToListAsync(ct);
        var todayItems = slots.Select(s =>
        {
            var b = bookings.Where(x => x.SlotId == s.Id).OrderBy(x => x.Status == BookingStatuses.Booked ? 0 : 1).FirstOrDefault();
            return new TodayItemDto(s.Id, s.StartsAt, s.EndsAt, b?.Format ?? string.Join(",", s.Formats), b?.Status ?? "free");
        }).ToList();
        var groupTiles = await toggles.IsEnabled(PsychologyModule.Groups.Key, ct) ? await groups.Dashboard(me, ct) : null;
        return new DashboardDto(todayCount, upcoming, drafts, free, next, todayItems, await assessments.Counts(me, ct), groupTiles);
    }

    /// <summary>Консультації, які буде знищено протягом вікна попередження (лише головний психолог).</summary>
    public async Task<IReadOnlyList<PendingRetentionDto>> PendingRetention(CancellationToken ct)
    {
        var me = await gate.RequireLead(ct);
        var years = await settings.Years(ct);
        var notice = await settings.NoticeDays(ct);
        var today = BookingRules.KyivDate(time.GetUtcNow());
        var cutoff = today.AddYears(-years);
        var rows = await db.Consultations.AsNoTracking()
            .Where(c => c.HeldOn >= cutoff && c.HeldOn < cutoff.AddDays(notice)).OrderBy(c => c.HeldOn).Take(500).ToListAsync(ct);
        var cards = await db.Assessments.AsNoTracking()
            .Where(a => a.HeldOn >= cutoff && a.HeldOn < cutoff.AddDays(notice)).OrderBy(a => a.HeldOn).Take(500).ToListAsync(ct);
        // Заходи: учасники й зміст видаляються через psych.groups.retention-years після ends_at (лише картка, без учасників).
        var groupYears = await settings.GroupsRetentionYears(ct);
        var groupFrom = time.GetUtcNow().AddYears(-groupYears);
        var groups = await db.GroupEvents.AsNoTracking()
            .Where(e => e.EndsAt >= groupFrom && e.EndsAt < groupFrom.AddDays(notice) && db.GroupParticipants.Any(p => p.EventId == e.Id))
            .OrderBy(e => e.EndsAt).Take(500).ToListAsync(ct);
        if (rows.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Consultation, rows.Select(r => r.Id), ct);
        if (cards.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Assessment, cards.Select(r => r.Id), ct);
        return rows.Select(r => new PendingRetentionDto(r.Id, r.StaffId, r.HeldOn, r.HeldOn.AddYears(years), r.Status, r.TopicCode, r.StaffId == me.Id))
            .Concat(cards.Select(a => new PendingRetentionDto(a.Id, a.StaffId, a.HeldOn, a.HeldOn.AddYears(years), a.Status, null, a.StaffId == me.Id,
                AccessEntityTypes.Assessment, a.Code)))
            .Concat(groups.Select(e =>
            {
                var owner = e.HostStaffId ?? e.CreatedBy ?? Guid.Empty;
                var held = BookingRules.KyivDate(e.EndsAt);
                return new PendingRetentionDto(e.Id, owner, held, held.AddYears(groupYears), e.Status, null, owner == me.Id, AccessEntityTypes.GroupEvent);
            }))
            .OrderBy(r => r.HeldOn).ToList();
    }

    /// <summary>Журнал доступу: головний психолог бачить усе, психолог — записи про власні картки.</summary>
    public async Task<IReadOnlyList<AccessLogDto>> AccessLog(DateTimeOffset? from, DateTimeOffset? to, Guid? entityId, string? entityType, CancellationToken ct)
    {
        var me = await gate.RequireStaff(ct);
        var query = db.AccessLog.AsNoTracking().AsQueryable();
        List<Guid>? mineIds = null;
        if (!me.IsLead)
        {
            // Психолог бачить записи про власні консультації й власні картки кандидатів.
            var consultations = await db.Consultations.AsNoTracking().Where(c => c.StaffId == me.Id).Select(c => c.Id).ToListAsync(ct);
            var cards = await db.Assessments.AsNoTracking().Where(a => a.StaffId == me.Id).Select(a => a.Id).ToListAsync(ct);
            query = query.Where(a => (a.EntityType == AccessEntityTypes.Consultation && a.EntityIds.Any(id => consultations.Contains(id)))
                                     || (a.EntityType == AccessEntityTypes.Assessment && a.EntityIds.Any(id => cards.Contains(id))));
            mineIds = [.. consultations, .. cards];
        }
        if (from is { } f) query = query.Where(a => a.OccurredAt >= f);
        if (to is { } t) query = query.Where(a => a.OccurredAt < t);
        if (entityId is { } e) query = query.Where(a => a.EntityIds.Contains(e));
        if (entityType is not null) query = query.Where(a => a.EntityType == entityType);
        var rows = await query.OrderByDescending(a => a.OccurredAt).Take(300).ToListAsync(ct);
        // Ім'я зовнішнього читача висновку (рекрутер, керівник): психолог бачить, хто дивився висновок.
        var external = rows.Where(a => a.StaffKind == PsychAccessLogger.RecruitingKind && a.UserId is not null).Select(a => a.UserId!.Value).Distinct().ToList();
        var names = external.Count == 0 ? [] : (await access.GetUsers(external, ct)).ToDictionary(u => u.UserId, u => u.Name);
        return rows.Select(a => new AccessLogDto(a.Id, a.UserId, a.StaffKind, a.Action, a.EntityType,
            mineIds is null ? a.EntityIds : a.EntityIds.Where(mineIds.Contains).ToArray(), a.Reason, a.OccurredAt,
            a.StaffKind == PsychAccessLogger.RecruitingKind && a.UserId is { } u ? names.GetValueOrDefault(u) : null)).ToList();
    }
}
