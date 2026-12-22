using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

internal static class RequestRules
{
    /// <summary>Зашифрована форма (канонічний JSON виду) і колонка дати. Форма розбирається типом виду: зайві поля відкидаються.</summary>
    public static (object Form, string Json) ParseForm(RequestType type, JsonElement form)
    {
        if (form.ValueKind != JsonValueKind.Object) throw new AppException("invalid_form", "Форма має бути об'єктом.");
        if (form.GetRawText().Length > RequestForms.MaxPayloadBytes) throw new AppException("invalid_form", "Форма завелика.", 413);
        var parsed = RequestForms.Parse(type.Code, form) ?? throw new AppException("invalid_form", "Поля форми не відповідають виду запиту.");
        return (parsed, RequestForms.Canonical(parsed));
    }

    public static async Task<RequestType> TypeOf(HrAdminDbContext db, string? code, CancellationToken ct) =>
        await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == code && t.Active, ct)
        ?? throw new AppException("unknown_type", "Невідомий вид запиту.");

    public static async Task Concurrent(HrAdminDbContext db, Func<Task> save)
    {
        try
        {
            await save();
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new AppException("concurrent_update", "Запит змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
    }
}

// ---- Чернетка ----

public sealed record CreateRequestCommand(string? Type, Guid? SubjectEmploymentId, Guid? DepartmentId, JsonElement Form) : ICommand<HrRequestCardDto>;

internal sealed class CreateRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestAvailability availability, SubjectResolver subjects, RequestCrypto crypto, RequestViews views,
    TimeProvider time) : ICommandHandler<CreateRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(CreateRequestCommand command, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var type = await RequestRules.TypeOf(db, command.Type, ct);
        await availability.Ensure(type, ct);
        var subject = await subjects.Resolve(type, command.SubjectEmploymentId, command.DepartmentId, s, ct);
        var (form, json) = RequestRules.ParseForm(type, command.Form);

        var r = HrRequest.NewDraft(type, s.Me, subject.DepartmentId, subject.DepartmentName);
        r.SetContent(crypto.Protect(r.Id, "payload", json), subject.DepartmentId, subject.DepartmentName, subject.PersonId, subject.EmploymentId,
            crypto.Protect(r.Id, "subject_name", subject.FullName), subject.PositionName, RequestForms.EffectiveDate(form));
        db.Requests.Add(r);
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Created, null, HrRequestStatuses.Draft, s.Me, time.GetUtcNow(), new { type = type.Code }));
        await db.SaveChangesAsync(ct);
        return await views.Card(r, s, ct);
    }
}

public sealed record UpdateRequestCommand(Guid Id, uint Version, Guid? SubjectEmploymentId, Guid? DepartmentId, JsonElement Form) : ICommand<HrRequestCardDto>;

internal sealed class UpdateRequestHandler(
    HrAdminDbContext db, RequestAccess access, SubjectResolver subjects, RequestCrypto crypto, RequestViews views, TimeProvider time)
    : ICommandHandler<UpdateRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(UpdateRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.LoadOwn(command.Id, ct);
        r.EnsureDraft();
        db.Entry(r).Property<uint>("xmin").OriginalValue = command.Version;
        var type = s.Types[r.TypeCode];
        var subject = await subjects.Resolve(type, command.SubjectEmploymentId ?? r.SubjectEmploymentId, command.SubjectEmploymentId is null ? command.DepartmentId ?? r.DepartmentId : null, s, ct);
        var (form, json) = RequestRules.ParseForm(type, command.Form);
        r.SetContent(crypto.Protect(r.Id, "payload", json), subject.DepartmentId, subject.DepartmentName, subject.PersonId, subject.EmploymentId,
            crypto.Protect(r.Id, "subject_name", subject.FullName), subject.PositionName, RequestForms.EffectiveDate(form));
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Updated, null, null, s.Me, time.GetUtcNow()));
        db.Touch(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        return await views.Card(r, s, ct);
    }
}

public sealed record DeleteRequestCommand(Guid Id) : ICommand<bool>;

internal sealed class DeleteRequestHandler(HrAdminDbContext db, RequestAccess access, IFileStore files) : ICommandHandler<DeleteRequestCommand, bool>
{
    public async Task<bool> Handle(DeleteRequestCommand command, CancellationToken ct)
    {
        var (r, _) = await access.LoadOwn(command.Id, ct);
        r.EnsureDraft();
        var fileRows = await db.Files.Where(f => f.RequestId == r.Id).ToListAsync(ct);
        db.Files.RemoveRange(fileRows);
        db.Events.RemoveRange(await db.Events.Where(e => e.RequestId == r.Id).ToListAsync(ct));
        db.Comments.RemoveRange(await db.Comments.Where(c => c.RequestId == r.Id).ToListAsync(ct));
        db.Requests.Remove(r);
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));
        foreach (var f in fileRows) await files.Delete(f.FileId, ct);
        return true;
    }
}

// ---- Надсилання ----

