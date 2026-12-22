using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class HrControlNoticeCodes
{
    public const string DeadlineHr = "hr-deadlines.hr";
    public const string DeadlineManager = "hr-deadlines.manager";
    public const string DataIssue = "hr-data.issue";
    public const string PersonalDataReminder = "hr-admin.personal-data-reminder";
}

/// <summary>
/// Сповіщення кадрових строків, військового обліку й перевірки даних. Події несуть лише id і коди; адресатів, назву підрозділу, вид і посилання
/// дає <see cref="IHrControlNoticeDirectory"/>. Тексти без ПІБ, статусу військового обліку, ТЦК і реквізитів; модель військових шаблонів
/// перевіряється білим списком ключів. Тогли вимкнено — нічого не надсилається.
/// </summary>
internal sealed class HrControlNotifier(OnboardingNotifier notifier, IAccessDirectory access, IHrControlNoticeDirectory directory, IFeatureToggles toggles, TimeProvider time)
{
    public Task<bool> Enabled(string area, CancellationToken ct) =>
        toggles.IsEnabled(area == DeadlineAreas.Military ? HrControlFeatureKeys.Military : HrControlFeatureKeys.Deadlines, ct);

    public Task<bool> On(string key, CancellationToken ct) => toggles.IsEnabled(key, ct);

    public Task<HrControlStepNotice?> Step(Guid deadlineId, int threshold, CancellationToken ct) => directory.GetStep(deadlineId, threshold, ct);
    public Task<HrControlTaskNotice?> Task(Guid taskId, CancellationToken ct) => directory.GetTask(taskId, ct);
    public Task<int> Count(Guid userId, DateOnly day, CancellationToken ct) => directory.CountOpenedTasks(userId, day, ct);

    public DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    public static string TemplateOf(string area, string audience) => area == DeadlineAreas.Military
        ? audience switch
        {
            DeadlineAudiences.MilitaryTask => MilitaryTemplateCodes.Task,
            DeadlineAudiences.MilitaryRepeat => MilitaryTemplateCodes.Repeat,
            DeadlineAudiences.MilitaryManager => MilitaryTemplateCodes.Manager,
            DeadlineAudiences.MilitaryLead => MilitaryTemplateCodes.Lead,
            _ => MilitaryTemplateCodes.Expired
        }
        : audience == DeadlineAudiences.Manager ? HrControlNoticeCodes.DeadlineManager : HrControlNoticeCodes.DeadlineHr;

    public async Task Send(IEnumerable<Guid> userIds, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        MilitaryTemplateCodes.EnsureModel(code, model.Keys);
        var users = (await access.GetUsers(userIds.Distinct().ToList(), ct)).ToList();
        await notifier.Send(users, code, model, dedupe, ct);
    }
}

