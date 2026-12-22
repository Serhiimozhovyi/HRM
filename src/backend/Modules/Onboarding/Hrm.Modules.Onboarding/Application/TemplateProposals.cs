using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

// Пропозиції керівника до шаблонів адаптації (БВ-3, Q-370, варіант «б»): керівник пропонує зміни для свого підрозділу, кадровик затверджує чи відхиляє.

public sealed record TemplateProposalDto(
    Guid Id, Guid DepartmentId, string DepartmentName, Guid? PositionId, string? PositionName, string Status, string Comment, string ProposedByName,
    DateTimeOffset ProposedAt, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionComment, Guid? TemplateId, bool CanDecide, bool CanWithdraw);

/// <summary>
/// Картка: запропоновані пункти й <see cref="Current"/> — те, що діє для цієї посади й підрозділу зараз (з нього й видно різницю); <c>null</c>, якщо підрозділ уже
/// поза областю читача. <see cref="CurrentStamp"/> повертають із затвердженням: воно не перезапише зміни, яких кадровик не бачив.
/// </summary>
public sealed record TemplateProposalCardDto(TemplateProposalDto Proposal, IReadOnlyList<TemplateItemDto> Items, TemplateDto? Current, string? CurrentStamp);

public sealed record TemplateProposalListDto(IReadOnlyList<TemplateProposalDto> Items, int Pending);

/// <summary>З чого починати пропозицію: шаблон, що діє зараз для підрозділу й посади.</summary>
public sealed record GetProposalBaseQuery(Guid DepartmentId, Guid? PositionId) : IQuery<TemplateDto>;

public sealed record CreateTemplateProposalCommand(Guid DepartmentId, Guid? PositionId, string Comment, IReadOnlyList<TemplateItemInput> Items) : ICommand<TemplateProposalCardDto>;

public sealed record ListTemplateProposalsQuery(string? Status) : IQuery<TemplateProposalListDto>;

public sealed record GetTemplateProposalQuery(Guid Id) : IQuery<TemplateProposalCardDto>;

public sealed record DecideTemplateProposalCommand(Guid Id, bool Accept, string? Comment, string? CurrentStamp) : ICommand<TemplateProposalCardDto>;

public sealed record WithdrawTemplateProposalCommand(Guid Id) : ICommand<TemplateProposalCardDto>;

internal sealed class CreateTemplateProposalValidator : AbstractValidator<CreateTemplateProposalCommand>
{
    public CreateTemplateProposalValidator()
    {
        RuleFor(x => x.Comment).NotEmpty().MaximumLength(1000).WithMessage("Поясніть, що й навіщо змінити (до 1000 символів).");
        RuleFor(x => x.Items).NotEmpty().WithMessage("У плані має лишитися хоча б один пункт.");
        TemplateMapping.ValidateItems(this, x => x.Items, _ => TemplateProcesses.Onboarding);
    }
}

internal sealed class DecideTemplateProposalValidator : AbstractValidator<DecideTemplateProposalCommand>
{
    public DecideTemplateProposalValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(1000).WithMessage("Коментар — до 1000 символів.");
        RuleFor(x => x.Comment).NotEmpty().When(x => !x.Accept).WithMessage("Поясніть керівнику, чому пропозицію відхилено.");
    }
}

