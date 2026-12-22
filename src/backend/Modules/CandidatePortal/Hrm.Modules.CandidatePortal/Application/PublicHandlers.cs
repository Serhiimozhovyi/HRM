using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using FluentValidation.Results;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Files.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.CandidatePortal.Application;

// ---- DTO публічного API ----

public sealed record PublicDocumentDto(Guid FileId, string Kind, string Name, long Size, string ScanStatus);

public sealed record PublicQuestionnaireDto(
    string Status, bool Editable, int TemplateVersion, JsonElement Data, IReadOnlyList<PublicDocumentDto> Documents,
    DateTimeOffset SessionExpiresAt);

public sealed record SessionIssued(string SessionToken, DateTimeOffset ExpiresAt, string Status);

public sealed record SectionSaved(string SectionId, DateTimeOffset SavedAt);

public sealed record SubmitResult(string Status, DateTimeOffset SubmittedAt);

internal static class PublicRules
{
    public const int MaxOtpRequestsPerHour = 5;
    public const int MaxDocuments = 10;

    public static ValidationException Invalid(IEnumerable<ValidationIssue> issues) =>
        new(issues.Select(i => new ValidationFailure(i.Path, i.Message)));

    /// <summary>HMAC коду з окремим ключем призначення «otp» (HKDF): не той ключ, що в blind index РНОКПП.</summary>
    public static string OtpHash(IFieldProtector protector, Guid otpId, string code) =>
        protector.BlindIndex(BlindIndexPurposes.Otp, $"{otpId:N}:{code}");

    public static QuestionnaireChecker Checker(TimeProvider time, int version) =>
        new(QuestionnaireTemplate.For(version), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime));
}

// ---- Код підтвердження ----

/// <summary>Надсилає код на email кандидата (асинхронно, через outbox і Notifications). Відповідь не залежить від адреси.</summary>
public sealed record RequestOtpCommand(string Token) : ICommand<bool>;

internal sealed class RequestOtpHandler(PortalDbContext db, LinkResolver links, IFieldProtector protector, TimeProvider time)
    : ICommandHandler<RequestOtpCommand, bool>
{
    public async Task<bool> Handle(RequestOtpCommand command, CancellationToken ct)
    {
        var (link, _) = await links.Resolve(command.Token, ct);
        var now = time.GetUtcNow();
        var hourAgo = now.AddHours(-1);
        var recent = await db.Otps.CountAsync(o => o.FormLinkId == link.Id && o.CreatedAt > hourAgo, ct);
        if (recent >= PublicRules.MaxOtpRequestsPerHour)
            throw new AppException("otp_rate_limited", "Забагато запитів коду. Спробуйте пізніше.", StatusCodes.Status429TooManyRequests);

        foreach (var live in await db.Otps.Where(o => o.FormLinkId == link.Id && o.ConsumedAt == null && o.ExpiresAt > now).ToListAsync(ct))
            live.Invalidate(now);

        var id = Guid.CreateVersion7();
        var code = PortalTokens.NewCode();
        db.Otps.Add(new Otp(id, link.Id, PublicRules.OtpHash(protector, id, code), now));
        db.OutgoingEmails.Add(OutgoingEmail.Request(OutgoingEmailKinds.Otp, link.Id, code, (v, c) => protector.Protect(v, c)));
        await db.SaveChangesAsync(ct);
        return true;
    }
}

public sealed record CreateSessionCommand(string Token, string Code) : ICommand<SessionIssued>;

