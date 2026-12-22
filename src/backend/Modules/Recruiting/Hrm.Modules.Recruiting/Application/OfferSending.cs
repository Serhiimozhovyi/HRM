using System.Globalization;
using FluentValidation;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Лист кандидату й відповідь (TDD offer-approval, PR 3) ----

/// <summary>Змінні шаблону <see cref="OfferLetter.Template"/>. Один складач для листа й перегляду: рекрутер бачить той самий текст, лише без суми.</summary>
internal static class OfferLetterModel
{
    public const string HiddenSalary = "прихований";
    private static readonly CultureInfo Ua = CultureInfo.GetCultureInfo("uk-UA");

    public static IReadOnlyDictionary<string, string> For(Offer offer, string candidateName, string departmentName, bool withSalary) => new Dictionary<string, string>
    {
        ["candidate_name"] = candidateName,
        ["position"] = offer.PositionName,
        ["department"] = departmentName,
        ["start_date"] = Date(offer.StartDate),
        ["salary"] = withSalary ? $"{(offer.SalaryAmount ?? 0).ToString("#,0.##", Ua)} грн" : HiddenSalary,
        ["probation"] = offer.ProbationMonths is > 0 and { } months ? $"{months} міс." : "",
        ["conditions"] = offer.Conditions ?? "",
        ["respond_by"] = Date(offer.RespondBy)
    };

    private static string Date(DateOnly? value) => value?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";
}

internal sealed class OfferLetterDirectory(RecruitingDbContext db) : IOfferLetterDirectory
{
    public async Task<OfferLetter?> Get(Guid offerId, CancellationToken ct = default)
    {
        var row = await (from o in db.Offers.AsNoTracking()
                         join a in db.Applications.AsNoTracking() on o.ApplicationId equals a.Id
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                         where o.Id == offerId && o.Status == OfferStatuses.Sent && o.LetterNumber > 0 && a.Status == ApplicationStatus.Active
                         select new { Offer = o, v.DepartmentName, c.FullName, c.Email }).FirstOrDefaultAsync(ct);
        return row?.Email is { Length: > 0 } email
            ? new OfferLetter(email, OfferLetterModel.For(row.Offer, row.FullName, row.DepartmentName, withSalary: true))
            : null;
    }
}

internal sealed class AcceptedOfferDirectory(RecruitingDbContext db) : IAcceptedOfferDirectory
{
    public async Task<AcceptedOfferTerms?> Get(Guid applicationId, CancellationToken ct = default) =>
        await db.Offers.AsNoTracking().Where(o => o.ApplicationId == applicationId && o.Status == OfferStatuses.Accepted)
            .OrderByDescending(o => o.Version).Select(o => new AcceptedOfferTerms(o.StartDate, o.ProbationMonths)).FirstOrDefaultAsync(ct);
}

/// <summary>Лист перед надсиланням. <see cref="CanSendLetter"/> = <c>false</c> — у кандидата немає email або листи кандидатам вимкнено: офер можна лише позначити переданим.</summary>
public sealed record OfferLetterPreviewDto(string Subject, string Body, bool CandidateHasEmail, bool LettersEnabled, bool SalaryVisible)
{
    public bool CanSendLetter => CandidateHasEmail && LettersEnabled;
}

public sealed record OfferLetterPreviewQuery(Guid ApplicationId) : IQuery<OfferLetterPreviewDto>;

