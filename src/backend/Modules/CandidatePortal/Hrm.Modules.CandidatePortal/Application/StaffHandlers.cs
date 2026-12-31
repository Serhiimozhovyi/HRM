using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.CandidatePortal.Application;

// ---- DTO API працівників ----

/// <summary>Статус анкети без змісту: його бачать рекрутер і керівник.</summary>
public sealed record QuestionnaireStatusDto(
    Guid Id, Guid ApplicationId, Guid CandidateId, string VacancyTitle, string DepartmentName, string Status,
    DateTimeOffset SentAt, DateTimeOffset? OpenedAt, DateTimeOffset? SubmittedAt, DateTimeOffset? VerifiedAt, DateTimeOffset? TransferredAt)
{
    /// <summary>ПІБ кандидата: лише в списках анкет і черзі служби безпеки (кого перевіряють). Null — кандидата знеособлено.</summary>
    [Hrm.Platform.Domain.Sensitive]
    public string? CandidateName { get; init; }
}

public sealed record QuestionnaireDocumentDto(Guid FileId, string Kind, string Name, long Size, string ScanStatus, DateTimeOffset CreatedAt);

public sealed record CorrectionDto(string Path, Guid? By, DateTimeOffset At);

/// <summary>
/// Анкета для кадровика: розділи (поля Protected розшифровано), документи, позначки виправлень. Розділ IV (SecurityOnly) і поля
/// SecurityOnly інших розділів (відомості про судимість) є в <see cref="Data"/> лише для того, хто має portal.questionnaire.security
/// (<see cref="SecuritySectionIncluded"/>); кадровик бачить лише «так/ні» (рішення Сергія, 2026-12-14, Q-285).
/// <see cref="FuturePersonConflict"/> — в Org уже є особа з тим самим РНОКПП з іншого джерела: автоматично не зв'язано.
/// </summary>
public sealed record QuestionnaireContentDto(
    QuestionnaireStatusDto Status, int TemplateVersion, JsonElement Data, IReadOnlyList<CorrectionDto> Corrections,
    IReadOnlyList<QuestionnaireDocumentDto> Documents, Guid? FuturePersonId, bool FuturePersonConflict, bool SecuritySectionIncluded);

/// <summary>
/// Для служби безпеки: розділ IV, документи й <see cref="SecurityFields"/> — поля SecurityOnly інших розділів разом із полями,
/// від яких вони залежать (<c>{ "personal": { "criminal_record": "yes", "criminal_details": "…" } }</c>).
/// </summary>
public sealed record SecuritySectionDto(
    Guid Id, Guid ApplicationId, string VacancyTitle, string DepartmentName, string Status, string SectionId, JsonElement Data, IReadOnlyList<CorrectionDto> Corrections,
    IReadOnlyList<QuestionnaireDocumentDto> Documents, JsonElement SecurityFields, int TemplateVersion,
    [property: Hrm.Platform.Domain.Sensitive] string? CandidateName = null);

/// <summary>Версії текстів розділу V, зафіксовані під час підпису (null — анкету ще не підписано або підписано до PR 2).</summary>
public sealed record ConsentMetaDto(
    int TemplateVersion, DateTimeOffset SignedAt, string? NoticeVersion, string? AckPersonalDataVersion, string? AckInternalRulesVersion);

/// <summary>
/// «Особовий листок» для кадровика: проєкція анкети — лише поля з ознакою PersonalSheet, без розділу IV і полів SecurityOnly
/// (зі складу родини — нічого, лише сімейний стан; Q-307). Дані не копіюються: щоразу збираються з анкети.
/// </summary>
public sealed record PersonalSheetDto(Guid Id, string Status, int TemplateVersion, JsonElement Data, ConsentMetaDto? Consent);

public sealed record ExportFile(byte[] Content, string ContentType, string FileName);

internal static class StaffMapping
{
    public static QuestionnaireStatusDto ToStatus(this Questionnaire q) =>
        new(q.Id, q.ApplicationId, q.CandidateId, q.VacancyTitle, q.DepartmentName, q.Status, q.SentAt, q.OpenedAt, q.SubmittedAt,
            q.VerifiedAt, q.TransferredAt);

