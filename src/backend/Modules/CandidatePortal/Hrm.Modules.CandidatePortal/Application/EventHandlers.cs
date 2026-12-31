using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.CandidatePortal.Application;

/// <summary>
/// Реакція на переходи заявки (Recruiting → Portal): етап «Перевірка СБ» створює анкету й ставить лист із посиланням
/// (тогл portal.auto-send); етап «Найм» фіксує найм і, якщо анкету вже перевірено, створює «майбутнього працівника»;
/// відмова чи зняття закривають посилання й сесії та запускають відлік строку зберігання.
/// Inbox-запис потрапляє в транзакцію SaveChanges цього обробника (PortalDbContext у конструкторі), а не в транзакцію
/// команди Org, яку обробник викликає раніше: збій збереження тут поверне подію на повтор, а Org ідемпотентний.
/// </summary>
internal sealed class ApplicationStageChangedHandler(
    PortalDbContext db, IFeatureToggles toggles, IApplicationDirectory applications, QuestionnaireIssuer issuer,
    FutureEmployeeRegistrar registrar, QuestionnaireCloser closer, ICandidateContactDirectory contacts, TimeProvider time)
    : IIntegrationEventHandler<ApplicationStageChanged>
{
    public async Task Handle(ApplicationStageChanged evt, CancellationToken ct)
    {
        switch (evt.ToStage)
        {
            case RecruitingStages.SecurityCheck: await AutoSend(evt, ct); break;
            case RecruitingStages.Hired: await Hired(evt, ct); break;
            case RecruitingStages.Rejected or RecruitingStages.Withdrawn: await Closed(evt, ct); break;
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task AutoSend(ApplicationStageChanged evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(CandidatePortalModule.QuestionnairesFeature.Key, ct)
            || !await toggles.IsEnabled(CandidatePortalModule.AutoSendFeature.Key, ct)) return;
        var application = await applications.Get(evt.ApplicationId, ct);
        if (application is null || application.Status != ApplicationStatuses.Active) return;
        // Без email лист не піде, а статус «Надіслано» був би неправдою: анкету надішле рекрутер, коли додасть адресу.
        if (string.IsNullOrWhiteSpace((await contacts.Get(application.CandidateId, ct))?.Email)) return;
        // Анкета вже є (повторна подія, ручне надсилання раніше) — нічого не дублюємо.
        await issuer.Issue(application, resend: false, ct);
    }

    private async Task Hired(ApplicationStageChanged evt, CancellationToken ct)
    {
        var questionnaire = await db.Questionnaires.FirstOrDefaultAsync(q => q.ApplicationId == evt.ApplicationId, ct);
        if (questionnaire is null || questionnaire.PurgedAt is not null) return;
        questionnaire.RegisterHired(time.GetUtcNow());
        await registrar.TryRegister(questionnaire, ct);
    }

    private async Task Closed(ApplicationStageChanged evt, CancellationToken ct)
    {
        var questionnaire = await db.Questionnaires.FirstOrDefaultAsync(q => q.ApplicationId == evt.ApplicationId, ct);
        if (questionnaire is null || questionnaire.PurgedAt is not null) return;
        await closer.Close(questionnaire, time.GetUtcNow(), ct);
    }
}

/// <summary>
/// Надіслану анкету перевіряє кадровик, розділ IV — служба безпеки: обидва дізнаються одразу. Сповіщення лише в застосунку, без ПІБ і змісту.
/// Дедуплікація за анкетою, тож повтор події нічого не додає.
/// </summary>
internal sealed class QuestionnaireNotices(PortalDbContext db, IUserNotifications notifications, IApplicationNoticeDirectory applications)
    : IIntegrationEventHandler<QuestionnaireSubmitted>, IIntegrationEventHandler<QuestionnaireVerified>
{
    public async Task Handle(QuestionnaireSubmitted evt, CancellationToken ct)
    {
        if (await db.Questionnaires.AsNoTracking().FirstOrDefaultAsync(q => q.Id == evt.QuestionnaireId, ct) is { PurgedAt: null } q)
        {
            await notifications.SendToHolders(PortalPermissions.QuestionnaireVerify, evt.DepartmentId, QuestionnaireNoticeCodes.Submitted,
                Model(q, $"/portal/questionnaires/{q.Id}"), $"{QuestionnaireNoticeCodes.Submitted}:{q.Id}", ct);
            await notifications.SendToHolders(PortalPermissions.QuestionnaireSecurity, evt.DepartmentId, QuestionnaireNoticeCodes.SecurityQueue,
                Model(q, $"/security/questionnaires/{q.Id}"), $"{QuestionnaireNoticeCodes.SecurityQueue}:{q.Id}", ct);
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task Handle(QuestionnaireVerified evt, CancellationToken ct)
    {
        if (await db.Questionnaires.AsNoTracking().FirstOrDefaultAsync(q => q.Id == evt.QuestionnaireId, ct) is { PurgedAt: null } q
            && await applications.Get(evt.ApplicationId, ct) is { } notice)
            await notifications.Send(notice.Recruiters, QuestionnaireNoticeCodes.Verified, Model(q, $"/recruiting/applications/{q.ApplicationId}"),
                $"{QuestionnaireNoticeCodes.Verified}:{q.Id}", ct);
        await db.SaveChangesAsync(ct);
    }

    private static Dictionary<string, string> Model(Questionnaire q, string link) =>
        new() { ["vacancy"] = q.VacancyTitle, ["department"] = q.DepartmentName, ["link"] = link };
}

/// <summary>
/// Ставить лист кандидату (посилання на анкету або код) у чергу Notifications: секрет розшифровується тут, у черзі
/// лежить лише зашифрованим (containsSecret) і стирається там після відправлення; у Portal він обнуляється одразу.
/// Порядок: спершу лист (Notifications, дедуплікація за id запису), потім збереження Portal з inbox у тій самій
/// транзакції — повтор після збою не задублює лист і не загубить подію.
/// </summary>
internal sealed class PortalEmailRequestedHandler(
    PortalDbContext db, ICandidateContactDirectory contacts, IApplicationDirectory applications, IExternalEmailQueue emails, IFieldProtector protector,
    IConfiguration configuration, TimeProvider time, ILogger<PortalEmailRequestedHandler> logger)
    : IIntegrationEventHandler<PortalEmailRequested>
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public async Task Handle(PortalEmailRequested evt, CancellationToken ct)
    {
        var item = await db.OutgoingEmails.FirstOrDefaultAsync(e => e.Id == evt.OutgoingEmailId, ct);
        if (item is null || item.QueuedAt is not null) return;

        var link = await db.FormLinks.AsNoTracking().FirstAsync(l => l.Id == item.FormLinkId, ct);
        var questionnaire = await db.Questionnaires.AsNoTracking().FirstAsync(q => q.Id == link.QuestionnaireId, ct);
        // Після злиття дублікатів заявка вже належить основному кандидату: адреса — його, а не прихованої картки.
        var candidateId = (await applications.Get(questionnaire.ApplicationId, ct))?.CandidateId ?? questionnaire.CandidateId;
        var contact = await contacts.Get(candidateId, ct);
        if (item.SecretProtected is null || contact is null || string.IsNullOrWhiteSpace(contact.Email)
            || !link.IsActive(time.GetUtcNow()))
        {
            // Без адреси, секрету чи живого посилання лист не потрібен; не повторюємо.
            logger.LogWarning("Лист кандидату {Kind} не поставлено: немає адреси, секрету або посилання вже недійсне (запис {Id})", item.Kind, item.Id);
            item.DiscardSecret();
            item.MarkQueued(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }

        var secret = protector.Unprotect(item.SecretProtected, item.SecretContext);
        var model = new Dictionary<string, string>
        {
            ["candidate_name"] = contact.FullName,
            ["vacancy"] = questionnaire.VacancyTitle,
            ["department"] = questionnaire.DepartmentName,
            ["expires_at"] = TimeZoneInfo.ConvertTime(link.ExpiresAt, Kyiv).ToString("dd.MM.yyyy HH:mm"),
            ["minutes"] = Otp.Lifetime.ToString()
        };
        string template;
        if (item.Kind == OutgoingEmailKinds.Link)
        {
            template = PortalTemplateCodes.QuestionnaireLink;
            // Токен — у фрагменті (#): браузер не надсилає його на сервер, тож він не потрапляє в журнали доступу й Referer.
            model["link"] = PortalLinks.ForToken(configuration, secret);
        }
        else
        {
            template = PortalTemplateCodes.Otp;
            model["code"] = secret;
        }

        await emails.Enqueue(template, contact.Email, model, item.DedupeKey, containsSecret: true, ct);
        item.MarkQueued(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Адреса анкети в листі: <c>{Portal:PublicBaseUrl}/q#{токен}</c>.</summary>
public static class PortalLinks
{
    public const string BaseUrlKey = "Portal:PublicBaseUrl";

    public static string ForToken(IConfiguration configuration, string token) =>
        $"{(configuration[BaseUrlKey] ?? "").TrimEnd('/')}/q#{token}";
}
