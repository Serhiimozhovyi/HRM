using Hrm.Modules.Access.Contracts;
using FluentValidation;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

public sealed record TemplateItemInput(
    string Phase, string Category, string Title, string? Description, string AssigneeKind, string? AssigneeRole, int? OffsetDays,
    bool RequiresApproval, int? ProcessStep, bool DocumentRequired = false);

internal static class TemplateMapping
{
    public static TemplateItemDto ToDto(ChecklistItem i) =>
        new(i.Id, i.Phase, i.Category, i.Title, i.Description, i.AssigneeKind, i.AssigneeRole, i.OffsetDays, i.RequiresApproval, i.SortOrder, i.ProcessStep, i.DocumentRequired);

    public static TemplateDto ToDto(ChecklistTemplate t, IReadOnlyList<ChecklistItem> items) =>
        new(t.Id, t.Name, t.PositionId, t.PositionName, t.DepartmentId, t.IsDefault, t.Active, items.Count, items.OrderBy(i => i.SortOrder).Select(ToDto).ToList()) { Process = t.Process };

    /// <summary>Правила пунктів за процесом: фази, категорії, типи виконавців, ролі й кроки різні для прийому й звільнення.</summary>
    public static void ValidateItems<T>(
        AbstractValidator<T> v, System.Linq.Expressions.Expression<Func<T, IEnumerable<TemplateItemInput>>> items, Func<T, string> process)
    {
        var read = items.Compile();
        v.RuleFor(items).NotNull().Must(i => i.Count() <= 100).WithMessage("У шаблоні має бути до 100 пунктів.");
        v.RuleForEach(items).ChildRules(item =>
        {
            item.RuleFor(i => i.Title).NotEmpty().MaximumLength(300).WithMessage("Вкажіть назву пункту (до 300 символів).");
            item.RuleFor(i => i.Description).MaximumLength(2000).WithMessage("Опис не може бути довшим за 2000 символів.");
            item.RuleFor(i => i.OffsetDays).InclusiveBetween(-60, 365).When(i => i.OffsetDays is not null)
                .WithMessage("Строк від дати виходу (останнього дня) — від −60 до 365 днів.");
        });
        v.RuleFor(x => x).Custom((command, context) =>
        {
            var exit = process(command) == TemplateProcesses.Offboarding;
            var phases = exit ? ExitPhases.All : Phases.All;
            var categories = exit ? Categories.Exit : Categories.All;
            var kinds = exit ? AssigneeKinds.Exit : AssigneeKinds.All;
            var (minStep, maxStep) = exit ? (1, 7) : (4, 7);
            var index = 0;
            foreach (var i in read(command) ?? [])
            {
                var path = $"Items[{index++}]";
                if (!phases.Contains(i.Phase)) context.AddFailure($"{path}.Phase", "Невідома фаза.");
                if (!categories.Contains(i.Category)) context.AddFailure($"{path}.Category", "Невідома категорія.");
                if (!kinds.Contains(i.AssigneeKind)) context.AddFailure($"{path}.AssigneeKind", "Невідомий тип виконавця.");
                else if (i.AssigneeKind != AssigneeKinds.Role ? i.AssigneeRole is not null : i.AssigneeRole is null || !ExecutorRoles.All.Contains(i.AssigneeRole))
                    context.AddFailure($"{path}.AssigneeRole", exit
                        ? "Для виконавця-ролі вкажіть роль: hr_admin, it_admin, facilities або hrbp; для інших типів роль не вказується."
                        : "Для виконавця-ролі вкажіть роль: hr_admin, it_admin, facilities або hrbp.");
                if (i.DocumentRequired && i.Category != Categories.HrDocument)
                    context.AddFailure($"{path}.DocumentRequired", "Документ особової справи — лише пункт категорії «кадровий документ».");
                if (i.ProcessStep is { } step && (step < minStep || step > maxStep))
                    context.AddFailure($"{path}.ProcessStep", $"Крок процесу — від {minStep} до {maxStep}.");
            }
        });
    }
}