    public static async Task<IReadOnlyList<QuestionnaireStatusDto>> WithNames(this IReadOnlyList<Questionnaire> rows, ICandidateContactDirectory contacts, CancellationToken ct)
    {
        var names = await contacts.Names(rows.Where(q => q.PurgedAt is null).Select(q => q.CandidateId).Distinct().ToList(), ct);
        return rows.Select(q => q.ToStatus() with { CandidateName = names.GetValueOrDefault(q.CandidateId) }).ToList();
    }

    public static IReadOnlyList<CorrectionDto> Corrections(this Questionnaire q, string? sectionId = null) =>
        (JsonSerializer.Deserialize<List<CorrectionDto>>(q.CorrectionsJson, JsonSerializerOptions.Web) ?? [])
        .Where(c => sectionId is null || c.Path.StartsWith(sectionId + ".", StringComparison.Ordinal)).ToList();

    /// <summary>Розділи, які бачить кадровик: розділ IV — лише з дозволом служби безпеки.</summary>
    public static Func<TemplateSection, bool> StaffSections(bool seesSecurity) => s => seesSecurity || !s.SecurityOnly;

    /// <summary>Вміст анкети для кадровика з урахуванням доступу до розділу IV (дані й позначки виправлень).</summary>
    public static async Task<QuestionnaireContentDto> Content(
        this Questionnaire q, PortalDbContext db, IFileStore files, IFieldProtector protector, bool seesSecurity, CancellationToken ct)
    {
        // Чернетку, яку кандидат ще заповнює (без підпису й згоди), працівники не бачать: лише статус (Q-319, робоче припущення).
        if (q.IsDraft)
            return new QuestionnaireContentDto(q.ToStatus(), q.TemplateVersion, new JsonObject().ToElement(), [], [], q.FuturePersonId, q.FuturePersonConflict, seesSecurity);
        var include = StaffSections(seesSecurity);
        var template = QuestionnaireTemplate.For(q.TemplateVersion);
        var hidden = template.Sections.Where(s => !include(s)).Select(s => s.Id + ".").ToList();
        var hiddenFields = seesSecurity ? [] : QuestionnaireData.SecurityFieldPaths(template);
        var data = QuestionnaireData.Reveal(template, QuestionnaireData.Parse(q.DataJson), protector, q.Id, include);
        if (!seesSecurity) QuestionnaireData.StripSecurityFields(template, data);
        var corrections = q.Corrections().Where(c => !hidden.Any(h => c.Path.StartsWith(h, StringComparison.Ordinal))
            && !hiddenFields.Contains(c.Path)).ToList();
        return new QuestionnaireContentDto(q.ToStatus(), q.TemplateVersion, data.ToElement(), corrections,
            await Documents(db, files, q.Id, ct), q.FuturePersonId, q.FuturePersonConflict, seesSecurity);
    }

    public static ConsentMetaDto? ConsentMeta(JsonObject stored) =>
        QuestionnaireData.ConsentMeta(stored) is { } meta
            ? new ConsentMetaDto(meta["template_version"]!.GetValue<int>(), meta["signed_at"]!.GetValue<DateTimeOffset>(),
                Text(meta, "notice_version"), Text(meta, "ack_personal_data_version"), Text(meta, "ack_internal_rules_version"))
            : null;

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static async Task<IReadOnlyList<QuestionnaireDocumentDto>> Documents(
        PortalDbContext db, IFileStore files, Guid questionnaireId, CancellationToken ct)
    {
        var rows = await db.Documents.AsNoTracking().Where(d => d.QuestionnaireId == questionnaireId).OrderBy(d => d.CreatedAt).ToListAsync(ct);
        var stored = (await files.Describe(rows.Select(r => r.FileId).ToList(), ct)).ToDictionary(f => f.Id);
        return rows.Where(r => stored.ContainsKey(r.FileId))
            .Select(r => new QuestionnaireDocumentDto(r.FileId, r.Kind, stored[r.FileId].Name, stored[r.FileId].Size, stored[r.FileId].ScanStatus, r.CreatedAt))
            .ToList();
    }
}

// ---- Надсилання посилання ----

/// <summary>Рекрутер надсилає (або надсилає повторно) посилання на анкету за заявкою кандидата.</summary>
public sealed record SendQuestionnaireCommand(Guid ApplicationId) : ICommand<QuestionnaireStatusDto>;

