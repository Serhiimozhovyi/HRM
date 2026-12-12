using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Onboarding.Application;

// ---- Кадрові події HR Admin ↔ справи Onboarding (TDD «hr-events-orders», PR 4; ADR-0025) ----
// HR Admin забирає справи стрічкою (IHrEventSourceFeed, pull); результат події повертається подіями hr-events.* (лише id і коди).

/// <summary>
/// Стрічка справ прийому й звільнення для кадрових подій. Без ПІБ, причин і оцінок (ПІБ — лише <see cref="GetDisplayNames"/> для показу). Працює, поки
/// ввімкнено модуль Onboarding; звільнення — поки ввімкнено ще й процес звільнення.
/// </summary>
internal sealed class HrEventSourceFeed(OnboardingDbContext db, IFeatureToggles toggles, ISettings settings, TimeProvider time) : IHrEventSourceFeed
{
    public Task<bool> Enabled(CancellationToken ct = default) => toggles.IsEnabled(OnboardingFeatureKeys.Module, ct);

    public async Task<HrEventSourcePage> ListActive(string kind, Guid? afterCaseId, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 500);
        var after = afterCaseId ?? Guid.Empty;
        var lookback = Math.Clamp(await settings.Get(HrEventFeedSettings.SyncLookbackDays, HrEventFeedSettings.DefaultSyncLookbackDays, ct), 1, 3650);
        var from = Kyiv.Today(time).AddDays(-lookback);
        IReadOnlyList<HrEventSourceState> items;
        if (kind == HrEventKinds.Hire)
        {
            var cases = await db.Cases.AsNoTracking()
                .Where(c => c.Id.CompareTo(after) > 0 && CaseStatuses.Active.Contains(c.Status) && c.PurgedAt == null && c.StartDate != null && c.StartDate >= from)
                .OrderBy(c => c.Id).Take(take).ToListAsync(ct);
            items = await HireStates(cases, ct);
        }
        else if (kind == HrEventKinds.Dismissal && await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct))
        {
            var cases = await db.ExitCases.AsNoTracking()
                .Where(c => c.Id.CompareTo(after) > 0 && ExitStatuses.Active.Contains(c.Status) && c.PurgedAt == null && c.LastDay >= from)
                .OrderBy(c => c.Id).Take(take).ToListAsync(ct);
            items = await ExitStates(cases, ct);
        }
        else items = [];
        Guid? next = items.Count == take ? (HrEventSourceRefs.OnboardingCaseId(items[^1].SourceRef) ?? HrEventSourceRefs.ExitCaseId(items[^1].SourceRef)) : null;
        return new HrEventSourcePage(items, next);
    }

    public async Task<IReadOnlyList<HrEventSourceState>> Get(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default)
    {
        var hireIds = sourceRefs.Select(HrEventSourceRefs.OnboardingCaseId).OfType<Guid>().Distinct().ToList();
        var exitIds = sourceRefs.Select(HrEventSourceRefs.ExitCaseId).OfType<Guid>().Distinct().ToList();
        var states = new List<HrEventSourceState>();
        if (hireIds.Count > 0)
            states.AddRange(await HireStates(await db.Cases.AsNoTracking().Where(c => hireIds.Contains(c.Id) && c.PurgedAt == null).ToListAsync(ct), ct));
        if (exitIds.Count > 0)
            states.AddRange(await ExitStates(await db.ExitCases.AsNoTracking().Where(c => exitIds.Contains(c.Id) && c.PurgedAt == null).ToListAsync(ct), ct));
        // Справу видалено чи знеособлено ретенцією: «джерело не знайдено».
        var found = states.Select(s => s.SourceRef).ToHashSet(StringComparer.Ordinal);
        foreach (var missing in sourceRefs.Distinct().Where(r => !found.Contains(r)))
        {
            var kind = HrEventSourceRefs.ExitCaseId(missing) is not null ? HrEventKinds.Dismissal : HrEventKinds.Hire;
            states.Add(new HrEventSourceState(missing, kind, HrEventSourceStatuses.Missing, null, null, Guid.Empty, null, null, null, null, DateTimeOffset.MinValue, null, null));
        }
        return states;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetDisplayNames(IReadOnlyCollection<string> sourceRefs, CancellationToken ct = default)
    {
        var hireIds = sourceRefs.Select(HrEventSourceRefs.OnboardingCaseId).OfType<Guid>().Distinct().ToList();
        var exitIds = sourceRefs.Select(HrEventSourceRefs.ExitCaseId).OfType<Guid>().Distinct().ToList();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (hireIds.Count > 0)
            foreach (var c in await db.Cases.AsNoTracking().Where(c => hireIds.Contains(c.Id) && c.PurgedAt == null).Select(c => new { c.Id, c.NewcomerName }).ToListAsync(ct))
                names[HrEventSourceRefs.OnboardingCase(c.Id)] = c.NewcomerName;
        if (exitIds.Count > 0)
            foreach (var c in await db.ExitCases.AsNoTracking().Where(c => exitIds.Contains(c.Id) && c.PurgedAt == null).Select(c => new { c.Id, c.LeaverName }).ToListAsync(ct))
                names[HrEventSourceRefs.ExitCase(c.Id)] = c.LeaverName;
        return names;
    }

    /// <summary>
    /// Справа адаптації: «наказ оформлено» — найпізніше закриття пунктів кроку 4 («Внесення в 1С»), якщо всі вони закриті (<c>done</c> чи <c>not_needed</c>,
    /// скасовані не рахуються) і хоча б один виконано; інакше null.
    /// </summary>
    private async Task<IReadOnlyList<HrEventSourceState>> HireStates(IReadOnlyList<OnboardingCase> cases, CancellationToken ct)
    {
        var ids = cases.Select(c => c.Id).ToList();
        var all = await db.Tasks.AsNoTracking().Where(t => ids.Contains(t.CaseId) && (t.ProcessStep == 4 || t.ProcessStep == 5) && t.Status != TaskStatuses.Cancelled)
            .Select(t => new { t.CaseId, t.ProcessStep, t.Status, t.DoneAt }).ToListAsync(ct);
        var steps = all.Where(t => t.ProcessStep == 4).GroupBy(t => t.CaseId).ToDictionary(g => g.Key, g => g.ToList());
        // Відкриті пункти кроку 5 («Підписання в DocNet»): стрічка повторить «підписано», якщо подія його вже виконала (ревʼю PR 4).
        var signPending = all.Where(t => t.ProcessStep == 5 && t.Status is TaskStatuses.Open or TaskStatuses.PendingApproval).Select(t => t.CaseId).ToHashSet();
        return cases.Select(c =>
        {
            DateTimeOffset? ack = null;
            if (steps.TryGetValue(c.Id, out var own) && own.All(t => t.Status is TaskStatuses.Done or TaskStatuses.NotNeeded) && own.Any(t => t.Status == TaskStatuses.Done))
                ack = own.Max(t => t.DoneAt);
            return new HrEventSourceState(HrEventSourceRefs.OnboardingCase(c.Id), HrEventKinds.Hire, HrEventSourceStatusMap.OfOnboarding(c.Status), c.PersonId, null,
                c.DepartmentId, c.StaffingUnitId, c.PositionId, c.StartDate, null, c.CreatedAt, ack, null, signPending.Contains(c.Id));
        }).ToList();
    }

    /// <summary>
    /// Справа звільнення: «наказ оформлено» — <c>order_ack_at</c>; для справи з ВТ — момент оформлення наказу за рішенням «завершити достроково» (справа з ВТ
    /// створюється лише після нього).
    /// </summary>
    private async Task<IReadOnlyList<HrEventSourceState>> ExitStates(IReadOnlyList<ExitCase> cases, CancellationToken ct)
    {
        var probation = cases.Where(c => c.Source == ExitSources.Probation && c.OnboardingCaseId != null && c.OrderAckAt == null).Select(c => c.OnboardingCaseId!.Value).Distinct().ToList();
        var acks = new Dictionary<Guid, DateTimeOffset>();
        if (probation.Count > 0)
            foreach (var d in await db.Decisions.AsNoTracking().Where(d => probation.Contains(d.CaseId) && d.RevokedAt == null && d.HrAckAt != null)
                         .OrderBy(d => d.Id).Select(d => new { d.CaseId, d.Decision, d.HrAckAt }).ToListAsync(ct))
                if (d.Decision == ProbationDecisions.TerminatedEarly) acks[d.CaseId] = d.HrAckAt!.Value;
        return cases.Select(c => new HrEventSourceState(HrEventSourceRefs.ExitCase(c.Id), HrEventKinds.Dismissal, HrEventSourceStatusMap.OfExit(c.Status), c.PersonId,
            c.EmploymentId, c.DepartmentId, null, c.PositionId, c.LastDay, c.RequestId ?? c.LinkedRequestId, c.CreatedAt,
            c.OrderAckAt ?? (c.Source == ExitSources.Probation && c.OnboardingCaseId is { } oc && acks.TryGetValue(oc, out var at) ? at : (DateTimeOffset?)null),
            c.OrgEndDate)).ToList();
    }
}