internal sealed class TemplateScope(IDataScope scope, IOrgDirectory org)
{
    /// <summary>
    /// Шаблон підрозділу керує той, чия область охоплює підрозділ; шаблон без підрозділу (за посадою) — лише область «все».
    /// Чужий підрозділ не відрізняється від неіснуючого.
    /// </summary>
    public async Task EnsureCanManage(Guid? departmentId, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(OnboardingPermissions.TemplateManage, ct);
        if (departmentId is null)
        {
            if (!allowed.Unrestricted) throw new ForbiddenException("Шаблон без підрозділу може змінювати лише користувач з областю «все».");
            return;
        }
        if (!allowed.Allows(departmentId.Value) || !await org.DepartmentExists(departmentId.Value, ct))
            throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
    }

    public async Task<string?> PositionName(Guid? positionId, CancellationToken ct)
    {
        if (positionId is null) return null;
        return await org.GetPositionName(positionId.Value, ct)
            ?? throw new NotFoundException("position_not_found", "Посаду не знайдено.");
    }
}

public sealed record ListTemplatesQuery(bool IncludeArchived, string Process = TemplateProcesses.Onboarding) : IQuery<IReadOnlyList<TemplateDto>>;

internal sealed class ListTemplatesHandler(OnboardingDbContext db) : IQueryHandler<ListTemplatesQuery, IReadOnlyList<TemplateDto>>
{
    public async Task<IReadOnlyList<TemplateDto>> Handle(ListTemplatesQuery query, CancellationToken ct)
    {
        if (!TemplateProcesses.All.Contains(query.Process)) throw new AppException("invalid_process", "Процес шаблону: onboarding або offboarding.", 400);
        var templates = await db.Templates.AsNoTracking().Where(t => t.Process == query.Process && (query.IncludeArchived || t.Active)).OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name).ToListAsync(ct);
        var ids = templates.Select(t => t.Id).ToList();
        var counts = await db.Items.AsNoTracking().Where(i => ids.Contains(i.TemplateId)).GroupBy(i => i.TemplateId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return templates.Select(t => new TemplateDto(t.Id, t.Name, t.PositionId, t.PositionName, t.DepartmentId, t.IsDefault, t.Active,
            counts.GetValueOrDefault(t.Id), []) { Process = t.Process }).ToList();
    }
}

public sealed record GetTemplateQuery(Guid Id) : IQuery<TemplateDto>;

internal sealed class GetTemplateHandler(OnboardingDbContext db) : IQueryHandler<GetTemplateQuery, TemplateDto>
{
    public async Task<TemplateDto> Handle(GetTemplateQuery query, CancellationToken ct)
    {
        var template = await db.Templates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == query.Id, ct)
            ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
        return TemplateMapping.ToDto(template, await db.Items.AsNoTracking().Where(i => i.TemplateId == template.Id).ToListAsync(ct));
    }
}

public sealed record SaveTemplateCommand(
    Guid? Id, string Name, Guid? PositionId, Guid? DepartmentId, IReadOnlyList<TemplateItemInput> Items, string Process = TemplateProcesses.Onboarding)
    : ICommand<TemplateDto>;

internal sealed class SaveTemplateValidator : AbstractValidator<SaveTemplateCommand>
{
    public SaveTemplateValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200).WithMessage("Вкажіть назву шаблону (до 200 символів).");
        RuleFor(x => x.Process).Must(TemplateProcesses.All.Contains).WithMessage("Процес шаблону: onboarding або offboarding.");
        TemplateMapping.ValidateItems(this, x => x.Items, x => x.Process);
    }
}