internal sealed class SendQuestionnaireHandler(
    PortalDbContext db, IApplicationDirectory applications, ICandidateContactDirectory contacts, QuestionnaireIssuer issuer,
    IDataScope scope, ICurrentUser user)
    : ICommandHandler<SendQuestionnaireCommand, QuestionnaireStatusDto>
{
    public async Task<QuestionnaireStatusDto> Handle(SendQuestionnaireCommand command, CancellationToken ct)
    {
        var application = await applications.Get(command.ApplicationId, ct);
        var allowed = await scope.DepartmentIds(PortalPermissions.QuestionnaireSend, ct);
        // Чужа або неіснуюча заявка — однакова відповідь. Область own — заявки, які створив сам користувач.
        var visible = application is not null && (allowed.Allows(application.DepartmentId)
            || (allowed.Own && user.UserId is { } me && application.CreatedBy == me));
        if (!visible)
            throw new NotFoundException("application_not_found", "Заявку кандидата не знайдено.");
        if (application!.Status != ApplicationStatuses.Active && application.Status != ApplicationStatuses.Hired)
            throw new AppException("application_not_active", "Заявка закрита: анкету надіслати не можна.", StatusCodes.Status409Conflict);

        var contact = await contacts.Get(application.CandidateId, ct);
        if (contact is null || string.IsNullOrWhiteSpace(contact.Email))
            throw new AppException("candidate_email_missing", "У кандидата немає email: надішліть анкету після його додавання.");

        var questionnaire = await issuer.Issue(application, resend: true, ct)
            ?? throw new AppException("questionnaire_already_submitted", "Анкету вже заповнено: повторно надіслати посилання не можна.", 409);
        await db.SaveChangesAsync(ct);
        return questionnaire.ToStatus();
    }
}

// ---- Статус ----

public sealed record GetQuestionnaireStatusQuery(Guid ApplicationId) : IQuery<QuestionnaireStatusDto>;

internal sealed class GetQuestionnaireStatusHandler(QuestionnaireAccess access)
    : IQueryHandler<GetQuestionnaireStatusQuery, QuestionnaireStatusDto>
{
    public async Task<QuestionnaireStatusDto> Handle(GetQuestionnaireStatusQuery query, CancellationToken ct) =>
        (await access.LoadByApplication(query.ApplicationId, PortalPermissions.QuestionnaireStatus, ct)).ToStatus();
}

public sealed record ListQuestionnairesQuery(string? Status, int Limit) : IQuery<IReadOnlyList<QuestionnaireStatusDto>>;

internal sealed class ListQuestionnairesHandler(QuestionnaireAccess access, ICandidateContactDirectory contacts)
    : IQueryHandler<ListQuestionnairesQuery, IReadOnlyList<QuestionnaireStatusDto>>
{
    public async Task<IReadOnlyList<QuestionnaireStatusDto>> Handle(ListQuestionnairesQuery query, CancellationToken ct)
    {
        var all = await access.Visible(PortalPermissions.QuestionnaireRead, ct);
        if (query.Status is { Length: > 0 } status) all = all.Where(q => q.Status == status);
        var rows = await all.AsNoTracking().OrderByDescending(q => q.CreatedAt).ThenByDescending(q => q.Id).Take(Math.Clamp(query.Limit, 1, 100)).ToListAsync(ct);
        return await rows.WithNames(contacts, ct);
    }
}

/// <summary>Служба безпеки бачить лише список анкет зі статусом (без змісту): інакше їй нема як знайти анкету для розділу IV.</summary>
public sealed record ListSecurityQuestionnairesQuery(string? Status, int Limit) : IQuery<IReadOnlyList<QuestionnaireStatusDto>>;

