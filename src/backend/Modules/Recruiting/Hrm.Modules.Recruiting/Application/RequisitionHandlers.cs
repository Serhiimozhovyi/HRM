using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

public sealed record RequisitionDto(
    Guid Id, string Status, Guid StaffingUnitId, Guid DepartmentId, string DepartmentName, string PositionName,
    decimal? Salary, string? ManagerName, int Headcount, JsonElement Fields, DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt, DateTimeOffset? DecidedAt, string? DecisionComment, bool SalaryVisible,
    decimal? AdvertSalaryMin, decimal? AdvertSalaryMax, string? AdvertSalaryNote, bool CanEditAdvertSalary,
    int Version, DateTimeOffset? ReturnedAt, bool CanEdit)
{
    /// <summary>Департамент → управління → відділ заявки (БВ-1); лише в картці заявки, у списку порожньо.</summary>
    public IReadOnlyList<string> DepartmentPath { get; init; } = [];

    /// <summary>Вакансія, відкрита за погодженою заявкою; лише в картці заявки й лише тим, хто бачить вакансії.</summary>
    public Guid? VacancyId { get; init; }

    /// <summary>Оклад — лише з <c>org.salary.read</c> на підрозділ заявки (як у штатному розкладі Org); інакше <c>null</c> і <c>SalaryVisible = false</c>.</summary>
    public static RequisitionDto From(Requisition r, RequisitionAccess access)
    {
        var visible = access.Salary.Allows(r.DepartmentId);
        return new(
            r.Id, r.Status.ToString().ToLowerInvariant(), r.StaffingUnitId, r.DepartmentId, r.DepartmentName, r.PositionName,
            visible ? r.Salary : null, r.ManagerName, r.Headcount, JsonDocument.Parse(r.FieldsJson).RootElement.Clone(), r.CreatedAt,
            r.SubmittedAt, r.DecidedAt, r.DecisionComment, visible,
            r.AdvertSalaryMin, r.AdvertSalaryMax, r.AdvertSalaryNote, access.CanEditAdvert(r) && r.Status != RequisitionStatus.Rejected,
            r.Version, r.ReturnedAt, r.Status == RequisitionStatus.Draft && access.CanEditContent(r));
    }
}

/// <summary>
/// Оклад вакансії — за тим самим правилом, що й у заявці (<c>org.salary.read</c> на підрозділ).
/// Вилка для оголошення (Q-282) — із заявки, видима всім читачам вакансії.
/// </summary>
public sealed record VacancyDto(
    Guid Id, Guid RequisitionId, Guid DepartmentId, string DepartmentName, string Title, decimal? Salary,
    int Openings, string Status, DateTimeOffset OpenedAt, bool SalaryVisible,
    decimal? AdvertSalaryMin, decimal? AdvertSalaryMax, string? AdvertSalaryNote, VacancyPipelineDto? Pipeline = null);

/// <summary>Кандидати вакансії в роботі: усього, на першому етапі (ще не розібрані), із простроченим етапом; <see cref="Hired"/> — найнято. Лише кількості; <c>null</c>, якщо користувач не бачить кандидатів підрозділу.</summary>
public sealed record VacancyPipelineDto(int Active, int New, int Overdue, int Hired);

internal static class SalaryScope
{
    public static Task<DepartmentScope> Load(IDataScope scope, CancellationToken ct) =>
        scope.DepartmentIds(OrgPermissionCodes.SalaryRead, ct);
}