internal sealed class SaveTemplateHandler(OnboardingDbContext db, TemplateScope scope) : ICommandHandler<SaveTemplateCommand, TemplateDto>
{
    public async Task<TemplateDto> Handle(SaveTemplateCommand command, CancellationToken ct)
    {
        ChecklistTemplate? template = null;
        if (command.Id is { } id)
            template = await db.Templates.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
        // Процес шаблону не змінюється: пункти валідуються за процесом із запиту, тож він має збігатися з процесом шаблону.
        var process = command.Process;
        if (template is not null && template.Process != process)
            throw new AppException("template_process_locked", "Процес шаблону змінити не можна.", 409);
        var isDefault = template?.IsDefault ?? false;
        if (isDefault && (command.PositionId is not null || command.DepartmentId is not null))
            throw new AppException("template_default", "Шаблон за замовчуванням не прив'язується до посади чи підрозділу.");
        if (!isDefault && command.PositionId is null && command.DepartmentId is null)
            throw new AppException("template_target_required", "Вкажіть посаду або підрозділ шаблону.");
        if (template is { DepartmentId: { } old }) await scope.EnsureCanManage(old, ct);
        await scope.EnsureCanManage(command.DepartmentId, ct);
        var positionName = await scope.PositionName(command.PositionId, ct);
        if (template is { Active: false }) throw new AppException("template_archived", "Архівний шаблон змінювати не можна.", 409);

        if (await db.Templates.AnyAsync(t => t.Active && t.Process == process && t.PositionId == command.PositionId && t.DepartmentId == command.DepartmentId && t.Id != command.Id, ct))
            throw new AppException("template_exists", "Для цієї посади й підрозділу вже є активний шаблон.", 409);

        if (template is null)
        {
            template = new ChecklistTemplate(command.Name, command.PositionId, positionName, command.DepartmentId, false, process);
            db.Templates.Add(template);
        }
        else
        {
            template.Update(command.Name, command.PositionId, positionName, command.DepartmentId);
            db.Items.RemoveRange(await db.Items.Where(i => i.TemplateId == template.Id).ToListAsync(ct));
        }
        var items = command.Items.Select((i, index) => new ChecklistItem(template.Id, i.Phase, i.Category, i.Title, i.Description, i.AssigneeKind,
            i.AssigneeRole, i.OffsetDays, i.RequiresApproval, index + 1, i.ProcessStep, process, i.DocumentRequired)).ToList();
        db.Items.AddRange(items);
        await db.SaveChangesAsync(ct);
        return TemplateMapping.ToDto(template, items);
    }
}

public sealed record ArchiveTemplateCommand(Guid Id) : ICommand<TemplateDto>;

internal sealed class ArchiveTemplateHandler(OnboardingDbContext db, TemplateScope scope) : ICommandHandler<ArchiveTemplateCommand, TemplateDto>
{
    public async Task<TemplateDto> Handle(ArchiveTemplateCommand command, CancellationToken ct)
    {
        var template = await db.Templates.FirstOrDefaultAsync(t => t.Id == command.Id, ct)
            ?? throw new NotFoundException("template_not_found", "Шаблон не знайдено.");
        await scope.EnsureCanManage(template.DepartmentId, ct);
        template.Archive();
        await db.SaveChangesAsync(ct);
        return TemplateMapping.ToDto(template, await db.Items.AsNoTracking().Where(i => i.TemplateId == template.Id).ToListAsync(ct));
    }
}

// ---- Матриця доступів (подання пунктів шаблонів, екран 02) ----

public sealed record GetAccessMatrixQuery : IQuery<AccessMatrixDto>;

