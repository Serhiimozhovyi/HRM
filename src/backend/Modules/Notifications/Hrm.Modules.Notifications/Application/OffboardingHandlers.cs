using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class OffboardingNoticeCodes
{
    public const string CaseCreated = "offboarding.case-created";
    public const string TaskAssigned = "offboarding.task-assigned";
    public const string ApprovalRequested = "offboarding.task-approval";
    public const string TaskDueSoon = "offboarding.task-due-soon";
    public const string TaskOverdue = "offboarding.task-overdue";
    public const string TaskEscalated = "offboarding.task-escalated";
    public const string AssigneesReminded = "offboarding.assignees-reminded";
    public const string InterviewInvited = "offboarding.interview-invited";
    public const string LastDayTomorrow = "offboarding.last-day-tomorrow";
    public const string Separated = "offboarding.separated";
    public const string CaseClosed = "offboarding.case-closed";
    public const string CaseCancelled = "offboarding.case-cancelled";
}

/// <summary>
/// Сповіщення звільнення: повідомлення в застосунку й email за шаблонами Scriban. Тексти містять лише ПІБ, посаду, підрозділ, дату й посилання:
/// ніколи причину, рекомендацію про повторний найм чи відповіді анкет (SDR-0001). ПІБ беремо через <see cref="ILeaverContactDirectory"/>:
/// події їх не несуть. Спільна логіка надсилання й дедуплікації — <see cref="OnboardingNotifier"/>.
/// </summary>
internal sealed class OffboardingNotifier(OnboardingNotifier notifier, ILeaverContactDirectory contacts, IFeatureToggles toggles)
{
    public async Task<bool> Enabled(CancellationToken ct) => await toggles.IsEnabled("onboarding", ct) && await toggles.IsEnabled("offboarding", ct);

    public Task<LeaverContact?> Contact(Guid caseId, CancellationToken ct) => contacts.Get(caseId, ct);
    public Task<LeaverTaskInfo?> GetTask(Guid taskId, CancellationToken ct) => contacts.GetTask(taskId, ct);
    public Task<IReadOnlyList<LeaverTaskInfo>> OpenTasks(Guid caseId, IEnumerable<Guid> taskIds, CancellationToken ct) => contacts.OpenTasks(caseId, taskIds.ToList(), ct);
    public Task<IReadOnlyList<LeaverTaskAssignee>> OpenAssignees(Guid caseId, CancellationToken ct) => contacts.OpenAssignees(caseId, ct);
    public OnboardingNotifier Inner => notifier;

    /// <summary>Користувачі ролі в підрозділі справи без самого працівника: він не отримує сповіщень про власне звільнення як HR, ІТ чи АГВ.</summary>
    public async Task<List<UserRef>> Role(string role, LeaverContact c, CancellationToken ct) =>
        (await notifier.Role(role, c.DepartmentId, ct)).Where(u => c.LeaverUserId is null || u.UserId != c.LeaverUserId).ToList();

    public static Dictionary<string, string> Model(LeaverContact c, string link, params (string Key, string Value)[] extra)
    {
        var model = new Dictionary<string, string>
        {
            ["leaver_name"] = c.FullName, ["position"] = c.PositionName, ["department"] = c.DepartmentName, ["last_day"] = OnboardingNotifier.Date(c.LastDay),
            ["link"] = link
        };
        foreach (var (key, value) in extra) model[key] = value;
        return model;
    }

    public async Task SendToAssignee(
        LeaverContact c, string kind, string? role, Guid? userId, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        if (kind == AssigneeKinds.Role && role is not null)
            await notifier.Send(await Role(role, c, ct), code, model, dedupe, ct);
        else if (userId is { } id)
            await notifier.Send(await notifier.Users([id], ct), code, model, dedupe, ct);
    }

    public static string AssigneeLink(Guid caseId, string kind) => kind switch
    {
        AssigneeKinds.Role => "/onboarding/tasks",
        AssigneeKinds.Leaver => "/my-exit",
        // Керівник і невідомий вид: справа звільнення (безпечніше, ніж чужий екран працівника).
        _ => $"/offboarding/{caseId}"
    };

    /// <summary>Посилання для людини, що має пункти кількох видів (напр. керівник, який ще й у ролі): загальне — справа; один вид — як <see cref="AssigneeLink(Guid, string)"/>.</summary>
    public static string AssigneeLink(Guid caseId, IReadOnlyCollection<string> kinds) =>
        kinds.Distinct().Count() == 1 ? AssigneeLink(caseId, kinds.First()) : $"/offboarding/{caseId}";
}