internal sealed class HrDeadlineStepReachedHandler(NotificationsDbContext db, HrControlNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrDeadlineStepReached>
{
    public async Task Handle(HrDeadlineStepReached evt, CancellationToken ct)
    {
        if (await notifier.Enabled(evt.Area, ct) && await notifier.Step(evt.DeadlineId, evt.Threshold, ct) is { } n)
        {
            var dedupe = $"hr-deadlines:{evt.DeadlineId}:{evt.Threshold}";
            foreach (var audience in evt.Audiences)
            {
                if (!n.RecipientsByAudience.TryGetValue(audience, out var users) || users.Count == 0) continue;
                var model = new Dictionary<string, string>
                {
                    ["department"] = n.DepartmentName, ["date"] = n.DueOn.ToString("dd.MM.yyyy"), ["days"] = n.DaysLeft.ToString(), ["kind"] = n.KindName,
                    ["link"] = n.LinkByAudience.GetValueOrDefault(audience, "/")
                };
                await notifier.Send(users, HrControlNotifier.TemplateOf(evt.Area, audience), model, dedupe, ct);
            }
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ранковий дайджест: одне повідомлення на користувача й добу з кількістю нових задач даних (ключ містить користувача й дату).</summary>
internal sealed class HrControlTaskOpenedHandler(NotificationsDbContext db, HrControlNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrControlTaskOpened>
{
    public async Task Handle(HrControlTaskOpened evt, CancellationToken ct)
    {
        if (evt.Area == ControlAreas.Data && await notifier.On(HrControlFeatureKeys.DataCheck, ct) && await notifier.Task(evt.TaskId, ct) is { } n)
        {
            var day = notifier.Today();
            foreach (var user in n.Recipients)
            {
                var dedupe = $"hr-control:digest:{user}:{day:yyyy-MM-dd}";
                if (await db.InboxItems.AnyAsync(i => i.UserId == user && i.DedupeKey == dedupe, ct)) continue;
                var count = await notifier.Count(user, day, ct);
                if (count == 0) continue;
                await notifier.Send([user], HrControlNoticeCodes.DataIssue,
                    new Dictionary<string, string> { ["count"] = count.ToString(), ["link"] = "/hr-control" }, dedupe, ct);
            }
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Нагадування працівнику про зміну облікових даних (ТЗ 3 §19): текст без ПІБ; без облікового запису — лист на робочу пошту.</summary>
internal sealed class PersonalDataReminderDueHandler(
    NotificationsDbContext db, HrControlNotifier notifier, IHrControlNoticeDirectory directory, ExternalEmailQueue external, IRealtimePublisher realtime)
    : IIntegrationEventHandler<PersonalDataReminderDue>
{
    public async Task Handle(PersonalDataReminderDue evt, CancellationToken ct)
    {
        if (await notifier.On(HrControlFeatureKeys.PersonalDataReminder, ct) && await directory.GetPersonalDataReminder(evt.ReminderId, ct) is { } to)
        {
            var dedupe = $"hr-control.personal-data:{evt.ReminderId}";
            var model = new Dictionary<string, string>();
            if (to.UserId is { } user) await notifier.Send([user], HrControlNoticeCodes.PersonalDataReminder, model, dedupe, ct);
            else if (to.Email is { } email) await external.Stage(HrControlNoticeCodes.PersonalDataReminder, email, model, dedupe, containsSecret: false, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class HrMilitaryEventHandler(NotificationsDbContext db, HrControlNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<HrMilitaryEvent>
{
    public async Task Handle(HrMilitaryEvent evt, CancellationToken ct)
    {
        if (await notifier.On(HrControlFeatureKeys.Military, ct) && await notifier.Task(evt.TaskId, ct) is { } n && n.Recipients.Count > 0)
        {
            var model = new Dictionary<string, string>
            {
                ["department"] = n.DepartmentName, ["date"] = notifier.Today().ToString("dd.MM.yyyy"), ["kind"] = n.KindName, ["link"] = n.Link
            };
            await notifier.Send(n.Recipients, MilitaryTemplateCodes.Event, model, $"hr-military.event:{evt.TaskId}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція HR Admin видалила задачі й строки: прибираємо повідомлення й листи за ключами дедуплікації (без перевірки тоглів).</summary>
internal sealed class HrControlPurgedHandler(NotificationsDbContext db, IRealtimePublisher realtime) : IIntegrationEventHandler<HrControlPurged>
{
    public async Task Handle(HrControlPurged evt, CancellationToken ct)
    {
        foreach (var id in evt.DeadlineIds)
        {
            var like = $"hr-deadlines:{id}:%";
            db.InboxItems.RemoveRange(await db.InboxItems.Where(i => EF.Functions.Like(i.DedupeKey, like)).ToListAsync(ct));
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => EF.Functions.Like(e.DedupeKey, like)).ToListAsync(ct));
        }
        foreach (var chunk in evt.TaskIds.Select(i => $"hr-military.event:{i}").Chunk(200))
        {
            var keys = chunk.ToList();
            db.InboxItems.RemoveRange(await db.InboxItems.Where(i => keys.Contains(i.DedupeKey)).ToListAsync(ct));
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => keys.Contains(e.DedupeKey)).ToListAsync(ct));
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}
