using FluentValidation;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Офер (TDD offer-approval, PR 1: дані й API без погодження) ----

/// <summary>
/// Версія оферу. <see cref="SalaryAmount"/> — лише з <c>org.salary.read</c> на підрозділ заявки; інакше <c>null</c> і
/// <see cref="SalaryVisible"/> = <c>false</c> (у UI — «прихований», Q-302). <see cref="SalaryFilled"/> показує, чи оклад узагалі задано.
/// <see cref="RowVersion"/> — для оптимістичного блокування PUT.
/// </summary>
public sealed record OfferDto(
    Guid Id, Guid ApplicationId, int Version, string Status, string PositionName, Guid DepartmentId, DateOnly? StartDate,
    decimal? SalaryAmount, string SalaryCurrency, bool SalaryVisible, bool SalaryFilled, int? ProbationMonths, string? Conditions,
    DateOnly? RespondBy, Guid? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt, DateTimeOffset? CancelledAt, uint RowVersion)
{
    public static OfferDto From(Offer o, bool salaryVisible, uint rowVersion) => new(
        o.Id, o.ApplicationId, o.Version, o.Status, o.PositionName, o.DepartmentId, o.StartDate,
        salaryVisible ? o.SalaryAmount : null, o.SalaryCurrency, salaryVisible, o.SalaryAmount is not null, o.ProbationMonths, o.Conditions,
        o.RespondBy, o.CreatedBy, o.CreatedAt, o.UpdatedAt, o.CancelledAt, rowVersion);
}

/// <summary>Офер заявки: чинна версія (<c>null</c>, якщо оферу ще немає), усі версії від нової до старої й права поточного користувача.</summary>
public sealed record OfferViewDto(
    OfferDto? Current, IReadOnlyList<OfferDto> Versions, bool CanEdit, bool SalaryVisible, string DefaultPositionName, string DepartmentName);

internal static class OfferErrors
{
    public static AppException SalaryForbidden() =>
        new("salary_forbidden", "Оклад в офері змінює лише користувач з правом перегляду окладу на підрозділ вакансії.", 403);
}

/// <summary>Доступ до оферу заявки: область права + обмеження керівника власними вакансіями (як висновок психолога й рішення, #99).</summary>
internal sealed class OfferAccess(RecruitingDbContext db, Visibility visibility, IDataScope scope)
{
    public async Task<JobApplication> Readable(Guid applicationId, CancellationToken ct)
    {
        var application = await visibility.Application(applicationId, RecruitingPermissions.OfferRead, ct);
        // Керівник найму (рішення за кандидатом без ведення воронки) бачить офер лише своїх вакансій; чужий — 404, як неіснуючий.
        if (await visibility.Allows(application, RecruitingPermissions.DecisionWrite, ct)
            && !await visibility.RunsOrManagesVacancy(application, ct))
            throw Visibility.ApplicationNotFound();
        return application;
    }

    public async Task<JobApplication> Writable(Guid applicationId, CancellationToken ct)
    {
        var application = await Readable(applicationId, ct);
        if (!await visibility.Allows(application, RecruitingPermissions.OfferWrite, ct)) throw new ForbiddenException();
        return application;
    }

    public async Task<bool> SalaryVisible(JobApplication application, CancellationToken ct) =>
        (await SalaryScope.Load(scope, ct)).Allows(application.DepartmentId);

    public uint RowVersion(Offer offer) => db.Entry(offer).Property<uint>("xmin").CurrentValue;

    public Task<Offer?> Current(Guid applicationId, CancellationToken ct) =>
        db.Offers.Where(o => o.ApplicationId == applicationId).OrderByDescending(o => o.Version).FirstOrDefaultAsync(ct);
}

public sealed record GetOfferQuery(Guid ApplicationId) : IQuery<OfferViewDto>;

internal sealed class GetOfferHandler(RecruitingDbContext db, OfferAccess access, Visibility visibility) : IQueryHandler<GetOfferQuery, OfferViewDto>
{
    public async Task<OfferViewDto> Handle(GetOfferQuery query, CancellationToken ct)
    {
        var application = await access.Readable(query.ApplicationId, ct);
        var salaryVisible = await access.SalaryVisible(application, ct);
        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == application.VacancyId, ct);
        var rows = await db.Offers.AsNoTracking().Where(o => o.ApplicationId == application.Id)
            .OrderByDescending(o => o.Version)
            .Select(o => new { Offer = o, RowVersion = EF.Property<uint>(o, "xmin") }).ToListAsync(ct);
        var versions = rows.Select(r => OfferDto.From(r.Offer, salaryVisible, r.RowVersion)).ToList();
        var canEdit = application.Status == ApplicationStatus.Active
                      && await visibility.Allows(application, RecruitingPermissions.OfferWrite, ct);
        return new OfferViewDto(versions.FirstOrDefault(), versions, canEdit, salaryVisible, vacancy.Title, vacancy.DepartmentName);
    }
}

