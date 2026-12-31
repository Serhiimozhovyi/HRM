using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Картка запиту: форма, файли, історія, коментари (за правилами видимості), процес і дії, доступні користувачу. Кожна видача картки запиту
/// <c>restricted</c> не ініціатору (перегляд і відповідь на будь-яку дію) пишеться в <c>audit.access_log</c> (SDR-0001).
/// </summary>
internal sealed class RequestViews(
    HrAdminDbContext db, RequestCrypto crypto, IAccessDirectory directory, IFileStore files, IProcessEngine engine, IEmployeeDirectory employees,
    IAccessLog accessLog, RequestAccess access, RequestAvailability availability, HrEventRequestLink hrEvents, HrEventAccess hrEventAccess, HrEventChecker checker, TimeProvider time)
{
    private static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

    public async Task<HrRequestCardDto> Card(HrRequest r, RequestScopes s, CancellationToken ct)
    {
        await access.RecordView(r, s, ct);

        var type = s.Types[r.TypeCode];
        var isInitiator = s.IsInitiator(r);
        var isHr = s.IsHr(r);
        var today = Kyiv.Today(time);

        var fileRows = await db.Files.AsNoTracking().Where(f => f.RequestId == r.Id).OrderBy(f => f.AddedAt).ToListAsync(ct);
        var described = (await files.Describe(fileRows.Select(f => f.FileId).ToList(), ct)).ToDictionary(f => f.Id);
        var events = await db.Events.AsNoTracking().Where(e => e.RequestId == r.Id).OrderBy(e => e.At).ThenBy(e => e.Kind == RequestEventKinds.Done).ThenBy(e => e.Id).ToListAsync(ct);
        var commentRows = isInitiator || isHr
            ? await db.Comments.AsNoTracking().Where(c => c.RequestId == r.Id && (isHr || !c.Internal)).OrderBy(c => c.CreatedAt).ThenBy(c => c.Id).ToListAsync(ct)
            : [];

        ProcessRunInfo? run = null;
        if (r.ProcessRunId is { } runId) run = (await engine.Get([runId], ct)).FirstOrDefault();

        var userIds = new List<Guid?> { r.InitiatorUserId, r.DecidedByUserId, r.PayReviewBy, r.HandlerUserId, run?.AssigneeUserId };
        userIds.AddRange(events.Select(e => e.ActorUserId));
        userIds.AddRange(commentRows.Select(c => (Guid?)c.AuthorUserId));
        var names = await Names(userIds, ct);
        string? Name(Guid? id) => id is { } v && names.TryGetValue(v, out var n) ? n : null;

        var engineName = run?.Engine ?? r.Engine;
        var engineChanged = run is not null && r.Engine is not null && run.Engine != r.Engine;
        var purged = r.PurgedAt is not null;
        var form = purged || string.IsNullOrEmpty(r.Payload) ? EmptyObject : JsonDocument.Parse(crypto.Unprotect(r.Id, "payload", r.Payload)).RootElement.Clone();
        form = await SalaryGate(r, form, isInitiator, ct);
        var personNames = await PersonNames(form, ct);

        // Запит веде кадрова подія: «Виконано» ставить подія, поки тогли ввімкнено.
        var byHrEvent = r.Handover == RequestHandovers.HrEvent && await availability.HrEventsOn(ct);
        var hrEvent = r.Handover == RequestHandovers.HrEvent ? await hrEvents.ForRequest(r.Id, ct) : null;
        var actions = new HrRequestActionsDto(
            CanEdit: isInitiator && r.IsDraft, CanSubmit: isInitiator && r.IsDraft, CanDelete: isInitiator && r.IsDraft,
            CanCancel: (isInitiator && r.Status is HrRequestStatuses.Submitted or HrRequestStatuses.InApproval) || (r.Status == HrRequestStatuses.Approved && !isInitiator && s.CanHandle(r) && !s.IsSubject(r)),
            CanClaim: isHr && r.HandlerUserId != s.Me
                && ((r.Status == HrRequestStatuses.InApproval && (s.CanDecide(r) || s.CanHandle(r))) || (r.Status == HrRequestStatuses.Approved && s.CanHandle(r) && r.Handover != RequestHandovers.HrEvent)),
            CanDecide: isHr && r.Status == HrRequestStatuses.InApproval && engineName == ProcessEngines.Manual && s.CanDecide(r)
                && (run?.AssigneeUserId is null || run.AssigneeUserId == s.Me),
            CanDone: isHr && r.Status == HrRequestStatuses.Approved && s.CanHandle(r) && !byHrEvent,
            CanComment: r.IsOpen && ((isInitiator && r.Awaiting == RequestAwaiting.Initiator) || isHr), CanCommentInternal: r.IsOpen && isHr,
            CanCopy: isInitiator && !r.IsDraft,
            CanAttach: (isInitiator && (r.IsDraft || (r.IsOpen && r.Awaiting == RequestAwaiting.Initiator))) || (isHr && r.Status == HrRequestStatuses.Approved && s.CanHandle(r)));

        return new HrRequestCardDto(
            r.Id, HrRequestNumber.Format(r.Number), r.TypeCode, type.Name, type.Category, type.Visibility, type.Fulfilment, r.Status, r.Awaiting, r.FormVersion,
            r.InitiatorUserId, Name(r.InitiatorUserId), r.DepartmentId, r.DepartmentName, r.SubjectPersonId, r.SubjectEmploymentId,
            purged ? null : crypto.Unprotect(r.Id, "subject_name", r.SubjectName) is { Length: > 0 } subject ? subject : null, r.PositionName, r.EffectiveDate, form,
            personNames, r.SubmittedAt, r.DueOn, r.IsOpen && r.DueOn is { } due && due < today, r.Outcome, r.DecidedByUserId, Name(r.DecidedByUserId), r.DecidedAt,
            Text(r, "decision_comment", r.DecisionComment), r.DoneAt, Text(r, "done_note", r.DoneNote), r.CancelledAt, Text(r, "cancel_reason", r.CancelReason),
            r.HandlerUserId, Name(r.HandlerUserId), r.CopiedFromId, purged, Version(r),
            new HrRequestProcessDto(r.ProcessRunId, engineName, run?.Status, run?.AssigneeUserId, Name(run?.AssigneeUserId), run?.ClaimedAt, engineChanged),
            fileRows.Select(f => described.TryGetValue(f.FileId, out var d)
                ? new HrRequestFileDto(f.FileId, d.Name, d.Size, f.Kind, f.AddedAt) : new HrRequestFileDto(f.FileId, "—", 0, f.Kind, f.AddedAt)).ToList(),
            events.Select(e => new HrRequestEventDto(e.Id, e.Kind, e.FromStatus, e.ToStatus, e.ActorUserId, Name(e.ActorUserId), e.At,
                JsonDocument.Parse(e.DataJson).RootElement.Clone())).ToList(),
            commentRows.Select(c => new HrRequestCommentDto(c.Id, c.AuthorUserId, Name(c.AuthorUserId), c.Kind, c.Internal, crypto.UnprotectComment(c.Id, c.Body), c.CreatedAt)).ToList(),
            actions, hrEvent,
            r.PayReview is { } state && engineName != ProcessEngines.Bpms && await availability.PayReviewOn(ct)
                ? new HrRequestPayReviewDto(state, Name(r.PayReviewBy), r.PayReviewAt, isHr ? Text(r, "pay_review_comment", r.PayReviewComment) : null,
                    isHr && r.Status == HrRequestStatuses.InApproval && s.PayReview.Allows(r.DepartmentId))
                : null)
        {
            Warnings = await Warnings(r, isHr && !purged, today, ct)
        };
    }

    /// <summary>Чи є куди переводити: лише HR, лише до рішення. Після погодження те саме показує кадрова подія.</summary>
    private async Task<IReadOnlyList<string>> Warnings(HrRequest r, bool visible, DateOnly today, CancellationToken ct)
    {
        if (!visible || r.TypeCode != HrRequestTypes.Transfer || r.Status is not (HrRequestStatuses.Submitted or HrRequestStatuses.InApproval) || string.IsNullOrEmpty(r.Payload)
            || RequestForms.Parse(r.TypeCode, crypto.Unprotect(r.Id, "payload", r.Payload)) is not TransferForm t) return [];
        var codes = await checker.Evaluate(HrEventKinds.Transfer, true, null, t.TargetDepartmentId, t.TargetPositionId, null, t.EffectiveDate ?? r.EffectiveDate ?? today, today, ct);
        return codes.Where(c => c is HrEventCheckCodes.StaffingUnitOccupied or HrEventCheckCodes.PositionNotInDepartment).ToList();
    }

    /// <summary>
    /// Грошові поля форми — новий оклад (<c>newSalary</c>) і сума/відсоток доплати (<c>amount</c>, <c>percent</c>) — бачить ініціатор або власник
    /// <c>hradmin.hr-event.pay</c>, область якого містить підрозділ запиту (як у пакетах для 1С); кожен такий показ не ініціатору пишеться в журнал доступу.
    /// Іншим поля прибираються з JSON повністю (Q-210, проміжне рішення; доплату закрито так само — аудит вимог 09 §3).
    /// </summary>
    private async Task<JsonElement> SalaryGate(HrRequest r, JsonElement form, bool isInitiator, CancellationToken ct)
    {
        if (isInitiator || form.ValueKind != JsonValueKind.Object || !SalaryFields.Any(f => form.TryGetProperty(f, out _))) return form;
        if ((await hrEventAccess.PayScope(ct)).Allows(r.DepartmentId))
        {
            await accessLog.RecordMany("hr_request", [r.Id], AccessActions.View, "salary", ct);
            return form;
        }
        var copy = new Dictionary<string, JsonElement>();
        foreach (var p in form.EnumerateObject())
            if (!SalaryFields.Contains(p.Name)) copy[p.Name] = p.Value;
        return JsonSerializer.SerializeToElement(copy);
    }

    /// <summary>Поля форми з грошима працівника: оклад переведення/зміни окладу й сума або відсоток доплати.</summary>
    private static readonly string[] SalaryFields = ["newSalary", "amount", "percent"];

    /// <summary>Імена працівників, обраних у полях форми (наставник): лише для показу в картці, не зберігаються й не логуються.</summary>
    private async Task<IReadOnlyDictionary<string, string>> PersonNames(JsonElement form, CancellationToken ct)
    {
        var result = new Dictionary<string, string>();
        foreach (var field in RequestForms.PersonFields)
            if (form.ValueKind == JsonValueKind.Object && form.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var person)
                && await employees.GetCard(person, ct) is { } card)
                result[field] = card.FullName;
        return result;
    }

    private string? Text(HrRequest r, string field, string cipher) =>
        r.PurgedAt is not null || string.IsNullOrEmpty(cipher) ? null : crypto.Unprotect(r.Id, field, cipher);

    private uint Version(HrRequest r) => db.Entry(r).Property<uint>("xmin").CurrentValue;

    public async Task<Dictionary<Guid, string>> Names(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return distinct.Count == 0 ? [] : (await directory.GetUsers(distinct, ct)).ToDictionary(u => u.UserId, u => u.Name);
    }
}

