using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

/// <summary>
/// Сповіщення розвитку персоналу. Події несуть лише id і коди; назву курсу, дедлайн, підрозділ і кількості дають <see cref="ILearningNoticeDirectory"/>.
/// Лист керівнику містить лише кількості (без ПІБ). Нагадування працівнику — лише з тоглом <c>development.reminders</c> і обліковим записом.
/// </summary>
internal sealed class DevelopmentNotifier(OnboardingNotifier notifier, ILearningNoticeDirectory directory, IAccessDirectory access, IFeatureToggles toggles)
{
    public async Task<bool> On(params string[] keys)
    {
        foreach (var key in keys)
            if (!await toggles.IsEnabled(key)) return false;
        return true;
    }

    public Task<LearningNotice?> Notice(Guid assignmentId, CancellationToken ct) => directory.Get(assignmentId, ct);

    public Task<LearningTeamDigestInfo?> Digest(Guid userId, CancellationToken ct) => directory.TeamDigest(userId, ct);

    public Task<LearningRequestNotice?> Request(Guid id, CancellationToken ct) => directory.Request(id, ct);

    public Task<LearningProgramNotice?> Program(Guid enrolmentId, CancellationToken ct) => directory.Program(enrolmentId, ct);

    public async Task<List<UserRef>> Users(IEnumerable<Guid?> ids, CancellationToken ct) => await notifier.Users(ids, ct);

    public Task<IReadOnlyList<UserRef>> Handlers(Guid departmentId, CancellationToken ct) => access.FindUsersByPermission(DevelopmentPermissionCodes.RequestHandle, departmentId, ct);

    public Task Send(IEnumerable<UserRef> users, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        DevelopmentTemplateCodes.EnsureModel(code, model.Keys);
        return notifier.Send(users, code, model, dedupe, ct);
    }

    public static string Date(DateOnly? d) => OnboardingNotifier.Date(d);
}

internal sealed class LearningAssignedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<LearningAssigned>
{
    public async Task Handle(LearningAssigned evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Notice(evt.AssignmentId, ct) is { UserId: { } user, IsActive: true } n)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.Assigned,
                new Dictionary<string, string> { ["course"] = n.CourseTitle, ["date"] = DevelopmentNotifier.Date(n.DueOn), ["link"] = "/me/learning" },
                $"development:{n.AssignmentId}:assigned", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class LearningDueSoonHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime, TimeProvider time) : IIntegrationEventHandler<LearningDueSoon>
{
    public async Task Handle(LearningDueSoon evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Notice(evt.AssignmentId, ct) is { UserId: { } user, IsActive: true } n)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            var days = n.DueOn is { } due ? Math.Max(0, due.DayNumber - today.DayNumber) : 0;
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.DueSoon,
                new Dictionary<string, string> { ["course"] = n.CourseTitle, ["date"] = DevelopmentNotifier.Date(n.DueOn), ["days"] = days.ToString(), ["link"] = "/me/learning" },
                $"development:{n.AssignmentId}:due-soon", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class LearningOverdueHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<LearningOverdue>
{
    public async Task Handle(LearningOverdue evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Notice(evt.AssignmentId, ct) is { UserId: { } user, IsActive: true } n)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.Overdue,
                new Dictionary<string, string> { ["course"] = n.CourseTitle, ["date"] = DevelopmentNotifier.Date(n.DueOn), ["link"] = "/me/learning" },
                $"development:{n.AssignmentId}:overdue", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class LearningTeamDigestHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<LearningTeamDigest>
{
    public async Task Handle(LearningTeamDigest evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Digest(evt.UserId, ct) is { } info)
            // Лише кількості: без ПІБ (SDR-0001, лист — канал витоку).
            await notifier.Send(await notifier.Users([evt.UserId], ct), DevelopmentTemplateCodes.TeamDigest,
                new Dictionary<string, string>
                {
                    ["count"] = info.Overdue.ToString(), ["no_account"] = info.WithoutAccount.ToString(), ["department"] = info.DepartmentName, ["link"] = "/development/team"
                }, $"development:digest:{evt.UserId}:{evt.Week}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class LearningRequestReceivedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<LearningRequestReceived>
{
    public async Task Handle(LearningRequestReceived evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.HrRequests) && await notifier.Request(evt.LearningRequestId, ct) is { } n)
            await notifier.Send(await notifier.Handlers(evt.DepartmentId, ct), DevelopmentTemplateCodes.Request,
                new Dictionary<string, string> { ["course"] = n.Number, ["department"] = n.DepartmentName, ["link"] = $"/development/requests/{n.LearningRequestId}" },
                $"development:request:{n.LearningRequestId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Запис на програму: один лист і одне повідомлення на запис (курси запису власних <c>development.assigned</c> не мають). Лише з нагадуваннями й обліковим записом.</summary>
internal sealed class LearningProgramAssignedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<LearningProgramAssigned>
{
    public async Task Handle(LearningProgramAssigned evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Program(evt.ProgramEnrolmentId, ct) is { UserId: { } user, IsActive: true } n)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.ProgramAssigned,
                new Dictionary<string, string>
                {
                    ["program"] = n.ProgramTitle, ["count"] = n.Courses.ToString(), ["date"] = DevelopmentNotifier.Date(n.DueOn), ["link"] = "/me/learning"
                }, $"development:program:{n.EnrolmentId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція прибрала призначення: повідомлення й листи про них видаляються (ключі містять id призначення).</summary>
internal sealed class LearningPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<LearningPurged>
{
    public async Task Handle(LearningPurged evt, CancellationToken ct)
    {
        var keys = evt.AssignmentIds.SelectMany(id => new[] { $"development:{id}:assigned", $"development:{id}:due-soon", $"development:{id}:overdue" }).ToList();
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        db.InboxItems.RemoveRange(await db.InboxItems.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
}
