using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Veterans.Application;

/// <summary>Збирання DTO: розшифрування вільного тексту, імена користувачів і підрозділів. Викликається лише після перевірки прав і запису в журнал доступу.</summary>
internal sealed class VeteranViews(VeteransDbContext db, VeteranCrypto crypto, IAccessDirectory access, IEmploymentFacts facts, TimeProvider time)
{
    public const string UnknownUser = "Користувача не знайдено";

    public async Task<Dictionary<Guid, VeteranUserRefDto>> Users(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        if (distinct.Count == 0) return [];
        return (await access.GetUsers(distinct, ct)).ToDictionary(u => u.UserId, u => new VeteranUserRefDto(u.UserId, u.Name));
    }

    public static VeteranUserRefDto User(IReadOnlyDictionary<Guid, VeteranUserRefDto> users, Guid id) =>
        users.TryGetValue(id, out var u) ? u : new VeteranUserRefDto(id, UnknownUser);

    public async Task<IReadOnlyDictionary<Guid, string>> DepartmentNames(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var distinct = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return distinct.Count == 0 ? new Dictionary<Guid, string>() : await facts.GetDepartmentNames(distinct, ct);
    }

    public VeteranNextActionDto? Action(SupportRequest r, DateOnly today, IReadOnlyDictionary<Guid, VeteranUserRefDto> users, bool withRequest = false)
    {
        if (!r.HasNextAction) return null;
        var label = crypto.ActionLabel(r);
        return new VeteranNextActionDto(crypto.ActionText(r), r.NextActionAssigneeUserId is { } u ? User(users, u) : null, label.Length == 0 ? null : label,
            r.NextActionDueOn!.Value, r.IsOpen && r.NextActionDueOn!.Value < today, withRequest ? r.Id : null, withRequest ? r.Number : null);
    }

    public VeteranRequestDto Request(SupportRequest r, DateOnly today, IReadOnlyDictionary<Guid, VeteranUserRefDto> users)
    {
        var action = Action(r, today, users);
        return new VeteranRequestDto(r.Id, r.Number, r.Topic, crypto.Title(r), r.Status, r.OpenedOn, r.ClosedOn, r.Outcome, action, r.IsOpen && action is null,
            action?.IsOverdue ?? false, r.Version);
    }

    /// <summary>Рядки списку: лічильники відкритих запитів і прострочених дій та найближча дія (розшифровується лише вона).</summary>
    public async Task<IReadOnlyList<VeteranCaseRowDto>> Rows(IReadOnlyList<VeteranCase> cases, CancellationToken ct)
    {
        if (cases.Count == 0) return [];
        var today = Kyiv.Today(time);
        var ids = cases.Select(c => c.Id).ToList();
        var open = await db.Requests.AsNoTracking().Where(r => ids.Contains(r.CaseId) && RequestStatuses.Open.Contains(r.Status)).ToListAsync(ct);
        var byCase = open.GroupBy(r => r.CaseId).ToDictionary(g => g.Key, g => g.ToList());
        var nearest = byCase.ToDictionary(g => g.Key, g => g.Value.Where(r => r.HasNextAction).OrderBy(r => r.NextActionDueOn).ThenBy(r => r.Number).FirstOrDefault());
        var users = await Users(cases.Select<VeteranCase, Guid?>(c => c.CoordinatorUserId).Concat(nearest.Values.Where(r => r is not null).Select(r => r!.NextActionAssigneeUserId)), ct);
        var departments = await DepartmentNames(cases.Select(c => c.DepartmentId), ct);
        return cases.Select(c =>
        {
            var requests = byCase.GetValueOrDefault(c.Id) ?? [];
            var near = nearest.GetValueOrDefault(c.Id);
            return Row(c, requests.Count, requests.Count(r => r.HasNextAction && r.NextActionDueOn!.Value < today), near is null ? null : Action(near, today, users, withRequest: true),
                users, departments);
        }).ToList();
    }

    private static VeteranCaseRowDto Row(VeteranCase c, int openRequests, int overdue, VeteranNextActionDto? action, IReadOnlyDictionary<Guid, VeteranUserRefDto> users,
        IReadOnlyDictionary<Guid, string> departments) =>
        new(c.Id, c.Code, c.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null, c.Category, c.Stage, c.OpenedOn, c.NextMeetingOn, openRequests, overdue, action,
            User(users, c.CoordinatorUserId), c.EmploymentEndedOn is not null, c.Version);

    /// <summary>Повна картка з запитами (відкриті першими, за строком наступної дії).</summary>
    public async Task<VeteranCaseDto> Card(VeteranCase c, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var requests = await db.Requests.AsNoTracking().Where(r => r.CaseId == c.Id).ToListAsync(ct);
        var users = await Users(requests.Select(r => r.NextActionAssigneeUserId).Append(c.CoordinatorUserId), ct);
        var departments = await DepartmentNames([c.DepartmentId], ct);
        var ordered = requests.Where(r => r.IsOpen).OrderBy(r => r.NextActionDueOn is null).ThenBy(r => r.NextActionDueOn).ThenBy(r => r.Number)
            .Concat(requests.Where(r => !r.IsOpen).OrderByDescending(r => r.ClosedOn).ThenByDescending(r => r.Number)).ToList();
        var open = requests.Where(r => r.IsOpen).ToList();
        var nearest = open.Where(r => r.HasNextAction).OrderBy(r => r.NextActionDueOn).ThenBy(r => r.Number).FirstOrDefault();
        var row = Row(c, open.Count, open.Count(r => r.HasNextAction && r.NextActionDueOn!.Value < today), nearest is null ? null : Action(nearest, today, users, withRequest: true), users, departments);
        return new VeteranCaseDto(row.Id, row.Code, row.DepartmentName, row.Category, row.Stage, row.OpenedOn, row.NextMeetingOn, row.OpenRequests, row.OverdueActions,
            row.NextAction, row.Coordinator, row.EmploymentEnded, row.Version, c.ClosedOn, c.CloseReason, c.PreferredContact, c.ConsentGivenOn, c.SubscribePosts,
            c.DeliveryEmail.Length > 0, c.Source, ordered.Select(r => Request(r, today, users)).ToList());
    }
}