// ---- Види ----

public sealed record GetRequestTypesQuery : IQuery<HrRequestTypesDto>;

internal sealed class GetRequestTypesHandler(HrAdminDbContext db, RequestAvailability availability) : IQueryHandler<GetRequestTypesQuery, HrRequestTypesDto>
{
    public async Task<HrRequestTypesDto> Handle(GetRequestTypesQuery query, CancellationToken ct)
    {
        var types = await db.Types.AsNoTracking().Where(t => t.Active).OrderBy(t => t.SortOrder).ToListAsync(ct);
        var result = new List<HrRequestTypeDto>();
        foreach (var t in types)
            if (await availability.IsAvailable(t, ct))
                result.Add(new HrRequestTypeDto(t.Code, t.Name, t.Description, t.Category, t.Visibility, t.Subject, t.Fulfilment, t.SlaDays, t.FormVersion));
        // Вакансія й наставник новачку вже є в Recruiting та Onboarding: плитки-посилання, а не види запитів.
        return new HrRequestTypesDto(result,
        [
            new HrRequestLinkDto("new-requisition", "Нова вакансія (заявка на підбір)", "/recruiting/requisitions"),
            new HrRequestLinkDto("newcomer-mentor", "Наставник новачку", "/onboarding")
        ]);
    }
}

