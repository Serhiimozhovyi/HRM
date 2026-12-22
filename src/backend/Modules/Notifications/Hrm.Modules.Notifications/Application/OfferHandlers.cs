using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

public static class OfferTemplateCodes
{
    public const string ApprovalRequested = "recruiting.offer.approval-requested";
    public const string Approved = "recruiting.offer.approved";
    public const string Returned = "recruiting.offer.returned";
}

/// <summary>
/// Сповіщення про офер (БВ-ОФ-5): посада, підрозділ і посилання — без ПІБ кандидата, окладу, умов і коментарів. Адресатів визначає Recruiting
/// (<see cref="IOfferNoticeDirectory"/>) за тими самими правилами, що й право на рішення.
/// </summary>
internal sealed class OfferNotifier(OnboardingNotifier notifier, IOfferNoticeDirectory directory, IFeatureToggles toggles)
{
    public async Task<OfferNotice?> Notice(Guid offerId, CancellationToken ct) =>
        await toggles.IsEnabled(RecruitingFeatureKeys.Offer, ct) ? await directory.Get(offerId, ct) : null;

    public async Task Send(IEnumerable<Guid> userIds, string code, OfferNotice n, CancellationToken ct) =>
        await notifier.Send(await notifier.Users(userIds.Select(id => (Guid?)id), ct), code, new Dictionary<string, string>
        {
            ["position"] = n.PositionName, ["department"] = n.DepartmentName, ["link"] = $"/recruiting/offers/{n.ApplicationId}"
        }, $"{code}:{n.OfferId}", ct);
}

internal sealed class OfferSubmittedNotice(NotificationsDbContext db, OfferNotifier offers, IRealtimePublisher realtime) : IIntegrationEventHandler<OfferSubmitted>
{
    public async Task Handle(OfferSubmitted evt, CancellationToken ct)
    {
        if (await offers.Notice(evt.OfferId, ct) is { } n) await offers.Send(n.Approvers, OfferTemplateCodes.ApprovalRequested, n, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OfferDecidedNotice(NotificationsDbContext db, OfferNotifier offers, IRealtimePublisher realtime) : IIntegrationEventHandler<OfferDecided>
{
    private const string OfferApproved = "approved";

    public async Task Handle(OfferDecided evt, CancellationToken ct)
    {
        // ТЗ-Р 6.2: про погоджений офер дізнаються рекрутер і керівник; повернутий доопрацьовує рекрутер.
        // Запізніла доставка: погоджений офер могли вже скасувати, «можна надсилати» було б неправдою.
        if (await offers.Notice(evt.OfferId, ct) is { } n && (!evt.Approved || n.Status == OfferApproved))
            await offers.Send(evt.Approved ? n.Recruiters.Concat(n.Managers) : n.Recruiters, evt.Approved ? OfferTemplateCodes.Approved : OfferTemplateCodes.Returned, n, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}
