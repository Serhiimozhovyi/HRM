using System.Text.Json;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Налаштування HR Admin (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class HrAdminSettings
{
    public const string BackdateDays = "hr-requests.backdate-days";
    public const int DefaultBackdateDays = 30;
    public const string FulfilDays = "hr-requests.fulfil-days";
    public const int DefaultFulfilDays = 5;
    public const string DraftRetentionDays = "hr-requests.draft-retention-days";
    public const int DefaultDraftRetentionDays = 30;
    public const string RetentionDays = "hr-requests.retention-days";
    public const int DefaultRetentionDays = 1095;
    public const string MaxFiles = "hr-requests.max-files";
    public const int DefaultMaxFiles = 10;
}

public static class HrAdminFileOwner
{
    public const string Module = "HrAdmin";
    public const string Request = "hr_request";
}

/// <summary>Календарні дні за Києвом (строки SLA, «сьогодні» для валідації форм).</summary>
public static class Kyiv
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);

    public static DateOnly DateOf(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, Zone).DateTime);

    /// <summary>Строк виконання за SLA: календарна дата подання за Києвом + <paramref name="slaDays"/>.</summary>
    public static DateOnly DueOn(DateTimeOffset submittedAt, int slaDays) => DateOf(submittedAt).AddDays(slaDays);

    /// <summary>Початок київської доби в UTC.</summary>
    public static DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
    }
}

/// <summary>
/// Шифрування полів запиту (SDR-0001): <c>hradmin.hr_request:{id}:{поле}</c>. Шифр, перенесений в інший запис чи поле, не розшифровується.
/// </summary>
internal sealed class RequestCrypto(IFieldProtector protector)
{
    public static string RequestContext(Guid id, string field) => $"hradmin.hr_request:{id}:{field}";
    public static string CommentContext(Guid id) => $"hradmin.hr_request_comment:{id}:body";

    public string Protect(Guid requestId, string field, string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : protector.Protect(text.Trim(), RequestContext(requestId, field));

    public string Unprotect(Guid requestId, string field, string cipher) =>
        string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, RequestContext(requestId, field));

    public string ProtectComment(Guid commentId, string text) => protector.Protect(text.Trim(), CommentContext(commentId));

    public string UnprotectComment(Guid commentId, string cipher) => string.IsNullOrEmpty(cipher) ? "" : protector.Unprotect(cipher, CommentContext(commentId));
}

/// <summary>Області користувача за дозволами запитів (рахуються один раз на запит API).</summary>
internal sealed record RequestScopes(
    Guid Me, Guid? Employee, IReadOnlyDictionary<string, RequestType> Types,
    DepartmentScope Create, DepartmentScope Read, DepartmentScope Handle, DepartmentScope Decide, DepartmentScope DecidePay, DepartmentScope DecideDevelopment,
    DepartmentScope PayReview)
{
    public DepartmentScope DecideScope(string permission) => permission switch
    {
        HrAdminPermissionCodes.RequestDecide => Decide,
        HrAdminPermissionCodes.RequestDecidePay => DecidePay,
        HrAdminPermissionCodes.RequestDecideDevelopment => DecideDevelopment,
        _ => DepartmentScope.None
    };

    public bool CanDecide(HrRequest r) =>
        Types.TryGetValue(r.TypeCode, out var type) && DecideScope(type.DecidePermission).Allows(r.DepartmentId);

    public bool CanHandle(HrRequest r) => Handle.Allows(r.DepartmentId);

    public bool IsInitiator(HrRequest r) => r.InitiatorUserId == Me;

    /// <summary>Виконує чи вирішує запит (бачить внутрішні нотатки): не ініціатор, не суб'єкт.</summary>
    public bool IsHr(HrRequest r) => !IsInitiator(r) && !IsSubject(r) && (CanDecide(r) || CanHandle(r));

    public bool IsSubject(HrRequest r) => r.SubjectUserId == Me || (Employee is { } e && r.SubjectPersonId == e);

    public bool IsRestricted(HrRequest r) => Types.TryGetValue(r.TypeCode, out var t) && t.IsRestricted;

    public string[] TypesOf(string permission) => Types.Values.Where(t => t.DecidePermission == permission).Select(t => t.Code).ToArray();
}

/// <summary>
/// Видимість запитів (TDD, «Видимість»): ініціатор — свої; <c>hradmin.request.read</c> — види <c>scope</c> області; той, хто вирішує чи виконує, —
/// усі види своєї області; суб'єкт запиту (<c>EmployeeId</c> чи обліковий запис) не бачить запит про себе, крім власних. Чужий запит — 404.
/// Чернетки бачить лише ініціатор. Фільтрація в SQL.
/// </summary>
internal sealed class RequestAccess(HrAdminDbContext db, IDataScope scope, ICurrentUser user, IAccessLog accessLog)
{
    private Task<RequestScopes>? _scopes;

    public static NotFoundException NotFound() => new("request_not_found", "Запит не знайдено.");

    public Guid Me => user.UserId ?? throw new ForbiddenException();

