using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>
/// Сповіщення ветеранського напряму. Події несуть лише id і дати; код картки й номер запиту дає <see cref="IVeteranNoticeDirectory"/>. У повідомленнях немає
/// ПІБ, теми, назви запиту й категорії (SDR-0001, ADR-0020, п. 3). Застаріле нагадування (картку закрито, запит завершено, строк змінено) не надсилається.
/// </summary>
internal sealed class VeteransNotifier(OnboardingNotifier notifier, IVeteranNoticeDirectory directory, IFeatureToggles toggles)
{
    /// <summary>Тогли й юридичний замок супроводу (<see cref="IVeteranNoticeDirectory.IsSupportApproved"/>): без висновку юриста нічого не надсилається.</summary>
    public async Task<bool> On(params string[] keys)
    {
        if (!directory.IsSupportApproved) return false;
        foreach (var key in keys)
            if (!await toggles.IsEnabled(key)) return false;
        return true;
    }

    public Task<VeteranNotice?> Notice(Guid caseId, Guid? requestId, CancellationToken ct) => directory.GetNotice(caseId, requestId, ct);

    public async Task Send(Guid userId, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        VeteranTemplateCodes.EnsureModel(code, model.Keys);
        await notifier.Send(await notifier.Users([userId], ct), code, model, dedupe, ct);
    }

    public static string Link(Guid caseId) => $"/veterans/cases/{caseId}";

    public static string Date(DateOnly day) => day.ToString("yyyy-MM-dd");
}

internal sealed class VeteranNextActionDueHandler(NotificationsDbContext db, VeteransNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranNextActionDue>
{
    public async Task Handle(VeteranNextActionDue evt, CancellationToken ct)
    {
        if (await notifier.On(VeteransFeatureKeys.Module, VeteransFeatureKeys.Support, VeteransFeatureKeys.Reminders)
            && await notifier.Notice(evt.CaseId, evt.RequestId, ct) is { CaseActive: true, RequestOpen: true, RequestNumber: { } number } n && n.ActionDueOn == evt.DueOn)
            await notifier.Send(evt.RecipientUserId, evt.Overdue ? VeteranTemplateCodes.NextActionOverdue : VeteranTemplateCodes.NextActionDue,
                new Dictionary<string, string>
                {
                    ["caseCode"] = VeteranCaseCode.Format(n.CaseCode), ["requestNumber"] = number.ToString(), ["dueOn"] = VeteransNotifier.Date(evt.DueOn),
                    ["link"] = VeteransNotifier.Link(n.CaseId)
                }, $"veterans:{evt.RequestId}:{(evt.Overdue ? "overdue" : "due")}:{evt.DueOn:yyyyMMdd}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class VeteranMeetingSoonHandler(NotificationsDbContext db, VeteransNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranMeetingSoon>
{
    public async Task Handle(VeteranMeetingSoon evt, CancellationToken ct)
    {
        if (await notifier.On(VeteransFeatureKeys.Module, VeteransFeatureKeys.Support, VeteransFeatureKeys.Reminders)
            && await notifier.Notice(evt.CaseId, null, ct) is { CaseActive: true } n && n.MeetingOn == evt.MeetingOn)
            await notifier.Send(evt.RecipientUserId, VeteranTemplateCodes.MeetingSoon,
                new Dictionary<string, string>
                {
                    ["caseCode"] = VeteranCaseCode.Format(n.CaseCode), ["meetingOn"] = VeteransNotifier.Date(evt.MeetingOn), ["link"] = VeteransNotifier.Link(n.CaseId)
                }, $"veterans:{evt.CaseId}:meeting:{evt.MeetingOn:yyyyMMdd}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class VeteranCaseHandedOverHandler(NotificationsDbContext db, VeteransNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranCaseHandedOver>
{
    public async Task Handle(VeteranCaseHandedOver evt, CancellationToken ct)
    {
        // Передача — окрема дія користувача, а не нагадування: надсилається, якщо супровід увімкнено (тогол reminders не потрібен). Ключ — версія з події
        // (повтор події не дублює, наступна передача — новий ключ); одержувач має бути й досі координатором (картку могли передати далі до доставки).
        if (await notifier.On(VeteransFeatureKeys.Module, VeteransFeatureKeys.Support) && await notifier.Notice(evt.CaseId, null, ct) is { CaseActive: true } n
            && n.CoordinatorUserId == evt.ToUserId)
            await notifier.Send(evt.ToUserId, VeteranTemplateCodes.CaseHandedOver,
                new Dictionary<string, string> { ["caseCode"] = VeteranCaseCode.Format(n.CaseCode), ["link"] = VeteransNotifier.Link(n.CaseId) },
                $"veterans:{evt.CaseId}:handover:{evt.Version}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Картку стерто за ретенцією: повідомлення картки й її запитів (ключі <c>veterans:{id}:…</c>) видаляються.</summary>
internal sealed class VeteranCasePurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<VeteranCasePurged>
{
    public async Task Handle(VeteranCasePurged evt, CancellationToken ct)
    {
        foreach (var prefix in evt.RequestIds.Append(evt.CaseId).Distinct().Select(id => $"veterans:{id}:"))
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}