// ---- Працівники області ----

public sealed record GetRequestPeopleQuery(string? Search, string? Cursor) : IQuery<HrRequestPeopleDto>;

/// <summary>Працівники області <c>hradmin.request.create</c> без окладу. Курсор Org містить ПІБ: клієнту він віддається лише захищеним (Data Protection).</summary>
internal sealed class GetRequestPeopleHandler(
    RequestAccess access, IOrgOverview overview, IEmployeeDirectory employees, IServiceProvider services, ICurrentUser user, TimeProvider time)
    : IQueryHandler<GetRequestPeopleQuery, HrRequestPeopleDto>
{
    private const int PageSize = 20;
    private const string CursorPurpose = "hr-requests.people-cursor";

    public async Task<HrRequestPeopleDto> Handle(GetRequestPeopleQuery query, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        IReadOnlyCollection<Guid> departments = s.Create.Unrestricted
            ? (await overview.GetDepartmentTree(null, ct)).Select(d => d.Id).ToList()
            : s.Create.DepartmentIds.ToList();
        if (departments.Count == 0) return new HrRequestPeopleDto([], null);
        var orgCursor = string.IsNullOrEmpty(query.Cursor) ? null : Unprotect(query.Cursor);
        var page = await overview.ListEmployees(departments, Kyiv.Today(time), query.Search, orgCursor, PageSize, ct);
        var items = new List<HrRequestPersonDto>();
        foreach (var e in page.Items)
        {
            var employment = (await employees.GetEmployments(e.PersonId, ct)).Where(x => x.DepartmentId == e.DepartmentId && x.EndDate is null)
                .OrderByDescending(x => x.StartDate).FirstOrDefault();
            items.Add(new HrRequestPersonDto(e.PersonId, employment?.EmploymentId, e.FullName, e.DepartmentId, e.DepartmentName, e.PositionName));
        }
        return new HrRequestPeopleDto(items, page.NextCursor is { } next ? Protector().Protect(next, TimeSpan.FromHours(1)) : null);
    }

    private ITimeLimitedDataProtector Protector() =>
        services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(CursorPurpose, (user.UserId ?? Guid.Empty).ToString("N")).ToTimeLimitedDataProtector();

    private string Unprotect(string cursor)
    {
        try { return Protector().Unprotect(cursor); }
        catch (System.Security.Cryptography.CryptographicException) { throw new AppException("invalid_cursor", "Некоректний курсор.", 400); }
    }
}

