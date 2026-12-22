using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Engagement.Domain;
using Hrm.Modules.Engagement.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Engagement.Application;

internal sealed class EngagementJobs(EngagementDbContext db, EnpsSurveys surveys, IFeatureToggles toggles, ISettings settings, TimeProvider time, ILogger<EngagementJobs> log)
    : IEngagementJobs
{
    /// <summary>Особисті записи календаря зберігаються два роки після дати.</summary>
    public const int AgendaKeepDays = 730;

    public async Task<int> RunTick(CancellationToken ct = default)
    {
        var (now, today, changed) = (time.GetUtcNow(), Kyiv.Today(time), 0);

        // Завершуємо й з вимкненим тоглом: відповіді не мають лишатися в базі довше за обіцяний строк.
        foreach (var id in await db.Surveys.Where(s => s.Status == EnpsStatuses.Active && s.EndsOn < today).Select(s => s.Id).ToListAsync(ct))
        {
            // HR міг завершити опитування між вибіркою й цим кроком.
            try { await surveys.Close(id, ct); changed++; }
            catch (Hrm.Platform.Domain.AppException e) when (e.Code == "enps_not_active") { db.ChangeTracker.Clear(); }
            // Збій одного опитування (наприклад, бракує старого ключа шифрування) не зупиняє решти; спроба повторюється на кожному запуску.
            catch (Exception e) when (e is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                log.LogError(e, "eNPS: опитування {SurveyId} не вдалося завершити", id);
            }
        }

        if (await toggles.IsEnabled(EngagementFeatureKeys.Enps, ct))
        {
            var remindFrom = today.AddDays(await settings.Get(EngagementSettings.EnpsRemindDays, EngagementSettings.DefaultEnpsRemindDays, ct));
            // Опитування, запущене менш ніж добу тому, вже має свіже запрошення.
            var launchedBefore = now.AddDays(-1);
            foreach (var s in await db.Surveys.Where(s => s.Status == EnpsStatuses.Active && s.RemindedAt == null && s.EndsOn <= remindFrom && s.LaunchedAt < launchedBefore).ToListAsync(ct))
            {
                s.Remind(now);
                changed++;
            }
        }

        if (await toggles.IsEnabled(EngagementFeatureKeys.Agenda, ct))
            foreach (var a in await db.Agenda.Where(a => a.RemindAt != null && a.RemindAt <= now).OrderBy(a => a.RemindAt).Take(500).ToListAsync(ct))
            {
                a.Remind(now);
                changed++;
            }

        var old = now.AddDays(-AgendaKeepDays);
        var expired = await db.Agenda.Where(a => a.StartsAt < old).OrderBy(a => a.StartsAt).Take(500).ToListAsync(ct);
        db.Agenda.RemoveRange(expired);
        await db.SaveChangesAsync(ct);
        return changed + expired.Count;
    }
}