/// <summary>
/// Що користувач може з окладом заявки: бачити точний оклад (<c>org.salary.read</c> на підрозділ) і змінювати вилку для оголошення (Q-282).
/// Вилку на весь підрозділ змінюють C&amp;B (<c>comp.salary.read</c>) і HR-адміністратор (<c>recruiting.requisition.approve</c>);
/// решта власників <c>org.salary.read</c> (керівник найму) — лише свої заявки: автор або керівник штатної одиниці,
/// як у <see cref="Visibility.RunsOrManagesVacancy"/>.
/// </summary>
public sealed record RequisitionAccess(DepartmentScope Salary, DepartmentScope CnbScope, DepartmentScope ApproveScope, DepartmentScope CreateScope, Guid? Me, Guid? Person)
{
    public static async Task<RequisitionAccess> Load(IDataScope scope, ICurrentUser user, CancellationToken ct) => new(
        await SalaryScope.Load(scope, ct),
        await scope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct),
        await scope.DepartmentIds(RecruitingPermissions.RequisitionApprove, ct),
        await scope.DepartmentIds(RecruitingPermissions.RequisitionCreate, ct),
        user.UserId, user.EmployeeId);

    public bool EditsWholeDepartment(Requisition r) =>
        Salary.Allows(r.DepartmentId) && (CnbScope.Allows(r.DepartmentId) || ApproveScope.Allows(r.DepartmentId));

    public bool ManagesOwn(Requisition r) =>
        (Me is { } me && r.CreatedBy == me) || (Person is { } person && r.ManagerPersonId == person);

    /// <summary>Зміст чернетки змінює той, хто може створити заявку на цей підрозділ: автор, керівник штатної одиниці або той, хто погоджує.</summary>
    public bool CanEditContent(Requisition r) =>
        CreateScope.Allows(r.DepartmentId) && (ManagesOwn(r) || ApproveScope.Allows(r.DepartmentId));

    public bool CanEditAdvert(Requisition r) => Salary.Allows(r.DepartmentId) && (EditsWholeDepartment(r) || ManagesOwn(r));
}

public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

internal static class ScopeFilter
{
    /// <summary>Чужий підрозділ не відрізняється від неіснуючого запису: 404.</summary>
    public static async Task<Requisition> LoadVisible(
        RecruitingDbContext db, IDataScope scope, ICurrentUser user, string permission, Guid id, CancellationToken ct)
    {
        var requisition = await db.Requisitions.FirstOrDefaultAsync(r => r.Id == id, ct);
        var allowed = await scope.DepartmentIds(permission, ct);
        // Власна область (Own) дає лише читання й подання; рішення за заявкою — тільки за підрозділом.
        var ownCounts = allowed.Own && permission != RecruitingPermissions.RequisitionApprove;
        var visible = requisition is not null && (allowed.Allows(requisition.DepartmentId)
            || (ownCounts && user.UserId is { } me && requisition.CreatedBy == me));
        if (!visible)
            throw new NotFoundException("requisition_not_found", "Заявку не знайдено.");
        return requisition!;
    }
}

public sealed record CreateRequisitionCommand(Guid StaffingUnitId, int Headcount, JsonElement? Fields) : ICommand<RequisitionDto>;

internal sealed class CreateRequisitionValidator : AbstractValidator<CreateRequisitionCommand>
{
    public CreateRequisitionValidator()
    {
        RuleFor(x => x.Headcount).InclusiveBetween(1, 100).WithMessage("Кількість осіб має бути від 1 до 100.");
        RuleFor(x => x.Fields).Custom((fields, context) =>
        {
            foreach (var (field, message) in RequisitionFields.Validate(fields))
                context.AddFailure(field, message);
        });
    }
}

internal sealed class CreateRequisitionHandler(RecruitingDbContext db, IOrgDirectory org, IDataScope scope, ICurrentUser user)
    : ICommandHandler<CreateRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(CreateRequisitionCommand command, CancellationToken ct)
    {
        var unit = await org.GetStaffingUnit(command.StaffingUnitId, ct);
        var allowed = await scope.DepartmentIds(RecruitingPermissions.RequisitionCreate, ct);
        if (unit is null || !allowed.Allows(unit.DepartmentId))
            throw new NotFoundException("staffing_unit_not_found", "Штатну одиницю не знайдено.");

        var fields = command.Fields is { ValueKind: JsonValueKind.Object } f ? f.GetRawText() : "{}";
        var requisition = Requisition.Create(unit, command.Headcount, fields);
        db.Requisitions.Add(requisition);
        db.RequisitionVersions.Add(requisition.Snapshot());
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct));
    }
}

public sealed record SubmitRequisitionCommand(Guid Id) : ICommand<RequisitionDto>;

internal sealed class SubmitRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, TimeProvider time)
    : ICommandHandler<SubmitRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(SubmitRequisitionCommand command, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionSubmit, command.Id, ct);
        if (RequisitionFields.MissingRequired(requisition.FieldsJson) is { Count: > 0 } missing)
            throw new AppException("requisition_fields_missing", $"Заповніть обов'язкові поля: {string.Join(", ", missing)}.", 409);
        requisition.Submit(user.UserId, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct));
    }
}