/// <summary>
/// Хто що бачить: керівник (<c>onboarding.template.propose</c>) — лише власні пропозиції; кадровик (<c>onboarding.template.manage</c>) — пропозиції підрозділів своєї області.
/// Решта — 404. Рішення про власну пропозицію неможливе.
/// </summary>
internal sealed class TemplateProposals(
    OnboardingDbContext db, IDataScope scope, IOrgDirectory org, IEmploymentFacts facts, CaseBuilder builder, IAccessDirectory directory, ICurrentUser user)
{
    public Guid Me => user.UserId ?? throw new ForbiddenException();

    public async Task<IQueryable<TemplateProposal>> Visible(CancellationToken ct)
    {
        var me = Me;
        var own = user.Has(OnboardingPermissions.TemplatePropose);
        var managed = await Managed(ct);
        var ids = managed.DepartmentIds.ToList();
        var all = managed.Unrestricted;
        return db.TemplateProposals.Where(p => (own && p.ProposedBy == me) || all || ids.Contains(p.DepartmentId));
    }

    public async Task<DepartmentScope> Managed(CancellationToken ct) =>
        user.Has(OnboardingPermissions.TemplateManage) ? await scope.DepartmentIds(OnboardingPermissions.TemplateManage, ct) : DepartmentScope.None;

    public async Task<TemplateProposal> Load(Guid id, CancellationToken ct) =>
        await (await Visible(ct)).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw NotFound();

    public static NotFoundException NotFound() => new("template_proposal_not_found", "Пропозицію не знайдено.");

    public async Task EnsureCanPropose(Guid departmentId, CancellationToken ct)
    {
        if (!(await scope.DepartmentIds(OnboardingPermissions.TemplatePropose, ct)).Allows(departmentId) || !await org.DepartmentExists(departmentId, ct))
            throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
    }

    /// <summary>Шаблон, що діє зараз: той самий вибір, що й для нової справи.</summary>
    public async Task<ChecklistTemplate?> Effective(Guid departmentId, Guid? positionId, CancellationToken ct) =>
        await builder.SelectTemplate(positionId, departmentId, ct) is { } id ? await db.Templates.AsNoTracking().FirstAsync(t => t.Id == id, ct) : null;

    public async Task<TemplateDto> WithItems(ChecklistTemplate t, CancellationToken ct) =>
        TemplateMapping.ToDto(t, await db.Items.AsNoTracking().Where(i => i.TemplateId == t.Id).ToListAsync(ct));

    public async Task<IReadOnlyList<TemplateProposalDto>> Rows(IReadOnlyList<TemplateProposal> items, CancellationToken ct)
    {
        var managed = await Managed(ct);
        var names = await UserNames.Load(directory, items.SelectMany(p => new[] { (Guid?)p.ProposedBy, p.DecidedBy }).ToArray(), ct);
        var departments = await facts.GetDepartmentNames(items.Select(p => p.DepartmentId).Distinct().ToList(), ct);
        string? Name(Guid? id) => id is { } x && names.TryGetValue(x, out var u) ? u.Name : null;
        return items.Select(p => new TemplateProposalDto(p.Id, p.DepartmentId, departments.GetValueOrDefault(p.DepartmentId) ?? "—", p.PositionId, p.PositionName, p.Status, p.Comment,
            Name(p.ProposedBy) ?? "—", p.ProposedAt, Name(p.DecidedBy), p.DecidedAt, p.DecisionComment, managed.Allows(p.DepartmentId) ? p.TemplateId : null,
            p.Status == ProposalStatuses.Pending && p.ProposedBy != Me && managed.Allows(p.DepartmentId),
            p.Status == ProposalStatuses.Pending && p.ProposedBy == Me)).ToList();
    }

    public async Task<TemplateProposalCardDto> Card(TemplateProposal p, CancellationToken ct)
    {
        var items = Items(p).Select((i, index) => new TemplateItemDto(Guid.Empty, i.Phase, i.Category, i.Title, i.Description, i.AssigneeKind, i.AssigneeRole, i.OffsetDays,
            i.RequiresApproval, index + 1, i.ProcessStep, i.DocumentRequired)).ToList();
        var row = (await Rows([p], ct))[0];
        var readable = (await Managed(ct)).Allows(p.DepartmentId) || (await scope.DepartmentIds(OnboardingPermissions.TemplatePropose, ct)).Allows(p.DepartmentId);
        var current = readable ? await Current(p, ct) : null;
        return new TemplateProposalCardDto(row, items, current, current is null ? null : Stamp(current));
    }

    public async Task<TemplateDto?> Current(TemplateProposal p, CancellationToken ct) =>
        await Effective(p.DepartmentId, p.PositionId, ct) is { } t ? await WithItems(t, ct) : null;

    public static string Stamp(TemplateDto t) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(t)))[..16];

    public static IReadOnlyList<TemplateItemInput> Items(TemplateProposal p) =>
        JsonSerializer.Deserialize<List<TemplateItemInput>>(p.ItemsJson, JsonSerializerOptions.Web) ?? [];
}

internal sealed class GetProposalBaseHandler(TemplateProposals proposals) : IQueryHandler<GetProposalBaseQuery, TemplateDto>
{
    public async Task<TemplateDto> Handle(GetProposalBaseQuery query, CancellationToken ct)
    {
        await proposals.EnsureCanPropose(query.DepartmentId, ct);
        var template = await proposals.Effective(query.DepartmentId, query.PositionId, ct) ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
        return await proposals.WithItems(template, ct);
    }
}

internal sealed class CreateTemplateProposalHandler(OnboardingDbContext db, TemplateProposals proposals, TemplateScope templates, TimeProvider time)
    : ICommandHandler<CreateTemplateProposalCommand, TemplateProposalCardDto>
{
    public async Task<TemplateProposalCardDto> Handle(CreateTemplateProposalCommand command, CancellationToken ct)
    {
        await proposals.EnsureCanPropose(command.DepartmentId, ct);
        var positionName = await templates.PositionName(command.PositionId, ct);
        var source = await proposals.Effective(command.DepartmentId, command.PositionId, ct) ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
        var proposal = new TemplateProposal(command.DepartmentId, command.PositionId, positionName, source.Id,
            JsonSerializer.Serialize(command.Items, JsonSerializerOptions.Web), command.Comment, proposals.Me, time.GetUtcNow());
        db.TemplateProposals.Add(proposal);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new AppException("proposal_exists", "Для цієї посади й підрозділу вже є нерозглянута пропозиція. Дочекайтеся рішення або відкличте її.", 409);
        }
        return await proposals.Card(proposal, ct);
    }
}

