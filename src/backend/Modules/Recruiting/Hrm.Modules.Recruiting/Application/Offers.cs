using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// ---- Офер (TDD offer-approval): дані, чернетка, скасування; погодження — OfferApprovals.cs ----

/// <summary>
/// Версія оферу. <see cref="SalaryAmount"/> — лише з <c>org.salary.read</c> на підрозділ заявки; інакше <c>null</c> і
/// <see cref="SalaryVisible"/> = <c>false</c> (у UI — «прихований», Q-302). <see cref="SalaryFilled"/> показує, чи оклад узагалі задано.
/// <see cref="RowVersion"/> — для оптимістичного блокування PUT.
/// </summary>
public sealed record OfferDto(
    Guid Id, Guid ApplicationId, int Version, string Status, string PositionName, Guid DepartmentId, DateOnly? StartDate,
    decimal? SalaryAmount, string SalaryCurrency, bool SalaryVisible, bool SalaryFilled, int? ProbationMonths, string? Conditions,
    DateOnly? RespondBy, Guid? CreatedBy, DateTimeOffset CreatedAt, DateTimeOffset? UpdatedAt, DateTimeOffset? CancelledAt, DateTimeOffset? SubmittedAt,
    DateTimeOffset? DecidedAt, DateTimeOffset? SentAt, int LetterNumber, DateTimeOffset? RespondedAt, string? DeclineReason, uint RowVersion)
{
    /// <param name="candidateVisible">Причина відмови — дані кандидата: C&amp;B без <c>recruiting.candidate.read</c> її не отримує.</param>
    public static OfferDto From(Offer o, bool salaryVisible, uint rowVersion, bool candidateVisible = false) => new(
        o.Id, o.ApplicationId, o.Version, o.Status, o.PositionName, o.DepartmentId, o.StartDate,
        salaryVisible ? o.SalaryAmount : null, o.SalaryCurrency, salaryVisible, o.SalaryAmount is not null, o.ProbationMonths, o.Conditions,
        o.RespondBy, o.CreatedBy, o.CreatedAt, o.UpdatedAt, o.CancelledAt, o.SubmittedAt, o.DecidedAt, o.SentAt, o.LetterNumber, o.RespondedAt, candidateVisible ? o.DeclineReason : null, rowVersion);
}

/// <summary>
/// Крок погодження версії <see cref="OfferId"/>. <see cref="Comment"/> — пояснення погоджувача (розшифровується із запуску процесу).
/// <see cref="CanDecide"/> — крок чекає саме на поточного користувача.
/// </summary>
public sealed record OfferStepDto(
    Guid Id, Guid OfferId, string Kind, string Status, string? DecidedByName, DateTimeOffset? DecidedAt, string? Comment, bool CanDecide);

/// <summary>Офер заявки: чинна версія (<c>null</c>, якщо оферу ще немає), усі версії від нової до старої й дії поточного користувача.
/// <see cref="LetterStatus"/> — стан останнього листа кандидату: preparing, queued, sent, failed (<c>null</c> — листа не було).
/// <see cref="CanSubmit"/> — чернетку можна подати (заявка на етапі «Офер»); <see cref="Steps"/> — погодження всіх версій.</summary>
public sealed record OfferViewDto(
    OfferDto? Current, IReadOnlyList<OfferDto> Versions, IReadOnlyList<OfferStepDto> Steps, bool CanEdit, bool CanSubmit, bool CanSend, bool CanRespond, bool CanCancel, bool SalaryVisible, string DefaultPositionName, string DepartmentName, string? LetterStatus);

internal static class OfferErrors
{
    public static AppException SalaryForbidden() =>
        new("salary_forbidden", "Оклад в офері змінює лише користувач з правом перегляду окладу на підрозділ вакансії.", 403);

    public static NotFoundException NotFound() => new("offer_not_found", "Оферу ще немає.");

    public static AppException Concurrent() => new("concurrent_update", "Офер змінено паралельно. Оновіть сторінку й повторіть дію.", 409);

    /// <summary>Кого бракує для кроку (підказка адміністратору, без імен).</summary>
    public static string NoApprover(string kind) => kind switch
    {
        OfferStepKinds.Manager => "у керівника вакансії немає облікового запису чи ролі керівника найму для цього підрозділу",
        OfferStepKinds.Salary => "немає користувача C&B для цього підрозділу",
        _ => "немає HRBP для цього підрозділу"
    };
}

