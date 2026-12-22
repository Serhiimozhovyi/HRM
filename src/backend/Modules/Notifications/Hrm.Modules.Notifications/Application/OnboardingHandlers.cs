using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class OnboardingNoticeCodes
{
    public const string CaseCreated = "onboarding.case-created";
    public const string TaskAssigned = "onboarding.task-assigned";
    public const string ApprovalRequested = "onboarding.task-approval";
    public const string TaskDueSoon = "onboarding.task-due-soon";
    public const string TaskOverdue = "onboarding.task-overdue";
    public const string TaskEscalated = "onboarding.task-escalated";
    public const string NewcomerStarted = "onboarding.newcomer-started";
    public const string CheckpointDue = "onboarding.checkpoint-due";
    public const string CheckpointMissed = "onboarding.checkpoint-missed";
    public const string DecisionDue = "onboarding.decision-due";
    public const string Decided = "onboarding.decided";
    public const string WorkplaceDue = "onboarding.workplace-due";
    public const string CheckpointsBackfilled = "onboarding.checkpoints-backfilled";
}

/// <summary>
/// Сповіщення адаптації: повідомлення в застосунку й email за шаблонами Scriban. Тексти містять лише ПІБ новачка, посаду,
/// підрозділ, дату й посилання: ніколи відповіді анкет, коментарі чи рішення по ВТ (SDR-0001). ПІБ і email беремо через
/// <see cref="INewcomerContactDirectory"/>, події їх не несуть.
/// </summary>
internal sealed class OnboardingNotifier(
    NotificationsDbContext db, IAccessDirectory access, INewcomerContactDirectory contacts, ExternalEmailQueue external, IFeatureToggles toggles)
{
    public async Task<bool> Enabled(CancellationToken ct) => await toggles.IsEnabled("onboarding", ct);

    public Task<NewcomerContact?> Contact(Guid caseId, CancellationToken ct) => contacts.Get(caseId, ct);

    public static Dictionary<string, string> Model(NewcomerContact c, string link, params (string Key, string Value)[] extra)
    {
        var model = new Dictionary<string, string>
        {
            ["newcomer_name"] = c.FullName, ["position"] = c.PositionName, ["department"] = c.DepartmentName, ["link"] = link
        };
        foreach (var (key, value) in extra) model[key] = value;
        return model;
    }

    public static string Date(DateOnly? date) => date?.ToString("dd.MM.yyyy") ?? "—";

    public async Task<List<UserRef>> Users(IEnumerable<Guid?> ids, CancellationToken ct) =>
        (await access.GetActiveUsers(ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList(), ct)).ToList();

    public Task<IReadOnlyList<UserRef>> Role(string role, Guid departmentId, CancellationToken ct) => access.FindUsersByRole(role, departmentId, ct);

    /// <summary>По одному повідомленню (в застосунку й email) кожному; дедуплікація за (користувач, ключ). <paramref name="emailModel"/> — окрема модель для листа (напр. без вільного тексту).</summary>
    public async Task Send(IEnumerable<UserRef> users, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct, bool email = true,
        IReadOnlyDictionary<string, string>? emailModel = null)
    {
        var templates = await db.Templates.AsNoTracking().Where(t => t.Code == code).ToListAsync(ct);
        var inApp = templates.FirstOrDefault(t => t.Channel == Channels.InApp);
        var mail = templates.FirstOrDefault(t => t.Channel == Channels.Email);
        foreach (var user in users.DistinctBy(u => u.UserId))
        {
            // Один обробник може звертатися до тієї самої людини двічі (керівник і наставник — одна особа): дублі ловимо й до SaveChanges.
            var staged = db.ChangeTracker.Entries<InboxItem>().Any(e => e.State == EntityState.Added && e.Entity.UserId == user.UserId && e.Entity.DedupeKey == dedupe);
            if (inApp is not null && !staged && !await db.InboxItems.AnyAsync(i => i.UserId == user.UserId && i.DedupeKey == dedupe, ct))
                db.InboxItems.Add(new InboxItem(user.UserId, Scribe.Render(inApp.Subject, model), Scribe.Render(inApp.Body, model),
                    model.GetValueOrDefault("link"), dedupe, EngagementTemplateCodes.Private.Contains(code) ? code : null));
            if (email && mail is not null && !string.IsNullOrWhiteSpace(user.Email)
                && !db.ChangeTracker.Entries<EmailOutboxItem>().Any(e => e.State == EntityState.Added && e.Entity.ToEmail == user.Email && e.Entity.DedupeKey == dedupe)
                && !await db.EmailOutbox.AnyAsync(e => e.ToEmail == user.Email && e.DedupeKey == dedupe, ct))
                db.EmailOutbox.Add(new EmailOutboxItem(user.UserId, user.Email, Scribe.Render(mail.Subject, emailModel ?? model), Scribe.Render(mail.Body, emailModel ?? model), dedupe));
        }
    }

    /// <summary>Новачок без облікового запису отримує лише листи на особистий email (зовнішній одержувач).</summary>
    public async Task SendToNewcomer(NewcomerContact c, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        if (c.NewcomerUserId is { } userId)
        {
            await Send(await Users([userId], ct), code, model, dedupe, ct);
            return;
        }
        // Без SaveChanges: обробник зберігає все одним викликом у кінці (InboxSaver), тіло листа з ПІБ — зашифроване до відправки.
        if (!string.IsNullOrWhiteSpace(c.PersonalEmail)) await external.Stage(code, c.PersonalEmail, model, dedupe, containsSecret: true, ct);
    }

    /// <summary>Виконавець задачі: призначений користувач, виконавці ролі в підрозділі або (новачок без акаунта) особистий email.</summary>
    public async Task SendToAssignee(
        NewcomerContact c, string kind, string? role, Guid? userId, string code, IReadOnlyDictionary<string, string> model, string dedupe, CancellationToken ct)
    {
        if (kind == AssigneeKinds.Role && role is not null)
            await Send(await Role(role, c.DepartmentId, ct), code, model, dedupe, ct);
        else if (userId is { } id)
            await Send(await Users([id], ct), code, model, dedupe, ct);
        else if (kind == AssigneeKinds.Newcomer)
            await SendToNewcomer(c, code, model, dedupe, ct);
    }

    public static string AssigneeLink(Guid caseId, string kind) => kind switch
    {
        AssigneeKinds.Role => "/onboarding/tasks",
        AssigneeKinds.Manager => $"/onboarding/{caseId}",
        AssigneeKinds.Mentor => "/my/mentees",
        _ => "/my"
    };
}

