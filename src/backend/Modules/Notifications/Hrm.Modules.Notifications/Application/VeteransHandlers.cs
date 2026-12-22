using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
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

/// <summary>
/// Картку стерто за ретенцією: повідомлення картки й її запитів (ключі <c>veterans:{id}:…</c>) і листи й повідомлення розсилки дописів цій картці (ключі
/// <c>veterans.post:{publicationId}:{caseId}</c>) видаляються.
/// </summary>
internal sealed class VeteranCasePurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<VeteranCasePurged>
{
    public async Task Handle(VeteranCasePurged evt, CancellationToken ct)
    {
        foreach (var prefix in evt.RequestIds.Append(evt.CaseId).Distinct().Select(id => $"veterans:{id}:"))
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
        }
        var suffix = $":{evt.CaseId}";
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(VeteranPostKeys.Prefix) && e.DedupeKey.EndsWith(suffix)).ToListAsync(ct));
        db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(VeteranPostKeys.Prefix) && e.DedupeKey.EndsWith(suffix)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Ключі дедуплікації розсилки дописів ветеранам: <c>veterans.post:{publicationId}:{caseId}</c> — по одному на картку-одержувача.</summary>
internal static class VeteranPostKeys
{
    public const string Prefix = "veterans.post:";

    public static string Publication(Guid publicationId) => $"{Prefix}{publicationId}:";

    public static string For(Guid publicationId, Guid caseId) => $"{Prefix}{publicationId}:{caseId}";
}