// ---- Список ----

public sealed record ListRequestsQuery(string? View, string? Status, string? Type, Guid? DepartmentId, string? Awaiting, string? Cursor, int Limit)
    : IQuery<HrRequestListDto>;

internal sealed class ListRequestsHandler(HrAdminDbContext db, RequestAccess access, RequestViews views, RequestCrypto crypto, TimeProvider time)
    : IQueryHandler<ListRequestsQuery, HrRequestListDto>
{
    public async Task<HrRequestListDto> Handle(ListRequestsQuery query, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var limit = Math.Clamp(query.Limit, 1, 100);
        var me = s.Me;
        IQueryable<HrRequest> q = query.View switch
        {
            "mine" => db.Requests.Where(r => r.InitiatorUserId == me),
            "queue" => access.Queue(s),
            "all" or null or "" => access.Visible(s),
            _ => throw new AppException("invalid_view", "Вигляд має бути mine, queue або all.", 400)
        };
        q = q.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.Status)) q = q.Where(r => r.Status == query.Status);
        if (!string.IsNullOrWhiteSpace(query.Type)) q = q.Where(r => r.TypeCode == query.Type);
        if (query.DepartmentId is { } department) q = q.Where(r => r.DepartmentId == department);
        if (!string.IsNullOrWhiteSpace(query.Awaiting)) q = q.Where(r => r.Awaiting == query.Awaiting);
        if (query.Cursor is not null && long.TryParse(query.Cursor, out var after)) q = q.Where(r => r.Number < after);

        var rows = await q.OrderByDescending(r => r.Number).Take(limit + 1).ToListAsync(ct);
        var page = rows.Take(limit).ToList();
        var names = await views.Names(page.Select(r => (Guid?)r.InitiatorUserId), ct);
        var today = Kyiv.Today(time);
        var items = page.Select(r => new HrRequestListItemDto(
            r.Id, HrRequestNumber.Format(r.Number), r.TypeCode, s.Types[r.TypeCode].Name, r.Status, r.Awaiting, r.DepartmentId, r.DepartmentName,
            r.PurgedAt is null && crypto.Unprotect(r.Id, "subject_name", r.SubjectName) is { Length: > 0 } subject ? subject : null, r.PositionName,
            r.InitiatorUserId, names.GetValueOrDefault(r.InitiatorUserId), r.SubmittedAt, r.DueOn, r.IsOpen && r.DueOn is { } due && due < today, r.Engine,
            r.HandlerUserId, r.InitiatorUserId == me, r.CreatedAt)).ToList();
        return new HrRequestListDto(items, rows.Count > limit ? page[^1].Number.ToString() : null);
    }
}

// ---- Картка ----

public sealed record GetRequestQuery(Guid Id) : IQuery<HrRequestCardDto>;

internal sealed class GetRequestHandler(RequestAccess access, RequestViews views) : IQueryHandler<GetRequestQuery, HrRequestCardDto>
{
    public async Task<HrRequestCardDto> Handle(GetRequestQuery query, CancellationToken ct)
    {
        var (r, s) = await access.Load(query.Id, ct);
        // Журнал доступу пише сама картка (RequestViews.Card).
        return await views.Card(r, s, ct);
    }
}