    public Task<RequestScopes> Scopes(CancellationToken ct) => _scopes ??= Load(ct);

    private async Task<RequestScopes> Load(CancellationToken ct)
    {
        var me = Me;
        var types = await db.Types.AsNoTracking().ToDictionaryAsync(t => t.Code, ct);
        async Task<DepartmentScope> Of(string permission) => user.Has(permission) ? await scope.DepartmentIds(permission, ct) : DepartmentScope.None;
        return new RequestScopes(me, user.EmployeeId, types,
            await Of(HrAdminPermissionCodes.RequestCreate), await Of(HrAdminPermissionCodes.RequestRead), await Of(HrAdminPermissionCodes.RequestHandle),
            await Of(HrAdminPermissionCodes.RequestDecide), await Of(HrAdminPermissionCodes.RequestDecidePay), await Of(HrAdminPermissionCodes.RequestDecideDevelopment),
            // Крок C&B: дозволу лише на нього немає, тож беремо найвужчий наявний дозвіл C&B щодо окладів (Q-363).
            await Of(HrControlPermissionCodes.DataCheckPay));
    }

    /// <summary>Показ обмеженого запиту (номер, статус, картка) не ініціатору пишеться в <c>audit.access_log</c> (SDR-0001).</summary>
    public async Task RecordView(HrRequest r, RequestScopes s, CancellationToken ct)
    {
        if (s.IsRestricted(r) && !s.IsInitiator(r)) await accessLog.Record("hr_request", r.Id, AccessActions.View, ct);
    }

    /// <summary>Запити, які користувач бачить (без чужих чернеток).</summary>
    public IQueryable<HrRequest> Visible(RequestScopes s) => Filter(s, includeOwn: true, includeRead: true);

    /// <summary>Черга: запити, які користувач може вирішити чи виконати (не власні, не про себе).</summary>
    public IQueryable<HrRequest> Queue(RequestScopes s) =>
        Filter(s, includeOwn: false, includeRead: false).Where(r => r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved);

    private IQueryable<HrRequest> Filter(RequestScopes s, bool includeOwn, bool includeRead)
    {
        var me = s.Me;
        Guid? employee = s.Employee;
        var scopeTypes = s.Types.Values.Where(t => !t.IsRestricted).Select(t => t.Code).ToArray();
        var readAll = includeRead && s.Read.Unrestricted;
        var readIds = includeRead ? s.Read.DepartmentIds.ToList() : [];
        var handleAll = s.Handle.Unrestricted;
        var handleIds = s.Handle.DepartmentIds.ToList();
        var decideAll = s.Decide.Unrestricted;
        var decideIds = s.Decide.DepartmentIds.ToList();
        var decideTypes = s.TypesOf(HrAdminPermissionCodes.RequestDecide);
        var payAll = s.DecidePay.Unrestricted;
        var payIds = s.DecidePay.DepartmentIds.ToList();
        var payTypes = s.TypesOf(HrAdminPermissionCodes.RequestDecidePay);
        var developmentAll = s.DecideDevelopment.Unrestricted;
        var developmentIds = s.DecideDevelopment.DepartmentIds.ToList();
        var developmentTypes = s.TypesOf(HrAdminPermissionCodes.RequestDecideDevelopment);

        return db.Requests.Where(r =>
            (includeOwn && r.InitiatorUserId == me)
            || (r.Status != HrRequestStatuses.Draft && r.InitiatorUserId != me
                && r.SubjectUserId != me && !(employee != null && r.SubjectPersonId == employee)
                && (((readAll || readIds.Contains(r.DepartmentId)) && scopeTypes.Contains(r.TypeCode))
                    || handleAll || handleIds.Contains(r.DepartmentId)
                    || ((decideAll || decideIds.Contains(r.DepartmentId)) && decideTypes.Contains(r.TypeCode))
                    || ((payAll || payIds.Contains(r.DepartmentId)) && payTypes.Contains(r.TypeCode))
                    || ((developmentAll || developmentIds.Contains(r.DepartmentId)) && developmentTypes.Contains(r.TypeCode)))));
    }

    /// <summary>Запит, який бачить користувач; інакше 404 (чужий не відрізняється від неіснуючого).</summary>
    public async Task<(HrRequest Request, RequestScopes Scopes)> Load(Guid id, CancellationToken ct)
    {
        var s = await Scopes(ct);
        var r = await Visible(s).FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw NotFound();
        return (r, s);
    }

    /// <summary>Запит ініціатора (редагування, надсилання, копія); не ініціатору — 404.</summary>
    public async Task<(HrRequest Request, RequestScopes Scopes)> LoadOwn(Guid id, CancellationToken ct)
    {
        var s = await Scopes(ct);
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == id && x.InitiatorUserId == s.Me, ct) ?? throw NotFound();
        return (r, s);
    }
}

