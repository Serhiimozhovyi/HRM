using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Зріз 3 (ТЗ 8), PR 4: обробка одного заходу джобою <c>development-events</c> (власний scope) і рядки <c>event_reminder</c> для повідомлень про перенесення
/// й скасування. Унікальний ключ «захід × особа × крок × версія» робить повтор безпечним.
/// </summary>
internal sealed class TrainingEventWorker(DevelopmentDbContext db, LearningPeople people, IMessengerReach messenger, IFeatureToggles toggles, TimeProvider time)
{
    public const string ReminderSteps = "development.events.reminder-steps";

    public async Task<bool> Start(Guid id, CancellationToken ct)
    {
        var e = await db.TrainingEvents.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null || !e.Start(time.GetUtcNow())) return false;
        db.Touch(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> Remind(Guid id, IReadOnlyList<EventReminderOffset> steps, CancellationToken ct)
    {
        var e = await db.TrainingEvents.FirstOrDefaultAsync(x => x.Id == id && x.Status == TrainingEventStatuses.Planned, ct);
        if (e is null) return false;
        var now = time.GetUtcNow();
        var persons = await Recipients(e, ct);
        var version = e.RescheduleCount;
        var done = (await db.EventReminders.AsNoTracking().Where(r => r.EventId == id && r.Version == version).Select(r => new { r.PersonId, r.Step }).ToListAsync(ct))
            .ToLookup(r => r.PersonId, r => r.Step);
        var due = persons.Select(p => (Person: p, Steps: EventReminderRules.Due(e.StartsAt, now, steps, done[p].ToHashSet())))
            .Where(x => x.Steps.Send is not null || x.Steps.Skipped.Count > 0).ToList();
        var (users, dismissed) = await people.Reach([.. due.Select(d => d.Person), e.ResponsiblePersonId], ct);
        if (e.SetResponsibleUser(users.TryGetValue(e.ResponsiblePersonId, out var lead) ? lead : null)) db.Touch(e);
        if (due.Count == 0)
        {
            if (!db.ChangeTracker.HasChanges()) return false;
            await db.SaveChangesAsync(ct);
            return true;
        }
        var remindersOn = await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct);
        var linked = await messenger.LinkedPersons(due.Select(d => d.Person).ToList(), ct);
        foreach (var (person, (send, skipped)) in due)
        {
            foreach (var step in skipped) db.EventReminders.Add(new EventReminder(id, person, step, version, ReminderStatuses.SkippedLate, now));
            if (send is null) continue;
            var status = Status(person, users, dismissed, remindersOn);
            // Без облікового запису, але з Telegram (ADR-0042): нагадуємо за день і за годину; решту кроків і змін повідомляє відповідальний.
            if (status == ReminderStatuses.SkippedNoUser && linked.Contains(person) && TrainingEventReminder.MessengerSteps.Contains(send))
                status = remindersOn ? ReminderStatuses.Sent : ReminderStatuses.SkippedToggle;
            db.EventReminders.Add(new EventReminder(id, person, send, version, status, now));
            if (status == ReminderStatuses.Sent) db.Publish(new TrainingEventReminder(id, person, send, version), time);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Одне прохання оцінити проведений захід (БВ-3): присутнім, хто ще не оцінив. Рядок записується й тоді, коли надіслати нікому, — повтору немає.</summary>
    public async Task<bool> AskRating(Guid id, CancellationToken ct)
    {
        var e = await db.TrainingEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.Status == TrainingEventStatuses.Done, ct);
        if (e is null) return false;
        var persons = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == id && p.Attended == true && p.PersonId != e.ResponsiblePersonId
                && !db.EventRatings.Any(r => r.EventId == id && r.PersonId == p.PersonId)
                && !db.EventReminders.Any(r => r.EventId == id && r.PersonId == p.PersonId && r.Step == EventReminderSteps.Rate))
            .Select(p => p.PersonId).ToListAsync(ct);
        if (persons.Count == 0) return false;
        var now = time.GetUtcNow();
        var (users, dismissed) = await people.Reach(persons, ct);
        var remindersOn = await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct);
        foreach (var person in persons)
        {
            var status = Status(person, users, dismissed, remindersOn);
            db.EventReminders.Add(new EventReminder(id, person, EventReminderSteps.Rate, EventReminderSteps.RateVersion, status, now));
            if (status == ReminderStatuses.Sent) db.Publish(new TrainingRatingRequested(id, person), time);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Рядки кроку <c>rescheduled</c> чи <c>cancelled</c> для всіх адресатів (без збереження): з них видно, кому повідомлення не дійде. Після перенесення кроки,
    /// що за новою датою вже настали, записуються пропущеними — повідомлення про перенесення їх замінює.
    /// </summary>
    public async Task Announce(TrainingEvent e, string step, IReadOnlyList<EventReminderOffset> steps, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var persons = await Recipients(e, ct);
        var (users, dismissed) = await people.Reach(persons, ct);
        e.SetResponsibleUser(users.TryGetValue(e.ResponsiblePersonId, out var lead) ? lead : null);
        var remindersOn = await toggles.IsEnabled(DevelopmentFeatureKeys.Reminders, ct);
        var (send, skipped) = step == EventReminderSteps.Rescheduled ? EventReminderRules.Due(e.StartsAt, now, steps, new HashSet<string>()) : (null, []);
        foreach (var person in persons)
        {
            db.EventReminders.Add(new EventReminder(e.Id, person, step, e.RescheduleCount, Status(person, users, dismissed, remindersOn), now));
            foreach (var s in send is null ? skipped : skipped.Append(send))
                db.EventReminders.Add(new EventReminder(e.Id, person, s, e.RescheduleCount, ReminderStatuses.SkippedLate, now));
        }
    }

    private static string Status(Guid person, Dictionary<Guid, Guid> users, HashSet<Guid> dismissed, bool remindersOn) =>
        dismissed.Contains(person) ? ReminderStatuses.SkippedInactive : !users.ContainsKey(person) ? ReminderStatuses.SkippedNoUser : remindersOn ? ReminderStatuses.Sent : ReminderStatuses.SkippedToggle;

    private async Task<List<Guid>> Recipients(TrainingEvent e, CancellationToken ct)
    {
        var persons = await db.TrainingParticipants.AsNoTracking().Where(p => p.EventId == e.Id).Select(p => p.PersonId).ToListAsync(ct);
        return persons.Append(e.ResponsiblePersonId).Distinct().ToList();
    }
}