public sealed record ApproveRequisitionCommand(Guid Id, string? Comment) : ICommand<RequisitionDto>;

internal sealed class ApproveRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ApproveRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(ApproveRequisitionCommand command, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionApprove, command.Id, ct);
        var vacancy = requisition.Approve(user.UserId, time.GetUtcNow(), command.Comment);
        db.Vacancies.Add(vacancy);
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct));
    }
}

public sealed record RejectRequisitionCommand(Guid Id, string Comment) : ICommand<RequisitionDto>;

internal sealed class RejectRequisitionValidator : AbstractValidator<RejectRequisitionCommand>
{
    public RejectRequisitionValidator() =>
        RuleFor(x => x.Comment).NotEmpty().WithMessage("Вкажіть причину відхилення.")
            .MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
}

internal sealed class ApproveRequisitionValidator : AbstractValidator<ApproveRequisitionCommand>
{
    public ApproveRequisitionValidator() =>
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
}

internal sealed class RejectRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, TimeProvider time)
    : ICommandHandler<RejectRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(RejectRequisitionCommand command, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionApprove, command.Id, ct);
        requisition.Reject(user.UserId, time.GetUtcNow(), command.Comment);
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct));
    }
}

public sealed record GetRequisitionQuery(Guid Id) : IQuery<RequisitionDto>;

internal sealed class GetRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, IOrgDirectory org, IEmploymentFacts facts)
    : IQueryHandler<GetRequisitionQuery, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(GetRequisitionQuery query, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionRead, query.Id, ct);
        var chain = await org.GetAncestors(requisition.DepartmentId, ct);
        var names = await facts.GetDepartmentNames(chain, ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct)) with
        {
            DepartmentPath = [.. chain.Select(id => names.GetValueOrDefault(id)).OfType<string>()],
            VacancyId = user.Has(RecruitingPermissions.VacancyRead)
                ? await db.Vacancies.AsNoTracking().Where(v => v.RequisitionId == requisition.Id).OrderBy(v => v.OpenedAt).Select(v => (Guid?)v.Id).FirstOrDefaultAsync(ct)
                : null
        };
    }
}

/// <summary>Keyset-пагінація за Id (UUIDv7 сортується за часом створення), нові першими.</summary>
public sealed record ListRequisitionsQuery(string? Cursor, int Limit, string? Status) : IQuery<Page<RequisitionDto>>;

internal sealed class ListRequisitionsHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user)
    : IQueryHandler<ListRequisitionsQuery, Page<RequisitionDto>>
{
    public async Task<Page<RequisitionDto>> Handle(ListRequisitionsQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(RecruitingPermissions.RequisitionRead, ct);
        var limit = Math.Clamp(query.Limit, 1, 100);
        var q = db.Requisitions.AsNoTracking().AsQueryable();
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            var me = allowed.Own ? user.UserId : null;
            q = q.Where(r => ids.Contains(r.DepartmentId) || (me != null && r.CreatedBy == me));
        }
        if (Enum.TryParse<RequisitionStatus>(query.Status, true, out var status)) q = q.Where(r => r.Status == status);
        if (query.Cursor is not null && Guid.TryParse(query.Cursor, out var after)) q = q.Where(r => r.Id.CompareTo(after) < 0);

        var rows = await q.OrderByDescending(r => r.Id).Take(limit + 1).ToListAsync(ct);
        var access = await RequisitionAccess.Load(scope, user, ct);
        var items = rows.Take(limit).Select(r => RequisitionDto.From(r, access)).ToList();
        return new Page<RequisitionDto>(items, rows.Count > limit ? items[^1].Id.ToString() : null);
    }
}

public sealed record ListVacanciesQuery : IQuery<IReadOnlyList<VacancyDto>>;

