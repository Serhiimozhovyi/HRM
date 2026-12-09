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
/// (тогл portal.auto-send); етап «Найм» фіксує найм і, якщо анкету вже перевірено, створює «майбутнього працівника».
/// Один SaveChanges у кінці: inbox-запис потрапляє в ту саму транзакцію.
/// </summary>
internal sealed class ApplicationStageChangedHandler(
    PortalDbContext db, IFeatureToggles toggles, IApplicationDirectory applications, QuestionnaireIssuer issuer,
    FutureEmployeeRegistrar registrar, TimeProvider time)
    : IIntegrationEventHandler<ApplicationStageChanged>
{
    public async Task Handle(ApplicationStageChanged evt, CancellationToken ct)
    {
        if (evt.ToStage == RecruitingStages.SecurityCheck) await AutoSend(evt, ct);
        else if (evt.ToStage == RecruitingStages.Hired) await Hired(evt, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task AutoSend(ApplicationStageChanged evt, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(CandidatePortalModule.QuestionnairesFeature.Key, ct)
            || !await toggles.IsEnabled(CandidatePortalModule.AutoSendFeature.Key, ct)) return;
        var application = await applications.Get(evt.ApplicationId, ct);
        if (application is null) return;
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
}

/// <summary>
/// Ставить лист кандидату (посилання на анкету або код) у чергу Notifications. Секрет розшифровується тут і одразу
/// обнуляється; дедуплікація за id запису робить обробник ідемпотентним.
/// </summary>
internal sealed class PortalEmailRequestedHandler(
    PortalDbContext db, ICandidateContactDirectory contacts, IExternalEmailQueue emails, IFieldProtector protector,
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
        var contact = await contacts.Get(questionnaire.CandidateId, ct);
        if (item.SecretProtected is null || contact is null || string.IsNullOrWhiteSpace(contact.Email))
        {
            // Без адреси чи секрету лист не потрібен; не повторюємо.
            logger.LogWarning("Лист кандидату {Kind} не поставлено: немає адреси або секрету (запис {Id})", item.Kind, item.Id);
            item.DiscardSecret();
            item.MarkQueued(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
            return;
        }

        var secret = protector.Unprotect(item.SecretProtected);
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
            model["link"] = $"{(configuration["Portal:PublicBaseUrl"] ?? "").TrimEnd('/')}/q/{secret}";
        }
        else
        {
            template = PortalTemplateCodes.Otp;
            model["code"] = secret;
        }

        // Спершу лист (дедуплікація за id), потім обнулення секрету: повтор після збою не задублює лист.
        await emails.Enqueue(template, contact.Email, model, $"portal.{item.Kind}:{item.Id}", ct);
        item.MarkQueued(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}
