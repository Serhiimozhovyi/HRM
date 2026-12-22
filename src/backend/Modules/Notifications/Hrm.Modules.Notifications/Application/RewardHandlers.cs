using System.Globalization;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

/// <summary>«Ваша загальна винагорода» надіслана → працівнику повідомлення в застосунку: лише рік і посилання, без сум. Листа немає (Q-365).</summary>
internal sealed class RewardStatementSentHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<RewardStatementSent>
{
    public async Task Handle(RewardStatementSent evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled(CompensationFeatureKeys.Rewards, ct)
            && (await access.FindActiveUsersByEmployees([evt.PersonId], ct)).TryGetValue(evt.PersonId, out var user))
            await notifier.Send(await notifier.Users([user], ct), CompensationTemplateCodes.RewardSent,
                new Dictionary<string, string> { ["year"] = evt.Year.ToString(CultureInfo.InvariantCulture), ["link"] = "/me/rewards" },
                $"compensation.reward:{evt.StatementId}:{evt.Version}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}
