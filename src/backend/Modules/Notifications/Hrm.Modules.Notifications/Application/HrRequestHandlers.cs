using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class HrRequestNoticeCodes
{
    public const string Submitted = "hr-requests.submitted";
    public const string Claimed = "hr-requests.claimed";
    public const string Decided = "hr-requests.decided";
    public const string ToFulfil = "hr-requests.to-fulfil";
    public const string Question = "hr-requests.question";
    public const string Answer = "hr-requests.answer";
    public const string Done = "hr-requests.done";
    public const string Cancelled = "hr-requests.cancelled";
    public const string Overdue = "hr-requests.overdue";
}

/// <summary>
/// Сповіщення запитів керівника до HR. Тексти містять лише номер, вид, підрозділ і посилання: без ПІБ суб'єкта, сум, причин і коментарів
/// (SDR-0001). Дані беремо через <see cref="IHrRequestNoticeDirectory"/>: події несуть лише id. Ручний рушій повідомляє кандидатів на
/// рішення сам (BPMS повідомляє у своєму каналі). Тогл <c>hr-requests</c> вимкнено — нічого не надсилається.
/// </summary>
internal sealed class HrRequestNotifier(OnboardingNotifier notifier, IAccessDirectory access, IHrRequestNoticeDirectory directory, IFeatureToggles toggles)
{
    public Task<bool> Enabled(CancellationToken ct) => toggles.IsEnabled(HrAdminFeatureKeys.Module, ct);
    public Task<HrRequestNotice?> Notice(Guid id, CancellationToken ct) => directory.Get(id, ct);

    public static Dictionary<string, string> Model(HrRequestNotice n, params (string Key, string Value)[] extra)
    {
        var model = new Dictionary<string, string>
        {
            ["number"] = n.Number, ["type"] = n.TypeName, ["department"] = n.DepartmentName, ["link"] = $"/hr-requests/{n.RequestId}"
        };
        foreach (var (key, value) in extra) model[key] = value;
        return model;
    }

    /// <summary>
    /// Надсилає всім адресатам, крім суб'єкта запиту (обліковий запис суб'єкта чи прив'язаний до його особи): запит про себе бачить лише ініціатор,
    /// тож суб'єкт не отримує ні повідомлень HR, ні копії HRBP, ні прострочень, ні відповідей — хіба що він сам ініціатор.
    /// </summary>
    public async Task Send(IEnumerable<UserRef> users, string code, HrRequestNotice n, string dedupeSuffix, CancellationToken ct, params (string Key, string Value)[] extra)
    {
        var excluded = await Excluded(n, ct);
        var recipients = users.Where(u => !excluded.Contains(u.UserId)).ToList();
        await notifier.Send(recipients, code, Model(n, extra), $"{code}:{n.RequestId}{dedupeSuffix}", ct);
    }

    public async Task<HashSet<Guid>> Excluded(HrRequestNotice n, CancellationToken ct)
    {
        var excluded = new HashSet<Guid>();
        if (n.SubjectUserId is { } subject) excluded.Add(subject);
        if (n.SubjectPersonId is { } person && await access.FindUserByEmployee(person, ct) is { } linked) excluded.Add(linked);
        excluded.Remove(n.InitiatorUserId);
        return excluded;
    }

    public async Task<List<UserRef>> Initiator(HrRequestNotice n, CancellationToken ct) => await notifier.Users([n.InitiatorUserId], ct);

    public async Task<List<UserRef>> WithPermission(string permission, HrRequestNotice n, CancellationToken ct) =>
        (await access.FindUsersByPermission(permission, n.DepartmentId, ct)).Where(u => u.UserId != n.InitiatorUserId).ToList();

    /// <summary>Виконавець запиту: той, хто взяв його в роботу; інакше кадровики області (<c>hradmin.request.handle</c>).</summary>
    public async Task<List<UserRef>> Handlers(HrRequestNotice n, CancellationToken ct) =>
        n.HandlerUserId is { } handler && handler != n.InitiatorUserId
            ? await notifier.Users([handler], ct)
            : await WithPermission(HrAdminPermissionCodes.RequestHandle, n, ct);

