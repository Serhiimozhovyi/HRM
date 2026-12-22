using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>Оцінка 360 (зріз 4 розвитку): запрошення, нагадування й відкритий результат. Без ПІБ, назв сесій і оцінок: лист — канал витоку (SDR-0001).</summary>
internal static class AssessmentNotices
{
    public static async Task Invite(DevelopmentNotifier notifier, ILearningNoticeDirectory directory, Guid sessionId, Guid userId, string code, string dedupe, CancellationToken ct)
    {
        // Анкету вже заповнено чи сесію завершено до доставки — повідомлення не потрібне.
        if (!await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Assessment) || await directory.AssessmentInvitation(sessionId, userId, ct) is not { } n) return;
        await notifier.Send(await notifier.Users([userId], ct), code,
            new Dictionary<string, string> { ["count"] = n.Pending.ToString(System.Globalization.CultureInfo.InvariantCulture), ["date"] = DevelopmentNotifier.Date(n.EndsOn), ["link"] = "/me/assessments" },
            dedupe, ct);
    }
}

internal sealed class AssessmentRequestedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, ILearningNoticeDirectory directory, IRealtimePublisher realtime)
    : IIntegrationEventHandler<AssessmentRequested>
{
    public async Task Handle(AssessmentRequested evt, CancellationToken ct)
    {
        await AssessmentNotices.Invite(notifier, directory, evt.SessionId, evt.UserId, DevelopmentTemplateCodes.AssessmentRequested,
            $"development:assessment:{evt.SessionId}:requested:{evt.UserId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class AssessmentDueHandler(NotificationsDbContext db, DevelopmentNotifier notifier, ILearningNoticeDirectory directory, IRealtimePublisher realtime)
    : IIntegrationEventHandler<AssessmentDue>
{
    public async Task Handle(AssessmentDue evt, CancellationToken ct)
    {
        await AssessmentNotices.Invite(notifier, directory, evt.SessionId, evt.UserId, DevelopmentTemplateCodes.AssessmentDue,
            $"development:assessment:{evt.SessionId}:due:{evt.EndsOn:yyyy-MM-dd}:{evt.UserId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class AssessmentReleasedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, ILearningNoticeDirectory directory, IRealtimePublisher realtime)
    : IIntegrationEventHandler<AssessmentReleased>
{
    public async Task Handle(AssessmentReleased evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Assessment) && await directory.AssessmentResultUser(evt.SubjectId, ct) is { } user)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.AssessmentReleased, new Dictionary<string, string> { ["link"] = "/me/assessments" },
                $"development:assessment-result:{evt.SubjectId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Сесію скасовано або видалено ретенцією: повідомлення й листи про неї видаляються.</summary>
internal sealed class AssessmentsPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<AssessmentsPurged>
{
    public async Task Handle(AssessmentsPurged evt, CancellationToken ct)
    {
        foreach (var prefix in evt.SessionIds.Select(id => $"development:assessment:{id}:").Concat(evt.SubjectIds.Select(id => $"development:assessment-result:{id}")))
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}