public sealed record SubmitRequestCommand(Guid Id) : ICommand<HrRequestCardDto>;

/// <summary>
/// Надсилання: перевірка тоглу виду, області, суб'єкта й форми; знімки; <c>due_on</c> за Києвом; перше збереження <c>submitted</c>, потім
/// <see cref="IProcessEngine"/> і друге збереження <c>in_approval</c> (<see cref="RequestWorkflow"/>). Збій запуску лишає <c>submitted</c> для джоби.
/// </summary>
internal sealed class SubmitRequestHandler(
    HrAdminDbContext db, RequestAccess access, RequestAvailability availability, SubjectResolver subjects, FormChecks checks, RequestCrypto crypto,
    RequestWorkflow workflow, RequestViews views, IAccessDirectory directory, ISettings settings, TimeProvider time)
    : ICommandHandler<SubmitRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(SubmitRequestCommand command, CancellationToken ct)
    {
        var (r, s) = await access.LoadOwn(command.Id, ct);
        r.EnsureDraft();
        var type = s.Types[r.TypeCode];
        await availability.Ensure(type, ct);

        // Область й суб'єкт перевіряються заново: працівника могли перевести, а область користувача — змінити.
        var subject = await subjects.Resolve(type, r.SubjectEmploymentId, r.SubjectEmploymentId is null ? r.DepartmentId : null, s, ct);
        var json = crypto.Unprotect(r.Id, "payload", r.Payload);
        var form = RequestForms.Parse(type.Code, json) ?? throw new AppException("invalid_form", "Поля форми не відповідають виду запиту.");
        var issues = RequestForms.Validate(form, new FormContext(Kyiv.Today(time), await settings.Get(HrAdminSettings.BackdateDays, HrAdminSettings.DefaultBackdateDays, ct)))
            .Concat(await checks.Check(form, ct)).ToList();
        FormChecks.Throw(issues);

        var now = time.GetUtcNow();
        Guid? subjectUser = subject.PersonId is { } person ? await directory.FindUserByEmployee(person, ct) : null;
        r.SetContent(r.Payload, subject.DepartmentId, subject.DepartmentName, subject.PersonId, subject.EmploymentId,
            crypto.Protect(r.Id, "subject_name", subject.FullName), subject.PositionName, RequestForms.EffectiveDate(form));
        r.Submit(now, Kyiv.DueOn(now, type.SlaDays), subjectUser);
        if (form is TransferForm { NewSalary: not null } && await availability.PayReviewOn(ct)) r.RequirePayReview();
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Submitted, HrRequestStatuses.Draft, HrRequestStatuses.Submitted, s.Me, now, new { dueOn = r.DueOn }));
        await RequestRules.Concurrent(db, () => db.SaveChangesAsync(ct));

        // Друге збереження: процес. Збій Start не скасовує надсилання (hr-requests-sync повторить); паралельне скасування — не 500, а актуальна картка.
        if (!await workflow.StartProcess(r, type, ct))
        {
            db.ChangeTracker.Clear();
            (r, s) = await access.LoadOwn(command.Id, ct);
        }
        return await views.Card(r, s, ct);
    }
}

// ---- Копія ----

public sealed record CopyRequestCommand(Guid Id) : ICommand<HrRequestCardDto>;

/// <summary>Нова чернетка з тією ж формою (замість «повернення на доопрацювання» після відхилення). Файли й коментарі не копіюються.</summary>
internal sealed class CopyRequestHandler(HrAdminDbContext db, RequestAccess access, RequestCrypto crypto, RequestViews views, TimeProvider time)
    : ICommandHandler<CopyRequestCommand, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(CopyRequestCommand command, CancellationToken ct)
    {
        var (source, s) = await access.LoadOwn(command.Id, ct);
        if (source.IsDraft) throw new AppException("invalid_status", "Чернетку копіювати не потрібно: вона вже редагується.", 409);
        if (source.PurgedAt is not null) throw new AppException("request_purged", "Зміст запиту вже стерто за строком зберігання.", 409);
        var type = s.Types[source.TypeCode];
        var copy = HrRequest.NewDraft(type, s.Me, source.DepartmentId, source.DepartmentName, source.Id);
        var json = crypto.Unprotect(source.Id, "payload", source.Payload);
        var name = crypto.Unprotect(source.Id, "subject_name", source.SubjectName);
        copy.SetContent(crypto.Protect(copy.Id, "payload", json), source.DepartmentId, source.DepartmentName, source.SubjectPersonId, source.SubjectEmploymentId,
            crypto.Protect(copy.Id, "subject_name", name), source.PositionName, source.EffectiveDate);
        db.Requests.Add(copy);
        db.Events.Add(new HrRequestEvent(copy.Id, RequestEventKinds.Created, null, HrRequestStatuses.Draft, s.Me, time.GetUtcNow(), new { type = type.Code, copiedFrom = source.Id }));
        await db.SaveChangesAsync(ct);
        return await views.Card(copy, s, ct);
    }
}