internal sealed class ListSecurityQuestionnairesHandler(QuestionnaireAccess access, ICandidateContactDirectory contacts)
    : IQueryHandler<ListSecurityQuestionnairesQuery, IReadOnlyList<QuestionnaireStatusDto>>
{
    public async Task<IReadOnlyList<QuestionnaireStatusDto>> Handle(ListSecurityQuestionnairesQuery query, CancellationToken ct)
    {
        var all = await access.Visible(PortalPermissions.QuestionnaireSecurity, ct);
        // Лише надіслані кандидатом: до того розділу IV ще немає.
        all = all.Where(q => q.Status != QuestionnaireStatuses.Sent && q.Status != QuestionnaireStatuses.Opened);
        if (query.Status is { Length: > 0 } status) all = all.Where(q => q.Status == status);
        var rows = await all.AsNoTracking().OrderByDescending(q => q.CreatedAt).ThenByDescending(q => q.Id).Take(Math.Clamp(query.Limit, 1, 100)).ToListAsync(ct);
        return await rows.WithNames(contacts, ct);
    }
}

// ---- Зміст ----

public sealed record GetQuestionnaireQuery(Guid Id) : IQuery<QuestionnaireContentDto>;

internal sealed class GetQuestionnaireHandler(
    PortalDbContext db, QuestionnaireAccess access, IFieldProtector protector, IFileStore files, IAccessLog accessLog)
    : IQueryHandler<GetQuestionnaireQuery, QuestionnaireContentDto>
{
    public async Task<QuestionnaireContentDto> Handle(GetQuestionnaireQuery query, CancellationToken ct)
    {
        var questionnaire = await access.Load(query.Id, PortalPermissions.QuestionnaireRead, ct);
        var content = await questionnaire.Content(db, files, protector, await access.SeesSecuritySection(questionnaire, ct), ct);
        await accessLog.Record("Questionnaire", questionnaire.Id, AccessActions.View, ct);
        return content;
    }
}

public sealed record GetPersonalSheetQuery(Guid Id) : IQuery<PersonalSheetDto>;

internal sealed class GetPersonalSheetHandler(QuestionnaireAccess access, IFieldProtector protector, IAccessLog accessLog)
    : IQueryHandler<GetPersonalSheetQuery, PersonalSheetDto>
{
    public async Task<PersonalSheetDto> Handle(GetPersonalSheetQuery query, CancellationToken ct)
    {
        var questionnaire = await access.Load(query.Id, PortalPermissions.QuestionnaireRead, ct);
        // Листок — лише з надісланої анкети: чернетку кандидат ще не підписав (згоди на обробку даних немає).
        if (questionnaire.IsDraft)
            throw new AppException("questionnaire_not_submitted", "Особовий листок доступний після надсилання анкети кандидатом.", 409);
        var template = QuestionnaireTemplate.For(questionnaire.TemplateVersion);
        var stored = QuestionnaireData.Parse(questionnaire.DataJson);
        // Розділ IV навіть не розшифровуємо — незалежно від дозволів того, хто читає.
        var revealed = QuestionnaireData.Reveal(template, stored, protector, questionnaire.Id, s => !s.SecurityOnly);
        var sheet = QuestionnaireData.PersonalSheet(template, revealed);
        await accessLog.Record("Questionnaire", questionnaire.Id, AccessActions.View, ct);
        return new PersonalSheetDto(questionnaire.Id, questionnaire.Status, questionnaire.TemplateVersion, sheet.ToElement(),
            StaffMapping.ConsentMeta(stored));
    }
}

public sealed record GetSecuritySectionQuery(Guid Id) : IQuery<SecuritySectionDto>;

