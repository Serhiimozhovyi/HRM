using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class HrEventNoticeCodes
{
    public const string Opened = "hr-events.opened";
    public const string StepOverdue = "hr-events.step-overdue";
    public const string Mismatch = "hr-events.mismatch";
    public const string AccessChange = "hr-events.access-change";

    /// <summary>Текст розбіжності з копією 1С за кодом (без дат і посад: лише що саме розходиться).</summary>
    public static string MismatchText(string code) => code switch
    {
        "date_differs" => "дата в копії 1С відрізняється від дати події",
        "position_differs" => "посада в копії 1С відрізняється від посади події",
        _ => "зміну не знайдено в копії 1С"
    };
}

/// <summary>
/// Повідомлення кадрових подій (TDD «hr-events-orders»). Події несуть лише id і коди; номер, вид, крок, термін, підрозділ і адресатів дає
/// <see cref="IHrEventNoticeDirectory"/>. Тексти без ПІБ працівника, сум і приміток. Тогл <c>hr-events</c> вимкнено — нічого не надсилається.
/// </summary>
internal sealed class HrEventNotifier(OnboardingNotifier notifier, IAccessDirectory access, IHrEventNoticeDirectory directory, IFeatureToggles toggles)
{
    public Task<bool> Enabled(CancellationToken ct) => toggles.IsEnabled(HrEventFeatureKeys.Module, ct);

    public Task<HrEventNotice?> Notice(Guid eventId, CancellationToken ct) => directory.Get(eventId, ct);

    public static Dictionary<string, string> Model(HrEventNotice n, HrEventNoticeStep? step) => new()
    {
        ["number"] = n.Number, ["kind"] = n.KindName, ["department"] = n.DepartmentName, ["step"] = step?.Name ?? "—",
        ["date"] = step?.DueOn?.ToString("dd.MM.yyyy") ?? "—", ["link"] = n.Link
    };

    public async Task Send(IEnumerable<Guid> userIds, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct, bool email)
    {
        var users = await access.GetActiveUsers(userIds.Distinct().ToList(), ct);
        await notifier.Send(users, code, model, dedupe, ct, email);
    }
}

/// <summary>Нова подія — кадровикам області в застосунку (крім того, хто її відкрив, і подій наздоганяння).</summary>
internal sealed class HrEventOpenedHandler(NotificationsDbContext db, HrEventNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<HrEventOpened>
{
    public async Task Handle(HrEventOpened evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.EventId, ct) is { Backfilled: false } n)
        {
            var first = n.Steps.FirstOrDefault();
            var recipients = n.Handlers.Where(u => u != n.CreatedBy);
            await notifier.Send(recipients, HrEventNoticeCodes.Opened, HrEventNotifier.Model(n, first), $"{HrEventNoticeCodes.Opened}:{n.EventId}", ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Прострочений крок — виконавцю, якщо він досі має <c>hradmin.hr-event.handle</c> в області події, інакше кадровикам області: лист і в застосунку.
/// Ключ — подія, крок, момент активації й термін (раз на активацію: повернутий крок з тим самим терміном повідомить знову).
/// </summary>
internal sealed class HrEventStepOverdueHandler(NotificationsDbContext db, HrEventNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrEventStepOverdue>
{
    public async Task Handle(HrEventStepOverdue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.EventId, ct) is { } n && n.Steps.FirstOrDefault(s => s.Code == evt.Step) is { } step)
        {
            var handler = n.HandlerUserId ?? evt.HandlerUserId;
            IReadOnlyList<Guid> recipients = handler is { } h && n.Handlers.Contains(h) ? [h] : n.Handlers;
            var activation = evt.ActivatedAt is { } at ? at.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-";
            await notifier.Send(recipients, HrEventNoticeCodes.StepOverdue, HrEventNotifier.Model(n, step),
                $"{HrEventNoticeCodes.StepOverdue}:{n.EventId}:{step.Code}:{activation}:{step.DueOn:yyyy-MM-dd}", ct, email: true);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Розбіжність з копією 1С (раз на код) — виконавцю, якщо він досі має <c>hradmin.hr-event.handle</c> в області події, інакше кадровикам області: лист і в
/// застосунку. Ключ — подія й код.
/// </summary>
internal sealed class HrEventMismatchHandler(NotificationsDbContext db, HrEventNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<HrEventMismatch>
{
    public async Task Handle(HrEventMismatch evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.EventId, ct) is { } n)
        {
            var handler = n.HandlerUserId ?? evt.HandlerUserId;
            IReadOnlyList<Guid> recipients = handler is { } h && n.Handlers.Contains(h) ? [h] : n.Handlers;
            var model = HrEventNotifier.Model(n, n.Steps.FirstOrDefault(s => s.Code == n.CurrentStep));
            model["mismatch"] = HrEventNoticeCodes.MismatchText(evt.Code);
            await notifier.Send(recipients, HrEventNoticeCodes.Mismatch, model, $"{HrEventNoticeCodes.Mismatch}:{n.EventId}:{evt.Code}", ct, email: true);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція знеособила кадрову подію: повідомлення й листи про неї видаляються (ключі містять id події).</summary>
internal sealed class HrEventPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<HrEventPurged>
{
    public async Task Handle(HrEventPurged evt, CancellationToken ct)
    {
        var id = evt.EventId.ToString();
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith("hr-events.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith("hr-events.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Задача ІТ «змінити доступи»: тим, хто видає доступи в одному з двох підрозділів переведення, крім самого переведеного. ПІБ — лише на сторінці задачі.</summary>
internal sealed class HrEventAccessChangeHandler(NotificationsDbContext db, HrEventNotifier notifier, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrEventAccessChangeOpened>
{
    private const string Permission = "access.assignment.write";

    public async Task Handle(HrEventAccessChangeOpened evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await toggles.IsEnabled(HrEventFeatureKeys.AccessChanges, ct) && await notifier.Notice(evt.EventId, ct) is { } n)
        {
            var users = (await access.FindUsersByPermission(Permission, evt.DepartmentId, ct)).Select(u => u.UserId).ToList();
            if (evt.TargetDepartmentId is { } target && target != evt.DepartmentId)
                users.AddRange((await access.FindUsersByPermission(Permission, target, ct)).Select(u => u.UserId));
            if (evt.PersonId is { } person && (await access.FindUsersByEmployees([person], ct)).TryGetValue(person, out var self)) users.RemoveAll(u => u == self);
            var model = HrEventNotifier.Model(n, null);
            model["date"] = evt.DueOn.ToString("dd.MM.yyyy");
            model["link"] = "/hr-events/access";
            await notifier.Send(users, HrEventNoticeCodes.AccessChange, model, $"{HrEventNoticeCodes.AccessChange}:{evt.EventId}:{evt.DueOn:yyyy-MM-dd}", ct, email: true);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}
