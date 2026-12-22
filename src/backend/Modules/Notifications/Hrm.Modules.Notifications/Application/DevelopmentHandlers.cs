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

    public Task<LearningPlanNotice?> Plan(Guid idpId, CancellationToken ct) => directory.Plan(idpId, ct);

    public Task<TrainingEventAudience?> TrainingAudience(Guid eventId, CancellationToken ct) => directory.TrainingAudience(eventId, ct);

    public Task<TrainingEventRecipient?> TrainingRecipient(Guid eventId, Guid personId, CancellationToken ct) => directory.TrainingRecipient(eventId, personId, ct);

    /// <summary>Змінні заходу: дата й час — за Києвом; місце й посилання — текст, який задав адміністратор навчання.</summary>
    public static Dictionary<string, string> EventModel(TrainingEventNotice n, string link)
    {
        var at = TimeZoneInfo.ConvertTime(n.StartsAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        return new Dictionary<string, string>
        {
            ["course"] = n.CourseTitle, ["date"] = at.ToString("dd.MM.yyyy"), ["time"] = at.ToString("HH:mm"), ["place"] = n.Location ?? "—", ["link_text"] = n.OnlineLinkText ?? "—", ["link"] = link
        };
    }

    public static string LeadLink(Guid eventId) => $"/development/my-events/{eventId}";

    public async Task<List<UserRef>> Users(IEnumerable<Guid?> ids, CancellationToken ct) => await notifier.Users(ids, ct);

    /// <summary>Файл місячного звіту — про всю компанію, тож адресати — лише з областю «все».</summary>
    public Task<IReadOnlyList<UserRef>> ReportReaders(CancellationToken ct) => access.FindUsersByPermissionInAllScope(DevelopmentPermissionCodes.EventsReport, ct);

    public Task<IReadOnlyList<UserRef>> Handlers(Guid departmentId, CancellationToken ct) => access.FindUsersByPermission(DevelopmentPermissionCodes.RequestHandle, departmentId, ct);

    /// <summary>
    /// Власник ІПР досі може його вести: не сам працівник плану і має <c>development.idp.manage</c> з областю, що охоплює підрозділ плану. Інакше нагадування
    /// не надсилається (власник утратив доступ — план «без власника», його перегляд бачать у вхідних тримачі області).
    /// </summary>
    public async Task<bool> OwnerCanManage(LearningPlanNotice n, CancellationToken ct) =>
        n.OwnerUserId != n.PersonUserId
        && (await access.FindUsersByPermission(DevelopmentPermissionCodes.IdpManage, n.DepartmentId, ct)).Any(u => u.UserId == n.OwnerUserId);

    public Task Send(IEnumerable<UserRef> users, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct, bool email = true)
    {
        DevelopmentTemplateCodes.EnsureModel(code, model.Keys);
        return notifier.Send(users, code, model, dedupe, ct, email);
    }

    public static string Date(DateOnly? d) => OnboardingNotifier.Date(d);
}

