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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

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

    /// <summary>
    /// Розділ IV (SecurityOnly) бачить і виправляє лише той, хто має portal.questionnaire.security з областю на цю анкету;
    /// кадровик без цього дозволу розділу не бачить (TDD, «Зміни після рев'ю»).
    /// </summary>
    public async Task<bool> SeesSecuritySection(Questionnaire q, CancellationToken ct) =>
        user.Has(PortalPermissions.QuestionnaireSecurity)
        && Allows(await scope.DepartmentIds(PortalPermissions.QuestionnaireSecurity, ct), q.DepartmentId, q.CreatedBy);

    public bool Allows(DepartmentScope allowed, Guid departmentId, Guid? createdBy) =>
        allowed.Allows(departmentId) || (allowed.Own && user.UserId is { } me && createdBy == me);

    private Questionnaire Check(Questionnaire? q, DepartmentScope allowed) =>
        q is not null && Allows(allowed, q.DepartmentId, q.CreatedBy)
            ? q
            : throw new NotFoundException("questionnaire_not_found", "Анкету не знайдено.");
}

/// <summary>Створює анкету за заявкою й випускає нове посилання (старі відкликаються); лист ставить у чергу подія portal.email-requested.</summary>
internal sealed class QuestionnaireIssuer(
    PortalDbContext db, ISettings settings, IFieldProtector protector, IOrgDirectory org, ICandidateContactDirectory contacts, TimeProvider time)
{
    /// <summary>Нова анкета або повторне надсилання. null — анкета вже заповнена й повторне надсилання неможливе.</summary>
    public async Task<Questionnaire?> Issue(ApplicationRef application, bool resend, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var questionnaire = await db.Questionnaires.FirstOrDefaultAsync(q => q.ApplicationId == application.ApplicationId, ct);
        if (questionnaire is null)
        {
            var initial = await Prefill(application, ct);
            questionnaire = Questionnaire.Create(application.CandidateId, application.ApplicationId, application.VacancyId,
                application.DepartmentId, application.VacancyTitle, application.DepartmentName, now, initial.ToJsonString());
            db.Questionnaires.Add(questionnaire);
        }
        else
        {
            if (!questionnaire.IsEditableByCandidate) return null;
            if (!resend)
            {
                RegisterHiredIfSo(questionnaire, application, now);
                return questionnaire;
            }
            foreach (var old in await db.FormLinks.Where(l => l.QuestionnaireId == questionnaire.Id && l.RevokedAt == null).ToListAsync(ct))
                old.Revoke(now);
        }
        // Анкету надіслано вже найнятому кандидату: подія «Найм» була раніше за анкету, тож фіксуємо найм тут, інакше
        // анкета лишилася б без HiredAt (без «майбутнього працівника» й під ретенцією).
        RegisterHiredIfSo(questionnaire, application, now);

        var days = await settings.Get(PortalSettings.LinkTtlDays, PortalSettings.DefaultLinkTtlDays, ct);
        var token = PortalTokens.NewToken();
        var link = new FormLink(questionnaire.Id, PortalTokens.Hash(token), now.AddDays(Math.Max(1, days)));
        db.FormLinks.Add(link);
        db.OutgoingEmails.Add(OutgoingEmail.Request(OutgoingEmailKinds.Link, link.Id, token, (v, c) => protector.Protect(v, c)));
        return questionnaire;
    }

    /// <summary>
    /// Те, що HRM уже знає (БВ-2 анкети): кандидат перевіряє й виправляє. ПІБ не підставляємо: у картці воно одним рядком, і порядок слів
    /// буває різний, а в документах помилка дорога.
    /// </summary>
    private async Task<JsonObject> Prefill(ApplicationRef application, CancellationToken ct)
    {
        var header = new JsonObject { ["department"] = application.DepartmentName, ["vacancy"] = application.VacancyTitle };
        var unit = application.StaffingUnitId is { } id ? await org.GetStaffingUnit(id, ct) : null;
        if (!string.IsNullOrWhiteSpace(unit?.EnterpriseName)) header["enterprise"] = unit.EnterpriseName;
        if (!string.IsNullOrWhiteSpace(unit?.ManagerName)) header["manager_name"] = unit.ManagerName;
        var initial = new JsonObject { ["header"] = header };
        if ((await contacts.Get(application.CandidateId, ct))?.Email is { Length: > 0 } email)
            initial["personal"] = new JsonObject { ["email"] = email };
        return initial;
    }

    private static void RegisterHiredIfSo(Questionnaire questionnaire, ApplicationRef application, DateTimeOffset now)
    {
        if (application.Status == ApplicationStatuses.Hired || application.StageCode == RecruitingStages.Hired)
            questionnaire.RegisterHired(now);
    }
}