internal sealed class CreateSessionHandler(PortalDbContext db, LinkResolver links, IFieldProtector protector, TimeProvider time)
    : ICommandHandler<CreateSessionCommand, SessionIssued>
{
    public async Task<SessionIssued> Handle(CreateSessionCommand command, CancellationToken ct)
    {
        var (link, questionnaire) = await links.Resolve(command.Token, ct);
        var now = time.GetUtcNow();
        var otp = await db.Otps.Where(o => o.FormLinkId == link.Id).OrderByDescending(o => o.CreatedAt).FirstOrDefaultAsync(ct);
        if (otp is null || !otp.IsLive(now))
            throw new AppException("otp_invalid", "Код недійсний або прострочений. Запросіть новий код.");
        if (otp.IsLocked)
            throw new AppException("otp_locked", "Забагато невдалих спроб. Запросіть новий код.", StatusCodes.Status429TooManyRequests);

        otp.RegisterAttempt();
        var code = (command.Code ?? "").Trim();
        var ok = code.Length == 6 && code.All(char.IsAsciiDigit)
            && PortalTokens.FixedTimeEquals(otp.CodeHash, PublicRules.OtpHash(protector, otp.Id, code));
        if (!ok)
        {
            // Ліміт на все життя посилання (усі коди разом): після нього посилання відкликається, потрібне нове від рекрутера.
            var revoked = link.RegisterFailedOtp(now);
            await SaveAttempt(ct);
            if (revoked)
                throw new AppException("link_locked", "Забагато невдалих спроб. Посилання заблоковано: попросіть рекрутера надіслати нове.",
                    StatusCodes.Status429TooManyRequests);
            var left = Otp.MaxAttempts - otp.Attempts;
            throw left > 0
                ? new AppException("otp_invalid", $"Невірний код. Залишилось спроб: {left}.")
                : new AppException("otp_locked", "Забагато невдалих спроб. Запросіть новий код.", StatusCodes.Status429TooManyRequests);
        }

        otp.Consume(now);
        link.RegisterOpen();
        questionnaire.MarkOpened(now);
        var token = PortalTokens.NewToken();
        var session = new PortalSession(link.Id, questionnaire.Id, PortalTokens.Hash(token), now);
        db.Sessions.Add(session);
        await SaveAttempt(ct);
        return new SessionIssued(token, session.ExpiresAt, questionnaire.Status);
    }

    // Паралельний підбір: програла спроба бачить конфлікт лічильника й вважається зайвою.
    private async Task SaveAttempt(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException("otp_locked", "Забагато одночасних спроб. Запросіть новий код.", StatusCodes.Status429TooManyRequests);
        }
    }
}

public sealed record CloseSessionCommand(string? SessionToken) : ICommand<bool>;