    public Task<IReadOnlyList<UserRef>> Hrbp(HrRequestNotice n, CancellationToken ct) => access.FindUsersByRole("hrbp", n.DepartmentId, ct);
}

internal sealed class HrRequestSubmittedHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestSubmitted>
{
    public async Task Handle(HrRequestSubmitted evt, CancellationToken ct)
    {
        // AI BPMS повідомляє виконавців сам; для ручного рушія кандидатів на рішення повідомляємо ми.
        if (evt.Engine == "manual" && await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
            await notifier.Send(await notifier.WithPermission(evt.DecidePermission, n, ct), HrRequestNoticeCodes.Submitted, n, "", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestClaimedHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestClaimed>
{
    public async Task Handle(HrRequestClaimed evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
            await notifier.Send(await notifier.Initiator(n, ct), HrRequestNoticeCodes.Claimed, n, $":{evt.HandlerUserId:N}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestDecidedHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestDecided>
{
    public async Task Handle(HrRequestDecided evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
        {
            var approved = evt.Outcome == HrRequestOutcomes.Approved;
            await notifier.Send(await notifier.Initiator(n, ct), HrRequestNoticeCodes.Decided, n, "", ct,
                ("outcome", approved ? "погоджено" : "відхилено"));
            // Погоджений запит чекає виконання кадровиком; звільнення одразу передано в Onboarding (статус «виконано»).
            if (approved && n.TypeCode != HrRequestTypes.Dismissal)
                await notifier.Send(await notifier.WithPermission(HrAdminPermissionCodes.RequestHandle, n, ct), HrRequestNoticeCodes.ToFulfil, n, "", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestCommentAddedHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestCommentAdded>
{
    public async Task Handle(HrRequestCommentAdded evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
        {
            var suffix = $":{Guid.NewGuid():N}";
            if (evt.ToInitiator) await notifier.Send(await notifier.Initiator(n, ct), HrRequestNoticeCodes.Question, n, suffix, ct);
            else await notifier.Send(await notifier.Handlers(n, ct), HrRequestNoticeCodes.Answer, n, suffix, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestDoneHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestDone>
{
    public async Task Handle(HrRequestDone evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
            await notifier.Send(await notifier.Initiator(n, ct), HrRequestNoticeCodes.Done, n, "", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestCancelledHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestCancelled>
{
    public async Task Handle(HrRequestCancelled evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
        {
            // Скасував ініціатор — повідомляємо виконавця; скасував кадровик — ініціатора.
            var recipients = evt.ByInitiator ? await notifier.Handlers(n, ct) : await notifier.Initiator(n, ct);
            await notifier.Send(recipients, HrRequestNoticeCodes.Cancelled, n, "", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrRequestOverdueHandler(NotificationsDbContext db, HrRequestNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrRequestOverdue>
{
    public async Task Handle(HrRequestOverdue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Notice(evt.RequestId, ct) is { } n)
        {
            var recipients = await notifier.Handlers(n, ct);
            // Запити з обмеженою видимістю HRBP не бачить, тож копію отримує лише за видами «scope».
            if (!n.Restricted) recipients.AddRange(await notifier.Hrbp(n, ct));
            await notifier.Send(recipients.Where(u => u.UserId != n.InitiatorUserId), HrRequestNoticeCodes.Overdue, n, "", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція стерла зміст запиту: повідомлення й листи про нього видаляються (ключі містять id запиту).</summary>
internal sealed class HrRequestPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<HrRequestPurged>
{
    public async Task Handle(HrRequestPurged evt, CancellationToken ct)
    {
        var id = evt.RequestId.ToString();
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith("hr-requests.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith("hr-requests.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
}