internal sealed class ListVacanciesHandler(RecruitingDbContext db, IDataScope scope, TimeProvider time)
    : IQueryHandler<ListVacanciesQuery, IReadOnlyList<VacancyDto>>
{
    public async Task<IReadOnlyList<VacancyDto>> Handle(ListVacanciesQuery query, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(RecruitingPermissions.VacancyRead, ct);
        var q = db.Vacancies.AsNoTracking().AsQueryable();
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            q = q.Where(v => ids.Contains(v.DepartmentId));
        }
        var rows = await q.OrderByDescending(v => v.Id).Take(200).ToListAsync(ct);
        var requisitionIds = rows.Select(v => v.RequisitionId).Distinct().ToList();
        var adverts = await db.Requisitions.AsNoTracking().Where(r => requisitionIds.Contains(r.Id))
            .Select(r => new { r.Id, r.AdvertSalaryMin, r.AdvertSalaryMax, r.AdvertSalaryNote }).ToDictionaryAsync(r => r.Id, ct);
        var salaryScope = await SalaryScope.Load(scope, ct);
        // Кількості кандидатів — лише в області права на кандидатів (служба безпеки бачить вакансії без них).
        var candidateScope = await scope.DepartmentIds(RecruitingPermissions.CandidateRead, ct);
        var vacancyIds = rows.Where(v => candidateScope.Allows(v.DepartmentId)).Select(v => v.Id).ToList();
        var now = time.GetUtcNow();
        var firstStage = await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).Select(s => s.Code).FirstOrDefaultAsync(ct);
        var pipelines = await db.Applications.AsNoTracking().Where(a => vacancyIds.Contains(a.VacancyId)).GroupBy(a => a.VacancyId)
            .Select(g => new
            {
                g.Key,
                Active = g.Count(a => a.Status == ApplicationStatus.Active),
                New = g.Count(a => a.Status == ApplicationStatus.Active && a.StageCode == firstStage),
                Overdue = g.Count(a => a.Status == ApplicationStatus.Active && a.SlaDueAt != null && a.SlaDueAt < now),
                Hired = g.Count(a => a.Status == ApplicationStatus.Hired)
            }).ToDictionaryAsync(x => x.Key, x => new VacancyPipelineDto(x.Active, x.New, x.Overdue, x.Hired), ct);
        return rows.Select(v =>
        {
            var visible = salaryScope.Allows(v.DepartmentId);
            var advert = adverts.GetValueOrDefault(v.RequisitionId);
            return new VacancyDto(v.Id, v.RequisitionId, v.DepartmentId, v.DepartmentName, v.Title,
                visible ? v.Salary : null, v.Openings, v.Status, v.OpenedAt, visible,
                advert?.AdvertSalaryMin, advert?.AdvertSalaryMax, advert?.AdvertSalaryNote,
                candidateScope.Allows(v.DepartmentId) ? pipelines.GetValueOrDefault(v.Id) ?? new VacancyPipelineDto(0, 0, 0, 0) : null);
        }).ToList();
    }
}

/// <summary>
/// Вилка окладу для оголошення (Q-282, рішення Сергія 2026-12-14). Змінює лише власник <c>org.salary.read</c> на підрозділ заявки
/// (за матрицею — C&amp;B, керівник найму й HR-адміністратор); рекрутер, HRBP і СБ отримують 403 на ендпоінті, хоча вилку бачать.
/// Точний оклад при цьому лишається закритим (Q-281).
/// </summary>
public sealed record SetAdvertSalaryCommand(Guid Id, decimal? Min, decimal? Max, string? Note) : ICommand<RequisitionDto>;

internal sealed class SetAdvertSalaryValidator : AbstractValidator<SetAdvertSalaryCommand>
{
    public const decimal MaxAmount = 9_999_999_999m;

    public SetAdvertSalaryValidator()
    {
        RuleFor(x => x.Min).InclusiveBetween(0, MaxAmount).When(x => x.Min is not null)
            .WithMessage("Мінімум вилки — невід'ємна сума.");
        RuleFor(x => x.Max).InclusiveBetween(0, MaxAmount).When(x => x.Max is not null)
            .WithMessage("Максимум вилки — невід'ємна сума.");
        RuleFor(x => x.Max).GreaterThanOrEqualTo(x => x.Min!.Value).When(x => x.Min is not null && x.Max is not null)
            .WithMessage("Мінімум вилки не може перевищувати максимум.");
        RuleFor(x => x.Note).MaximumLength(200).WithMessage("Примітка до вилки — до 200 символів.");
    }
}

