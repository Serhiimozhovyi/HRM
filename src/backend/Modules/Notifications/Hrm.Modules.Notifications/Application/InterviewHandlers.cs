using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;

namespace Hrm.Modules.Notifications.Application;

public static class InterviewTemplateCodes
{
    public const string Staff = "recruiting.interview.";
    public const string Candidate = "recruiting.interview.candidate.";
    public const string Reminder = "reminder";
}

/// <summary>
/// Сповіщення про співбесіди (БВ-14): учасники й організатор — у застосунку й листом; кандидат — листом, якщо рекрутер цього не вимкнув і
/// ввімкнено <c>recruiting.letters</c>. Внутрішня примітка й причина скасування в повідомлення не потрапляють.
/// </summary>
internal sealed class InterviewNotifier(
    NotificationsDbContext db, OnboardingNotifier notifier, ExternalEmailQueue external, IInterviewNoticeDirectory directory, IFeatureToggles toggles,
    IRealtimePublisher realtime) : IIntegrationEventHandler<InterviewChanged>, IIntegrationEventHandler<InterviewReminder>
{
    private const string Planned = "planned";

    public Task Handle(InterviewChanged evt, CancellationToken ct) => Notify(evt.InterviewId, evt.Sequence, evt.Change, evt.RemovedUserIds, ct);

    public Task Handle(InterviewReminder evt, CancellationToken ct) => Notify(evt.InterviewId, evt.Sequence, InterviewTemplateCodes.Reminder, [], ct);

    private async Task Notify(Guid interviewId, int sequence, string change, IReadOnlyList<Guid> removed, CancellationToken ct)
    {
        // Запізніла доставка: час уже змінили або скасували, про чинний стан скаже подія з новішим номером.
        if (await toggles.IsEnabled(RecruitingFeatureKeys.Interviews, ct) && await directory.Get(interviewId, ct) is { } n && n.Sequence == sequence
            && (change == InterviewChanges.Cancelled || n.Status == Planned))
        {
            var model = new Dictionary<string, string>
            {
                ["candidate_name"] = n.CandidateName, ["vacancy"] = n.VacancyTitle, ["department"] = n.DepartmentName, ["time"] = n.When,
                ["place"] = n.Place ?? n.Format switch { "phone" => "телефоном", "office" => "в офісі", _ => "онлайн, посилання надішлемо окремо" },
                ["link"] = $"/recruiting/applications/{n.ApplicationId}"
            };
            var key = $"{interviewId}:{sequence}";
            var code = InterviewTemplateCodes.Staff + change;
            await notifier.Send(await notifier.Users(n.UserIds.Select(id => (Guid?)id), ct), code, model, $"{code}:{key}", ct);
            if (removed.Count > 0)
            {
                var cancelled = InterviewTemplateCodes.Staff + InterviewChanges.Cancelled;
                await notifier.Send(await notifier.Users(removed.Except(n.UserIds).Select(id => (Guid?)id), ct), cancelled, model, $"{cancelled}:{key}", ct);
            }
            if (n.NotifyCandidate && !string.IsNullOrWhiteSpace(n.CandidateEmail) && await toggles.IsEnabled(RecruitingTemplateCodes.LettersToggle, ct))
            {
                var letter = InterviewTemplateCodes.Candidate + change;
                model.Remove("link");
                await external.Stage(letter, n.CandidateEmail, model, $"{letter}:{key}", false, ct);
            }
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}