internal sealed class GetSecuritySectionHandler(
    PortalDbContext db, QuestionnaireAccess access, IFieldProtector protector, IFileStore files, IAccessLog accessLog, ICandidateContactDirectory contacts)
    : IQueryHandler<GetSecuritySectionQuery, SecuritySectionDto>
{
    public async Task<SecuritySectionDto> Handle(GetSecuritySectionQuery query, CancellationToken ct)
    {
        var questionnaire = await access.Load(query.Id, PortalPermissions.QuestionnaireSecurity, ct);
        if (questionnaire.IsDraft)
            throw new AppException("questionnaire_not_submitted", "Розділ доступний після надсилання анкети кандидатом.", 409);
        var section = QuestionnaireTemplate.For(questionnaire.TemplateVersion).Sections.First(s => s.SecurityOnly);
        var stored = QuestionnaireData.Parse(questionnaire.DataJson)[section.Id] as JsonObject ?? new JsonObject();
        var data = QuestionnaireData.RevealSection(section, stored, protector, questionnaire.Id);
        var documents = await StaffMapping.Documents(db, files, questionnaire.Id, ct);
        var all = QuestionnaireData.Parse(questionnaire.DataJson);
        var securityFields = new JsonObject();
        foreach (var (s, field) in QuestionnaireData.SecurityFields(QuestionnaireTemplate.For(questionnaire.TemplateVersion)))
        {
            if (all[s.Id] is not JsonObject stored2) continue;
            var revealed = QuestionnaireData.RevealSection(s, stored2, protector, questionnaire.Id);
            var target = securityFields[s.Id] as JsonObject ?? new JsonObject();
            securityFields[s.Id] = target;
            if (field.RequiredWhen is { Section: null } when && revealed[when.Field] is { } dep) target[when.Field] = dep.DeepClone();
            if (revealed[field.Key] is { } value) target[field.Key] = value.DeepClone();
        }
        await accessLog.Record("Questionnaire", questionnaire.Id, AccessActions.View, ct);
        return new SecuritySectionDto(questionnaire.Id, questionnaire.ApplicationId, questionnaire.VacancyTitle, questionnaire.DepartmentName, questionnaire.Status, section.Id, data.ToElement(),
            questionnaire.Corrections(section.Id), documents, securityFields.ToElement(), questionnaire.TemplateVersion,
            (await contacts.Get(questionnaire.CandidateId, ct))?.FullName);
    }
}

// ---- Виправлення й перевірка ----

public sealed record CorrectSectionCommand(Guid Id, string SectionId, JsonElement Data) : ICommand<QuestionnaireContentDto>;

internal sealed class CorrectSectionHandler(
    PortalDbContext db, QuestionnaireAccess access, IFieldProtector protector, IFileStore files, ICurrentUser user, IAccessLog accessLog, TimeProvider time)
    : ICommandHandler<CorrectSectionCommand, QuestionnaireContentDto>
{
    public async Task<QuestionnaireContentDto> Handle(CorrectSectionCommand command, CancellationToken ct)
    {
        var questionnaire = await access.Load(command.Id, PortalPermissions.QuestionnaireVerify, ct);
        var seesSecurity = await access.SeesSecuritySection(questionnaire, ct);
        var section = QuestionnaireTemplate.For(questionnaire.TemplateVersion).Section(command.SectionId);
        // Розділ IV без дозволу служби безпеки — як неіснуючий.
        if (section is null || section.Fields.Count == 0 || (section.SecurityOnly && !seesSecurity))
            throw new NotFoundException("section_not_found", "Розділ анкети не знайдено.");
        if (command.Data.ValueKind != JsonValueKind.Object)
            throw PublicRules.Invalid([new ValidationIssue(section.Id, "Очікується об'єкт з полями розділу.")]);

        var stored = QuestionnaireData.Parse(questionnaire.DataJson);
        var before = stored[section.Id] is JsonObject old ? QuestionnaireData.RevealSection(section, old, protector, questionnaire.Id) : new JsonObject();
        // Поля SecurityOnly (відомості про судимість) без дозволу служби безпеки: надіслане ігнорується, збережене лишається.
        var submitted = seesSecurity ? command.Data.ToNode() : QuestionnaireData.KeepSecurityFields(section, command.Data.ToNode(), before);
        var result = PublicRules.Checker(time, questionnaire.TemplateVersion).CheckSection(section, submitted,
            QuestionnaireData.Reveal(QuestionnaireTemplate.For(questionnaire.TemplateVersion), stored, protector, questionnaire.Id), strict: true);
        if (!result.IsValid) throw PublicRules.Invalid(result.Issues);

        // Відповідь містить усю анкету, тож це теж перегляд: запис до змін, без журналу 503.
        await accessLog.Record("Questionnaire", questionnaire.Id, AccessActions.View, ct);
        var changed = QuestionnaireData.ChangedPaths(section.Id, before, result.Data);
        if (changed.Count == 0) return await questionnaire.Content(db, files, protector, seesSecurity, ct);

        var now = time.GetUtcNow();
        var corrections = questionnaire.Corrections().Where(c => !changed.Contains(c.Path)).ToList();
        corrections.AddRange(changed.Select(p => new CorrectionDto(p, user.UserId, now)));
        stored[section.Id] = QuestionnaireData.ProtectSection(section, result.Data, protector, questionnaire.Id);
        questionnaire.CorrectByStaff(stored.ToJsonString(), JsonSerializer.Serialize(corrections, JsonSerializerOptions.Web));
        await db.SaveChangesAsync(ct);
        return await questionnaire.Content(db, files, protector, seesSecurity, ct);
    }
}

