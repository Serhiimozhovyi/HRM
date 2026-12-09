using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.CandidatePortal.Application;

public static class PortalSettings
{
    public const string LinkTtlDays = "portal.link-ttl-days";
    public const int DefaultLinkTtlDays = 7;
    public const string RetentionDays = "portal.retention-days";
    public const int DefaultRetentionDays = 180;
}

public static class PortalFileOwner
{
    public const string Module = "CandidatePortal";
    public const string Questionnaire = "questionnaire";
}

internal static class PortalErrors
{
    /// <summary>Невідомий, прострочений і відкликаний токен відповідають однаково: без підказок (ADR-0013).</summary>
    public static NotFoundException LinkNotFound() => new("link_not_found", "Посилання недійсне або застаріло.");

    public static AppException SessionRequired() =>
        new("session_required", "Підтвердіть email кодом, щоб продовжити.", StatusCodes.Status401Unauthorized);
}

/// <summary>Знаходить активне посилання за токеном; токен, якого немає, і той, що вичерпав строк чи відкликаний, — однаковий 404.</summary>
internal sealed class LinkResolver(PortalDbContext db, TimeProvider time)
{
    public async Task<(FormLink Link, Questionnaire Questionnaire)> Resolve(string? token, CancellationToken ct)
    {
        if (!PortalTokens.LooksLikeToken(token)) throw PortalErrors.LinkNotFound();
        var hash = PortalTokens.Hash(token!);
        var link = await db.FormLinks.FirstOrDefaultAsync(l => l.TokenHash == hash, ct);
        if (link is null || !link.IsActive(time.GetUtcNow())) throw PortalErrors.LinkNotFound();
        var questionnaire = await db.Questionnaires.FirstAsync(q => q.Id == link.QuestionnaireId, ct);
        if (questionnaire.PurgedAt is not null) throw PortalErrors.LinkNotFound();
        return (link, questionnaire);
    }
}

/// <summary>Сесія анкети за cookie: хеш у БД, 30 хв ковзного вікна; діє, доки діє посилання.</summary>
internal sealed class PublicSessions(PortalDbContext db, TimeProvider time)
{
    public async Task<(PortalSession Session, Questionnaire Questionnaire)> Require(string? sessionToken, CancellationToken ct)
    {
        if (!PortalTokens.LooksLikeToken(sessionToken)) throw PortalErrors.SessionRequired();
        var now = time.GetUtcNow();
        var hash = PortalTokens.Hash(sessionToken!);
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (session is null || !session.IsActive(now)) throw PortalErrors.SessionRequired();
        var link = await db.FormLinks.AsNoTracking().FirstAsync(l => l.Id == session.FormLinkId, ct);
        if (!link.IsActive(now)) throw PortalErrors.SessionRequired();
        var questionnaire = await db.Questionnaires.FirstAsync(q => q.Id == session.QuestionnaireId, ct);
        if (questionnaire.PurgedAt is not null) throw PortalErrors.SessionRequired();
        if (session.Slide(now)) await db.SaveChangesAsync(ct);
        return (session, questionnaire);
    }
}

/// <summary>Область видимості анкети — через підрозділ вакансії, як у кандидата; чужа анкета — 404.</summary>
internal sealed class QuestionnaireAccess(PortalDbContext db, IDataScope scope, ICurrentUser user)
{
    public async Task<Questionnaire> Load(Guid id, string permission, CancellationToken ct) =>
        Check(await db.Questionnaires.FirstOrDefaultAsync(q => q.Id == id, ct), await scope.DepartmentIds(permission, ct));

    public async Task<Questionnaire> LoadByApplication(Guid applicationId, string permission, CancellationToken ct) =>
        Check(await db.Questionnaires.FirstOrDefaultAsync(q => q.ApplicationId == applicationId, ct), await scope.DepartmentIds(permission, ct));

    public async Task<IQueryable<Questionnaire>> Visible(string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        IQueryable<Questionnaire> query = db.Questionnaires;
        if (allowed.Unrestricted) return query;
        var ids = allowed.DepartmentIds.ToList();
        var me = user.UserId;
        var own = allowed.Own;
        return query.Where(q => ids.Contains(q.DepartmentId) || (own && me != null && q.CreatedBy == me));
    }

