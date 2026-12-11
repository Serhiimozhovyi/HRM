using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Veterans.Application;

/// <summary>
/// Запити з наступною дією (хто, до коли). Права й область — за карткою запиту (чуже чи відсутнє — однаковий 404); перед даними пишеться рядок журналу
/// доступу картки. <c>Version</c> запиту росте лише з дією користувача; версія картки від дій над запитами не залежить.
/// </summary>
internal sealed class VeteranRequestService(
    VeteransDbContext db, VeteransAccess access, VeteranViews views, VeteranHistory history, VeteranCrypto crypto, IAccessLog accessLog, IAccessDirectory users, TimeProvider time)
{
    private const string EntityType = "veteran_case";

    private async Task<VeteranCase> FindCase(Guid caseId, CancellationToken ct)
    {
        var scope = await access.Write(ct);
        return await db.Cases.InScope(scope).FirstOrDefaultAsync(c => c.Id == caseId, ct) ?? throw VeteransAccess.CaseNotFound();
    }

    private async Task<(SupportRequest Request, VeteranCase Case)> FindRequest(Guid requestId, CancellationToken ct)
    {
        var scope = await access.Write(ct);
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct) ?? throw VeteransAccess.RequestNotFound();
        var c = await db.Cases.InScope(scope).FirstOrDefaultAsync(x => x.Id == r.CaseId, ct) ?? throw VeteransAccess.RequestNotFound();
        return (r, c);
    }

    private async Task<VeteranRequestDto> Dto(SupportRequest r, CancellationToken ct)
    {
        var users = await views.Users([r.NextActionAssigneeUserId], ct);
        return views.Request(r, Kyiv.Today(time), users);
    }

    /// <summary>Виконавець-користувач — лише з <c>veterans.case.write</c> в області картки; інакше 422 <c>veteran_assignee_invalid</c>.</summary>
    private async Task EnsureAssignee(Guid userId, VeteranCase c, CancellationToken ct)
    {
        var candidates = c.DepartmentId is { } d ? await users.FindUsersByPermission(VeteransPermissionCodes.CaseWrite, d, ct) : await users.FindUsersByPermissionInAllScope(VeteransPermissionCodes.CaseWrite, ct);
        if (candidates.All(u => u.UserId != userId))
            throw new AppException("veteran_assignee_invalid", "Виконавець не має прав на цю картку.", 422);
    }

    private static (string Text, string? Label, DateOnly Due) ValidateAction(string? text, Guid? assigneeUserId, string? assigneeLabel, DateOnly? dueOn)
    {
        var t = VeteranRules.Required(text, VeteranRules.ActionTextMax, "Наступна дія");
        var label = assigneeLabel?.Trim();
        if (label is { Length: > VeteranRules.LabelMax }) throw VeteranRules.Invalid($"Виконавець: не більше {VeteranRules.LabelMax} символів.");
        var hasLabel = !string.IsNullOrEmpty(label);
        if (assigneeUserId is null && !hasLabel)
            throw new AppException("veteran_assignee_invalid", "Вкажіть виконавця: користувача або роль.", 422);
        if (assigneeUserId is not null && hasLabel)
            throw new AppException("veteran_assignee_invalid", "Вкажіть або користувача, або роль, а не обидва значення.", 422);
        return (t, hasLabel ? label : null, dueOn ?? throw VeteranRules.Invalid("Вкажіть, до коли виконати дію."));
    }

    public async Task<(VeteranRequestDto Request, bool Created)> Create(Guid caseId, VeteranRequestCreateRequest body, string? key, CancellationToken ct)
    {
        var c = await FindCase(caseId, ct);
        await accessLog.Record(EntityType, c.Id, AccessActions.View, ct);
        if (key is not null && await db.Requests.FirstOrDefaultAsync(r => r.CaseId == caseId && r.CreatedWithKey == key, ct) is { } existing) return (await Dto(existing, ct), false);
        c.EnsureOpen();
        var topic = VeteranRules.OneOf(body.Topic, RequestTopics.All, "Тема");
        var title = VeteranRules.Required(body.Title, VeteranRules.TitleMax, "Назва запиту");
        var hasAction = !string.IsNullOrWhiteSpace(body.NextActionText);
        (string Text, string? Label, DateOnly Due) action = default;
        if (hasAction)
        {
            action = ValidateAction(body.NextActionText, body.AssigneeUserId, body.AssigneeLabel, body.DueOn);
            if (body.AssigneeUserId is { } u) await EnsureAssignee(u, c, ct);
        }

        var id = Guid.CreateVersion7();
        var r = SupportRequest.Create(id, caseId, topic, crypto.Title(id, title), Kyiv.Today(time), key);
        if (hasAction) r.SetNextAction(crypto.ActionText(id, action.Text), body.AssigneeUserId, crypto.ActionLabel(id, action.Label), action.Due);
        db.Requests.Add(r);
        var me = access.Me;
        history.Add(caseId, id, me, CaseEventKinds.RequestOpened, [VeteranHistory.Change("topic", null, topic)]);
        if (hasAction) history.Add(caseId, id, me, CaseEventKinds.NextActionSet, ActionChanges(r));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (key is not null && VeteranDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            return (await Dto(await db.Requests.FirstAsync(x => x.CaseId == caseId && x.CreatedWithKey == key, ct), ct), false);
        }
        return (await Dto(r, ct), true);
    }

    private static List<VeteranChangeDto> ActionChanges(SupportRequest r) =>
    [
        VeteranHistory.Change("assignee", null, r.NextActionAssigneeUserId?.ToString() ?? "role"), VeteranHistory.Change("dueOn", null, r.NextActionDueOn)
    ];

    public async Task<VeteranRequestDto> Update(Guid id, VeteranRequestUpdateRequest body, CancellationToken ct)
    {
        var (r, c) = await FindRequest(id, ct);
        await accessLog.Record(EntityType, c.Id, AccessActions.View, ct);
        r.EnsureVersion(body.Version);
        r.EnsureOpen();
        var topic = body.Topic is null ? r.Topic : VeteranRules.OneOf(body.Topic, RequestTopics.All, "Тема");
        var oldTitle = crypto.Title(r);
        var title = body.Title is null ? oldTitle : VeteranRules.Required(body.Title, VeteranRules.TitleMax, "Назва запиту");
        var changes = new List<VeteranChangeDto>();
        if (topic != r.Topic) changes.Add(VeteranHistory.Change("topic", r.Topic, topic));
        if (!string.Equals(title, oldTitle, StringComparison.Ordinal)) changes.Add(VeteranHistory.Changed("title"));
        if (changes.Count == 0) return await Dto(r, ct);
        r.Edit(topic, string.Equals(title, oldTitle, StringComparison.Ordinal) ? r.Title : crypto.Title(r.Id, title));
        r.Bump();
        history.Add(c.Id, r.Id, access.Me, CaseEventKinds.RequestUpdated, changes);
        await SaveVersioned(r, ct);
        return await Dto(r, ct);
    }

    public async Task<VeteranRequestDto> SetNextAction(Guid id, VeteranNextActionRequest body, CancellationToken ct)
    {
        var (r, c) = await FindRequest(id, ct);
        await accessLog.Record(EntityType, c.Id, AccessActions.View, ct);
        r.EnsureVersion(body.Version);
        r.EnsureOpen();
        var me = access.Me;
        if (string.IsNullOrWhiteSpace(body.Text))
        {
            if (r.ClearNextAction())
            {
                r.Bump();
                history.Add(c.Id, r.Id, me, CaseEventKinds.NextActionCleared);
                await SaveVersioned(r, ct);
            }
            return await Dto(r, ct);
        }
        var action = ValidateAction(body.Text, body.AssigneeUserId, body.AssigneeLabel, body.DueOn);
        if (body.AssigneeUserId is { } u) await EnsureAssignee(u, c, ct);
        var wasDue = r.NextActionDueOn;
        var wasAssignee = r.NextActionAssigneeUserId?.ToString() ?? (r.NextActionAssigneeLabel.Length > 0 ? "role" : null);
        r.SetNextAction(crypto.ActionText(r.Id, action.Text), body.AssigneeUserId, crypto.ActionLabel(r.Id, action.Label), action.Due);
        r.Bump();
        history.Add(c.Id, r.Id, me, CaseEventKinds.NextActionSet,
            [VeteranHistory.Change("assignee", wasAssignee, body.AssigneeUserId?.ToString() ?? "role"), VeteranHistory.Change("dueOn", wasDue, action.Due), VeteranHistory.Changed("text")]);
        await SaveVersioned(r, ct);
        return await Dto(r, ct);
    }

    public async Task<VeteranRequestDto> ChangeStatus(Guid id, VeteranRequestStatusRequest body, CancellationToken ct)
    {
        var (r, c) = await FindRequest(id, ct);
        await accessLog.Record(EntityType, c.Id, AccessActions.View, ct);
        r.EnsureVersion(body.Version);
        r.EnsureOpen();
        var to = VeteranRules.OneOf(body.Status, RequestStatuses.All, "Статус");
        var was = r.Status;
        var cleared = r.ChangeStatus(to, body.Outcome, Kyiv.Today(time));
        r.Bump();
        var me = access.Me;
        var changes = new List<VeteranChangeDto> { VeteranHistory.Change("status", was, to) };
        if (r.Outcome is not null) changes.Add(VeteranHistory.Change("outcome", null, r.Outcome));
        history.Add(c.Id, r.Id, me, CaseEventKinds.RequestStatusChanged, changes);
        if (cleared) history.Add(c.Id, r.Id, me, CaseEventKinds.NextActionCleared);
        await SaveVersioned(r, ct);
        return await Dto(r, ct);
    }

    private async Task SaveVersioned(SupportRequest r, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var current = await db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r.Id, ct) ?? throw VeteransAccess.RequestNotFound();
            throw new AppException("veteran_request_version_conflict", "Запит вже змінили: оновіть картку й повторіть дію.", 409,
                new Dictionary<string, object?> { ["version"] = current.Version, ["changedAt"] = current.UpdatedAt ?? current.CreatedAt });
        }
    }
}