/// <summary>Доступ до оферу заявки: область права + обмеження керівника власними вакансіями (як висновок психолога й рішення, #99).</summary>
internal sealed class OfferAccess(RecruitingDbContext db, Visibility visibility, IDataScope scope, ICurrentUser user)
{
    public async Task<JobApplication> Readable(Guid applicationId, CancellationToken ct)
    {
        var application = await visibility.Application(applicationId, RecruitingPermissions.OfferRead, ct);
        // Керівник найму (рішення за кандидатом без ведення воронки) бачить офер лише своїх вакансій; чужий — 404, як неіснуючий.
        if (await visibility.Allows(application, RecruitingPermissions.DecisionWrite, ct)
            && !await visibility.RunsOrManagesVacancy(application, ct)
            && !await ApprovesDepartment(application, ct))
            throw Visibility.ApplicationNotFound();
        return application;
    }

    /// <summary>C&amp;B чи HRBP підрозділу, який водночас керівник найму: погоджує офери всіх вакансій області, а не лише власних.</summary>
    private async Task<bool> ApprovesDepartment(JobApplication application, CancellationToken ct) =>
        (user.Has(RecruitingPermissions.OfferApproveSalary) && (await scope.DepartmentIds(RecruitingPermissions.OfferApproveSalary, ct)).Allows(application.DepartmentId)
            && await SalaryVisible(application, ct))
        || (user.Has(RecruitingPermissions.OfferApproveHrbp) && (await scope.DepartmentIds(RecruitingPermissions.OfferApproveHrbp, ct)).Allows(application.DepartmentId));

    public async Task<JobApplication> Writable(Guid applicationId, CancellationToken ct)
    {
        var application = await Readable(applicationId, ct);
        if (!await visibility.Allows(application, RecruitingPermissions.OfferWrite, ct)) throw new ForbiddenException();
        return application;
    }

    public async Task<bool> SalaryVisible(JobApplication application, CancellationToken ct) =>
        (await SalaryScope.Load(scope, ct)).Allows(application.DepartmentId);

    public static void EnsureActive(JobApplication application)
    {
        if (application.Status != ApplicationStatus.Active)
            throw new AppException("application_not_active", "Заявка вже закрита: офер не змінюється.", 409);
    }

    /// <summary>На етап «Офер» пускає перевірка висновку психолога (ADR-0024), тож погодження й надсилання можливі лише з нього.</summary>
    public static void EnsureOfferStage(JobApplication application)
    {
        if (application.StageCode != StageCodes.Offer)
            throw new AppException("offer_stage_required", "Спершу переведіть кандидата на етап «Офер».", 409);
    }

    /// <summary>Зберігає; паралельна зміна чи друга відкрита версія — 409 <c>concurrent_update</c>.</summary>
    public async Task Save(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw OfferErrors.Concurrent();
        }
    }

    public uint RowVersion(Offer offer) => db.Entry(offer).Property<uint>("xmin").CurrentValue;

    public Task<Offer?> Current(Guid applicationId, CancellationToken ct) =>
        db.Offers.Where(o => o.ApplicationId == applicationId).OrderByDescending(o => o.Version).FirstOrDefaultAsync(ct);
}

public sealed record GetOfferQuery(Guid ApplicationId) : IQuery<OfferViewDto>;