    public bool Allows(DepartmentScope allowed, Guid departmentId, Guid? createdBy) =>
        allowed.Allows(departmentId) || (allowed.Own && user.UserId is { } me && createdBy == me);

    private Questionnaire Check(Questionnaire? q, DepartmentScope allowed) =>
        q is not null && Allows(allowed, q.DepartmentId, q.CreatedBy)
            ? q
            : throw new NotFoundException("questionnaire_not_found", "Анкету не знайдено.");
}

/// <summary>Створює анкету за заявкою й випускає нове посилання (старі відкликаються); лист ставить у чергу подія portal.email-requested.</summary>
internal sealed class QuestionnaireIssuer(PortalDbContext db, ISettings settings, IFieldProtector protector, TimeProvider time)
{
    /// <summary>Нова анкета або повторне надсилання. null — анкета вже заповнена й повторне надсилання неможливе.</summary>
    public async Task<Questionnaire?> Issue(ApplicationRef application, bool resend, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var questionnaire = await db.Questionnaires.FirstOrDefaultAsync(q => q.ApplicationId == application.ApplicationId, ct);
        if (questionnaire is null)
        {
            var initial = new JsonObject
            {
                ["header"] = new JsonObject { ["department"] = application.DepartmentName, ["vacancy"] = application.VacancyTitle }
            };
            questionnaire = Questionnaire.Create(application.CandidateId, application.ApplicationId, application.VacancyId,
                application.DepartmentId, application.VacancyTitle, application.DepartmentName, now, initial.ToJsonString());
            db.Questionnaires.Add(questionnaire);
        }
        else
        {
            if (!questionnaire.IsEditableByCandidate) return null;
            if (!resend) return questionnaire;
            foreach (var old in await db.FormLinks.Where(l => l.QuestionnaireId == questionnaire.Id && l.RevokedAt == null).ToListAsync(ct))
                old.Revoke(now);
        }

        var days = await settings.Get(PortalSettings.LinkTtlDays, PortalSettings.DefaultLinkTtlDays, ct);
        var token = PortalTokens.NewToken();
        var link = new FormLink(questionnaire.Id, PortalTokens.Hash(token), now.AddDays(Math.Max(1, days)));
        db.FormLinks.Add(link);
        db.OutgoingEmails.Add(OutgoingEmail.Request(OutgoingEmailKinds.Link, link.Id, protector.Protect(token)));
        return questionnaire;
    }
}

/// <summary>
/// «Майбутній працівник»: коли анкету перевірено й кандидата найнято, просить Org створити особу (source = hrm). У команді
/// немає відкритого РНОКПП, лише blind index. Org ідемпотентний, тож повторний виклик безпечний.
/// </summary>
internal sealed class FutureEmployeeRegistrar(IFieldProtector protector, IDispatcher dispatcher)
{
    public async Task TryRegister(Questionnaire questionnaire, CancellationToken ct)
    {
        if (!questionnaire.ReadyForFutureEmployee) return;
        var data = QuestionnaireData.Reveal(QuestionnaireTemplate.V1, QuestionnaireData.Parse(questionnaire.DataJson), protector);
        var personal = data["personal"] as JsonObject;
        string? Get(string key) => personal?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        var lastName = Get("last_name");
        var firstName = Get("first_name");
        if (lastName is null || firstName is null) return;
        var taxId = Get("tax_id");
        var personId = await dispatcher.Send(new RegisterFutureEmployeeCommand(
            questionnaire.Id.ToString("N"), lastName, firstName, Get("middle_name"), Get("email"),
            taxId is null ? null : protector.BlindIndex(taxId)), ct);
        questionnaire.SetFuturePerson(personId);
    }
}

internal static class JsonExtensions
{
    public static JsonObject ToNode(this JsonElement element) =>
        JsonNode.Parse(element.GetRawText()) as JsonObject ?? new JsonObject();

    public static JsonElement ToElement(this JsonNode node) => JsonSerializer.SerializeToElement(node);
}