/// <summary>Дописи стерто за ретенцією: листи (зокрема ще не надіслані) й повідомлення розсилки їхніх публікацій видаляються.</summary>
internal sealed class VeteranPostPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<VeteranPostPurged>
{
    public async Task Handle(VeteranPostPurged evt, CancellationToken ct)
    {
        foreach (var prefix in evt.PublicationIds.Distinct().Select(VeteranPostKeys.Publication))
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.TelegramOutbox.RemoveRange(await db.TelegramOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Нові чернетки після моніторингу (PR 3): повідомлення в застосунку всім, хто має <c>veterans.post.review</c>. Зміст публічний, юридичний замок супроводу не потрібен —
/// лише тогли veterans і veterans.monitoring. Лише кількість і посилання.
/// </summary>
internal sealed class VeteranDraftsReadyHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranDraftsReady>
{
    public async Task Handle(VeteranDraftsReady evt, CancellationToken ct)
    {
        if (evt.DraftCount > 0 && await toggles.IsEnabled(VeteransFeatureKeys.Module, ct) && await toggles.IsEnabled(VeteransFeatureKeys.Monitoring, ct))
        {
            var model = new Dictionary<string, string> { ["count"] = evt.DraftCount.ToString(System.Globalization.CultureInfo.InvariantCulture), ["link"] = "/veterans/posts" };
            VeteranTemplateCodes.EnsureModel(VeteranTemplateCodes.DraftsReady, model.Keys);
            await notifier.Send(await access.FindUsersWithPermission(VeteransPermissionCodes.PostReview, ct), VeteranTemplateCodes.DraftsReady, model,
                $"veterans.run:{evt.RunId}:drafts", ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Моніторинг не виконано (PR 3): повідомлення в застосунку тим, хто має <c>veterans.monitoring.manage</c>. Текст помилки агента не показується.</summary>
internal sealed class VeteranMonitoringFailedHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranMonitoringFailed>
{
    public async Task Handle(VeteranMonitoringFailed evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled(VeteransFeatureKeys.Module, ct) && await toggles.IsEnabled(VeteransFeatureKeys.Monitoring, ct))
        {
            var model = new Dictionary<string, string> { ["link"] = "/veterans/monitoring" };
            VeteranTemplateCodes.EnsureModel(VeteranTemplateCodes.MonitoringFailed, model.Keys);
            await notifier.Send(await access.FindUsersWithPermission(VeteransPermissionCodes.MonitoringManage, ct), VeteranTemplateCodes.MonitoringFailed, model,
                $"veterans.run:{evt.RunId}:failed", ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Розсилка погодженого допису (PR 3). Зміст і одержувачів дає <see cref="IVeteranPostDelivery"/> лише зараз (подія несе тільки id і канал); дозвіл (тогли, юридичний
/// замок, погодження, ліміт) перевіряє Veterans. Ключ дедуплікації — публікація й картка-одержувач (<c>veterans.post:{publicationId}:{caseId}</c>): повтор події
/// чи повтор розсилки не дублює лист і повідомлення, а стирання картки (<see cref="VeteranCasePurged"/>) чи допису (<see cref="VeteranPostPurged"/>) видаляє їх.
/// Шаблон і наявні ключі читаються один раз на розсилку. Порядок: листи й повідомлення в черзі (без збереження) → Veterans позначає публікацію виконаною → одне
/// збереження Notifications; якщо збереження не вдалось, повтор події знову бере одержувачів (виконана публікація допускається) і дописує пропущені.
/// </summary>
internal sealed class VeteranPublicationQueuedHandler(
    NotificationsDbContext db, IVeteranPostDelivery delivery, ExternalEmailQueue external, IRealtimePublisher realtime) : IIntegrationEventHandler<VeteranPublicationQueued>
{
    public async Task Handle(VeteranPublicationQueued evt, CancellationToken ct)
    {
        var d = await delivery.GetDelivery(evt.PublicationId, ct);
        if (d is null || !d.Allowed)
        {
            if (d is { Reason: not "not_queued" and { } reason }) await delivery.MarkFailed(evt.PublicationId, reason, ct);
            await InboxSaver.Save(db, realtime, ct);
            return;
        }
        if (d.Channel == Channels.Telegram)
        {
            await StagePost(d, ct);
            await InboxSaver.Save(db, realtime, ct);
            return;
        }
        var model = new Dictionary<string, string> { ["postTitle"] = d.Title, ["postText"] = d.Text, ["sourceUrl"] = d.SourceUrl };
        VeteranTemplateCodes.EnsureModel(VeteranTemplateCodes.Post, model.Keys);
        if (d.Channel == "email")
        {
            var mail = d.Recipients.Where(r => !string.IsNullOrWhiteSpace(r.Email)).Select(r => (r.Email!, VeteranPostKeys.For(d.PublicationId, r.CaseId))).ToList();
            await external.StageMany(VeteranTemplateCodes.Post, model, mail, ct);
        }
        else
        {
            var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Code == VeteranTemplateCodes.Post && t.Channel == Channels.InApp, ct);
            if (template is not null)
            {
                var prefix = VeteranPostKeys.Publication(d.PublicationId);
                var existing = (await db.InboxItems.AsNoTracking().Where(i => i.DedupeKey.StartsWith(prefix)).Select(i => new { i.UserId, i.DedupeKey }).ToListAsync(ct))
                    .Select(i => (i.UserId, i.DedupeKey)).ToHashSet();
                var users = existing.Select(i => i.UserId).ToHashSet();
                var title = Scribe.Render(template.Subject, model);
                var body = Scribe.Render(template.Body, model);
                foreach (var r in d.Recipients)
                {
                    // Один користувач — одне повідомлення на публікацію, навіть якщо в нього кілька карток.
                    if (r.UserId is not { } userId || !users.Add(userId)) continue;
                    db.InboxItems.Add(new InboxItem(userId, title, body, null, VeteranPostKeys.For(d.PublicationId, r.CaseId)));
                }
            }
        }
        await delivery.MarkQueued(evt.PublicationId, d.Recipients.Count, ct);
        await InboxSaver.Save(db, realtime, ct);
    }

    /// <summary>
    /// Допис у канал Telegram (ADR-0040): один рядок черги на публікацію. Публікація стає виконаною лише після надсилання (<see cref="TelegramProcessor"/>), а повтор
    /// після збою повертає в чергу той самий рядок.
    /// </summary>
    private async Task StagePost(VeteranPostDelivery d, CancellationToken ct)
    {
        if (d.Text.Length > Domain.TelegramRules.MaxText)
        {
            await delivery.MarkFailed(d.PublicationId, "telegram_too_long", ct);
            return;
        }
        var key = $"{VeteranPostKeys.Publication(d.PublicationId)}channel";
        var item = await db.TelegramOutbox.FirstOrDefaultAsync(m => m.DedupeKey == key, ct);
        if (item is null) db.TelegramOutbox.Add(TelegramOutboxItem.ToVeteransChannel(d.PublicationId, d.Text, key));
        else if (item.Status is TelegramStatuses.Failed or TelegramStatuses.Skipped) item.Requeue();
    }
}