internal sealed class ListTemplateProposalsHandler(TemplateProposals proposals) : IQueryHandler<ListTemplateProposalsQuery, TemplateProposalListDto>
{
    private const int Max = 200;

    public async Task<TemplateProposalListDto> Handle(ListTemplateProposalsQuery query, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(query.Status) && !ProposalStatuses.All.Contains(query.Status))
            throw new AppException("invalid_status", "Невідомий стан пропозиції.", 400);
        var visible = (await proposals.Visible(ct)).AsNoTracking();
        var pending = await visible.CountAsync(p => p.Status == ProposalStatuses.Pending, ct);
        if (!string.IsNullOrEmpty(query.Status)) visible = visible.Where(p => p.Status == query.Status);
        var rows = await visible.OrderByDescending(p => p.Status == ProposalStatuses.Pending).ThenByDescending(p => p.ProposedAt).Take(Max).ToListAsync(ct);
        return new TemplateProposalListDto(await proposals.Rows(rows, ct), pending);
    }
}

internal sealed class GetTemplateProposalHandler(TemplateProposals proposals) : IQueryHandler<GetTemplateProposalQuery, TemplateProposalCardDto>
{
    public async Task<TemplateProposalCardDto> Handle(GetTemplateProposalQuery query, CancellationToken ct) => await proposals.Card(await proposals.Load(query.Id, ct), ct);
}

internal sealed class DecideTemplateProposalHandler(OnboardingDbContext db, TemplateProposals proposals, TimeProvider time)
    : ICommandHandler<DecideTemplateProposalCommand, TemplateProposalCardDto>
{
    public async Task<TemplateProposalCardDto> Handle(DecideTemplateProposalCommand command, CancellationToken ct)
    {
        var p = await proposals.Load(command.Id, ct);
        // Видима за авторством, але поза областю кадровика: рішення не за ним.
        if (!(await proposals.Managed(ct)).Allows(p.DepartmentId)) throw TemplateProposals.NotFound();
        var now = time.GetUtcNow();
        if (!command.Accept) p.Reject(proposals.Me, command.Comment!, now);
        else
        {
            p.EnsurePending();
            if (await proposals.Current(p, ct) is { } current && TemplateProposals.Stamp(current) != command.CurrentStamp)
                throw new AppException("template_changed", "План тим часом змінили. Оновіть сторінку й перегляньте різницю ще раз.", 409);
            var template = await db.Templates.FirstOrDefaultAsync(t => t.Active && t.Process == TemplateProcesses.Onboarding && !t.IsDefault
                && t.PositionId == p.PositionId && t.DepartmentId == p.DepartmentId, ct);
            if (template is null)
            {
                var name = string.Join(" · ", new[] { p.PositionName, (await proposals.Rows([p], ct))[0].DepartmentName }.Where(x => !string.IsNullOrEmpty(x)));
                template = new ChecklistTemplate(name.Length > 200 ? name[..200] : name, p.PositionId, p.PositionName, p.DepartmentId, false);
                db.Templates.Add(template);
            }
            else db.Items.RemoveRange(await db.Items.Where(i => i.TemplateId == template.Id).ToListAsync(ct));
            db.Items.AddRange(TemplateProposals.Items(p).Select((i, index) => new ChecklistItem(template.Id, i.Phase, i.Category, i.Title, i.Description, i.AssigneeKind,
                i.AssigneeRole, i.OffsetDays, i.RequiresApproval, index + 1, i.ProcessStep, TemplateProcesses.Onboarding, i.DocumentRequired)));
            p.Accept(proposals.Me, template.Id, command.Comment, now);
        }
        await db.SaveChangesAsync(ct);
        return await proposals.Card(p, ct);
    }
}

internal sealed class WithdrawTemplateProposalHandler(OnboardingDbContext db, TemplateProposals proposals, TimeProvider time)
    : ICommandHandler<WithdrawTemplateProposalCommand, TemplateProposalCardDto>
{
    public async Task<TemplateProposalCardDto> Handle(WithdrawTemplateProposalCommand command, CancellationToken ct)
    {
        var p = await proposals.Load(command.Id, ct);
        if (p.ProposedBy != proposals.Me) throw new ForbiddenException("Відкликати пропозицію може лише її автор.");
        p.Withdraw(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await proposals.Card(p, ct);
    }
}