internal sealed class SetAdvertSalaryHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user)
    : ICommandHandler<SetAdvertSalaryCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(SetAdvertSalaryCommand command, CancellationToken ct)
    {
        var requisition = await db.Requisitions.FirstOrDefaultAsync(r => r.Id == command.Id, ct);
        var access = await RequisitionAccess.Load(scope, user, ct);
        // Без org.salary.read на підрозділ заявки вона для цієї дії не існує: 404, як і для чужого підрозділу.
        if (requisition is null || !access.Salary.Allows(requisition.DepartmentId))
            throw new NotFoundException("requisition_not_found", "Заявку не знайдено.");
        // Керівник найму — лише своя заявка (Q-282/Q-283).
        if (!access.CanEditAdvert(requisition)) throw Visibility.NotVacancyManager();
        requisition.SetAdvertSalary(command.Min, command.Max, command.Note);
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, access);
    }
}

/// <summary>
/// Рядок черги C&amp;B «Заявки без вилки в моїй області» (Q-282, доповнення — рішення Сергія 2026-12-14).
/// Навмисно мінімальний: посада, підрозділ, дата — без кандидатів, опису, автора й окладу.
/// </summary>
public sealed record AdvertSalaryQueueItemDto(Guid Id, string PositionName, string DepartmentName, DateTimeOffset Date);

/// <summary>
/// Черга заявок без вилки для оголошення: подані (<c>Submitted</c>) і погоджені (<c>Approved</c>), у яких не задано ні мінімуму, ні максимуму.
/// Чернетки ще не передані в роботу, відхилені вилку не приймають. Область — підрозділи <c>org.salary.read</c>, і лише заявки, де
/// користувач може змінити вилку (<see cref="RequisitionAccess.CanEditAdvert"/>): C&amp;B і HR-адміністратор — увесь підрозділ,
/// керівник найму — свої заявки. Дата — подання (для старих записів без неї — створення); найстаріші першими, до 200 рядків.
/// </summary>
public sealed record AdvertSalaryQueueQuery : IQuery<IReadOnlyList<AdvertSalaryQueueItemDto>>;

internal sealed class AdvertSalaryQueueHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user)
    : IQueryHandler<AdvertSalaryQueueQuery, IReadOnlyList<AdvertSalaryQueueItemDto>>
{
    public async Task<IReadOnlyList<AdvertSalaryQueueItemDto>> Handle(AdvertSalaryQueueQuery query, CancellationToken ct)
    {
        var access = await RequisitionAccess.Load(scope, user, ct);
        if (!access.Salary.Unrestricted && access.Salary.DepartmentIds.Count == 0) return [];
        var q = db.Requisitions.AsNoTracking()
            .Where(r => (r.Status == RequisitionStatus.Submitted || r.Status == RequisitionStatus.Approved)
                && r.AdvertSalaryMin == null && r.AdvertSalaryMax == null);
        if (!access.Salary.Unrestricted)
        {
            var ids = access.Salary.DepartmentIds.ToList();
            q = q.Where(r => ids.Contains(r.DepartmentId));
        }
        // «Лише свої» для керівника найму — у SQL (як RequisitionAccess.ManagesOwn), щоб ліміт діяв уже після фільтра.
        if (!access.CnbScope.Unrestricted && !access.ApproveScope.Unrestricted)
        {
            var whole = access.CnbScope.DepartmentIds.Concat(access.ApproveScope.DepartmentIds).Distinct().ToList();
            var me = access.Me;
            var person = access.Person;
            q = q.Where(r => whole.Contains(r.DepartmentId)
                || (me != null && r.CreatedBy == me) || (person != null && r.ManagerPersonId == person));
        }
        // Увесь предикат — у SQL; ліміт після фільтра. Найстаріші (за датою подання, інакше створення) першими.
        return await q.OrderBy(r => r.SubmittedAt ?? r.CreatedAt).ThenBy(r => r.Id).Take(200)
            .Select(r => new AdvertSalaryQueueItemDto(r.Id, r.PositionName, r.DepartmentName, r.SubmittedAt ?? r.CreatedAt))
            .ToListAsync(ct);
    }
}
