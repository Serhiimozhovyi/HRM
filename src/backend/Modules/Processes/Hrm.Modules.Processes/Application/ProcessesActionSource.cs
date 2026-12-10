using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Processes.Domain;
using Hrm.Modules.Processes.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Processes.Application;

public static class ProcessActionKinds
{
    public const string Approval = "processes.approval";
    public const string Attention = "processes.attention";
}

/// <summary>
/// Вхідні дії Processes: крок ручного погодження (<c>processes.approval</c>) бачать ті, хто має <c>DecidePermission</c> запуску в області його
/// підрозділу (<see cref="IDataScope"/>), не ініціатор; після «взяти в роботу» — лише той, хто взяв. <c>processes.attention</c> — запуски BPMS, що
/// не стартували після N спроб, для <c>processes.run.manage</c>. Запуски модуля-власника з вимкненим тоглом не показуються (вхідних немає).
/// </summary>
internal sealed class ProcessesActionSource(
    ProcessesDbContext db, ICurrentUser user, IDataScope scope, IFeatureToggles toggles, ISettings settings, TimeProvider time) : IPendingActionSource
{
    public const string ModuleName = "Processes";

    /// <summary>
    /// Тогл модуля-власника запуску: без нього запуски його модуля у вхідних не показуються (відкат = вимкнути тогл власника, запуски лишаються в БД).
    /// Лише ключ тоглу: Processes не знає доменних модулів.
    /// </summary>
    private static readonly Dictionary<string, string> OwnerGates = new(StringComparer.Ordinal) { ["HrAdmin"] = "hr-requests" };

    public string Module => ModuleName;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var enabledOwners = new List<string>();
        foreach (var (owner, gate) in OwnerGates)
            if (await toggles.IsEnabled(gate, ct)) enabledOwners.Add(owner);

        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>();
        // Ні ініціатор, ні виключені (суб'єкт запиту про себе) крок не бачать.
        var open = db.Runs.AsNoTracking().Where(r => r.Engine == ProcessEngines.Manual && r.Status == ProcessRunStatuses.Running
            && r.InitiatorUserId != me && !r.ExcludedUserIds.Contains(me) && enabledOwners.Contains(r.SourceModule));

        parts.Add(await Part(open.Where(r => r.AssigneeUserId == me), today, max, ct));
        // Не взяті: окремо за кожним дозволом, який є і в користувача, і в запусках (області різні, тож умови не зливаємо).
        var permissions = await open.Where(r => r.AssigneeUserId == null).Select(r => r.DecidePermission).Distinct().ToListAsync(ct);
        foreach (var permission in permissions.Where(user.Has))
        {
            var allowed = await scope.DepartmentIds(permission, ct);
            var q = open.Where(r => r.AssigneeUserId == null && r.DecidePermission == permission);
            if (!allowed.Unrestricted)
            {
                var ids = allowed.DepartmentIds.ToList();
                q = q.Where(r => ids.Contains(r.DepartmentId));
            }
            parts.Add(await Part(q, today, max, ct));
        }

        if (user.Has(ProcessesPermissionCodes.RunManage) && await toggles.IsEnabled(ProcessesFeatureKeys.Bpms, ct))
        {
            var after = Math.Max(1, await settings.Get(ProcessesSettings.BpmsAlertAfter, ProcessesSettings.DefaultBpmsAlertAfter, ct));
            var attention = RunAttention.Of(db.Runs.AsNoTracking(), after).Where(r => r.InitiatorUserId != me && !r.ExcludedUserIds.Contains(me));
            var total = await attention.CountAsync(ct);
            var rows = await attention.OrderBy(r => r.Id).Take(max).Select(r => new { r.Id, r.Title, r.Subject, r.CancelRequestedAt }).ToListAsync(ct);
            parts.Add((rows.Select(r => new PendingAction($"{ProcessActionKinds.Attention}:{r.Id}", ModuleName, ProcessActionKinds.Attention,
                r.CancelRequestedAt is null ? "BPMS не прийняв запуск" : "BPMS не прийняв скасування", $"{r.Title}: {r.Subject}", null, null, false,
                "/admin/processes")), total, 0));
        }
        return PendingActionOrder.Merge(parts, max);
    }

    private static async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> Part(IQueryable<ProcessRun> query, DateOnly today, int max, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(r => r.DueOn != null && r.DueOn < today, ct);
        var rows = await query.OrderBy(r => r.DueOn == null).ThenBy(r => r.DueOn).ThenBy(r => r.Id).Take(max)
            .Select(r => new { r.Id, r.Title, r.Subject, r.DueOn, r.Link }).ToListAsync(ct);
        return (rows.Select(r => new PendingAction($"{ProcessActionKinds.Approval}:{r.Id}", ModuleName, ProcessActionKinds.Approval, r.Title, r.Subject, null,
            r.DueOn, r.DueOn is { } d && d < today, r.Link)), total, overdue);
    }
}
