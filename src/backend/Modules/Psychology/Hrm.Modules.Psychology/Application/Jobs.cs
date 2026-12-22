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

    /// <summary>Нагадування психологам про консультації дня після часу Settings <c>psych.reminder.staff-time</c>. Повертає кількість повідомлень.</summary>
    Task<int> RunStaffDay(CancellationToken ct);

    /// <summary>Нагадування учасникам заходів за день і за 2 години (PR 4; ті самі зміщення, що й для консультацій).</summary>
    Task<int> RunGroupReminders(CancellationToken ct);

    /// <summary>Прострочені пропозиції місця → наступному в листі очікування (PR 4).</summary>
    Task<int> RunGroupOffers(CancellationToken ct);
    Task<RetentionResult> RunRetention(CancellationToken ct);

    /// <summary>Кількість карток, строк зберігання яких минув (для попередження, коли ретенцію вимкнено).</summary>
    Task<int> CountExpired(CancellationToken ct);

    /// <summary>Опитування після заходів: відкриття вікон (подія на рівні заходу) і закриття з перемішаним перенесенням буфера.</summary>
    Task<GroupFeedbackRunResult> RunGroupFeedback(CancellationToken ct);
}

public sealed record GroupFeedbackRunResult(int Opened, int Closed);

public sealed class PsychJobs(PsychDbContext db, PsychSettings settings, PsychCrypto crypto, TimeProvider time, ILogger<PsychJobs> log, GroupWaitlist waitlist, PsychNotifier notifier) : IPsychJobs
{
    /// <summary>Вікно не відкривається заднім числом для заходів, що закінчились давніше (напр. при першому ввімкненні тогла).</summary>
    public const int FeedbackOpenLookbackDays = 30;

    public async Task<GroupFeedbackRunResult> RunGroupFeedback(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var days = await settings.GroupsFeedbackDays(ct);
        var since = now.AddDays(-FeedbackOpenLookbackDays);
        var toOpen = await db.GroupEvents
            .Where(e => e.Status == GroupStatuses.Held && e.FeedbackClosesAt == null && e.EndsAt <= now && e.EndsAt >= since)
            .OrderBy(e => e.EndsAt).Take(Batch).ToListAsync(ct);
        foreach (var e in toOpen) e.OpenFeedback(now.AddDays(days));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { toOpen.Clear(); }
        db.ChangeTracker.Clear();

        await FlushQueues(now, ct);

        var closeBefore = now.AddMinutes(-FeedbackCloseGraceMinutes);
        var toClose = await db.GroupEvents.AsNoTracking()
            // Закриття — завжди через FeedbackCloseGraceMinutes після кінця вікна, незалежно від голосів «у дорозі»: затримка показу
            // не сигналізує про свіжий голос. Голоси, що встигли, перемішуються з усіма; пізніші джоба відкидає (FlushQueues).
            .Where(e => e.FeedbackClosesAt != null && e.FeedbackClosesAt <= closeBefore && e.FeedbackClosedAt == null)
            .OrderBy(e => e.FeedbackClosesAt).Select(e => e.Id).Take(Batch).ToListAsync(ct);
        var closed = 0;
        foreach (var id in toClose)
            if (await CloseFeedback(id, now, ct)) closed++;
        if (toOpen.Count > 0 || closed > 0)
            log.LogInformation("Опитування заходів: відкрито {Opened}, закрито {Closed}", toOpen.Count, closed);
        return new GroupFeedbackRunResult(toOpen.Count, closed);
    }

    /// <summary>Мінімальний пакет перенесення черги в буфер: один голос у транзакції зв'язав би рядок буфера з моментом голосу.</summary>
    public const int FeedbackFlushMin = 3;

