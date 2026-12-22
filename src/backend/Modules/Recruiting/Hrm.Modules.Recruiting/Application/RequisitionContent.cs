using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

// Зміст заявки після створення (БВ-2, БВ-3): правка чернетки з версіями, повернення на доопрацювання, шаблони.

public sealed record RequisitionVersionDto(int Number, int Headcount, JsonElement Fields, string? AuthorName, DateTimeOffset CreatedAt);

public sealed record RequisitionTemplateDto(Guid Id, string Name, JsonElement Fields, bool IsActive);

internal static class RequisitionRules
{
    public const string HeadcountMessage = "Кількість осіб має бути від 1 до 100.";

    public static void AddFields<T>(ValidationContext<T> context, JsonElement? fields)
    {
        foreach (var (field, message) in RequisitionFields.Validate(fields)) context.AddFailure(field, message);
    }

    public static string Raw(JsonElement? fields) => fields is { ValueKind: JsonValueKind.Object } f ? f.GetRawText() : "{}";

    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

public sealed record EditRequisitionCommand(Guid Id, int Version, int Headcount, JsonElement? Fields) : ICommand<RequisitionDto>;

internal sealed class EditRequisitionValidator : AbstractValidator<EditRequisitionCommand>
{
    public EditRequisitionValidator()
    {
        RuleFor(x => x.Headcount).InclusiveBetween(1, 100).WithMessage(RequisitionRules.HeadcountMessage);
        RuleFor(x => x.Fields).Custom((fields, context) => RequisitionRules.AddFields(context, fields));
    }
}

internal sealed class EditRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user)
    : ICommandHandler<EditRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(EditRequisitionCommand command, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionRead, command.Id, ct);
        var access = await RequisitionAccess.Load(scope, user, ct);
        if (!access.CanEditContent(requisition))
            throw new AppException("requisition_not_editable", "Змінити заявку може її автор, керівник штатної одиниці або той, хто погоджує заявки підрозділу.", 403);

        var fields = RequisitionRules.Raw(command.Fields);
        // Збереження без змін версії не додає, але конфлікт версій і статус перевіряються однаково.
        var same = command.Version == requisition.Version && command.Headcount == requisition.Headcount
                   && requisition.Status == RequisitionStatus.Draft
                   && JsonNode.DeepEquals(JsonNode.Parse(fields), JsonNode.Parse(requisition.FieldsJson));
        if (!same)
        {
            db.RequisitionVersions.Add(requisition.Edit(command.Version, command.Headcount, fields, user.UserId));
            await db.SaveChangesAsync(ct);
        }
        return RequisitionDto.From(requisition, access);
    }
}

public sealed record ReturnRequisitionCommand(Guid Id, string Comment) : ICommand<RequisitionDto>;

internal sealed class ReturnRequisitionValidator : AbstractValidator<ReturnRequisitionCommand>
{
    public ReturnRequisitionValidator() =>
        RuleFor(x => x.Comment).NotEmpty().WithMessage("Напишіть, що доопрацювати.")
            .MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
}

internal sealed class ReturnRequisitionHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, TimeProvider time)
    : ICommandHandler<ReturnRequisitionCommand, RequisitionDto>
{
    public async Task<RequisitionDto> Handle(ReturnRequisitionCommand command, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionApprove, command.Id, ct);
        requisition.Return(user.UserId, time.GetUtcNow(), command.Comment.Trim());
        await db.SaveChangesAsync(ct);
        return RequisitionDto.From(requisition, await RequisitionAccess.Load(scope, user, ct));
    }
}

public sealed record RequisitionVersionsQuery(Guid Id) : IQuery<IReadOnlyList<RequisitionVersionDto>>;

