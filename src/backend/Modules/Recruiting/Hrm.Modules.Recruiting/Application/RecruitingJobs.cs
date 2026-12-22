using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>Денні задачі: події про прострочені етапи й «старі» вакансії. Прострочення — одна транзакція на заявку; повторний запуск нічого не дублює.</summary>
internal sealed class RecruitingJobs(RecruitingDbContext db, ISettings settings, TimeProvider time) : IRecruitingJobs
{
    private const int Batch = 200;

    public async Task<int> NotifyOverdueApplications(CancellationToken ct = default)
    {
        var total = 0;
        var skipped = new List<Guid>();
        while (true)
        {
            var now = time.GetUtcNow();
            // Лише відкриті вакансії: після закриття заявки знімаються, а прострочення на закритій вакансії нікого не стосується.
            var due = await db.Applications
                .Where(a => a.Status == ApplicationStatus.Active && a.SlaDueAt < now && a.SlaNotifiedAt == null
                    && !skipped.Contains(a.Id)
                    && db.Vacancies.Any(v => v.Id == a.VacancyId && v.Status == VacancyStatus.Open))
                .OrderBy(a => a.SlaDueAt).Take(Batch).ToListAsync(ct);
            if (due.Count == 0) return total;

            var vacancyIds = due.Select(a => a.VacancyId).Distinct().ToList();
            var titles = await db.Vacancies.AsNoTracking().Where(v => vacancyIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Title, ct);
            var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Name, ct);
            foreach (var application in due)
            {
                // Одна заявка — одна транзакція: паралельний перехід цієї заявки не зриває решту пачки.
                application.MarkSlaOverdueNotified(now, titles.GetValueOrDefault(application.VacancyId, ""),
                    stages.GetValueOrDefault(application.StageCode, application.StageCode));
                try
                {
                    await db.SaveChangesAsync(ct);
                    total++;
                }
                catch (DbUpdateConcurrencyException)
                {
                    skipped.Add(application.Id);
                    db.Entry(application).State = EntityState.Detached;
                }
            }
            if (due.Count < Batch) return total;
        }
    }

    public async Task<int> NotifyAgedVacancies(CancellationToken ct = default)
    {
        var thresholds = ParseThresholds(await settings.Get(RecruitingSettings.VacancyAgeDays, RecruitingSettings.DefaultVacancyAgeDays, ct));
        if (thresholds.Count == 0) return 0;

        var now = time.GetUtcNow();
        var earliest = now.AddDays(-thresholds[0]);
        var top = thresholds[^1];
        var candidates = await db.Vacancies
            .Where(v => v.Status == VacancyStatus.Open && v.OpenedAt <= earliest && v.AgeNotifiedDays < top)
            .ToListAsync(ct);

        var notified = 0;
        foreach (var vacancy in candidates)
        {
            var age = (now - vacancy.OpenedAt).TotalDays;
            foreach (var threshold in thresholds.Where(t => t > vacancy.AgeNotifiedDays && age >= t).ToList())
            {
                vacancy.MarkAgeNotified(threshold);
                notified++;
            }
        }
        if (notified > 0) await db.SaveChangesAsync(ct);
        return notified;
    }

    public async Task<int> RemindInterviews(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var until = now.AddHours(Math.Clamp(await settings.Get(InterviewSettings.ReminderHours, InterviewSettings.DefaultReminderHours, ct), 1, 168));
        // Призначену менш ніж за годину до запуску не нагадуємо: учасники щойно отримали запрошення.
        var fresh = now.AddHours(-1);
        var due = await db.Interviews.Where(i => i.Status == InterviewStatuses.Planned && i.RemindedAt == null && i.StartsAt > now && i.StartsAt <= until
                                                 && (i.UpdatedAt ?? i.CreatedAt) < fresh).OrderBy(i => i.StartsAt).Take(Batch).ToListAsync(ct);
        var total = 0;
        foreach (var id in due.Select(i => i.Id))
        {
            // Одна співбесіда — одна транзакція: паралельне перенесення не зриває решту.
            db.ChangeTracker.Clear();
            var interview = await db.Interviews.FirstAsync(i => i.Id == id, ct);
            interview.Remind(now);
            try { await db.SaveChangesAsync(ct); total++; }
            catch (DbUpdateConcurrencyException) { }
        }
        db.ChangeTracker.Clear();
        return total;
    }

    public async Task<int> ExpireOffers(CancellationToken ct = default)
    {
        var today = KyivCalendar.DateOf(time.GetUtcNow());
        var ids = await db.Offers.AsNoTracking().Where(o => o.Status == OfferStatuses.Sent && o.RespondBy < today
            && db.Applications.Any(a => a.Id == o.ApplicationId && a.Status == ApplicationStatus.Active)).OrderBy(o => o.RespondBy).Select(o => o.Id).ToListAsync(ct);
        var total = 0;
        foreach (var id in ids)
        {
            // Один офер — одна транзакція: відповідь, яку рекрутер вносить саме зараз, не зриває решту.
            db.ChangeTracker.Clear();
            var offer = await db.Offers.FirstAsync(o => o.Id == id, ct);
            if (!offer.Expire(today)) continue;
            try { await db.SaveChangesAsync(ct); total++; }
            catch (DbUpdateConcurrencyException) { }
        }
        db.ChangeTracker.Clear();
        return total;
    }

    /// <summary>«60,90» → [60, 90]; сміття ігнорується.</summary>
    internal static List<int> ParseThresholds(string value) =>
        value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => int.TryParse(v, out var days) && days > 0 ? days : 0).Where(d => d > 0).Distinct().Order().ToList();
}
