using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Realtime;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Notifications.Application;

public static class RecruitingTemplateCodes
{
    public const string ManagerNotice = "application.manager-notice";
    public const string SlaOverdue = "application.sla-overdue";
    public const string VacancyAge = "vacancy.age";
    public const string PublicationFailed = "vacancy.publication-failed";

    /// <summary>Перемикач листів кандидатам (Recruiting: recruiting.letters).</summary>
    public const string LettersToggle = "recruiting.letters";
}

/// <summary>
/// Перехід заявки між етапами: лист кандидату на зовнішній email (один на перехід) і повідомлення керівнику
/// (в застосунку й email) для етапів із notify_manager. Один SaveChanges у кінці: inbox-запис ідемпотентності
/// потрапляє в ту саму транзакцію.
/// </summary>
internal sealed class ApplicationStageChangedHandler(
    NotificationsDbContext db, ICandidateContactDirectory contacts, IAccessDirectory access,
    ILetterRenderer letters, IFeatureToggles toggles, IRealtimePublisher realtime)
    : IIntegrationEventHandler<ApplicationStageChanged>
{
    public async Task Handle(ApplicationStageChanged evt, CancellationToken ct)
    {
        var contact = await contacts.Get(evt.CandidateId, ct);
        if (contact is not null)
        {
            await QueueCandidateLetter(evt, contact, ct);
            await NotifyManager(evt, contact, ct);
        }
        await InboxSaver.Save(db, realtime, ct);
    }

    private async Task QueueCandidateLetter(ApplicationStageChanged evt, CandidateContact contact, CancellationToken ct)
    {
        if (!evt.SendLetter || evt.CandidateTemplate is null || string.IsNullOrWhiteSpace(contact.Email)) return;
        if (!await toggles.IsEnabled(RecruitingTemplateCodes.LettersToggle, ct)) return;

        var dedupe = $"application.stage-changed:{evt.TransitionId}";
        if (await db.EmailOutbox.AnyAsync(e => e.ToEmail == contact.Email && e.DedupeKey == dedupe, ct)) return;
        var letter = await letters.Render(evt.CandidateTemplate,
            new LetterModel(contact.FullName, evt.VacancyTitle, evt.DepartmentName, evt.ToStageName, null), ct);
        if (letter is null) return;
        db.EmailOutbox.Add(new EmailOutboxItem(null, contact.Email, letter.Subject, letter.Body, dedupe, RecipientKinds.ExternalEmail));
    }

    private async Task NotifyManager(ApplicationStageChanged evt, CandidateContact contact, CancellationToken ct)
    {
        if (!evt.NotifyManager || evt.ManagerUserId is not { } managerId) return;
        var manager = (await access.GetUsers([managerId], ct)).FirstOrDefault();
        if (manager is null) return;

        var templates = await db.Templates.AsNoTracking().Where(t => t.Code == RecruitingTemplateCodes.ManagerNotice).ToListAsync(ct);
        var link = $"/recruiting/applications/{evt.ApplicationId}";
        var model = new { candidate_name = contact.FullName, vacancy = evt.VacancyTitle, department = evt.DepartmentName, stage = evt.ToStageName, link };
        var dedupe = $"application.manager-notice:{evt.TransitionId}";

        if (templates.FirstOrDefault(t => t.Channel == Channels.InApp) is { } inApp
            && !await db.InboxItems.AnyAsync(i => i.UserId == managerId && i.DedupeKey == dedupe, ct))
            db.InboxItems.Add(new InboxItem(managerId, Scribe.Render(inApp.Subject, model), Scribe.Render(inApp.Body, model), link, dedupe));

        if (templates.FirstOrDefault(t => t.Channel == Channels.Email) is { } email && !string.IsNullOrWhiteSpace(manager.Email)
            && !await db.EmailOutbox.AnyAsync(e => e.ToEmail == manager.Email && e.DedupeKey == dedupe, ct))
            db.EmailOutbox.Add(new EmailOutboxItem(managerId, manager.Email, Scribe.Render(email.Subject, model), Scribe.Render(email.Body, model), dedupe));
    }
}