internal sealed class OfferLetterPreviewHandler(RecruitingDbContext db, OfferAccess access, ILetterRenderer renderer, IFeatureToggles toggles)
    : IQueryHandler<OfferLetterPreviewQuery, OfferLetterPreviewDto>
{
    public async Task<OfferLetterPreviewDto> Handle(OfferLetterPreviewQuery query, CancellationToken ct)
    {
        // Лист містить ПІБ кандидата, тож перегляд — лише тому, хто веде офер, а не погоджувачам.
        var application = await access.Writable(query.ApplicationId, ct);
        var offer = await access.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        var salaryVisible = await access.SalaryVisible(application, ct);
        var candidate = await db.Candidates.AsNoTracking().Where(c => c.Id == application.CandidateId).Select(c => new { c.FullName, c.Email }).FirstAsync(ct);
        var department = await db.Vacancies.AsNoTracking().Where(v => v.Id == application.VacancyId).Select(v => v.DepartmentName).FirstAsync(ct);
        var letter = await renderer.Render(OfferLetter.Template, OfferLetterModel.For(offer, candidate.FullName, department, salaryVisible), ct)
            ?? throw new NotFoundException("letter_template_not_found", "Шаблон листа з офером не знайдено.");
        return new OfferLetterPreviewDto(letter.Subject, letter.Body, !string.IsNullOrEmpty(candidate.Email),
            await toggles.IsEnabled(RecruitingModule.LettersFeature.Key, ct), salaryVisible);
    }
}

/// <param name="SendLetter"><c>false</c> — умови передано особисто; система лише фіксує дату й відлічує строк відповіді.</param>
public sealed record SendOfferCommand(Guid ApplicationId, bool SendLetter, uint? RowVersion) : ICommand<OfferDto>;

internal sealed class SendOfferHandler(RecruitingDbContext db, OfferAccess access, IFeatureToggles toggles, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SendOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(SendOfferCommand command, CancellationToken ct)
    {
        var application = await access.Writable(command.ApplicationId, ct);
        OfferAccess.EnsureActive(application);
        var offer = await access.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        if (command.RowVersion is { } expected) db.Entry(offer).Property<uint>("xmin").OriginalValue = expected;
        var now = time.GetUtcNow();
        offer.Send(command.SendLetter, user.UserId, now, KyivCalendar.DateOf(now));
        OfferAccess.EnsureOfferStage(application);
        if (command.SendLetter)
        {
            if (!await toggles.IsEnabled(RecruitingModule.LettersFeature.Key, ct))
                throw new AppException("letters_disabled", "Листи кандидатам вимкнено: передайте умови самі й позначте офер переданим.", 409);
            if (!await db.Candidates.AnyAsync(c => c.Id == application.CandidateId && c.Email != null && c.Email != "", ct))
                throw new AppException("candidate_no_email", "У кандидата немає email: додайте його або позначте офер переданим особисто.", 409);
        }
        await access.Save(ct);
        return OfferDto.From(offer, await access.SalaryVisible(application, ct), access.RowVersion(offer));
    }
}

public sealed record RespondOfferCommand(Guid ApplicationId, bool Accepted, string? Reason, string? ReasonKind, uint? RowVersion) : ICommand<OfferDto>;

internal sealed class RespondOfferValidator : AbstractValidator<RespondOfferCommand>
{
    public RespondOfferValidator()
    {
        RuleFor(x => x.Reason).MaximumLength(Offer.DeclineReasonMax).WithMessage("Причина не може бути довшою за 1000 символів.");
        RuleFor(x => x.ReasonKind).Must(k => k is null || OfferDeclineKinds.All.Contains(k)).WithMessage("Невідомий вид причини відмови.");
    }
}

/// <summary>Відповідь кандидата вносить рекрутер (кандидат відповідає поза системою).</summary>
internal sealed class RespondOfferHandler(RecruitingDbContext db, OfferAccess access, TimeProvider time) : ICommandHandler<RespondOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(RespondOfferCommand command, CancellationToken ct)
    {
        var application = await access.Writable(command.ApplicationId, ct);
        OfferAccess.EnsureActive(application);
        var offer = await access.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        if (command.RowVersion is { } expected) db.Entry(offer).Property<uint>("xmin").OriginalValue = expected;
        offer.Respond(command.Accepted, command.Reason, time.GetUtcNow(), command.ReasonKind);
        await access.Save(ct);
        return OfferDto.From(offer, await access.SalaryVisible(application, ct), access.RowVersion(offer));
    }
}