    /// <summary>
    /// Накопичувачі → буфер (ADR-0027), для заходів з відкритим вікном. Коли в черзі щонайменше <see cref="FeedbackFlushMin"/> голоси —
    /// токени й голоси переносяться однією транзакцією (спільний xmin пакета), перемішано, з новими v4 id. Таймером
    /// (<c>psych.groups.feedback-flush-hours</c> від першого спостереження, стан — у неаудитованій <c>group_feedback_flush_state</c>)
    /// переносяться лише токени: голоси менше пакета лишаються в черзі до закриття вікна й перемішуються з усіма.
    /// Голоси, що потрапили в чергу вже закритого заходу (після межі очікування), видаляються без змін результатів.
    /// </summary>
    private async Task FlushQueues(DateTimeOffset now, CancellationToken ct)
    {
        var flushAfter = TimeSpan.FromHours(await settings.GroupsFeedbackFlushHours(ct));
        var ids = await db.GroupFeedbackQueue.AsNoTracking().Select(q => q.EventId)
            .Union(db.GroupFeedbackPendingTokens.AsNoTracking().Select(t => t.EventId)).Distinct().Take(Batch).ToListAsync(ct);
        foreach (var id in ids)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var e = await db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {id} for update").AsNoTracking().FirstOrDefaultAsync(ct);
            if (e is null) continue;
            var queue = await db.GroupFeedbackQueue.Where(q => q.EventId == id).ToListAsync(ct);
            var pending = await db.GroupFeedbackPendingTokens.Where(t => t.EventId == id).ToListAsync(ct);
            var state = await db.GroupFeedbackFlushStates.FirstOrDefaultAsync(x => x.EventId == id, ct);
            if (e.FeedbackClosedAt is not null)
            {
                // Голос, що не встиг до закриття: результати вже показано, додавати його не можна (k=1 з різниці середніх).
                db.GroupFeedbackQueue.RemoveRange(queue);
                db.GroupFeedbackPendingTokens.RemoveRange(pending);
                if (state is not null) db.GroupFeedbackFlushStates.Remove(state);
            }
            else if (queue.Count >= FeedbackFlushMin)
            {
                MoveTokens(id, pending);
                var moved = queue.Select(q =>
                {
                    var row = new GroupFeedbackBufferRow { EventId = id, Score = q.Score };
                    row.CommentProtected = Recrypt(GroupFeedbackService.QueueTable, q.Id, GroupFeedbackService.BufferTable, row.Id, q.CommentProtected);
                    return row;
                }).ToList();
                GroupFeedbackService.Shuffle(moved);
                db.GroupFeedbackBuffer.AddRange(moved);
                db.GroupFeedbackQueue.RemoveRange(queue);
                if (state is not null) db.GroupFeedbackFlushStates.Remove(state);
            }
            else if (pending.Count > 0)
            {
                if (state is null) db.GroupFeedbackFlushStates.Add(new GroupFeedbackFlushState { EventId = id, SeenAt = now });
                else if (now - state.SeenAt >= flushAfter)
                {
                    // Лише токени: голоси менше пакета чекають закриття вікна.
                    MoveTokens(id, pending);
                    db.GroupFeedbackFlushStates.Remove(state);
                }
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private void MoveTokens(Guid eventId, List<GroupFeedbackTokenPending> pending)
    {
        var tokens = pending.Select(p => new GroupFeedbackToken { EventId = eventId, ClientHash = p.ClientHash }).ToList();
        GroupFeedbackService.Shuffle(tokens);
        db.GroupFeedbackTokens.AddRange(tokens);
        db.GroupFeedbackPendingTokens.RemoveRange(pending);
    }

    /// <summary>Закриття вікна — завжди через стільки хвилин після його кінця: голоси «в дорозі» (токен є, голосу ще немає) встигають.</summary>
    public const int FeedbackCloseGraceMinutes = 10;

    private string? Recrypt(string fromTable, Guid fromId, string toTable, Guid toId, string? ciphertext) =>
        ciphertext is null ? null
            : crypto.Protect(toTable, toId, GroupFeedbackService.CommentField, crypto.Unprotect(fromTable, fromId, GroupFeedbackService.CommentField, ciphertext));

    /// <summary>
    /// Закриття вікна однією транзакцією під <c>FOR UPDATE</c> рядка заходу: буфер переноситься в <c>group_feedback</c> у криптографічно
    /// випадковому порядку з новими v4 id (коментар перешифровується під новий id), буфер і токени видаляються, агрегати оновлюються.
    /// Після цього в БД немає ні зв'язку з людиною, ні порядку, ні часу голосу.
    /// </summary>
    private async Task<bool> CloseFeedback(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var e = await db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {id} for update").FirstOrDefaultAsync(ct);
        if (e is null || e.FeedbackClosedAt is not null) return false;
        // Буфер і залишок черги (менше пакета) — разом, перемішано.
        var buffer = await db.GroupFeedbackBuffer.Where(b => b.EventId == id).ToListAsync(ct);
        var queue = await db.GroupFeedbackQueue.Where(q => q.EventId == id).ToListAsync(ct);
        var moved = buffer.Select(b => (Table: GroupFeedbackService.BufferTable, b.Id, b.Score, b.CommentProtected))
            .Concat(queue.Select(q => (Table: GroupFeedbackService.QueueTable, q.Id, q.Score, q.CommentProtected)))
            .Select(x =>
            {
                var row = new GroupFeedbackRow { EventId = id, Score = x.Score };
                row.CommentProtected = Recrypt(x.Table, x.Id, GroupFeedbackService.FeedbackTable, row.Id, x.CommentProtected);
                return row;
            }).ToList();
        GroupFeedbackService.Shuffle(moved);
        db.GroupFeedback.AddRange(moved);
        db.GroupFeedbackBuffer.RemoveRange(buffer);
        db.GroupFeedbackQueue.RemoveRange(queue);
        db.GroupFeedbackTokens.RemoveRange(await db.GroupFeedbackTokens.Where(t => t.EventId == id).ToListAsync(ct));
        db.GroupFeedbackPendingTokens.RemoveRange(await db.GroupFeedbackPendingTokens.Where(t => t.EventId == id).ToListAsync(ct));
        db.GroupFeedbackFlushStates.RemoveRange(await db.GroupFeedbackFlushStates.Where(x => x.EventId == id).ToListAsync(ct));
        var scores = (await db.GroupFeedback.AsNoTracking().Where(f => f.EventId == id).Select(f => f.Score).ToListAsync(ct))
            .Concat(moved.Select(m => m.Score)).ToList();
        e.CloseFeedback(scores.Count, scores.Count == 0 ? null : Math.Round((decimal)scores.Average(), 2), now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }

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
            // Пропущені — у SQL (як у RunReminders): учасник, зареєстрований уже у вікні нагадування (остання зміна рядка), і запізніле «за день».
            query = query.Where(x => (x.p.UpdatedAt ?? x.p.CreatedAt) < x.StartsAt - offset);
            if (kind == "day") query = query.Where(x => x.StartsAt > now + TimeSpan.FromMinutes(two));
            var due = await query.OrderBy(x => x.StartsAt).Take(Batch).ToListAsync(ct);
            foreach (var x in due)
                if (x.p.MarkReminded(kind, now)) marked++;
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

    public async Task<int> RunStaffDay(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = BookingRules.KyivDate(now);
        var from = BookingRules.KyivMoment(today, await settings.StaffDayTime(ct));
        if (now < from) return 0;
        var end = BookingRules.KyivMoment(today.AddDays(1), TimeOnly.MinValue);
        // Записи, зроблені вже після часу нагадування, не рахуються: про них психолог отримав окреме повідомлення.
        var rows = await db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatuses.Booked && b.StartsAt > now && b.StartsAt < end && b.CreatedAt < from)
            .Join(db.Staff.Where(s => s.Active), b => b.StaffId, s => s.Id, (b, s) => new { s.Id, s.UserId, b.StartsAt })
            .GroupBy(x => new { x.Id, x.UserId }).Select(g => new { g.Key.Id, g.Key.UserId, Count = g.Count(), First = g.Min(x => x.StartsAt) })
            .ToListAsync(ct);
        var sent = 0;
        foreach (var r in rows) sent += await notifier.StaffDay(r.Id, r.UserId, today, r.Count, r.First, ct);
        return sent;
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
                    || db.GroupParticipants.Any(p => p.EventId == e.Id)
                    || db.GroupFeedback.Any(f => f.EventId == e.Id && f.CommentProtected != null)))
                .OrderBy(e => e.Id).Take(100).ToListAsync(ct);
            if (batch.Count == 0) break;
            var batchIds = batch.Select(e => e.Id).ToList();
            var rows = await db.GroupParticipants.Where(p => batchIds.Contains(p.EventId)).ToListAsync(ct);
            db.GroupParticipants.RemoveRange(rows);
            // Коментарі опитування — зміст; оцінки й агрегати лишаються для звітів.
            foreach (var f in await db.GroupFeedback.Where(f => batchIds.Contains(f.EventId) && f.CommentProtected != null).ToListAsync(ct))
                f.CommentProtected = null;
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
    /// Покинуті чернетки процедур кандидатів: строк рахується від останньої зміни самої процедури. Картка видаляється разом з останньою
    /// процедурою; передані висновки й свіжі чернетки колег лишаються. Психолог може саме цієї миті змінити, передати чи видалити чернетку, тож
    /// кожна читається наново й видаляється окремо з перевіркою <c>xmin</c>: конфлікт означає, що вона вже не покинута, і джоба не падає без
    /// підсумкового рядка purge. Видалення через відстеження EF: проходить інтерцептор і потрапляє в psych.change_log.
    /// </summary>
    private async Task<int> PurgeDrafts(DateTimeOffset before, List<Guid> ids, CancellationToken ct)
    {
        var stale = await db.AssessmentProcedures.AsNoTracking()
            .Where(p => p.Status == AssessmentStatuses.Draft && (p.UpdatedAt ?? p.CreatedAt) < before)
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.AssessmentId }).ToListAsync(ct);
        var total = 0;
        foreach (var row in stale)
        {
            db.ChangeTracker.Clear();
            var card = await db.Assessments.FirstOrDefaultAsync(a => a.Id == row.AssessmentId, ct);
            var procedure = card?.Procedures.FirstOrDefault(p => p.Id == row.Id);
            if (card is null || procedure is null || procedure.IsFinal || (procedure.UpdatedAt ?? procedure.CreatedAt) >= before) continue;
            if (card.Procedures.Count == 1) db.Assessments.Remove(card);
            else
            {
                card.RemoveProcedure(procedure);
                db.AssessmentProcedures.Remove(procedure);
                db.Entry(card).Property(a => a.Status).IsModified = true;
            }
            try
            {
                await db.SaveChangesAsync(ct);
                ids.Add(row.Id);
                if (row.AssessmentId != row.Id) ids.Add(row.AssessmentId);
                total++;
            }
            catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation })
            {
                // Паралельна зміна, передача чи видалення між вибіркою й записом: це вже не покинута чернетка.
            }
        }
        db.ChangeTracker.Clear();
        return total;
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
        var rowIds = rows.Select(r => r.Id).ToList();
        var topics = (await db.ConsultationTopics.AsNoTracking().Where(t => rowIds.Contains(t.ConsultationId))
                .Join(db.Topics.AsNoTracking(), t => t.TopicCode, x => x.Code, (t, x) => new { t.ConsultationId, t.TopicCode, x.Sort }).ToListAsync(ct))
            .GroupBy(t => t.ConsultationId).ToDictionary(g => g.Key, g => (string?)g.OrderBy(t => t.Sort).First().TopicCode);
        if (rows.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Consultation, rows.Select(r => r.Id), ct);
        if (cards.Count > 0) await log.Write(me.Kind, AccessActions.List, AccessEntityTypes.Assessment, cards.Select(r => r.Id), ct);
        return rows.Select(r => new PendingRetentionDto(r.Id, r.StaffId, r.HeldOn, r.HeldOn.AddYears(years), r.Status, topics.GetValueOrDefault(r.Id), r.StaffId == me.Id))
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
            // Дії над процедурою — лише власною: причини перегляду чи зміни процедури колеги в спільній картці не видно.
            var own = await db.AssessmentProcedures.AsNoTracking().Where(p => p.StaffId == me.Id).Select(p => new { p.Id, p.AssessmentId }).ToListAsync(ct);
            var procedures = own.Select(p => p.Id).ToList();
            // Процедура, що була окремою карткою до об'єднання (міграція AssessmentProcedures), зберегла її id: рядки тієї картки — за ним.
            var cards = procedures.Concat(own.Select(p => p.AssessmentId)).Distinct().ToList();
            query = query.Where(a => (a.EntityType == AccessEntityTypes.Consultation && a.EntityIds.Any(id => consultations.Contains(id)))
                                     || (a.EntityType == AccessEntityTypes.Assessment
                                         && (AccessActions.OfProcedure.Contains(a.Action)
                                             ? procedures.Contains(a.EntityIds[0])
                                             : a.EntityIds.Any(id => cards.Contains(id)))));
            mineIds = [.. consultations, .. cards];
        }
        if (from is { } f) query = query.Where(a => a.OccurredAt >= f);
        if (to is { } t) query = query.Where(a => a.OccurredAt < t);
        if (entityId is { } e)
        {
            // Картка кандидата: і її власні рядки, і рядки процедур, що були окремими картками до об'єднання.
            var ids = await db.AssessmentProcedures.AsNoTracking().Where(p => p.AssessmentId == e).Select(p => p.Id).ToListAsync(ct);
            ids.Add(e);
            query = query.Where(a => a.EntityIds.Any(id => ids.Contains(id)));
        }
        if (entityType is not null) query = query.Where(a => a.EntityType == entityType);
        var rows = await query.OrderByDescending(a => a.OccurredAt).Take(300).ToListAsync(ct);
        // Ім'я зовнішнього читача висновку (рекрутер, керівник): психолог бачить, хто дивився висновок.
        var external = rows.Where(a => a.StaffKind is PsychAccessLogger.RecruitingKind or PsychAccessLogger.HrKind && a.UserId is not null).Select(a => a.UserId!.Value).Distinct().ToList();
        var names = external.Count == 0 ? [] : (await access.GetUsers(external, ct)).ToDictionary(u => u.UserId, u => u.Name);
        return rows.Select(a => new AccessLogDto(a.Id, a.UserId, a.StaffKind, a.Action, a.EntityType,
            // Дія над процедурою — один об'єкт: другий id (картки) потрібен лише для пошуку.
            a.EntityType == AccessEntityTypes.Assessment && AccessActions.OfProcedure.Contains(a.Action) ? a.EntityIds[..1]
                : mineIds is null ? a.EntityIds : a.EntityIds.Where(mineIds.Contains).ToArray(), a.Reason, a.OccurredAt,
            a.StaffKind is PsychAccessLogger.RecruitingKind or PsychAccessLogger.HrKind && a.UserId is { } u ? names.GetValueOrDefault(u) : null)).ToList();
    }
}