internal sealed class CloseSessionHandler(PortalDbContext db, TimeProvider time) : ICommandHandler<CloseSessionCommand, bool>
{
    public async Task<bool> Handle(CloseSessionCommand command, CancellationToken ct)
    {
        if (!PortalTokens.LooksLikeToken(command.SessionToken)) return false;
        var hash = PortalTokens.Hash(command.SessionToken!);
        var session = await db.Sessions.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (session is null) return false;
        session.Close(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return true;
    }
}

// ---- Анкета ----

public sealed record GetPublicQuestionnaireQuery(string? SessionToken) : IQuery<PublicQuestionnaireDto>;

internal sealed class GetPublicQuestionnaireHandler(
    PortalDbContext db, PublicSessions sessions, IFieldProtector protector, IFileStore files)
    : IQueryHandler<GetPublicQuestionnaireQuery, PublicQuestionnaireDto>
{
    public async Task<PublicQuestionnaireDto> Handle(GetPublicQuestionnaireQuery query, CancellationToken ct)
    {
        var (session, questionnaire) = await sessions.Require(query.SessionToken, ct);
        var data = QuestionnaireData.Reveal(QuestionnaireTemplate.For(questionnaire.TemplateVersion), QuestionnaireData.Parse(questionnaire.DataJson), protector, questionnaire.Id);
        return new PublicQuestionnaireDto(questionnaire.Status, questionnaire.IsEditableByCandidate, questionnaire.TemplateVersion,
            data.ToElement(), await Documents(db, files, questionnaire.Id, ct), session.ExpiresAt);
    }

    public static async Task<IReadOnlyList<PublicDocumentDto>> Documents(PortalDbContext db, IFileStore files, Guid questionnaireId, CancellationToken ct)
    {
        var rows = await db.Documents.AsNoTracking().Where(d => d.QuestionnaireId == questionnaireId).OrderBy(d => d.CreatedAt).ToListAsync(ct);
        var stored = (await files.Describe(rows.Select(r => r.FileId).ToList(), ct)).ToDictionary(f => f.Id);
        return rows.Where(r => stored.ContainsKey(r.FileId))
            .Select(r => new PublicDocumentDto(r.FileId, r.Kind, stored[r.FileId].Name, stored[r.FileId].Size, stored[r.FileId].ScanStatus))
            .ToList();
    }
}

/// <summary>Автозбереження розділу: чернетка перевіряється за типами й форматами; обов'язковість — при надсиланні.</summary>
public sealed record SaveSectionCommand(string? SessionToken, string SectionId, JsonElement Data) : ICommand<SectionSaved>;

internal sealed class SaveSectionHandler(PortalDbContext db, PublicSessions sessions, IFieldProtector protector, TimeProvider time)
    : ICommandHandler<SaveSectionCommand, SectionSaved>
{
    public async Task<SectionSaved> Handle(SaveSectionCommand command, CancellationToken ct)
    {
        var (_, questionnaire) = await sessions.Require(command.SessionToken, ct);
        var section = QuestionnaireTemplate.For(questionnaire.TemplateVersion).Section(command.SectionId);
        if (section is null || section.Fields.Count == 0)
            throw new NotFoundException("section_not_found", "Розділ анкети не знайдено.");
        if (command.Data.ValueKind != JsonValueKind.Object)
            throw PublicRules.Invalid([new ValidationIssue(section.Id, "Очікується об'єкт з полями розділу.")]);

        var stored = QuestionnaireData.Parse(questionnaire.DataJson);
        var result = PublicRules.Checker(time, questionnaire.TemplateVersion).CheckSection(section, command.Data.ToNode(), stored, strict: false);
        if (!result.IsValid) throw PublicRules.Invalid(result.Issues);

        if (result.Data.Count == 0) stored.Remove(section.Id);
        else stored[section.Id] = QuestionnaireData.ProtectSection(section, result.Data, protector, questionnaire.Id);
        questionnaire.SaveByCandidate(stored.ToJsonString());
        await db.SaveChangesAsync(ct);
        return new SectionSaved(section.Id, time.GetUtcNow());
    }
}

public sealed record SubmitQuestionnaireCommand(string? SessionToken) : ICommand<SubmitResult>;

internal sealed class SubmitQuestionnaireHandler(PortalDbContext db, PublicSessions sessions, IFieldProtector protector, TimeProvider time)
    : ICommandHandler<SubmitQuestionnaireCommand, SubmitResult>
{
    public async Task<SubmitResult> Handle(SubmitQuestionnaireCommand command, CancellationToken ct)
    {
        var (_, questionnaire) = await sessions.Require(command.SessionToken, ct);
        if (!questionnaire.IsEditableByCandidate)
            throw new AppException("questionnaire_locked", "Анкету вже надіслано.", StatusCodes.Status409Conflict);

        var revealed = QuestionnaireData.Reveal(QuestionnaireTemplate.For(questionnaire.TemplateVersion), QuestionnaireData.Parse(questionnaire.DataJson), protector, questionnaire.Id);
        var kinds = (await db.Documents.AsNoTracking().Where(d => d.QuestionnaireId == questionnaire.Id).Select(d => d.Kind).ToListAsync(ct)).ToHashSet();
        var issues = PublicRules.Checker(time, questionnaire.TemplateVersion).CheckAll(revealed, kinds);
        if (issues.Count > 0) throw PublicRules.Invalid(issues);

        var now = time.GetUtcNow();
        // Версії текстів ознайомлень і повідомлення про наслідки — разом із підписом (БВ-Q-7, БВ-Q-9).
        var stored = QuestionnaireData.Parse(questionnaire.DataJson);
        QuestionnaireData.StampConsent(stored, questionnaire.TemplateVersion, now);
        questionnaire.SaveByCandidate(stored.ToJsonString());
        questionnaire.Submit(now);
        await db.SaveChangesAsync(ct);
        return new SubmitResult(questionnaire.Status, now);
    }
}

// ---- Документи ----

public sealed record UploadPublicDocumentCommand(string? SessionToken, string Kind, Stream Content, string Name, string ContentType)
    : ICommand<PublicDocumentDto>;

internal sealed class UploadPublicDocumentHandler(PortalDbContext db, PublicSessions sessions, IFileStore files)
    : ICommandHandler<UploadPublicDocumentCommand, PublicDocumentDto>
{
    public async Task<PublicDocumentDto> Handle(UploadPublicDocumentCommand command, CancellationToken ct)
    {
        var (_, questionnaire) = await sessions.Require(command.SessionToken, ct);
        if (!questionnaire.IsEditableByCandidate)
            throw new AppException("questionnaire_locked", "Анкету вже надіслано: документи змінити не можна.", StatusCodes.Status409Conflict);
        if (!DocumentKinds.All.Contains(command.Kind))
            throw PublicRules.Invalid([new ValidationIssue("kind", $"Вид документа: {string.Join(", ", DocumentKinds.All)}.")]);
        if (await db.Documents.CountAsync(d => d.QuestionnaireId == questionnaire.Id, ct) >= PublicRules.MaxDocuments)
            throw new AppException("too_many_documents", $"Не більше {PublicRules.MaxDocuments} документів.");

        var stored = await files.Save(new FileOwner(PortalFileOwner.Module, PortalFileOwner.Questionnaire, questionnaire.Id),
            command.Content, command.Name, command.ContentType, ct);
        try
        {
            db.Documents.Add(new QuestionnaireDocument(questionnaire.Id, stored.Id, command.Kind));
            // Рядок анкети оновлюється разом із документом: паралельне завантаження чи подання отримає конфлікт xmin (409),
            // тож ліміт документів і «без документів після подання» не обходяться гонкою.
            db.Touch(questionnaire);
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await files.Delete(stored.Id, CancellationToken.None);
            throw;
        }
        return new PublicDocumentDto(stored.Id, command.Kind, stored.Name, stored.Size, stored.ScanStatus);
    }
}

public sealed record DeletePublicDocumentCommand(string? SessionToken, Guid FileId) : ICommand<bool>;

internal sealed class DeletePublicDocumentHandler(PortalDbContext db, PublicSessions sessions, IFileStore files)
    : ICommandHandler<DeletePublicDocumentCommand, bool>
{
    public async Task<bool> Handle(DeletePublicDocumentCommand command, CancellationToken ct)
    {
        var (_, questionnaire) = await sessions.Require(command.SessionToken, ct);
        if (!questionnaire.IsEditableByCandidate)
            throw new AppException("questionnaire_locked", "Анкету вже надіслано: документи змінити не можна.", StatusCodes.Status409Conflict);
        var document = await db.Documents.FirstOrDefaultAsync(d => d.QuestionnaireId == questionnaire.Id && d.FileId == command.FileId, ct)
            ?? throw new NotFoundException("document_not_found", "Документ не знайдено.");
        db.Documents.Remove(document);
        db.Touch(questionnaire);
        await db.SaveChangesAsync(ct);
        await files.Delete(document.FileId, ct);
        return true;
    }
}

/// <summary>Шаблон анкети; <see cref="Version"/> — версія конкретної анкети (порожньо — поточна).</summary>
public sealed record GetTemplateQuery(int? Version = null) : IQuery<QuestionnaireTemplate>;

internal sealed class GetTemplateHandler : IQueryHandler<GetTemplateQuery, QuestionnaireTemplate>
{
    public Task<QuestionnaireTemplate> Handle(GetTemplateQuery query, CancellationToken ct)
    {
        var version = query.Version ?? QuestionnaireTemplate.CurrentVersion;
        if (version < 1 || version > QuestionnaireTemplate.CurrentVersion)
            return Task.FromException<QuestionnaireTemplate>(new NotFoundException("template_not_found", "Версію шаблону анкети не знайдено."));
        return Task.FromResult(QuestionnaireTemplate.For(version));
    }
}