/// <summary>
/// Зберегти чернетку оферу. Немає оферу або чинна версія закрита — створюється нова версія (умови копіюються з попередньої);
/// чинна чернетка редагується на місці. <see cref="SalaryAmount"/> = <c>null</c> (поле не передано) ніколи не стирає наявний оклад;
/// очистити його можна лише явно, <see cref="ClearSalary"/> = <c>true</c>. Без права на оклад передана сума чи очищення — 403 <c>salary_forbidden</c>.
/// </summary>
public sealed record SaveOfferCommand(
    Guid ApplicationId, string? PositionName, DateOnly? StartDate, decimal? SalaryAmount, string? SalaryCurrency,
    int? ProbationMonths, string? Conditions, DateOnly? RespondBy, uint? RowVersion, bool ClearSalary = false) : ICommand<OfferDto>;

internal sealed class SaveOfferValidator : AbstractValidator<SaveOfferCommand>
{
    public SaveOfferValidator()
    {
        RuleFor(x => x.PositionName).MaximumLength(300).WithMessage("Посада не може бути довшою за 300 символів.");
        RuleFor(x => x.SalaryAmount).GreaterThan(0).LessThan(100_000_000).When(x => x.SalaryAmount is not null)
            .WithMessage("Оклад має бути додатним числом.");
        RuleFor(x => x).Must(x => !(x.ClearSalary && x.SalaryAmount is not null))
            .WithName("clearSalary").WithMessage("Або оклад, або clearSalary, не обидва.");
        RuleFor(x => x.SalaryCurrency).Must(c => c is null || c == "UAH").WithMessage("Валюта окладу: UAH.");
        RuleFor(x => x.ProbationMonths).InclusiveBetween(0, Offer.MaxProbationMonths).When(x => x.ProbationMonths is not null)
            .WithMessage("Випробувальний строк — від 0 до 6 місяців.");
        RuleFor(x => x.Conditions).MaximumLength(Offer.ConditionsMax).WithMessage("Умови не можуть бути довшими за 2000 символів.");
        RuleFor(x => x).Must(x => x.RespondBy is null || x.StartDate is null || x.RespondBy <= x.StartDate)
            .WithName("respondBy").WithMessage("Строк відповіді кандидата не може бути пізніше дати виходу.");
    }
}

internal sealed class SaveOfferHandler(RecruitingDbContext db, OfferAccess access) : ICommandHandler<SaveOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(SaveOfferCommand command, CancellationToken ct)
    {
        var application = await access.Writable(command.ApplicationId, ct);
        if (application.Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: офер не змінюється.", 409);
        var salaryVisible = await access.SalaryVisible(application, ct);
        if ((command.SalaryAmount is not null || command.ClearSalary) && !salaryVisible) throw OfferErrors.SalaryForbidden();

        var current = await access.Current(application.Id, ct);
        Offer offer;
        if (current is { IsDraft: true })
        {
            if (command.RowVersion is { } expected) db.Entry(current).Property<uint>("xmin").OriginalValue = expected;
            offer = current;
        }
        else if (current is null || OfferStatuses.Closed.Contains(current.Status))
        {
            offer = new Offer(application.Id, (current?.Version ?? 0) + 1, application.DepartmentId);
            if (current is not null) offer.CopyFrom(current);
            db.Offers.Add(offer);
        }
        else throw new AppException("offer_not_draft", "Офер на погодженні або вже надісланий: змінювати можна лише чернетку.", 409);

        var position = string.IsNullOrWhiteSpace(command.PositionName)
            ? (offer.PositionName.Length > 0 ? offer.PositionName
                : await db.Vacancies.Where(v => v.Id == application.VacancyId).Select(v => v.Title).FirstAsync(ct))
            : command.PositionName;
        offer.SetTerms(position, command.StartDate, command.ProbationMonths, command.Conditions, command.RespondBy);
        if (command.ClearSalary) offer.SetSalary(null, offer.SalaryCurrency);
        else if (command.SalaryAmount is { } amount) offer.SetSalary(amount, command.SalaryCurrency ?? "UAH");
        Concurrency.Touch(db, offer);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            throw new AppException("concurrent_update", "Офер змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("concurrent_update", "Офер змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
        return OfferDto.From(offer, salaryVisible, access.RowVersion(offer));
    }
}

public sealed record CancelOfferCommand(Guid ApplicationId) : ICommand<OfferDto>;

internal sealed class CancelOfferHandler(RecruitingDbContext db, OfferAccess access, TimeProvider time) : ICommandHandler<CancelOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(CancelOfferCommand command, CancellationToken ct)
    {
        var application = await access.Writable(command.ApplicationId, ct);
        if (application.Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: офер не змінюється.", 409);
        var offer = await access.Current(application.Id, ct)
                    ?? throw new NotFoundException("offer_not_found", "Оферу ще немає.");
        offer.Cancel(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return OfferDto.From(offer, await access.SalaryVisible(application, ct), access.RowVersion(offer));
    }
}
