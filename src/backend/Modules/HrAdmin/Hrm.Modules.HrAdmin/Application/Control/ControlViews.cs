using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Екрани «Строки і контроль даних»: плитки, строки, картка для керівника й запуск перевірки кнопкою. Шапка читає лише невійськові запуски
/// (<c>deadlines</c>, <c>data-check</c>): військові фази пишуть свої рядки <c>check_run</c>.
/// </summary>
internal sealed class ControlViews(
    HrAdminDbContext db, ControlAccess access, IEmployeeDirectory people, IEmploymentFacts facts, IAccessLog accessLog, IDataScope scope, ICurrentUser user,
    DataCheckJobs dataCheck, HrEventService hrEvents, Hrm.Platform.Features.IFeatureToggles toggles, TimeProvider time)
{
    private const int MaxLimit = 100;

    public async Task<HrControlSummaryDto> Summary(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var deadlines = new List<HrControlKindCountDto>();
        if (s.Features.Deadlines && user.Has(HrControlPermissionCodes.DeadlineHandle))
        {
            var to = today.AddDays(30);
            var rows = await access.Deadlines(s).AsNoTracking()
                .Where(d => (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired) && d.DueOn <= to)
                .GroupBy(d => d.Kind).Select(g => new { Kind = g.Key, Count = g.Count(), Overdue = g.Count(x => x.DueOn < today) }).ToListAsync(ct);
            deadlines = rows.OrderBy(r => r.Kind).Select(r => new HrControlKindCountDto(r.Kind, DeadlineKinds.Name(r.Kind), r.Count, r.Overdue)).ToList();
        }
        var data = new List<HrControlKindCountDto>();
        if (s.Features.DataCheck)
        {
            var rows = await access.HrTasks(s).AsNoTracking().Where(t => t.Area == ControlAreas.Data && t.Status == ControlTaskStatuses.Open)
                .GroupBy(t => t.Kind).Select(g => new { Kind = g.Key, Count = g.Count(), Overdue = g.Count(x => x.DueOn != null && x.DueOn < today) }).ToListAsync(ct);
            data = rows.OrderBy(r => r.Kind).Select(r => new HrControlKindCountDto(r.Kind, ControlTaskKinds.Name(r.Kind), r.Count, r.Overdue)).ToList();
        }
        // Кожен процес рахується один раз (TDD hr-events-orders, «Плитки БВ-6», «Зміни після рев'ю PR 2»): запит, переданий у кадрову подію, рахується як
        // подія (живою й з простроченим кроком), лише поки ввімкнено обидва тогли (hr-events і hr-events.requests) і користувач бачить журнал подій
        // (hradmin.hr-event.read). Інакше він рахується як запит, а подія з запиту — ні (те саме правило, що у вхідних).
        var eventsOn = await toggles.IsEnabled(HrEventFeatureKeys.Module, ct);
        var requestsOn = eventsOn && await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct);
        var readsEvents = eventsOn && user.Has(HrEventPermissionCodes.Read);
        var asEvent = requestsOn && readsEvents;
        var hrEvent = RequestHandovers.HrEvent;
        int overdue = 0, unfinishedRequests = 0;
        if (user.Has(HrAdminPermissionCodes.RequestHandle))
        {
            var handle = await scope.DepartmentIds(HrAdminPermissionCodes.RequestHandle, ct);
            var ids = handle.DepartmentIds.ToList();
            var requests = db.Requests.AsNoTracking().Where(r => (handle.Unrestricted || ids.Contains(r.DepartmentId)) && !(asEvent && r.Handover == hrEvent));
            overdue = await requests.CountAsync(r => (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved)
                && r.DueOn != null && r.DueOn < today, ct);
            unfinishedRequests = await requests.CountAsync(r => r.Status == HrRequestStatuses.Approved, ct);
        }
        var (unfinishedEvents, overdueEvents) = readsEvents ? await hrEvents.Counts(requestsOn, ct) : (0, 0);
        var openTasks = await access.HrTasks(s).AsNoTracking().CountAsync(t => t.Status == ControlTaskStatuses.Open, ct);
        var overdueTasks = await access.HrTasks(s).AsNoTracking().CountAsync(t => t.Status == ControlTaskStatuses.Open && t.DueOn != null && t.DueOn < today, ct);
        return new HrControlSummaryDto(s.Features.Deadlines, s.Features.DataCheck, deadlines, data, overdue, await LastRun(CheckJobs.DataCheck, ct), await LastRun(CheckJobs.Deadlines, ct),
            unfinishedEvents + openTasks + unfinishedRequests, overdueEvents + overdueTasks + overdue);
    }

    private async Task<HrControlRunInfoDto?> LastRun(string job, CancellationToken ct) =>
        await db.CheckRuns.AsNoTracking().Where(r => r.Job == job && r.FinishedAt != null).OrderByDescending(r => r.StartedAt)
            .Select(r => new HrControlRunInfoDto(r.Job, r.StartedAt, r.FinishedAt, r.Found, r.Opened, r.Closed, r.Failed, r.ErrorCode, r.Manual)).FirstOrDefaultAsync(ct);

    public async Task<HrControlDeadlinePage> Deadlines(string? kind, Guid? departmentId, int? days, string? status, string? cursor, int limit, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var q = access.Deadlines(s);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(d => d.Kind == kind);
        if (departmentId is { } dep) q = q.Where(d => d.DepartmentId == dep);
        if (days is { } n) { var to = today.AddDays(Math.Clamp(n, 0, 366)); q = q.Where(d => d.DueOn <= to); }
        status = string.IsNullOrWhiteSpace(status) ? "live" : status;
        q = status switch
        {
            "live" => q.Where(d => d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired),
            "all" => q,
            _ => q.Where(d => d.Status == status)
        };
        if (Cursor.Parse(cursor) is { } c) q = q.Where(d => d.DueOn > c.Date || (d.DueOn == c.Date && d.Id.CompareTo(c.Id) > 0));
        limit = Math.Clamp(limit, 1, MaxLimit);
        var rows = await q.AsNoTracking().OrderBy(d => d.DueOn).ThenBy(d => d.Id).Take(limit + 1).ToListAsync(ct);
        var next = rows.Count > limit ? Cursor.Format(rows[limit - 1].DueOn, rows[limit - 1].Id) : null;
        rows = rows.Take(limit).ToList();
        var ids = rows.Select(r => r.Id).ToList();
        var steps = (await db.DeadlineSteps.AsNoTracking().Where(x => ids.Contains(x.DeadlineId)).ToListAsync(ct)).ToLookup(x => x.DeadlineId);
        var tasks = (await db.ControlTasks.AsNoTracking().Where(t => t.DeadlineId != null && ids.Contains(t.DeadlineId.Value)).Select(t => new { t.Id, t.DeadlineId, t.Status }).ToListAsync(ct))
            .ToDictionary(t => t.DeadlineId!.Value);
        var cards = (await people.GetCards(rows.Select(r => r.PersonId).Distinct().ToList(), ct)).ToDictionary(x => x.PersonId);
        var departments = await facts.GetDepartmentNames(rows.Where(r => r.DepartmentId != null).Select(r => r.DepartmentId!.Value).Distinct().ToList(), ct);
        var items = rows.Select(d =>
        {
            cards.TryGetValue(d.PersonId, out var card);
            tasks.TryGetValue(d.Id, out var task);
            return new HrControlDeadlineDto(d.Id, d.Kind, DeadlineKinds.Name(d.Kind), d.DueOn, DeadlinePlanner.DaysLeft(today, d.DueOn), d.Status, d.DepartmentId,
                d.DepartmentId is { } dd ? departments.GetValueOrDefault(dd) : null, d.PersonId, card?.FullName, card?.PositionName, d.ManagerUserId != null,
                steps[d.Id].OrderByDescending(x => x.ThresholdDays).Select(x => new HrControlStepDto(x.ThresholdDays, x.Status, x.Audiences, x.At)).ToList(),
                task?.Id, task?.Status);
        }).ToList();
        return new HrControlDeadlinePage(items, next);
    }

    /// <summary>
    /// Картка повідомлення для керівника. <c>employment</c>: підрозділ строку в області <c>deadline.notice</c> (інакше 404), доплата — лише адресатам кроку.
    /// <c>military</c>: тогл <c>hr-military.manager-notice</c> і користувач серед адресатів-керівників кроку; кожен перегляд — у <c>access_log</c>.
    /// </summary>
    public async Task<HrControlNoticeDto> Notice(Guid deadlineId, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var d = await db.Deadlines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deadlineId, ct) ?? throw ControlAccess.DeadlineNotFound();
        var recipients = (await db.DeadlineSteps.AsNoTracking().Where(x => x.DeadlineId == deadlineId).ToListAsync(ct))
            .Select(x => ControlRecipients.FromJson(x.Recipients)).ToList();
        var asManager = recipients.Any(r => r.TryGetValue(DeadlineAudiences.Manager, out var ids) && ids.Contains(s.Me));
        var anyRecipient = recipients.Any(r => r.Values.Any(ids => ids.Contains(s.Me)));
        string? hint;
        if (d.IsMilitary)
        {
            if (!s.Features.Military || !s.Features.ManagerNotice || !asManager) throw ControlAccess.DeadlineNotFound();
            hint = "Зверніться до військово-облікового столу.";
        }
        else
        {
            // C&B не має загального дозволу на повідомлення про строки: лише те, що адресоване саме йому (кінець тимчасової доплати).
            var asCnb = recipients.Any(r => r.TryGetValue(DeadlineAudiences.Cnb, out var ids) && ids.Contains(s.Me));
            if (!s.Features.Deadlines || d.DepartmentId is not { } dep || !(s.DeadlineNotice.Allows(dep) || (asCnb && s.DataPay.Allows(dep)))) throw ControlAccess.DeadlineNotFound();
            if (d.Kind == TermEndKinds.TemporaryAllowanceEnd && !anyRecipient) throw ControlAccess.DeadlineNotFound();
            hint = "Зверніться до кадровика.";
        }
        var card = (await people.GetCards([d.PersonId], ct)).FirstOrDefault();
        var department = d.DepartmentId is { } dd ? (await facts.GetDepartmentNames([dd], ct)).GetValueOrDefault(dd) : null;
        if (d.IsMilitary) await accessLog.Record("military_notice", d.Id, AccessActions.View, ct);
        return new HrControlNoticeDto(d.Id, d.Area, d.Kind, DeadlineKinds.Name(d.Kind), d.DueOn, DeadlinePlanner.DaysLeft(Kyiv.Today(time), d.DueOn),
            card?.FullName ?? "", card?.PositionName, department ?? card?.DepartmentName, hint);
    }

    /// <summary>
    /// «Перевірити зараз»: не частіше ніж раз на 10 хвилин (429) і лише з областю «все». Web-хост не має Hangfire, тож перевірка виконується в запиті
    /// (відхід від TDD, див. «Зміни після рев'ю»). Нічна джоба й кнопка взаємовиключні через advisory lock: поки йде інша перевірка — 409.
    /// </summary>
    public async Task<HrControlRunResultDto> RunDataCheck(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!s.DataRun.Unrestricted) throw new ForbiddenException();
        var since = time.GetUtcNow().AddMinutes(-HrControlSettings.ManualRunPauseMinutes);
        if (await db.CheckRuns.AsNoTracking().AnyAsync(r => r.Job == CheckJobs.DataCheck && r.Manual && r.StartedAt > since, ct))
            throw new AppException("data_check_too_soon", $"Перевірку запускали менше ніж {HrControlSettings.ManualRunPauseMinutes} хвилин тому.", 429);
        var changes = await dataCheck.TryRun(true, ct)
                      ?? throw new AppException("data_check_running", "Перевірка вже виконується. Спробуйте за кілька хвилин.", 409);
        return new HrControlRunResultDto(changes, time.GetUtcNow());
    }
}