internal sealed class OnboardingCaseCreatedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingCaseCreated>
{
    public async Task Handle(OnboardingCaseCreated evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var link = $"/onboarding/{evt.CaseId}";
            await notifier.Send(await notifier.Role("hr_admin", evt.DepartmentId, ct), OnboardingNoticeCodes.CaseCreated,
                OnboardingNotifier.Model(c, link), $"{OnboardingNoticeCodes.CaseCreated}:{evt.CaseId}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Welcome-лист на особистий email: один раз на версію (ключ дедуплікації з версією), шаблон — Settings. Лист рендериться з
/// поточних даних справи, тому подія застарілої версії (кадровик уже надіслав новішу) і подія закритої справи пропускаються.
/// Тіло (ПІБ, адреса, дата виходу) у черзі зашифроване й стирається після відправки, як листи анкети кандидата.
/// </summary>
internal sealed class WelcomeRequestedHandler(
    NotificationsDbContext db, IWelcomeLetterSource source, ExternalEmailQueue queue, ISettings settings, IFeatureToggles toggles)
    : IIntegrationEventHandler<WelcomeRequested>
{
    public async Task Handle(WelcomeRequested evt, CancellationToken ct)
    {
        if (await toggles.IsEnabled("onboarding", ct)
            && await source.Get(evt.CaseId, ct) is { PersonalEmail: { } email, CaseActive: true } letter && !string.IsNullOrWhiteSpace(email)
            && letter.Version == evt.Version)
        {
            var template = await settings.Get("onboarding.welcome-template", OnboardingTemplateCodes.Welcome, ct);
            await queue.Stage(template, email, WelcomeModel.From(letter), $"onboarding.welcome:{evt.CaseId}:{evt.Version}", containsSecret: true, ct);
        }
        await db.SaveChangesAsync(ct);
    }
}

internal static class WelcomeModel
{
    public static Dictionary<string, string> From(WelcomeLetter letter) => new()
    {
        ["newcomer_name"] = letter.NewcomerName,
        ["position"] = letter.PositionName,
        ["department"] = letter.DepartmentName,
        ["start_date"] = OnboardingNotifier.Date(letter.StartDate),
        ["start_time"] = letter.StartTime ?? "—",
        ["address"] = letter.Address ?? "—",
        ["meet_by"] = letter.MeetBy ?? "—",
        ["contact_name"] = letter.ContactName ?? "—",
        ["contact_email"] = letter.ContactEmail ?? "—",
        ["bring"] = string.Join("\n", letter.Bring.Select(b => $"— {b}"))
    };
}

internal sealed class OnboardingTaskAssignedHandler(NotificationsDbContext db, OnboardingNotifier notifier, INewcomerContactDirectory contacts, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingTaskAssigned>
{
    public async Task Handle(OnboardingTaskAssigned evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await contacts.GetTask(evt.TaskId, ct) is { } task)
        {
            var model = OnboardingNotifier.Model(c, OnboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind),
                ("task", task.Title), ("due_date", OnboardingNotifier.Date(evt.DueDate)));
            await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OnboardingNoticeCodes.TaskAssigned, model,
                $"{OnboardingNoticeCodes.TaskAssigned}:{evt.TaskId}:{evt.AssigneeRole ?? evt.AssigneeUserId?.ToString() ?? evt.AssigneeKind}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Запит на погодження — керівнику справи; без керівника — кадровикам підрозділу (вони погоджують замість нього).</summary>
internal sealed class OnboardingApprovalRequestedHandler(NotificationsDbContext db, OnboardingNotifier notifier, INewcomerContactDirectory contacts, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingTaskApprovalRequested>
{
    public async Task Handle(OnboardingTaskApprovalRequested evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await contacts.GetTask(evt.TaskId, ct) is { } task)
        {
            var recipients = evt.ManagerUserId is { } manager
                ? await notifier.Users([manager], ct)
                : (await notifier.Role("hr_admin", evt.DepartmentId, ct)).ToList();
            var dedupe = $"{OnboardingNoticeCodes.ApprovalRequested}:{evt.TaskId}" + (evt.Reminder ? ":reminder" : "");
            await notifier.Send(recipients, OnboardingNoticeCodes.ApprovalRequested,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("task", task.Title)), dedupe, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Справу заведено з датою виходу в минулому: кадровикам одне зведення замість повідомлень HRBP про кожну точку.</summary>
internal sealed class CheckpointsBackfilledHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingCheckpointsBackfilled>
{
    public async Task Handle(OnboardingCheckpointsBackfilled evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
            await notifier.Send(await notifier.Role("hr_admin", evt.DepartmentId, ct), OnboardingNoticeCodes.CheckpointsBackfilled,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("days", string.Join(", ", evt.Days))),
                $"{OnboardingNoticeCodes.CheckpointsBackfilled}:{evt.CaseId}:{string.Join('-', evt.Days)}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>
/// Ретенція скасованої справи: листи (welcome, задачі, точки) і повідомлення в застосунку з ПІБ новачка видаляються. Ключі
/// дедуплікації Onboarding містять id справи, задачі чи точки.
/// </summary>
internal sealed class OnboardingCasePurgedHandler(NotificationsDbContext db) : IIntegrationEventHandler<OnboardingCasePurged>
{
    public async Task Handle(OnboardingCasePurged evt, CancellationToken ct)
    {
        foreach (var id in evt.TaskIds.Concat(evt.CheckpointIds).Append(evt.CaseId).Select(i => i.ToString()).Distinct())
        {
            db.EmailOutbox.RemoveRange(await db.EmailOutbox.Where(e => e.DedupeKey.StartsWith("onboarding.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
            db.InboxItems.RemoveRange(await db.InboxItems.Where(e => e.DedupeKey.StartsWith("onboarding.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
            db.TelegramOutbox.RemoveRange(await db.TelegramOutbox.Where(e => e.DedupeKey.StartsWith("onboarding.") && e.DedupeKey.Contains(id)).ToListAsync(ct));
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Строк пункту наближається. Новачку ще й Telegram, якщо чат підключено: лише дата, раз на день строку, без назви пункту.</summary>
internal sealed class OnboardingTaskDueSoonHandler(
    NotificationsDbContext db, OnboardingNotifier notifier, TelegramNotifier telegram, INewcomerContactDirectory contacts, IRealtimePublisher realtime) : IIntegrationEventHandler<OnboardingTaskDueSoon>
{
    public async Task Handle(OnboardingTaskDueSoon evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await contacts.GetTask(evt.TaskId, ct) is { } task)
        {
            await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OnboardingNoticeCodes.TaskDueSoon,
                OnboardingNotifier.Model(c, OnboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind), ("task", task.Title), ("due_date", OnboardingNotifier.Date(evt.DueDate))),
                $"{OnboardingNoticeCodes.TaskDueSoon}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct);
            if (evt.AssigneeKind == AssigneeKinds.Newcomer && !c.AutomationExcluded)
                await telegram.Stage(new TelegramRecipient(c.NewcomerUserId, c.PersonId), TelegramTemplateCodes.PlanReminder,
                    new Dictionary<string, string> { ["date"] = OnboardingNotifier.Date(evt.DueDate) }, $"{TelegramTemplateCodes.PlanReminder}:{evt.CaseId}:{evt.DueDate:yyyy-MM-dd}",
                    TelegramTime.EndOf(evt.DueDate), ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Прострочена задача: виконавцю; з <c>Escalate</c> — HRBP підрозділу (один раз).</summary>
internal sealed class OnboardingTaskOverdueHandler(NotificationsDbContext db, OnboardingNotifier notifier, INewcomerContactDirectory contacts, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingTaskOverdue>
{
    public async Task Handle(OnboardingTaskOverdue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c && await contacts.GetTask(evt.TaskId, ct) is { } task)
        {
            var due = OnboardingNotifier.Date(evt.DueDate);
            if (evt.Escalate)
                await notifier.Send(await notifier.Role("hrbp", evt.DepartmentId, ct), OnboardingNoticeCodes.TaskEscalated,
                    OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("task", task.Title), ("due_date", due)),
                    $"{OnboardingNoticeCodes.TaskEscalated}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct, email: false);
            else
                await notifier.SendToAssignee(c, evt.AssigneeKind, evt.AssigneeRole, evt.AssigneeUserId, OnboardingNoticeCodes.TaskOverdue,
                    OnboardingNotifier.Model(c, OnboardingNotifier.AssigneeLink(evt.CaseId, evt.AssigneeKind), ("task", task.Title), ("due_date", due)),
                    $"{OnboardingNoticeCodes.TaskOverdue}:{evt.TaskId}:{evt.DueDate:yyyy-MM-dd}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class NewcomerStartedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<NewcomerStarted>
{
    public async Task Handle(NewcomerStarted evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
            await notifier.Send(await notifier.Users([c.ManagerUserId, c.MentorUserId], ct), OnboardingNoticeCodes.NewcomerStarted,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("start_date", OnboardingNotifier.Date(evt.StartDate))),
                $"{OnboardingNoticeCodes.NewcomerStarted}:{evt.CaseId}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Точка настала: повідомлення новачку, наставнику й керівнику (кожен заповнює свою анкету чи позначає зустріч).</summary>
internal sealed class CheckpointDueHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingCheckpointDue>
{
    public async Task Handle(OnboardingCheckpointDue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var dedupe = $"{OnboardingNoticeCodes.CheckpointDue}:{evt.CheckpointId}";
            var day = evt.Day.ToString();
            await notifier.Send(await notifier.Users([c.ManagerUserId], ct), OnboardingNoticeCodes.CheckpointDue,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("day", day)), dedupe, ct);
            await notifier.Send(await notifier.Users([c.MentorUserId], ct), OnboardingNoticeCodes.CheckpointDue,
                OnboardingNotifier.Model(c, "/my/mentees", ("day", day)), dedupe, ct);
            if (!c.AutomationExcluded)
                await notifier.SendToNewcomer(c, OnboardingNoticeCodes.CheckpointDue, OnboardingNotifier.Model(c, "/my", ("day", day)), dedupe, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

internal sealed class CheckpointMissedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingCheckpointMissed>
{
    public async Task Handle(OnboardingCheckpointMissed evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
            await notifier.Send(await notifier.Role("hrbp", evt.DepartmentId, ct), OnboardingNoticeCodes.CheckpointMissed,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("day", evt.Day.ToString())),
                $"{OnboardingNoticeCodes.CheckpointMissed}:{evt.CheckpointId}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Нагадування про рішення по ВТ керівнику; за 3 дні й менше — ще HRBP.</summary>
internal sealed class ProbationDecisionDueHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<ProbationDecisionDue>
{
    public async Task Handle(ProbationDecisionDue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var model = OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("days_left", evt.DaysLeft.ToString()));
            var dedupe = $"{OnboardingNoticeCodes.DecisionDue}:{evt.CaseId}:{evt.DaysLeft}";
            var recipients = await notifier.Users([c.ManagerUserId], ct);
            if (evt.DaysLeft <= 3) recipients.AddRange(await notifier.Role("hrbp", evt.DepartmentId, ct));
            await notifier.Send(recipients, OnboardingNoticeCodes.DecisionDue, model, dedupe, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Скоро вихід новачка: керівнику справи (без керівника — кадровикам підрозділу) нагадування підготувати робоче місце.</summary>
internal sealed class OnboardingWorkplaceDueHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<OnboardingWorkplaceDue>
{
    public async Task Handle(OnboardingWorkplaceDue evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var recipients = await notifier.Users([c.ManagerUserId], ct);
            if (recipients.Count == 0) recipients.AddRange(await notifier.Role("hr_admin", evt.DepartmentId, ct));
            await notifier.Send(recipients, OnboardingNoticeCodes.WorkplaceDue,
                OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}", ("start_date", OnboardingNotifier.Date(evt.StartDate))),
                $"{OnboardingNoticeCodes.WorkplaceDue}:{evt.CaseId}:{evt.StartDate:yyyy-MM-dd}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Рішення ухвалено: кадровикам і HRBP — лише «відкрийте картку» (без змісту рішення й оцінок).</summary>
internal sealed class ProbationDecidedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<ProbationDecided>
{
    public async Task Handle(ProbationDecided evt, CancellationToken ct)
    {
        if (await notifier.Enabled(ct) && await notifier.Contact(evt.CaseId, ct) is { } c)
        {
            var recipients = (await notifier.Role("hr_admin", evt.DepartmentId, ct)).Concat(await notifier.Role("hrbp", evt.DepartmentId, ct));
            await notifier.Send(recipients, OnboardingNoticeCodes.Decided, OnboardingNotifier.Model(c, $"/onboarding/{evt.CaseId}"),
                $"{OnboardingNoticeCodes.Decided}:{evt.CaseId}:{evt.Decision}:{evt.NewEndDate:yyyy-MM-dd}", ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}