/// <summary>Справу створено: кадровик і HRBP підрозділу та керівник справи (TDD, «Події»); сам працівник — ні.</summary>
internal sealed class OffboardingCaseCreatedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingCaseCreated>
{
    public async Task Handle(OffboardingCaseCreated evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var recipients = (await notifier.Role("hr_admin", c, ct)).Concat(await notifier.Role("hrbp", c, ct))
                .Concat((await notifier.Inner.Users([c.ManagerUserId], ct)).Where(u => u.UserId != c.LeaverUserId));
            await notifier.Inner.Send(recipients, OffboardingNoticeCodes.CaseCreated,
                OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}"), $"{OffboardingNoticeCodes.CaseCreated}:{evt.CaseId}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingTaskAssignedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingTaskAssigned>
{
    public async Task Handle(OffboardingTaskAssigned evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await notifier.GetTask(evt.TaskId, ct) is { } task)
            await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OffboardingNoticeCodes.TaskAssigned,
                OffboardingNotifier.Model(c, OffboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind), ("task", task.Title),
                    ("due_date", OnboardingNotifier.Date(evt.DueDate))),
                $"{OffboardingNoticeCodes.TaskAssigned}:{evt.TaskId}:{evt.AssigneeRole ?? evt.AssigneeUserId?.ToString() ?? evt.AssigneeKind}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingApprovalRequestedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingTaskApprovalRequested>
{
    public async Task Handle(OffboardingTaskApprovalRequested evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await notifier.GetTask(evt.TaskId, ct) is { } task)
        {
            var recipients = evt.ManagerUserId is { } manager
                ? await notifier.Inner.Users([manager], ct)
                : await notifier.Role("hr_admin", c, ct);
            await notifier.Inner.Send(recipients, OffboardingNoticeCodes.ApprovalRequested,
                OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}", ("task", task.Title)),
                $"{OffboardingNoticeCodes.ApprovalRequested}:{evt.TaskId}" + (evt.Reminder ? ":reminder" : ""), ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingTaskDueSoonHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingTaskDueSoon>
{
    public async Task Handle(OffboardingTaskDueSoon evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await notifier.GetTask(evt.TaskId, ct) is { } task)
            await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OffboardingNoticeCodes.TaskDueSoon,
                OffboardingNotifier.Model(c, OffboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind), ("task", task.Title),
                    ("due_date", OnboardingNotifier.Date(evt.DueDate))),
                $"{OffboardingNoticeCodes.TaskDueSoon}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingTaskOverdueHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingTaskOverdue>
{
    public async Task Handle(OffboardingTaskOverdue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await notifier.GetTask(evt.TaskId, ct) is { } task)
        {
            var due = OnboardingNotifier.Date(evt.DueDate);
            if (evt.Escalate)
                await notifier.Inner.Send(await notifier.Role("hrbp", c, ct), OffboardingNoticeCodes.TaskEscalated,
                    OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}", ("task", task.Title), ("due_date", due)),
                    $"{OffboardingNoticeCodes.TaskEscalated}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct, email: false);
            else
                await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OffboardingNoticeCodes.TaskOverdue,
                    OffboardingNotifier.Model(c, OffboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind), ("task", task.Title), ("due_date", due)),
                    $"{OffboardingNoticeCodes.TaskOverdue}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Ручне нагадування виконавцям («Нагадати виконавцям»): кожен виконавець отримує одне повідомлення зі списком своїх відкритих пунктів
/// (назви пунктів з обхідного листа, ПІБ і посада працівника, посилання; без причин, рекомендацій і відповідей). Працівник, що звільняється,
/// отримує лише пункти, призначені особисто йому, а не пункти ролей, до яких він належить. Пункт, закритий після запиту, пропускається.
/// </summary>
internal sealed class OffboardingAssigneesRemindedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingAssigneesReminded>
{
    public async Task Handle(OffboardingAssigneesReminded evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var open = (await notifier.OpenTasks(evt.CaseId, evt.Targets.Select(t => t.TaskId), ct)).ToDictionary(t => t.TaskId);
            var byUser = new Dictionary<Guid, Reminder>();
            foreach (var target in evt.Targets)
            {
                if (!open.TryGetValue(target.TaskId, out var task)) continue;
                var users = target.AssigneeKind == AssigneeKinds.Role && target.AssigneeRole is { } role
                    ? await notifier.Role(role, c, ct)
                    : await notifier.Inner.Users([target.AssigneeUserId], ct);
                foreach (var user in users)
                {
                    if (!byUser.TryGetValue(user.UserId, out var entry)) byUser[user.UserId] = entry = new Reminder(user);
                    entry.Add(task, target.AssigneeKind);
                }
            }
            foreach (var entry in byUser.Values)
            {
                var link = OffboardingNotifier.AssigneeLink(evt.CaseId, entry.Kinds);
                var count = entry.Count.ToString();
                await notifier.Inner.Send([entry.User], OffboardingNoticeCodes.AssigneesReminded,
                    OffboardingNotifier.Model(c, link, ("tasks", string.Join("; ", entry.AppTitles)), ("count", count)),
                    $"{OffboardingNoticeCodes.AssigneesReminded}:{evt.CaseId}:{evt.ReminderId}", ct,
                    emailModel: OffboardingNotifier.Model(c, link, ("tasks", entry.EmailTasks()), ("count", count)));
            }
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Пункти одного адресата в нагадуванні. У застосунку — усі назви; у листі — лише назви з шаблону обхідного листа, а пункти, додані
/// кадровиком вручну (вільний текст), — нейтральним «Додаткова задача».
/// </summary>
internal sealed class Reminder(UserRef user)
{
    public const string ExtraTaskLabel = "Додаткова задача";

    private readonly HashSet<Guid> _seen = [];
    private readonly List<string> _templateTitles = [];
    private int _extra;

    public UserRef User { get; } = user;
    public int Count => _seen.Count;
    public HashSet<string> Kinds { get; } = [];
    public List<string> AppTitles { get; } = [];

    public void Add(LeaverTaskInfo task, string kind)
    {
        if (!_seen.Add(task.TaskId)) return;
        Kinds.Add(kind);
        if (!AppTitles.Contains(task.Title)) AppTitles.Add(task.Title);
        if (task.FromTemplate) { if (!_templateTitles.Contains(task.Title)) _templateTitles.Add(task.Title); }
        else _extra++;
    }

    public string EmailTasks() =>
        string.Join("; ", _extra == 0 ? _templateTitles : [.._templateTitles, _extra == 1 ? ExtraTaskLabel : $"{ExtraTaskLabel} ({_extra})"]);
}

/// <summary>Запрошення працівнику заповнити анкету звільнення (лише в застосунку й на робочий email; без змісту питань).</summary>
internal sealed class OffboardingInterviewInvitedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingInterviewInvited>
{
    public async Task Handle(OffboardingInterviewInvited evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { LeaverUserId: { } leaver } c)
            await notifier.Inner.Send(await notifier.Inner.Users([leaver], ct), OffboardingNoticeCodes.InterviewInvited,
                OffboardingNotifier.Model(c, "/my-exit"), $"{OffboardingNoticeCodes.InterviewInvited}:{evt.CaseId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Завтра останній день: лише виконавці з відкритими пунктами справи — ролі (ІТ, АГВ, кадровик…) у підрозділі й призначені користувачі (керівник);
/// працівник не отримує цього сповіщення ні як виконавець, ні як учасник ролі.
/// </summary>
internal sealed class OffboardingLastDayTomorrowHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingLastDayTomorrow>
{
    public async Task Handle(OffboardingLastDayTomorrow evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var assignees = await notifier.OpenAssignees(evt.CaseId, ct);
            var recipients = new List<UserRef>();
            foreach (var role in assignees.Where(a => a.Kind == AssigneeKinds.Role && a.Role is not null).Select(a => a.Role!).Distinct())
                recipients.AddRange(await notifier.Role(role, c, ct));
            recipients.AddRange((await notifier.Inner.Users(assignees.Where(a => a.Kind != AssigneeKinds.Role).Select(a => a.UserId), ct))
                .Where(u => u.UserId != c.LeaverUserId));
            await notifier.Inner.Send(recipients, OffboardingNoticeCodes.LastDayTomorrow, OffboardingNotifier.Model(c, "/onboarding/tasks"),
                $"{OffboardingNoticeCodes.LastDayTomorrow}:{evt.CaseId}:{c.LastDay:yyyy-MM-dd}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingSeparatedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingSeparated>
{
    public async Task Handle(OffboardingSeparated evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
            await notifier.Inner.Send(await notifier.Role("hr_admin", c, ct), OffboardingNoticeCodes.Separated,
                OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}", ("open_tasks", evt.OpenTasks.ToString())),
                $"{OffboardingNoticeCodes.Separated}:{evt.CaseId}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingCaseClosedHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingCaseClosed>
{
    public async Task Handle(OffboardingCaseClosed evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
            await notifier.Inner.Send(await notifier.Inner.Users([c.ManagerUserId], ct), OffboardingNoticeCodes.CaseClosed,
                OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}"), $"{OffboardingNoticeCodes.CaseClosed}:{evt.CaseId}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class OffboardingCaseCancelledHandler(NotificationsDbContext db, OffboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OffboardingCaseCancelled>
{
    public async Task Handle(OffboardingCaseCancelled evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var key = $"{OffboardingNoticeCodes.CaseCancelled}:{evt.CaseId}";
            await notifier.Inner.Send(await notifier.Inner.Users([c.ManagerUserId], ct), OffboardingNoticeCodes.CaseCancelled,
                OffboardingNotifier.Model(c, $"/offboarding/{evt.CaseId}"), key, ct, email: false);
            // ІТ й АГВ картки справи не бачать: їхня сторінка — черга задач.
            await notifier.Inner.Send((await notifier.Role("it_admin", c, ct)).Concat(await notifier.Role("facilities", c, ct)), OffboardingNoticeCodes.CaseCancelled,
                OffboardingNotifier.Model(c, "/onboarding/tasks"), key, ct, email: false);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Ретенція скасованої справи звільнення: листи й повідомлення з ПІБ видаляються (ключі містять id справи й задач).</summary>
internal sealed class OffboardingCasePurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<OffboardingCasePurged>
{
    public async Task Handle(OffboardingCasePurged evt, CancellationToken ct)
    {
        foreach (var id in evt.TaskIds.Append(evt.CaseId).Select(i => i.ToString()).Distinct())
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith("offboarding.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith("offboarding.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}