/// <summary>Чи ведуть зараз накази справ кадрові події: обидва тогли HR Admin (<c>hr-events</c> і <c>hr-events.onboarding</c>).</summary>
internal sealed class HrEventOwnership(IFeatureToggles toggles)
{
    public async Task<bool> On(CancellationToken ct) =>
        await toggles.IsEnabled(HrEventFeatureKeys.Module, ct) && await toggles.IsEnabled(HrEventFeatureKeys.Onboarding, ct);
}

/// <summary>Подію відкрито чи до неї приєднано справу: справа Onboarding запам'ятовує подію (<c>hr_event_id</c>). Не своя справа — нічого.</summary>
internal sealed class HrEventOpenedLinkHandler(OnboardingDbContext db) : IIntegrationEventHandler<HrEventOpened>
{
    public async Task Handle(HrEventOpened evt, CancellationToken ct)
    {
        if (HrEventSourceRefs.OnboardingCaseId(evt.SourceRef) is { } caseId
            && await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, ct) is { } c && c.LinkHrEvent(evt.EventId))
            db.Touch(c);
        else if (HrEventSourceRefs.ExitCaseId(evt.SourceRef) is { } exitId
                 && await db.ExitCases.FirstOrDefaultAsync(c => c.Id == exitId, ct) is { } x && x.LinkHrEvent(evt.EventId))
            db.Touch(x);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Подію закрито: скасовану — посилання в справі знімається (наказ і дату знову веде справа); виконану — посилання в справі звільнення лишається для картки, але
/// вхідні справи вона більше не приглушує (<see cref="ExitCase.HrEventDoneAt"/>). Справа адаптації вхідних не приглушує — для <c>done</c> нічого.
/// </summary>
internal sealed class HrEventClosedLinkHandler(OnboardingDbContext db, TimeProvider time) : IIntegrationEventHandler<HrEventClosed>
{
    public async Task Handle(HrEventClosed evt, CancellationToken ct)
    {
        var cancelled = evt.Status == "cancelled";
        if (cancelled && HrEventSourceRefs.OnboardingCaseId(evt.SourceRef) is { } caseId
            && await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, ct) is { } c && c.UnlinkHrEvent(evt.EventId))
            db.Touch(c);
        else if (HrEventSourceRefs.ExitCaseId(evt.SourceRef) is { } exitId && await db.ExitCases.FirstOrDefaultAsync(c => c.Id == exitId, ct) is { } x
                 && (cancelled ? x.UnlinkHrEvent(evt.EventId) : x.MarkHrEventDone(evt.EventId, time.GetUtcNow())))
            db.Touch(x);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Наказ внесено в 1С у події (не з джерела): справа звільнення — «наказ оформлено» (<see cref="ExitCase.AckOrderFromHrEvent"/>; без категорії — чекає її й
/// вхідна «Вкажіть категорію звільнення»), справа адаптації — системне закриття відкритих пунктів кроку 4 з коментарем «HE-…». Закрита справа — нічого
/// (лог, не 409 і не повтор outbox). Тогли <c>hr-events</c> і <c>hr-events.onboarding</c> вимкнено — нічого.
/// </summary>
internal sealed class HrEventOrderRegisteredHandler(
    OnboardingDbContext db, HrEventOwnership ownership, IEnumerable<IHrEventLinks> links, TimeProvider time, ILogger<HrEventOrderRegisteredHandler> logger)
    : IIntegrationEventHandler<HrEventOrderRegistered>
{
    public async Task Handle(HrEventOrderRegistered evt, CancellationToken ct)
    {
        if (HrEventSourceRefs.IsOnboarding(evt.SourceRef) && await ownership.On(ct))
        {
            var now = time.GetUtcNow();
            if (HrEventSourceRefs.ExitCaseId(evt.SourceRef) is { } exitId && await db.ExitCases.FirstOrDefaultAsync(c => c.Id == exitId, ct) is { } x)
            {
                switch (x.AckOrderFromHrEvent(evt.EventId, now))
                {
                    case HrEventAckResult.Acked:
                        db.Touch(x);
                        ExitLog.Add(db, x.Id, "order_acked", null, now, new { hrEventId = evt.EventId });
                        break;
                    case HrEventAckResult.CategoryMissing:
                        db.Touch(x);
                        ExitLog.Add(db, x.Id, "order_registered_no_category", null, now, new { hrEventId = evt.EventId });
                        break;
                    case HrEventAckResult.CaseClosed:
                        logger.LogInformation("Справа звільнення {CaseId} закрита: «наказ оформлено» з кадрової події {EventId} не ставиться", x.Id, evt.EventId);
                        break;
                }
            }
            else if (HrEventSourceRefs.OnboardingCaseId(evt.SourceRef) is { } caseId && await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, ct) is { } c)
            {
                await HrEventTaskCloser.Close(db, links, c, 4, evt.EventId, false, now, logger, ct);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Підписано в DocNet (чи крок пропущено) у події прийому: пункти кроку 5 справи адаптації закриваються (пропуск — «не потрібно»).</summary>
internal sealed class HrEventOrderSignedHandler(
    OnboardingDbContext db, HrEventOwnership ownership, IEnumerable<IHrEventLinks> links, TimeProvider time, ILogger<HrEventOrderSignedHandler> logger)
    : IIntegrationEventHandler<HrEventOrderSigned>
{
    public async Task Handle(HrEventOrderSigned evt, CancellationToken ct)
    {
        if (HrEventSourceRefs.OnboardingCaseId(evt.SourceRef) is { } caseId && await ownership.On(ct)
            && await db.Cases.FirstOrDefaultAsync(c => c.Id == caseId, ct) is { } c)
            await HrEventTaskCloser.Close(db, links, c, 5, evt.EventId, evt.Skipped, time.GetUtcNow(), logger, ct);
        await db.SaveChangesAsync(ct);
    }
}

internal static class HrEventTaskCloser
{
    /// <summary>
    /// Системне закриття пунктів кроку <paramref name="processStep"/> справи адаптації: лише активна справа й пункти у статусах <c>open</c>/<c>pending_approval</c>.
    /// Без збереження.
    /// </summary>
    public static async Task Close(
        OnboardingDbContext db, IEnumerable<IHrEventLinks> links, OnboardingCase c, int processStep, Guid eventId, bool skip, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        if (!c.IsActive)
        {
            logger.LogInformation("Справа адаптації {CaseId} закрита: пункти кроку {Step} з кадрової події {EventId} не закриваються", c.Id, processStep, eventId);
            return;
        }
        var tasks = await db.Tasks.Where(t => t.CaseId == c.Id && t.ProcessStep == processStep
                                              && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval)).ToListAsync(ct);
        if (tasks.Count == 0) return;
        // HR Admin не зареєстрував IHrEventLinks (модуль поза складом хоста) — коментар без номера.
        var number = links.FirstOrDefault() is { } l ? (await l.Get([eventId], ct)).GetValueOrDefault(eventId)?.Number ?? "" : "";
        var comment = processStep == 4 ? $"Наказ внесено в 1С: кадрова подія {number}" : $"Підписано в DocNet: кадрова подія {number}";
        var closed = 0;
        foreach (var t in tasks)
            if (skip ? t.SkipBySystem(now) : t.CompleteBySystem(now, comment.Trim())) closed++;
        if (closed > 0) db.Events.Add(new CaseEvent(c.Id, skip ? "hr_event_tasks_skipped" : "hr_event_tasks_done", null, now, new { hrEventId = eventId, processStep, tasks = closed }));
    }
}

/// <summary>Номер і стан кадрової події для карток справ (лише id, номер, статус).</summary>
public sealed record OnboardingHrEventDto(Guid Id, string Number, string Status);
