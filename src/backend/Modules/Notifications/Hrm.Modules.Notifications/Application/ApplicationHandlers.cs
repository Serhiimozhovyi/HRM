using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

public static class ApplicationNoticeCodes
{
    public const string Decided = "application.manager-decided";
    public const string SecurityChecked = "application.security-checked";
}

/// <summary>
/// Наступному виконавцю по кандидату: рішення керівника — рекрутеру, висновок служби безпеки — рекрутеру й керівнику. Лише в застосунку; ПІБ, самого
/// рішення й висновку в тексті немає — їх видно на картці найму за правами.
/// </summary>
internal sealed class ApplicationNotifier(OnboardingNotifier notifier, IApplicationNoticeDirectory directory)
{
    public async Task Send(Guid applicationId, string code, Guid sourceId, Guid? author, bool managers, CancellationToken ct)
    {
        if (await directory.Get(applicationId, ct) is not { } n) return;
        var recipients = (managers ? n.Recruiters.Concat(n.Managers) : n.Recruiters).Where(u => u != author).Select(u => (Guid?)u);
        await notifier.Send(await notifier.Users(recipients, ct), code, new Dictionary<string, string>
        {
            ["vacancy"] = n.VacancyTitle, ["department"] = n.DepartmentName, ["link"] = $"/recruiting/applications/{n.ApplicationId}"
        }, $"{code}:{sourceId}", ct, email: false);
    }
}

internal sealed class ApplicationDecidedHandler(NotificationsDbContext db, ApplicationNotifier notices, IRealtimePublisher realtime)
    : IIntegrationEventHandler<ApplicationDecided>
{
    public async Task Handle(ApplicationDecided evt, CancellationToken ct)
    {
        await notices.Send(evt.ApplicationId, ApplicationNoticeCodes.Decided, evt.DecisionId, evt.ByUserId, managers: false, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class SecurityCheckRecordedHandler(NotificationsDbContext db, ApplicationNotifier notices, IRealtimePublisher realtime)
    : IIntegrationEventHandler<SecurityCheckRecorded>
{
    public async Task Handle(SecurityCheckRecorded evt, CancellationToken ct)
    {
        await notices.Send(evt.ApplicationId, ApplicationNoticeCodes.SecurityChecked, evt.CheckId, evt.ByUserId, managers: true, ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}
