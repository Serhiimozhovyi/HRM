using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

public static class HrAdminActionKinds
{
    /// <summary>Погоджений запит, який треба виконати (кадровику, що взяв його чи має область).</summary>
    public const string Fulfil = "hr-requests.fulfil";

    /// <summary>Ініціатор відповів на питання: очікує виконавця.</summary>
    public const string Reply = "hr-requests.reply";

    /// <summary>HR поставив питання: очікує відповіді ініціатора.</summary>
    public const string Clarification = "hr-requests.clarification";

    /// <summary>Запит на погодженні без жодного кандидата, що може його вирішити: потрібне призначення (HR-адміністратору).</summary>
    public const string Unrouted = "hr-requests.unrouted";
}

/// <summary>
/// Вхідні дії HR Admin. Ті самі правила видимості, що й у списку запитів (<see cref="RequestAccess"/>); без ПІБ суб'єкта й змісту:
/// номер, вид і підрозділ. Крок погодження ручного рушія показує Processes (<c>processes.approval</c>), тут його немає.
/// </summary>
internal sealed class HrAdminActionSource(
    HrAdminDbContext db, RequestAccess access, ICurrentUser user, IFeatureToggles toggles, ISettings settings, IAccessDirectory directory, TimeProvider time)
    : IPendingActionSource
{
    private const int UnroutedCheckLimit = 50;

    public string Module => "HrAdmin";

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        if (!await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) return PendingActionPage.Empty;
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>();

        // Запити, які користувач сам надіслав і від яких чекають відповіді.
        var mine = db.Requests.AsNoTracking().Where(r => r.InitiatorUserId == me && r.Awaiting == RequestAwaiting.Initiator
            && (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved));
        parts.Add(await Part(mine, HrAdminActionKinds.Clarification, "Відповісти на питання HR", s, today, max, ct));

        var handleAll = s.Handle.Unrestricted;
        var handleIds = s.Handle.DepartmentIds.ToList();
        var queue = access.Queue(s).AsNoTracking();

        var fulfilDays = await settings.Get(HrAdminSettings.FulfilDays, HrAdminSettings.DefaultFulfilDays, ct);
        var overdueBefore = Kyiv.StartOf(today.AddDays(-fulfilDays));
        var fulfil = queue.Where(r => r.Status == HrRequestStatuses.Approved
            && (r.HandlerUserId == me || (r.HandlerUserId == null && (handleAll || handleIds.Contains(r.DepartmentId)))));
        parts.Add(await Part(fulfil, HrAdminActionKinds.Fulfil, "Виконати запит", s, today, max, ct, fulfilDays, overdueBefore));

        var reply = queue.Where(r => r.Awaiting == RequestAwaiting.Handler && (r.HandlerUserId == me || r.HandlerUserId == null));
        parts.Add(await Part(reply, HrAdminActionKinds.Reply, "Є відповідь на питання", s, today, max, ct));

        if (user.Has(HrAdminPermissionCodes.RequestHandle) && (s.Handle.Unrestricted || s.Handle.DepartmentIds.Count > 0)) parts.Add(await Unrouted(s, today, max, ct));
        return PendingActionOrder.Merge(parts, max);
    }

    private async Task<(IEnumerable<PendingAction>, int, int)> Part(
        IQueryable<HrRequest> query, string kind, string title, RequestScopes s, DateOnly today, int max, CancellationToken ct,
        int? fulfilDays = null, DateTimeOffset? overdueBefore = null)
    {
        var total = await query.CountAsync(ct);
        var overdue = fulfilDays is not null
            ? await query.CountAsync(r => r.DecidedAt < overdueBefore, ct)
            : await query.CountAsync(r => r.DueOn != null && r.DueOn < today, ct);
        var rows = await query.OrderBy(r => r.Number).Take(max)
            .Select(r => new { r.Id, r.Number, r.TypeCode, r.DepartmentName, r.DueOn, r.DecidedAt }).ToListAsync(ct);
        var items = rows.Select(r =>
        {
            var dueOn = fulfilDays is { } days ? r.DecidedAt is { } decided ? Kyiv.DateOf(decided).AddDays(days) : (DateOnly?)null : r.DueOn;
            return new PendingAction($"{kind}:{r.Id}", "HrAdmin", kind, $"{title} {HrRequestNumber.Format(r.Number)}",
                s.Types.TryGetValue(r.TypeCode, out var t) ? t.Name : r.TypeCode, r.DepartmentName, dueOn, dueOn is { } d && d < today, $"/hr-requests/{r.Id}");
        });
        return (items, total, overdue);
    }

    /// <summary>
    /// Запити на погодженні (ручний рушій) у підрозділах області <c>handle</c> користувача (кадровик області «вся компанія» чи «піддерево» — лише свої
    /// підрозділи), яких нікому вирішити: жоден активний користувач, крім ініціатора й суб'єкта (вони вирішувати не можуть), не має
    /// <c>decide_permission</c> виду в області підрозділу. Власні запити й запити про себе користувач тут не бачить. Перевіряємо перші запити за
    /// номером (ліміт), щоб не навантажувати вхідні.
    /// </summary>
    private async Task<(IEnumerable<PendingAction>, int, int)> Unrouted(RequestScopes s, DateOnly today, int max, CancellationToken ct)
    {
        var me = s.Me;
        Guid? employee = s.Employee;
        var query = db.Requests.AsNoTracking()
            .Where(r => r.Status == HrRequestStatuses.InApproval && r.Engine == ProcessEngines.Manual && r.HandlerUserId == null
                        && r.InitiatorUserId != me && r.SubjectUserId != me && !(employee != null && r.SubjectPersonId == employee));
        if (!s.Handle.Unrestricted)
        {
            var ids = s.Handle.DepartmentIds.ToList();
            query = query.Where(r => ids.Contains(r.DepartmentId));
        }
        var candidates = await query.OrderBy(r => r.Number).Take(UnroutedCheckLimit)
            .Select(r => new { r.Id, r.Number, r.TypeCode, r.DepartmentId, r.DepartmentName, r.DueOn, r.InitiatorUserId, r.SubjectUserId, r.SubjectPersonId })
            .ToListAsync(ct);
        var items = new List<PendingAction>();
        foreach (var r in candidates)
        {
            if (!s.Types.TryGetValue(r.TypeCode, out var type)) continue;
            var excluded = new HashSet<Guid> { r.InitiatorUserId };
            if (r.SubjectUserId is { } subjectUser) excluded.Add(subjectUser);
            else if (r.SubjectPersonId is { } person && await directory.FindUserByEmployee(person, ct) is { } linked) excluded.Add(linked);
            if ((await directory.FindUsersByPermission(type.DecidePermission, r.DepartmentId, ct)).Any(u => !excluded.Contains(u.UserId))) continue;
            items.Add(new PendingAction($"{HrAdminActionKinds.Unrouted}:{r.Id}", "HrAdmin", HrAdminActionKinds.Unrouted,
                $"Немає кому погодити запит {HrRequestNumber.Format(r.Number)}", type.Name, r.DepartmentName, r.DueOn,
                r.DueOn is { } d && d < today, $"/hr-requests/{r.Id}"));
        }
        return (items.Take(max).ToList(), items.Count, items.Count(i => i.Overdue));
    }
}
