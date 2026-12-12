using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

internal enum FeedOutcome
{
    None,
    Opened,
    Changed
}

/// <summary>
/// Стрічка Onboarding (PR 4, TDD «Входи», п. 2): одна справа — один виклик у власному DI-scope. Реалізацію <see cref="IHrEventSourceFeed"/> дає Onboarding
/// через DI; HR Admin про Onboarding не знає (ребер графа немає).
/// </summary>
internal sealed class HrEventFeedWorker(
    HrAdminDbContext db, HrEventChecker checker, HrEventRequestLink requests, IEmployeeDirectory people, ISettings settings, TimeProvider time)
{
    /// <summary>
    /// Застосовує стан справи: нова активна справа (<paramref name="allowNew"/>) — приєднання до ручної події тієї самої особи й виду (дата ±30 днів, найближча,
    /// далі найраніше створена) або нова подія (<c>backfilled</c>, якщо справі понад добу); відкрита подія — оновлення з джерела, скасування до наказу
    /// (<c>cancelled</c>) і закриття <c>onec</c> з джерела (новий <c>OrderAckAt</c>). Закриту подію стрічка не змінює, крім повторної передачі результату в
    /// справу (<see cref="HrEvent.PropagateToSource"/>).
    /// </summary>
    public async Task<FeedOutcome> Apply(HrEventSourceState s, bool allowNew, CancellationToken ct)
    {
        if (s.Kind is not (HrEventKinds.Hire or HrEventKinds.Dismissal)) return FeedOutcome.None;
        var now = time.GetUtcNow();
        var today = Kyiv.Today(time);
        var cfg = await HrEventConfig.Load(settings, ct);
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.SourceRef == s.SourceRef, ct);
        var opened = false;
        var changed = false;
        if (e is null)
        {
            if (!allowNew || s.Status != HrEventSourceStatuses.Active || s.EffectiveDate is null || s.DepartmentId == Guid.Empty) return FeedOutcome.None;
            e = await FindManual(s, ct);
            if (e is not null) changed = e.AttachSource(s.SourceRef, s.RequestId, now);
            else
            {
                e = HrEvent.OpenFromSource(s, cfg.StepsFor(s.Kind), await Checks(s, today, ct), s.CreatedAt < now - HrEventSettings.BackfillAge, now, today, cfg.Terms);
                db.HrEvents.Add(e);
                opened = changed = true;
            }
        }
        if (e.IsLive)
        {
            if (e.SyncFromSource(s, now))
            {
                changed = true;
                if (!opened && s.Status != HrEventSourceStatuses.Missing) e.SetChecks(await Checks(s with { EffectiveDate = e.EffectiveDate }, today, ct));
            }
            if (s.Status == HrEventSourceStatuses.Cancelled) changed |= e.CancelBySource(now);
            else if (s.Status != HrEventSourceStatuses.Missing && s.OrderAckAt is { } ack)
                changed |= e.ApplySourceOrderAck(ack, Kyiv.DateOf(ack), now, today, cfg.Terms);
        }
        // Загублений «наказ оформлено» чи «підписано» (приєднання після ручного onec, тогл вимкнений під час кроку): ще раз, раз на подію; і для виконаної події.
        changed |= e.PropagateToSource(s, now);
        if (!changed) return FeedOutcome.None;
        if (!opened) db.Touch(e);
        db.TrackNewLog(e);
        if (e.IsLive || opened) await requests.AfterChange(e, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DecisionRules.IsHrEventDuplicate(ex))
        {
            // Подію паралельно змінив кадровик чи відкрив інший запуск: наступний запуск застосує стан знову (усе ідемпотентно).
            db.ChangeTracker.Clear();
            return FeedOutcome.None;
        }
        return opened ? FeedOutcome.Opened : FeedOutcome.Changed;
    }

    private async Task<HrEvent?> FindManual(HrEventSourceState s, CancellationToken ct)
    {
        if (s.PersonId is not { } person || s.EffectiveDate is not { } date) return null;
        var from = date.AddDays(-HrEventSettings.AttachWindowDays);
        var to = date.AddDays(HrEventSettings.AttachWindowDays);
        var live = HrEventStatuses.Live.ToList();
        var candidates = await db.HrEvents.Include(x => x.Steps)
            .Where(x => x.SourceRef == null && x.Origin == HrEventOrigins.Manual && x.PersonId == person && x.Kind == s.Kind && live.Contains(x.Status)
                        && x.EffectiveDate >= from && x.EffectiveDate <= to)
            .ToListAsync(ct);
        return candidates.OrderBy(x => Math.Abs(x.EffectiveDate.DayNumber - date.DayNumber)).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).FirstOrDefault();
    }

    private async Task<string[]> Checks(HrEventSourceState s, DateOnly today, CancellationToken ct)
    {
        var hire = s.Kind == HrEventKinds.Hire;
        var employment = !hire && s.EmploymentId is { } id ? await people.GetEmployment(id, ct) : null;
        return await checker.Evaluate(s.Kind, s.PersonId is not null, hire ? s.StaffingUnitId : null, hire ? s.DepartmentId : null, hire ? s.PositionId : null, employment,
            s.EffectiveDate ?? today, today, ct);
    }

    /// <summary>Ретенція однієї події: примітки й причини стираються, <c>hr-events.purged</c>.</summary>
    public async Task<bool> Purge(Guid eventId, CancellationToken ct)
    {
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null || !e.Purge(time.GetUtcNow())) return false;
        db.TrackNewLog(e);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Закриту подію паралельно змінила стрічка (повторна передача в справу): не збій — наступна ретенція знеособить її.
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }
}

/// <summary>Номер і стан подій для картки справи Onboarding (<see cref="IHrEventLinks"/>).</summary>
internal sealed class HrEventLinks(HrAdminDbContext db) : IHrEventLinks
{
    public async Task<IReadOnlyDictionary<Guid, HrEventLink>> Get(IReadOnlyCollection<Guid> eventIds, CancellationToken ct = default)
    {
        if (eventIds.Count == 0) return new Dictionary<Guid, HrEventLink>();
        var ids = eventIds.Distinct().ToList();
        var rows = await db.HrEvents.AsNoTracking().Where(e => ids.Contains(e.Id)).Select(e => new { e.Id, e.Number, e.Status }).ToListAsync(ct);
        return rows.ToDictionary(r => r.Id, r => new HrEventLink(r.Id, HrEventNumber.Format(r.Number), r.Status));
    }
}