/// <summary>
/// Заявку закрито без найму (відмова або зняття): посилання відкликаються, сесії й коди закриваються, незашифровані
/// секрети листів стираються. Від цієї дати рахується строк зберігання анкети.
/// </summary>
internal sealed class QuestionnaireCloser(PortalDbContext db)
{
    public async Task Close(Questionnaire questionnaire, DateTimeOffset now, CancellationToken ct)
    {
        questionnaire.RegisterClosed(now);
        var links = await db.FormLinks.Where(l => l.QuestionnaireId == questionnaire.Id).ToListAsync(ct);
        var linkIds = links.Select(l => l.Id).ToList();
        foreach (var link in links) link.Revoke(now);
        foreach (var session in await db.Sessions.Where(s => linkIds.Contains(s.FormLinkId) && s.ExpiresAt > now).ToListAsync(ct))
            session.Close(now);
        foreach (var otp in await db.Otps.Where(o => linkIds.Contains(o.FormLinkId) && o.ConsumedAt == null && o.ExpiresAt > now).ToListAsync(ct))
            otp.Invalidate(now);
        foreach (var email in await db.OutgoingEmails.Where(e => linkIds.Contains(e.FormLinkId) && e.SecretProtected != null).ToListAsync(ct))
            email.DiscardSecret();
    }
}

/// <summary>
/// «Майбутній працівник»: коли анкету перевірено й кандидата найнято, просить Org створити особу (source = hrm). У команді
/// немає відкритого РНОКПП, лише blind index. Org ідемпотентний, тож повторний виклик безпечний. Якщо Org уже має особу
/// з тим самим РНОКПП з іншого джерела, анкета отримує позначку конфлікту для кадровика замість автоматичного зв'язку.
/// </summary>
internal sealed class FutureEmployeeRegistrar(IFieldProtector protector, IDispatcher dispatcher)
{
    public async Task TryRegister(Questionnaire questionnaire, CancellationToken ct)
    {
        if (!questionnaire.ReadyForFutureEmployee) return;
        var personalSection = QuestionnaireTemplate.For(questionnaire.TemplateVersion).Section("personal")!;
        var data = QuestionnaireData.Reveal(QuestionnaireTemplate.For(questionnaire.TemplateVersion), QuestionnaireData.Parse(questionnaire.DataJson), protector,
            questionnaire.Id, s => s.Id == personalSection.Id);
        var personal = data["personal"] as JsonObject;
        string? Get(string key) => personal?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        var lastName = Get("last_name");
        var firstName = Get("first_name");
        if (lastName is null || firstName is null) return;
        var taxId = Get("tax_id");
        var result = await dispatcher.Send(new RegisterFutureEmployeeCommand(
            questionnaire.Id.ToString("N"), lastName, firstName, Get("middle_name"), Get("email"),
            taxId is null ? null : protector.BlindIndex(BlindIndexPurposes.TaxId, taxId)), ct);
        if (result.PersonId is { } personId) questionnaire.SetFuturePerson(personId);
        else if (result.Conflict) questionnaire.FlagFuturePersonConflict();
    }
}

internal static class JsonExtensions
{
    public static JsonObject ToNode(this JsonElement element) =>
        JsonNode.Parse(element.GetRawText()) as JsonObject ?? new JsonObject();

    public static JsonElement ToElement(this JsonNode node) => JsonSerializer.SerializeToElement(node);
}

/// <summary>
/// Без Portal:PublicBaseUrl посилання в листі кандидату вийшло б відносним і непрацюючим: поза Local, Development і тестами
/// хост не стартує. Адреса має бути абсолютною https (у Local дозволено http).
/// </summary>
internal sealed class PortalConfigurationCheck(IConfiguration configuration, IHostEnvironment environment) : IHostedService
{
    private static readonly string[] Relaxed = ["Local", "Development", "Test", "Testing"];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Збірка генерує OpenAPI, запускаючи хост без конфігурації середовища (GetDocument.Insider): там перевірка не потрібна.
        if (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") return Task.CompletedTask;
        Validate(configuration[PortalLinks.BaseUrlKey], environment.EnvironmentName);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public static void Validate(string? baseUrl, string environmentName)
    {
        if (Relaxed.Contains(environmentName, StringComparer.OrdinalIgnoreCase)) return;
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(
                $"Не задано {PortalLinks.BaseUrlKey} (абсолютна https-адреса Hrm.Public) у середовищі {environmentName}: посилання в листах кандидатам не працювали б.");
    }
}
