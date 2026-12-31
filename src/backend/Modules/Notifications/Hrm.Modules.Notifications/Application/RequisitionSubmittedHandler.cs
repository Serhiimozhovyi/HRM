using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;
using Scriban;
using Template = Scriban.Template;

namespace Hrm.Modules.Notifications.Application;

public static class TemplateCodes
{
    public const string RequisitionSubmitted = "requisition.submitted";
    public const string RequisitionApproved = "requisition.approved";
    public const string RequisitionRejected = "requisition.rejected";
    public const string VacancyOpened = "vacancy.opened";
    public const string RequisitionReturned = "requisition.returned";
}

internal sealed class RequisitionSubmittedHandler(NotificationsDbContext db, IAccessDirectory access, IRealtimePublisher realtime)
    : IIntegrationEventHandler<RequisitionSubmitted>
{
    private const string Recruiter = "recruiter";
    private const string ApprovePermission = "recruiting.requisition.approve";

    public async Task Handle(RequisitionSubmitted evt, CancellationToken ct)
    {
        var templates = await db.Templates.AsNoTracking()
            .Where(t => t.Code == TemplateCodes.RequisitionSubmitted).ToListAsync(ct);
        var inApp = templates.FirstOrDefault(t => t.Channel == Channels.InApp);
        var email = templates.FirstOrDefault(t => t.Channel == Channels.Email);
        var model = new
        {
            requisition_id = evt.RequisitionId,
            position = evt.PositionName,
            department = evt.DepartmentName,
            link = $"/recruiting/requisitions/{evt.RequisitionId}"
        };

        // Повторне подання після доопрацювання — нове сповіщення; перше зберігає старий ключ.
        var dedupe = $"{TemplateCodes.RequisitionSubmitted}:{evt.RequisitionId}{(evt.Round > 1 ? $":{evt.Round}" : "")}";
        // Рекрутери готуються до пошуку, а вирішують ті, хто має право погодити (власну заявку погодити не можна, тож автора пропускаємо).
        var approvers = (await access.FindUsersByPermission(ApprovePermission, evt.DepartmentId, ct)).Where(u => u.UserId != evt.RequestedBy);
        foreach (var user in (await access.FindUsersByRole(Recruiter, evt.DepartmentId, ct)).Concat(approvers).DistinctBy(u => u.UserId))
        {
            if (inApp is not null && !await db.InboxItems.AnyAsync(i => i.UserId == user.UserId && i.DedupeKey == dedupe, ct))
                db.InboxItems.Add(new InboxItem(user.UserId, Render(inApp.Subject, model), Render(inApp.Body, model), model.link, dedupe));

            if (email is not null && !string.IsNullOrWhiteSpace(user.Email)
                && !await db.EmailOutbox.AnyAsync(e => e.ToEmail == user.Email && e.DedupeKey == dedupe, ct))
                db.EmailOutbox.Add(new EmailOutboxItem(user.UserId, user.Email, Render(email.Subject, model), Render(email.Body, model), dedupe));
        }
        await InboxSaver.Save(db, realtime, ct);
    }

    private static string Render(string template, object model) => Template.Parse(template).Render(model);
}

/// <summary>Заявку погоджено й вакансію відкрито: рекрутери області отримують посилання одразу на вакансію.</summary>
internal sealed class VacancyOpenedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<RequisitionApproved>
{
    public async Task Handle(RequisitionApproved evt, CancellationToken ct)
    {
        await notifier.Send(await notifier.Role("recruiter", evt.DepartmentId, ct), TemplateCodes.VacancyOpened, new Dictionary<string, string>
        {
            ["position"] = evt.PositionName, ["link"] = $"/recruiting/vacancies/{evt.VacancyId}"
        }, $"{TemplateCodes.VacancyOpened}:{evt.VacancyId}", ct, email: false);
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Автор дізнається про рішення за своєю заявкою на підбір; коментар погоджувача — лише в самій заявці.</summary>
internal sealed class RequisitionDecidedHandler(NotificationsDbContext db, OnboardingNotifier notifier, IRealtimePublisher realtime)
    : IIntegrationEventHandler<RequisitionDecided>
{
    public async Task Handle(RequisitionDecided evt, CancellationToken ct)
    {
        var code = evt.Outcome switch
        {
            RequisitionOutcomes.Approved => TemplateCodes.RequisitionApproved,
            RequisitionOutcomes.Rejected => TemplateCodes.RequisitionRejected,
            _ => TemplateCodes.RequisitionReturned
        };
        await notifier.Send(await notifier.Users([evt.AuthorUserId], ct), code, new Dictionary<string, string>
        {
            ["position"] = evt.PositionName, ["link"] = $"/recruiting/requisitions/{evt.RequisitionId}"
        }, $"{code}:{evt.RequisitionId}:{evt.Round}", ct);
        await InboxSaver.Save(db, realtime, ct);
    }
}
