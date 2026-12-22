using System.Globalization;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Engagement.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Запрошення й нагадування про eNPS усім учасникам з обліковим записом, незалежно від того, хто вже відповів: система цього не розголошує.</summary>
internal sealed class EnpsNotices(
    NotificationsDbContext db, OnboardingNotifier notifier, ISurveyAudience surveys, IAccessDirectory access, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<EnpsOpened>, IIntegrationEventHandler<EnpsReminder>
{
    public Task Handle(EnpsOpened evt, CancellationToken ct) => Send(evt.SurveyId, EngagementTemplateCodes.EnpsOpened, ct);

    public Task Handle(EnpsReminder evt, CancellationToken ct) => Send(evt.SurveyId, EngagementTemplateCodes.EnpsReminder, ct);

    private async Task Send(Guid surveyId, string template, CancellationToken ct)
    {
        if (await toggles.IsEnabled(EngagementFeatureKeys.Enps, ct) && await surveys.Get(surveyId, ct) is { } audience)
            foreach (var chunk in audience.PersonIds.Chunk(500))
            {
                var users = (await access.FindActiveUsersByEmployees(chunk, ct)).Values;
                await notifier.Send(await notifier.Users(users.Select(u => (Guid?)u), ct), template,
                    new Dictionary<string, string> { ["ends_on"] = audience.EndsOn.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), ["link"] = "/me/survey" },
                    $"{template}:{surveyId}", ct, email: false);
            }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Нагадування власнику про подію календаря: лише вид і час, назву видно на сторінці календаря.</summary>
internal sealed class AgendaReminderHandler(NotificationsDbContext db, OnboardingNotifier notifier, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<AgendaReminder>
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public async Task Handle(AgendaReminder evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled(EngagementFeatureKeys.Agenda, ct))
        {
            var at = TimeZoneInfo.ConvertTime(evt.StartsAt, Kyiv);
            await notifier.Send(await notifier.Users([evt.UserId], ct), EngagementTemplateCodes.AgendaReminder,
                new Dictionary<string, string>
                {
                    ["kind"] = evt.Kind == "meeting" ? "зустріч" : "задача", ["at"] = at.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                    ["link"] = $"/manager/agenda?date={at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"
                },
                $"{EngagementTemplateCodes.AgendaReminder}:{evt.ItemId}:{evt.StartsAt.ToUnixTimeSeconds()}", ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Звернення «маю намір звільнитися» → HR-партнерам підрозділу: без імені й підрозділу, бо екран сповіщень можуть побачити інші (ADR-0041).</summary>
internal sealed class LeaveIntentHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, ILeaveIntentAudience audience, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<LeaveIntentSubmitted>
{
    public async Task Handle(LeaveIntentSubmitted evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled(OnboardingFeatureKeys.LeaveIntent, ct))
            await notifier.Send(await notifier.Users((await audience.Readers(evt.IntentId, ct)).Select(u => (Guid?)u), ct), EngagementTemplateCodes.LeaveIntent,
                new Dictionary<string, string> { ["link"] = $"/offboarding/intents?id={evt.IntentId}" }, $"{EngagementTemplateCodes.LeaveIntent}:{evt.IntentId}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}