internal sealed class GetOfferHandler(
    RecruitingDbContext db, OfferAccess access, OfferApprovals approvals, Visibility visibility, IProcessEngine engine, IAccessDirectory users, IExternalEmailQueue emails, ICurrentUser user) : IQueryHandler<GetOfferQuery, OfferViewDto>
{
    public async Task<OfferViewDto> Handle(GetOfferQuery query, CancellationToken ct)
    {
        var application = await access.Readable(query.ApplicationId, ct);
        var salaryVisible = await access.SalaryVisible(application, ct);
        var vacancy = await db.Vacancies.AsNoTracking().FirstAsync(v => v.Id == application.VacancyId, ct);
        var rows = await db.Offers.AsNoTracking().Where(o => o.ApplicationId == application.Id)
            .OrderByDescending(o => o.Version)
            .Select(o => new { Offer = o, RowVersion = EF.Property<uint>(o, "xmin") }).ToListAsync(ct);
        var candidateVisible = user.Has(RecruitingPermissions.CandidateRead) && await visibility.Allows(application, RecruitingPermissions.CandidateRead, ct);
        var versions = rows.Select(r => OfferDto.From(r.Offer, salaryVisible, r.RowVersion, candidateVisible)).ToList();
        var current = versions.FirstOrDefault();
        var writable = application.Status == ApplicationStatus.Active
                       && await visibility.Allows(application, RecruitingPermissions.OfferWrite, ct);
        return new OfferViewDto(current, versions, await Steps(application, rows.Select(r => r.Offer).ToList(), ct),
            CanEdit: writable && (current is null || current.Status == OfferStatuses.Draft || OfferStatuses.Closed.Contains(current.Status)),
            CanSubmit: writable && current?.Status == OfferStatuses.Draft && application.StageCode == StageCodes.Offer,
            CanSend: writable && current?.Status is OfferStatuses.Approved or OfferStatuses.Sent && application.StageCode == StageCodes.Offer,
            CanRespond: writable && current?.Status is OfferStatuses.Sent or OfferStatuses.Expired or OfferStatuses.Accepted or OfferStatuses.Declined,
            CanCancel: writable && current is not null && current.Status != OfferStatuses.Accepted && !OfferStatuses.Closed.Contains(current.Status),
            salaryVisible, vacancy.Title, vacancy.DepartmentName,
            current is { LetterNumber: > 0 } ? await emails.Status(OfferLetter.Key(current.Id, current.LetterNumber), ct) ?? "preparing" : null);
    }

    private async Task<IReadOnlyList<OfferStepDto>> Steps(JobApplication application, IReadOnlyList<Offer> versions, CancellationToken ct)
    {
        var ids = versions.Select(o => o.Id).ToList();
        var steps = await db.OfferSteps.AsNoTracking().Where(s => ids.Contains(s.OfferId)).ToListAsync(ct);
        if (steps.Count == 0) return [];
        var names = (await users.GetUsers(steps.Where(s => s.DecidedBy is not null).Select(s => s.DecidedBy!.Value).Distinct().ToList(), ct))
            .ToDictionary(u => u.UserId, u => u.Name);
        var comments = (await engine.Get(steps.Where(s => s.DecidedAt is not null && s.ProcessRunId is not null).Select(s => s.ProcessRunId!.Value).ToList(), ct))
            .ToDictionary(r => r.RunId, r => r.DecisionComment);
        var result = new List<OfferStepDto>();
        foreach (var s in steps.OrderBy(s => OfferStepKinds.All.ToList().IndexOf(s.Kind)))
        {
            var open = s.IsPending && application.Status == ApplicationStatus.Active && application.StageCode == StageCodes.Offer
                       && versions.Any(o => o.Id == s.OfferId && o.Status == OfferStatuses.OnApproval && o.SubmittedBy != user.UserId);
            result.Add(new OfferStepDto(s.Id, s.OfferId, s.Kind, s.Status, s.DecidedBy is { } by ? names.GetValueOrDefault(by) : null, s.DecidedAt,
                s.ProcessRunId is { } run ? comments.GetValueOrDefault(run) : null, open && await approvals.CanDecide(s.Kind, application, ct)));
        }
        return result;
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
        OfferAccess.EnsureActive(application);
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
        await access.Save(ct);
        return OfferDto.From(offer, salaryVisible, access.RowVersion(offer));
    }
}

public sealed record CancelOfferCommand(Guid ApplicationId) : ICommand<OfferDto>;

internal sealed class CancelOfferHandler(RecruitingDbContext db, OfferAccess access, TimeProvider time) : ICommandHandler<CancelOfferCommand, OfferDto>
{
    public async Task<OfferDto> Handle(CancelOfferCommand command, CancellationToken ct)
    {
        var application = await access.Writable(command.ApplicationId, ct);
        OfferAccess.EnsureActive(application);
        var offer = await access.Current(application.Id, ct) ?? throw OfferErrors.NotFound();
        offer.Cancel(time.GetUtcNow(), await db.OfferSteps.Where(s => s.OfferId == offer.Id).ToListAsync(ct));
        await access.Save(ct);
        return OfferDto.From(offer, await access.SalaryVisible(application, ct), access.RowVersion(offer));
    }
}