internal sealed class RequisitionVersionsHandler(RecruitingDbContext db, IDataScope scope, ICurrentUser user, IAccessDirectory access)
    : IQueryHandler<RequisitionVersionsQuery, IReadOnlyList<RequisitionVersionDto>>
{
    public async Task<IReadOnlyList<RequisitionVersionDto>> Handle(RequisitionVersionsQuery query, CancellationToken ct)
    {
        var requisition = await ScopeFilter.LoadVisible(db, scope, user, RecruitingPermissions.RequisitionRead, query.Id, ct);
        var rows = await db.RequisitionVersions.AsNoTracking().Where(v => v.RequisitionId == query.Id)
            .OrderByDescending(v => v.Number).Take(100).ToListAsync(ct);
        var authors = rows.Select(v => v.CreatedBy).OfType<Guid>().Distinct().ToList();
        var names = authors.Count == 0 ? [] : (await access.GetUsers(authors, ct)).ToDictionary(u => u.UserId, u => u.Name);
        var items = rows.Select(v => new RequisitionVersionDto(v.Number, v.Headcount, RequisitionRules.Parse(v.FieldsJson),
            v.CreatedBy is { } by ? names.GetValueOrDefault(by) : null, v.CreatedAt)).ToList();
        // Заявки, створені сідом повз команду, рядка версії не мають: показуємо чинний зміст.
        if (items.Count == 0)
            items.Add(new RequisitionVersionDto(requisition.Version, requisition.Headcount, RequisitionRules.Parse(requisition.FieldsJson), null, requisition.CreatedAt));
        return items;
    }
}

public sealed record ListRequisitionTemplatesQuery(bool IncludeInactive) : IQuery<IReadOnlyList<RequisitionTemplateDto>>;

internal sealed class ListRequisitionTemplatesHandler(RecruitingDbContext db)
    : IQueryHandler<ListRequisitionTemplatesQuery, IReadOnlyList<RequisitionTemplateDto>>
{
    public async Task<IReadOnlyList<RequisitionTemplateDto>> Handle(ListRequisitionTemplatesQuery query, CancellationToken ct) =>
        (await db.RequisitionTemplates.AsNoTracking().Where(t => query.IncludeInactive || t.IsActive).OrderBy(t => t.Name).Take(200).ToListAsync(ct))
        .Select(t => new RequisitionTemplateDto(t.Id, t.Name, RequisitionRules.Parse(t.FieldsJson), t.IsActive)).ToList();
}

/// <summary><paramref name="Id"/> порожній — новий шаблон.</summary>
public sealed record SaveRequisitionTemplateCommand(Guid? Id, string Name, JsonElement? Fields, bool IsActive) : ICommand<RequisitionTemplateDto>;

internal sealed class SaveRequisitionTemplateValidator : AbstractValidator<SaveRequisitionTemplateCommand>
{
    public SaveRequisitionTemplateValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Вкажіть назву шаблону.").MaximumLength(200).WithMessage("Назва не довша за 200 символів.");
        // Дату повернення задають у самій заявці, тож у шаблоні тимчасової вакансії її може не бути.
        RuleFor(x => x.Fields).Custom((fields, context) =>
        {
            foreach (var (field, message) in RequisitionFields.Validate(fields).Where(e => e.Field != $"fields.{RequisitionFields.ExpectedReturnDate}"))
                context.AddFailure(field, message);
        });
    }
}

internal sealed class SaveRequisitionTemplateHandler(RecruitingDbContext db, IDataScope scope)
    : ICommandHandler<SaveRequisitionTemplateCommand, RequisitionTemplateDto>
{
    public async Task<RequisitionTemplateDto> Handle(SaveRequisitionTemplateCommand command, CancellationToken ct)
    {
        // Шаблони спільні для всіх підрозділів: область одного підрозділу їх не змінює.
        if (!(await scope.DepartmentIds(RecruitingPermissions.RequisitionApprove, ct)).Unrestricted)
            throw new AppException("requisition_template_forbidden", "Шаблони заявок змінює HR-адміністратор з доступом до всіх підрозділів.", 403);
        var name = command.Name.Trim();
        if (await db.RequisitionTemplates.AnyAsync(t => t.Name == name && t.Id != command.Id, ct))
            throw new AppException("requisition_template_name_taken", "Шаблон із такою назвою вже є.", 409);

        var fields = RequisitionRules.Raw(command.Fields);
        RequisitionTemplate? template;
        if (command.Id is { } id)
        {
            template = await db.RequisitionTemplates.FirstOrDefaultAsync(t => t.Id == id, ct)
                       ?? throw new NotFoundException("requisition_template_not_found", "Шаблон не знайдено.");
            template.Update(name, fields, command.IsActive);
        }
        else
        {
            template = new RequisitionTemplate(name, fields);
            db.RequisitionTemplates.Add(template);
        }
        await db.SaveChangesAsync(ct);
        return new RequisitionTemplateDto(template.Id, template.Name, RequisitionRules.Parse(template.FieldsJson), template.IsActive);
    }
}
