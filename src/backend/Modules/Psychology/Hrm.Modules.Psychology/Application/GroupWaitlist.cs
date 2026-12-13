using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Лист очікування заходу (TDD «Психологія, зріз 3», PR 4). Усі зміни — під <c>SELECT … FOR UPDATE</c> рядка заходу: звільнене місце
/// в тій самій транзакції пропонується першому в черзі (<c>offered</c>, строк <c>min(now + offer-hours, starts_at − cancel-min-hours)</c>);
/// пізніше за <c>cancel-min-hours</c> до початку пропозиції немає — місце вільне для самозапису. Прострочена пропозиція — наступному.
/// </summary>
public sealed class GroupWaitlist(PsychDbContext db, PsychSettings settings, TimeProvider time)
{
    private const int MaxOffersPerCall = 500;
    private const int EventsPerRun = 100;

    /// <summary>Блокує рядок заходу до кінця транзакції.</summary>
    public Task<GroupEvent?> Lock(Guid id, CancellationToken ct) =>
        db.GroupEvents.FromSql($"select g.*, g.xmin from psych.group_event g where id = {id} for update").FirstOrDefaultAsync(ct);

    /// <summary>Пропонує вільні місця першим у черзі. Викликати лише під блокуванням рядка <paramref name="e"/>.</summary>
    public async Task<int> OfferFreeSeats(GroupEvent e, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var cancelHours = await settings.GroupsCancelMinHours(ct);
        if (!e.CanOfferSeat(now, cancelHours)) return 0;
        var latest = e.StartsAt - TimeSpan.FromHours(cancelHours);
        var byHours = now + TimeSpan.FromHours(await settings.GroupsOfferHours(ct));
        var expires = byHours < latest ? byHours : latest;
        var free = Math.Min(e.FreeSeats ?? MaxOffersPerCall, MaxOffersPerCall);
        var queue = await db.GroupParticipants
            .Where(p => p.EventId == e.Id && p.Status == GroupParticipantStatuses.Waitlisted)
            .OrderBy(p => p.WaitlistSeq).Take(free).ToListAsync(ct);
        foreach (var p in queue)
        {
            e.TakeSeat();
            p.Offer(expires);
        }
        return queue.Count;
    }

    /// <summary>
    /// Прострочені пропозиції (джоба <c>psych-group-offers</c>): учасник виходить з черги, місце пропонується наступному. Кожен захід —
    /// власна коротка транзакція під блокуванням рядка, тож прийняття пропозиції в той самий момент не перевищить місткість.
    /// </summary>
    public async Task<int> ExpireOffers(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var events = await db.GroupParticipants.AsNoTracking()
            .Where(p => p.Status == GroupParticipantStatuses.Offered && p.OfferExpiresAt <= now)
            // Закриті заходи не чіпаємо: скасування заходу знімає пропозиції саме, проведений — лишається як є.
            .Where(p => db.GroupEvents.Any(e => e.Id == p.EventId && (e.Status == GroupStatuses.Draft || e.Status == GroupStatuses.Announced)))
            .Select(p => p.EventId).Distinct().OrderBy(x => x).Take(EventsPerRun).ToListAsync(ct);
        var expired = 0;
        foreach (var id in events)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var e = await Lock(id, ct);
            if (e is null || !e.IsOpen) continue;
            var stale = await db.GroupParticipants
                .Where(p => p.EventId == id && p.Status == GroupParticipantStatuses.Offered && p.OfferExpiresAt <= now).ToListAsync(ct);
            foreach (var p in stale)
            {
                p.Cancel();
                e.ReleaseSeat();
            }
            await OfferFreeSeats(e, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            expired += stale.Count;
        }
        return expired;
    }

    /// <summary>Перенесення заходу (під блокуванням): строки виданих пропозицій обрізаються до <c>starts_at − cancel-min-hours</c>.</summary>
    public async Task ClampOffers(GroupEvent e, CancellationToken ct)
    {
        var latest = e.StartsAt - TimeSpan.FromHours(await settings.GroupsCancelMinHours(ct));
        var offered = await db.GroupParticipants.Where(p => p.EventId == e.Id && p.Status == GroupParticipantStatuses.Offered).ToListAsync(ct);
        foreach (var p in offered) p.ClampOffer(latest);
    }

    /// <summary>Позиція в черзі: скільки учасників очікують не пізніше за цього (1 — перший).</summary>
    public async Task<Dictionary<Guid, int>> Positions(IReadOnlyCollection<GroupParticipant> mine, CancellationToken ct)
    {
        var result = new Dictionary<Guid, int>();
        foreach (var p in mine.Where(p => p is { Status: GroupParticipantStatuses.Waitlisted, WaitlistSeq: not null }))
            result[p.EventId] = await db.GroupParticipants.CountAsync(x => x.EventId == p.EventId
                && x.Status == GroupParticipantStatuses.Waitlisted && x.WaitlistSeq <= p.WaitlistSeq, ct);
        return result;
    }
}