public sealed record HrRequestCreateBody(string? Type, Guid? SubjectEmploymentId, Guid? DepartmentId, JsonElement Form);
public sealed record HrRequestUpdateBody(uint Version, Guid? SubjectEmploymentId, Guid? DepartmentId, JsonElement Form);
public sealed record HrRequestDecisionBody(bool Approve, string? Comment);
public sealed record HrRequestPayReviewBody(bool Confirm, string? Comment);
public sealed record HrRequestDoneBody(string? Note, IReadOnlyList<Guid>? FileIds);
public sealed record HrRequestCancelBody(string? Reason);
public sealed record HrRequestCommentBody(string? Kind, string? Body, bool Internal);

public sealed record HrRequestTypeDto(
    string Code, string Name, string Description, string Category, string Visibility, string Subject, string Fulfilment, int SlaDays, int FormVersion);

public sealed record HrRequestLinkDto(string Code, string Title, string Route);
public sealed record HrRequestTypesDto(IReadOnlyList<HrRequestTypeDto> Types, IReadOnlyList<HrRequestLinkDto> Links);

public sealed record HrRequestPersonDto(Guid PersonId, Guid? EmploymentId, string FullName, Guid DepartmentId, string DepartmentName, string PositionName);
public sealed record HrRequestPeopleDto(IReadOnlyList<HrRequestPersonDto> Items, string? NextCursor);

public sealed record HrRequestListItemDto(
    Guid Id, string Number, string TypeCode, string TypeName, string Status, string Awaiting, Guid DepartmentId, string DepartmentName, string? SubjectName,
    string PositionName, Guid InitiatorUserId, string? InitiatorName, DateTimeOffset? SubmittedAt, DateOnly? DueOn, bool Overdue, string? Engine,
    Guid? HandlerUserId, bool Mine, DateTimeOffset CreatedAt);

public sealed record HrRequestListDto(IReadOnlyList<HrRequestListItemDto> Items, string? NextCursor);

public sealed record HrRequestFileDto(Guid FileId, string Name, long Size, string Kind, DateTimeOffset AddedAt);
public sealed record HrRequestEventDto(Guid Id, string Kind, string? FromStatus, string? ToStatus, Guid? ActorUserId, string? ActorName, DateTimeOffset At, JsonElement Data);
public sealed record HrRequestCommentDto(Guid Id, Guid AuthorUserId, string? AuthorName, string Kind, bool Internal, string Body, DateTimeOffset CreatedAt);

public sealed record HrRequestProcessDto(
    Guid? RunId, string? Engine, string? Status, Guid? AssigneeUserId, string? AssigneeName, DateTimeOffset? ClaimedAt, bool EngineChanged);

/// <summary>Крок C&amp;B щодо нового окладу: <c>pending</c>, <c>confirmed</c>, <c>declined</c>. Коментар бачить лише HR (ініціатору — null).</summary>
public sealed record HrRequestPayReviewDto(string State, string? ByName, DateTimeOffset? At, string? Comment, bool CanReview);

public sealed record HrRequestActionsDto(
    bool CanEdit, bool CanSubmit, bool CanDelete, bool CanCancel, bool CanClaim, bool CanDecide, bool CanDone, bool CanComment, bool CanCommentInternal,
    bool CanCopy, bool CanAttach);

public sealed record HrRequestCardDto(
    Guid Id, string Number, string TypeCode, string TypeName, string Category, string Visibility, string Fulfilment, string Status, string Awaiting,
    int FormVersion, Guid InitiatorUserId, string? InitiatorName, Guid DepartmentId, string DepartmentName, Guid? SubjectPersonId, Guid? SubjectEmploymentId,
    string? SubjectName, string PositionName, DateOnly? EffectiveDate, JsonElement Form, IReadOnlyDictionary<string, string> PersonNames, DateTimeOffset? SubmittedAt, DateOnly? DueOn, bool Overdue, string? Outcome,
    Guid? DecidedByUserId, string? DecidedByName, DateTimeOffset? DecidedAt, string? DecisionComment, DateTimeOffset? DoneAt, string? DoneNote,
    DateTimeOffset? CancelledAt, string? CancelReason, Guid? HandlerUserId, string? HandlerName, Guid? CopiedFromId, bool Purged, uint Version,
    HrRequestProcessDto Process, IReadOnlyList<HrRequestFileDto> Files, IReadOnlyList<HrRequestEventDto> History, IReadOnlyList<HrRequestCommentDto> Comments,
    HrRequestActionsDto Actions, HrRequestHrEventDto? HrEvent, HrRequestPayReviewDto? PayReview)
{
    /// <summary>
    /// Попередження для того, хто вирішує (переведення до рішення): <c>staffing_unit_occupied</c> — вільної ставки на цільовій посаді немає,
    /// <c>position_not_in_department</c> — посади немає в штатному розкладі підрозділу. Рішення не блокують.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Кадрова подія, у яку передано погоджений запит: номер, статус і активний крок з назвою (<c>HrEventCatalog.StepName</c>). Без кроків, строків,
/// реквізитів наказу, приміток і сум (F-704).
/// </summary>
public sealed record HrRequestHrEventDto(Guid Id, string Number, string Status, string? CurrentStep, string? CurrentStepName);