internal sealed class GetAccessMatrixHandler(OnboardingDbContext db) : IQueryHandler<GetAccessMatrixQuery, AccessMatrixDto>
{
    public async Task<AccessMatrixDto> Handle(GetAccessMatrixQuery query, CancellationToken ct)
    {
        var templates = await db.Templates.AsNoTracking().Where(t => t.Active && t.Process == TemplateProcesses.Onboarding)
            .OrderByDescending(t => t.IsDefault).ThenBy(t => t.Name).ToListAsync(ct);
        var ids = templates.Select(t => t.Id).ToList();
        var items = await db.Items.AsNoTracking().Where(i => ids.Contains(i.TemplateId) && Categories.Matrix.Contains(i.Category)).ToListAsync(ct);
        var rows = items.GroupBy(i => (i.Category, i.Title)).OrderBy(g => Categories.Matrix.ToList().IndexOf(g.Key.Category)).ThenBy(g => g.Key.Title)
            .Select(g => new MatrixRowDto(g.Key.Category, g.Key.Title, templates.Select(t =>
            {
                var item = g.FirstOrDefault(i => i.TemplateId == t.Id);
                return new MatrixCellDto(t.Id, item is not null, item?.RequiresApproval ?? false, item?.AssigneeRole);
            }).ToList())).ToList();
        return new AccessMatrixDto(
            templates.Select(t => new MatrixPositionDto(t.Id, t.Name, t.PositionId, t.PositionName, t.DepartmentId, t.IsDefault)).ToList(), rows);
    }
}

// ---- Довідник ----

public sealed record GetReferenceQuery : IQuery<ReferenceDto>;

internal sealed class GetReferenceHandler(OnboardingDbContext db, ISettings settings, IFeatureToggles toggles) : IQueryHandler<GetReferenceQuery, ReferenceDto>
{
    public async Task<ReferenceDto> Handle(GetReferenceQuery query, CancellationToken ct)
    {
        var checkpoints = await db.CheckpointDefinitions.AsNoTracking().Where(d => d.Active).OrderBy(d => d.Day).ToListAsync(ct);
        return new ReferenceDto(Phases.All, Categories.All, AssigneeKinds.All, ExecutorRoles.All,
            [ProbationDecisions.Passed, ProbationDecisions.Extended, ProbationDecisions.TerminatedEarly],
            checkpoints.Select(d => new ReferenceCheckpointDto(d.Day, d.Title, d.MeetingWith, d.Forms)).ToList(),
            await settings.Get(OnboardingSettings.ProbationDays, OnboardingSettings.DefaultProbationDays, ct),
            await settings.Get(OnboardingSettings.ProbationMaxDays, OnboardingSettings.DefaultProbationMaxDays, ct),
            await toggles.IsEnabled(OnboardingModule.ProbationFeature.Key, ct),
            await toggles.IsEnabled(OnboardingModule.NewcomerCabinetFeature.Key, ct),
            await toggles.IsEnabled(OnboardingModule.WelcomeAutoSendFeature.Key, ct))
        {
            TemplateProposals = await toggles.IsEnabled(OnboardingModule.TemplateProposalsFeature.Key, ct)
        };
    }
}

// ---- Вибір людей (наставник, керівник, обліковий запис новачка) ----

/// <summary>Людина для вибору: лише id та ім'я (email не віддається; посади й підрозділу в обліковому записі Access немає).</summary>
public sealed record PersonDto(Guid UserId, string Name);

public sealed record SearchPeopleQuery(string Query) : IQuery<IReadOnlyList<PersonDto>>;

internal sealed class SearchPeopleHandler(IAccessDirectory directory, ICurrentUser user) : IQueryHandler<SearchPeopleQuery, IReadOnlyList<PersonDto>>
{
    public async Task<IReadOnlyList<PersonDto>> Handle(SearchPeopleQuery query, CancellationToken ct)
    {
        // Каталог людей — лише тим, хто планує: кадровик (case.manage) або керівник (plan.edit, наставник своєї справи).
        if (!user.Has(OnboardingPermissions.CaseManage) && !user.Has(OnboardingPermissions.PlanEdit)) throw new ForbiddenException();
        return (await directory.SearchUsers(query.Query, 15, ct)).Select(u => new PersonDto(u.UserId, u.Name)).ToList();
    }
}