public sealed record VerifyQuestionnaireCommand(Guid Id) : ICommand<QuestionnaireStatusDto>;

internal sealed class VerifyQuestionnaireHandler(
    PortalDbContext db, QuestionnaireAccess access, FutureEmployeeRegistrar registrar, ICurrentUser user, TimeProvider time)
    : ICommandHandler<VerifyQuestionnaireCommand, QuestionnaireStatusDto>
{
    public async Task<QuestionnaireStatusDto> Handle(VerifyQuestionnaireCommand command, CancellationToken ct)
    {
        var questionnaire = await access.Load(command.Id, PortalPermissions.QuestionnaireVerify, ct);
        questionnaire.Verify(time.GetUtcNow(), user.UserId);
        // Кандидата вже найнято: «майбутній працівник» створюється зараз (Org ідемпотентний).
        await registrar.TryRegister(questionnaire, ct);
        await db.SaveChangesAsync(ct);
        return questionnaire.ToStatus();
    }
}

public sealed record MarkTransferredCommand(Guid Id) : ICommand<QuestionnaireStatusDto>;

internal sealed class MarkTransferredHandler(PortalDbContext db, QuestionnaireAccess access, ICurrentUser user, TimeProvider time)
    : ICommandHandler<MarkTransferredCommand, QuestionnaireStatusDto>
{
    public async Task<QuestionnaireStatusDto> Handle(MarkTransferredCommand command, CancellationToken ct)
    {
        var questionnaire = await access.Load(command.Id, PortalPermissions.QuestionnaireExport, ct);
        questionnaire.MarkTransferred(time.GetUtcNow(), user.UserId);
        await db.SaveChangesAsync(ct);
        return questionnaire.ToStatus();
    }
}

// ---- Пакет для 1С ----

public sealed record ExportQuestionnaireQuery(Guid Id, string Format) : IQuery<ExportFile>;

internal sealed class ExportQuestionnaireValidator : AbstractValidator<ExportQuestionnaireQuery>
{
    public ExportQuestionnaireValidator() =>
        RuleFor(x => x.Format).Must(f => f is "xlsx" or "json").WithMessage("Формат: xlsx або json.");
}

internal sealed class ExportQuestionnaireHandler(QuestionnaireAccess access, IFieldProtector protector, IAccessLog accessLog, TimeProvider time)
    : IQueryHandler<ExportQuestionnaireQuery, ExportFile>
{
    public async Task<ExportFile> Handle(ExportQuestionnaireQuery query, CancellationToken ct)
    {
        var questionnaire = await access.Load(query.Id, PortalPermissions.QuestionnaireExport, ct);
        if (questionnaire.Status is not (QuestionnaireStatuses.Verified or QuestionnaireStatuses.Transferred1C))
            throw new AppException("questionnaire_not_verified", "Пакет для 1С формується лише з перевіреної анкети.", 409);
        // Розділ IV (родина, судимості, періоди без роботи, згода СБ) у пакет для 1С не йде ніколи: його навіть не розшифровуємо.
        var stored = QuestionnaireData.Parse(questionnaire.DataJson);
        var data = QuestionnaireData.Reveal(QuestionnaireTemplate.For(questionnaire.TemplateVersion), stored, protector,
            questionnaire.Id, s => !s.SecurityOnly);
        QuestionnaireData.StripSecurityFields(QuestionnaireTemplate.For(questionnaire.TemplateVersion), data);
        var package = ZupPackage.From(questionnaire, data, time.GetUtcNow(), StaffMapping.ConsentMeta(stored));
        await accessLog.Record("Questionnaire", questionnaire.Id, AccessActions.Export, ct);
        var name = $"questionnaire-{questionnaire.Id:N}";
        return query.Format == "json"
            ? new ExportFile(package.ToJson(), "application/json", name + ".json")
            : new ExportFile(package.ToXlsx(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
    }
}