/// <summary>Прострочений SLA етапу: повідомлення рекрутеру заявки (один раз на етап).</summary>
internal sealed class ApplicationSlaOverdueHandler(NotificationsDbContext db, ICandidateContactDirectory contacts, IRealtimePublisher realtime)
    : IIntegrationEventHandler<ApplicationSlaOverdue>
{
    public async Task Handle(ApplicationSlaOverdue evt, CancellationToken ct)
    {
        if (evt.RecruiterId is { } recruiterId)
        {
            var template = await db.Templates.AsNoTracking()
                .FirstOrDefaultAsync(t => t.Code == RecruitingTemplateCodes.SlaOverdue && t.Channel == Channels.InApp, ct);
            var dedupe = $"{RecruitingTemplateCodes.SlaOverdue}:{evt.ApplicationId}:{evt.DueAt:O}";
            if (template is not null && !await db.InboxItems.AnyAsync(i => i.UserId == recruiterId && i.DedupeKey == dedupe, ct))
            {
                var link = $"/recruiting/applications/{evt.ApplicationId}";
                var model = new
                {
                    candidate_name = (await contacts.Get(evt.CandidateId, ct))?.FullName ?? "—",
                    vacancy = evt.VacancyTitle,
                    stage = evt.StageName,
                    due_date = evt.DueAt.ToString("dd.MM.yyyy"),
                    link
                };
                db.InboxItems.Add(new InboxItem(recruiterId, Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model), link, dedupe));
            }
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Вакансія відкрита понад поріг днів (60/90): повідомлення рекрутерам і HRBP області (один раз на поріг).</summary>
internal sealed class VacancyAgeThresholdHandler(NotificationsDbContext db, IAccessDirectory access, IRealtimePublisher realtime)
    : IIntegrationEventHandler<VacancyAgeThresholdReached>
{
    public async Task Handle(VacancyAgeThresholdReached evt, CancellationToken ct)
    {
        var template = await db.Templates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Code == RecruitingTemplateCodes.VacancyAge && t.Channel == Channels.InApp, ct);
        if (template is not null)
        {
            var recipients = (await access.FindUsersByRole("recruiter", evt.DepartmentId, ct))
                .Concat(await access.FindUsersByRole("hrbp", evt.DepartmentId, ct))
                .DistinctBy(u => u.UserId).ToList();
            var link = $"/recruiting/vacancies/{evt.VacancyId}";
            var model = new { vacancy = evt.VacancyTitle, department = evt.DepartmentName, days = evt.Days, link };
            var dedupe = $"{RecruitingTemplateCodes.VacancyAge}:{evt.VacancyId}:{evt.Days}";
            foreach (var user in recipients)
                if (!await db.InboxItems.AnyAsync(i => i.UserId == user.UserId && i.DedupeKey == dedupe, ct))
                    db.InboxItems.Add(new InboxItem(user.UserId, Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model), link, dedupe));
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}

/// <summary>Сайт не прийняв, не зняв або сам прибрав оголошення: повідомлення тому, хто публікував; для автоматичних — рекрутерам області.</summary>
internal sealed class VacancyPublicationFailedHandler(NotificationsDbContext db, IAccessDirectory access, IRealtimePublisher realtime)
    : IIntegrationEventHandler<VacancyPublicationFailed>
{
    public async Task Handle(VacancyPublicationFailed evt, CancellationToken ct)
    {
        var template = await db.Templates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Code == RecruitingTemplateCodes.PublicationFailed && t.Channel == Channels.InApp, ct);
        if (template is not null)
        {
            var recipients = evt.RequestedBy is { } by ? await access.GetActiveUsers([by], ct) : [];
            if (recipients.Count == 0) recipients = await access.FindUsersByRole("recruiter", evt.DepartmentId, ct);
            var link = $"/recruiting/vacancies/{evt.VacancyId}";
            var model = new { vacancy = evt.VacancyTitle, site = evt.Site, link };
            var dedupe = $"{RecruitingTemplateCodes.PublicationFailed}:{evt.NoticeId}";
            foreach (var user in recipients.DistinctBy(u => u.UserId))
                if (!await db.InboxItems.AnyAsync(i => i.UserId == user.UserId && i.DedupeKey == dedupe, ct))
                    db.InboxItems.Add(new InboxItem(user.UserId, Scribe.Render(template.Subject, model), Scribe.Render(template.Body, model), link, dedupe));
        }
        await InboxSaver.Save(db, realtime, ct);
    }
}