internal sealed class LearningAssignedHandler(
    NotificationsDbContext db, DevelopmentNotifier notifier, TelegramNotifier telegram, IRealtimePublisher realtime, TimeProvider time) : IIntegrationEventHandler<LearningAssigned>
{
    public async Task Handle(LearningAssigned evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Notice(evt.AssignmentId, ct) is { IsActive: true } n)
        {
            var key = $"development:{n.AssignmentId}:assigned";
            if (n.UserId is { } user)
                await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.Assigned,
                    new Dictionary<string, string> { ["course"] = n.CourseTitle, ["date"] = DevelopmentNotifier.Date(n.DueOn), ["link"] = "/me/learning" }, key, ct);
            var model = new Dictionary<string, string> { ["course"] = Domain.TelegramRules.Course(n.CourseTitle) };
            if (n.DueOn is { } due) model["date"] = DevelopmentNotifier.Date(due);
            await telegram.Stage(new TelegramRecipient(n.UserId, n.PersonId), DevelopmentTemplateCodes.Assigned, model, key, time.GetUtcNow().AddDays(3), ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class LearningDueSoonHandler(
    NotificationsDbContext db, DevelopmentNotifier notifier, TelegramNotifier telegram, IRealtimePublisher realtime, TimeProvider time) : IIntegrationEventHandler<LearningDueSoon>
{
    public async Task Handle(LearningDueSoon evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Reminders) && await notifier.Notice(evt.AssignmentId, ct) is { IsActive: true } n)
        {
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            var days = n.DueOn is { } due ? Math.Max(0, due.DayNumber - today.DayNumber) : 0;
            var key = $"development:{n.AssignmentId}:due-soon";
            if (n.UserId is { } user)
                await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.DueSoon,
                    new Dictionary<string, string> { ["course"] = n.CourseTitle, ["date"] = DevelopmentNotifier.Date(n.DueOn), ["days"] = days.ToString(), ["link"] = "/me/learning" }, key, ct);
            if (n.DueOn is { } dueOn)
                await telegram.Stage(new TelegramRecipient(n.UserId, n.PersonId), DevelopmentTemplateCodes.DueSoon,
                    new Dictionary<string, string> { ["course"] = Domain.TelegramRules.Course(n.CourseTitle), ["date"] = DevelopmentNotifier.Date(dueOn) }, key, TelegramTime.EndOf(dueOn), ct);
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

/// <summary>
/// ІПР активовано: працівнику — лист і повідомлення (лише кінець періоду й посилання; назва плану — вільний текст, у листи не йде). Лише з тоглами development і
/// development.idp та обліковим записом.
/// </summary>
internal sealed class DevelopmentPlanActivatedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<DevelopmentPlanActivated>
{
    public async Task Handle(DevelopmentPlanActivated evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Idp) && await notifier.Plan(evt.IdpId, ct) is { PersonUserId: { } user, IsActive: true } n)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.IdpActivated,
                new Dictionary<string, string> { ["date"] = DevelopmentNotifier.Date(n.PeriodTo), ["link"] = "/me/idp" },
                $"development:idp:{n.IdpId}:activated", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Зміст активного ІПР змінився: лише повідомлення в застосунку (без листа і без назви плану), не частіше разу на день (ключ з датою).</summary>
internal sealed class DevelopmentPlanUpdatedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<DevelopmentPlanUpdated>
{
    public async Task Handle(DevelopmentPlanUpdated evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Idp) && await notifier.Plan(evt.IdpId, ct) is { PersonUserId: { } user, IsActive: true } n)
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.IdpUpdated,
                new Dictionary<string, string> { ["date"] = DevelopmentNotifier.Date(n.PeriodTo), ["link"] = "/me/idp" }, $"development:idp:{n.IdpId}:updated:{evt.Day:yyyy-MM-dd}", ct,
                email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Перегляд ІПР наближається: власнику плану (якщо він досі власник, дата та сама, він не працівник плану й досі має <c>development.idp.manage</c> в області
/// плану) — лист і повідомлення з підрозділом і датою, без назви плану й ПІБ.
/// </summary>
internal sealed class DevelopmentPlanReviewDueHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<DevelopmentPlanReviewDue>
{
    public async Task Handle(DevelopmentPlanReviewDue evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Idp) && await notifier.Plan(evt.IdpId, ct) is { IsActive: true } n
            && n.OwnerUserId == evt.UserId && n.NextReviewOn == evt.NextReviewOn && await notifier.OwnerCanManage(n, ct))
            await notifier.Send(await notifier.Users([evt.UserId], ct), DevelopmentTemplateCodes.IdpReviewDue,
                new Dictionary<string, string> { ["department"] = n.DepartmentName, ["date"] = DevelopmentNotifier.Date(n.NextReviewOn), ["link"] = $"/development/idps/{n.IdpId}" },
                $"development:idp:{n.IdpId}:review:{evt.NextReviewOn:yyyy-MM-dd}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція прибрала ІПР: повідомлення й листи про них видаляються (ключі <c>development:idp:{id}:…</c>).</summary>
internal sealed class DevelopmentPlansPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<DevelopmentPlansPurged>
{
    public async Task Handle(DevelopmentPlansPurged evt, CancellationToken ct)
    {
        foreach (var id in evt.IdpIds)
        {
            var prefix = $"development:idp:{id}:";
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith(prefix)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Ретенція прибрала призначення: повідомлення й листи про них видаляються (ключі містять id призначення).</summary>
internal sealed class LearningPurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<LearningPurged>
{
    public async Task Handle(LearningPurged evt, CancellationToken ct)
    {
        var keys = evt.AssignmentIds.SelectMany(id => new[] { $"development:{id}:assigned", $"development:{id}:due-soon", $"development:{id}:overdue" }).ToList();
        db.TelegramOutbox.RemoveRange(await db.TelegramOutbox.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        db.InboxItems.RemoveRange(await db.InboxItems.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Нагадування про захід (ТЗ 8, БВ-14): учаснику — коли й де; відповідальному — ще кількість учасників і скільки з них без облікового запису (ПІБ — лише в HRM).
/// У Telegram — лише кроки за день і за годину, без місця (вільний текст) і без кількостей. Захід перенесли, скасували чи він почався до доставки події — не надсилається.
/// </summary>
internal sealed class TrainingEventReminderHandler(NotificationsDbContext db, DevelopmentNotifier notifier, TelegramNotifier telegram, IRealtimePublisher realtime) : IIntegrationEventHandler<TrainingEventReminder>
{
    public async Task Handle(TrainingEventReminder evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Events, DevelopmentFeatureKeys.Reminders)
            && await notifier.TrainingRecipient(evt.EventId, evt.PersonId, ct) is { } r && r.Event.Status == "planned" && r.Event.Version == evt.Version)
        {
            var model = DevelopmentNotifier.EventModel(r.Event, r.Lead ? DevelopmentNotifier.LeadLink(evt.EventId) : "/me/learning");
            if (r.Lead)
            {
                model["count"] = r.Event.Participants.ToString();
                model["no_account"] = r.Event.WithoutAccount.ToString();
            }
            var key = $"development:event:{evt.EventId}:{evt.PersonId}:{evt.Step}:{evt.Version}";
            if (r.UserId is { } user)
                await notifier.Send(await notifier.Users([user], ct), r.Lead ? DevelopmentTemplateCodes.EventReminderLead : DevelopmentTemplateCodes.EventReminder, model, key, ct);
            if (TrainingEventReminder.MessengerSteps.Contains(evt.Step))
                await telegram.Stage(new TelegramRecipient(r.UserId, evt.PersonId), DevelopmentTemplateCodes.EventReminder,
                    new Dictionary<string, string> { ["course"] = Domain.TelegramRules.Course(r.Event.CourseTitle), ["date"] = model["date"], ["time"] = model["time"] }, key, r.Event.StartsAt, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Просять оцінити проведений захід: учаснику, раз на захід. Факт вилучили до доставки — не надсилається.</summary>
internal sealed class TrainingRatingRequestedHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<TrainingRatingRequested>
{
    public async Task Handle(TrainingRatingRequested evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Events, DevelopmentFeatureKeys.Reminders, DevelopmentFeatureKeys.Rating)
            && await notifier.TrainingRecipient(evt.EventId, evt.PersonId, ct) is { UserId: { } user, Lead: false } r && r.Event.Status == "done")
        {
            var model = DevelopmentNotifier.EventModel(r.Event, "/me/learning");
            await notifier.Send(await notifier.Users([user], ct), DevelopmentTemplateCodes.RatingRequested,
                new Dictionary<string, string> { ["course"] = model["course"], ["date"] = model["date"], ["link"] = model["link"] }, $"development:event:{evt.EventId}:rate", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Захід перенесено: учасникам і відповідальному, раз на перенесення. Наступне перенесення чи скасування до доставки — це повідомлення зайве.</summary>
internal sealed class TrainingEventRescheduledHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<TrainingEventRescheduled>
{
    public async Task Handle(TrainingEventRescheduled evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Events, DevelopmentFeatureKeys.Reminders)
            && await notifier.TrainingAudience(evt.EventId, ct) is { } a && a.Event.Version == evt.Version && a.Event.Status != "cancelled")
            await TrainingEventBroadcast.Send(notifier, a, DevelopmentTemplateCodes.EventRescheduled, $"development:event:{evt.EventId}:rescheduled:{evt.Version}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Захід скасовано: учасникам і відповідальному.</summary>
internal sealed class TrainingEventCancelledHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<TrainingEventCancelled>
{
    public async Task Handle(TrainingEventCancelled evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Events, DevelopmentFeatureKeys.Reminders)
            && await notifier.TrainingAudience(evt.EventId, ct) is { } a && a.Event.Status == "cancelled")
            await TrainingEventBroadcast.Send(notifier, a, DevelopmentTemplateCodes.EventCancelled, $"development:event:{evt.EventId}:cancelled:{evt.Version}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Місячний звіт готовий: лише місяць, версія й посилання.</summary>
internal sealed class TrainingMonthlyReportReadyHandler(NotificationsDbContext db, DevelopmentNotifier notifier, IRealtimePublisher realtime) : IIntegrationEventHandler<TrainingMonthlyReportReady>
{
    public async Task Handle(TrainingMonthlyReportReady evt, CancellationToken ct)
    {
        if (await notifier.On(DevelopmentFeatureKeys.Module, DevelopmentFeatureKeys.Events) && DateOnly.TryParseExact(evt.Month + "-01", "yyyy-MM-dd", out var month))
            await notifier.Send(await notifier.ReportReaders(ct), evt.Corrected ? DevelopmentTemplateCodes.MonthlyReportCorrected : DevelopmentTemplateCodes.MonthlyReport,
                new Dictionary<string, string> { ["month"] = month.ToString("MM.yyyy"), ["version"] = evt.Version.ToString(), ["link"] = "/development/reports" },
                $"development:monthly-report:{evt.Month}:{evt.Version}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal static class TrainingEventBroadcast
{
    public static async Task Send(DevelopmentNotifier notifier, TrainingEventAudience a, string code, string dedupe, CancellationToken ct)
    {
        await notifier.Send(await notifier.Users(a.ParticipantUserIds.Select(u => (Guid?)u), ct), code, DevelopmentNotifier.EventModel(a.Event, "/me/learning"), dedupe, ct);
        if (a.ResponsibleUserId is { } lead)
            await notifier.Send(await notifier.Users([lead], ct), code, DevelopmentNotifier.EventModel(a.Event, DevelopmentNotifier.LeadLink(a.Event.EventId)), dedupe, ct);
    }
}
