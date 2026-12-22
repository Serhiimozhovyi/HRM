using System.Globalization;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Допустимі резолюції задачі за її видом.</summary>
public static class ControlTaskRules
{
    public static IReadOnlyList<string> Resolutions(string area, string kind, string permission)
    {
        if (kind is ControlTaskKinds.Reservation or ControlTaskKinds.Deferral) return ControlResolutions.ReservationResolutions;
        if (area == ControlAreas.Deadline) return ControlResolutions.DeadlineResolutions;
        if (permission == HrControlPermissionCodes.MilitaryHandle)
            return area == ControlAreas.Military ? [ControlResolutions.Returned, ControlResolutions.NotApplicable, ControlResolutions.Other]
                : [ControlResolutions.FixedIn1C, ControlResolutions.NotApplicable, ControlResolutions.Other];
        return [ControlResolutions.FixedIn1C, ControlResolutions.Other];
    }

    public static bool CanDismiss(string area) => area == ControlAreas.Data;
}

/// <summary>
/// Задачі контролю: список, картка й дії (взяти, етап, опрацьовано, не помилка, відкрити знову). Видимість — у SQL за дозволом задачі й областю
/// підрозділу, чужа чи неіснуюча задача — 404. Примітка шифрується (<c>hradmin.control_task:{id}:note</c>). ПІБ береться з Org за <c>person_id</c>.
/// </summary>
internal sealed class ControlTaskService(
    HrAdminDbContext db, ControlAccess access, MilitaryCrypto crypto, IEmployeeDirectory people, IEmploymentFacts facts, IAccessDirectory directory, IAccessLog accessLog,
    TimeProvider time)
{
    private const int MaxLimit = 100;

    public async Task<HrControlTaskPage> List(
        bool military, string? area, string? kind, string? rule, string? status, Guid? departmentId, bool mine, string? cursor, int limit, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var q = military ? access.MilitaryTasks(s) : access.HrTasks(s);
        if (!string.IsNullOrWhiteSpace(area)) q = q.Where(t => t.Area == area);
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(t => t.Kind == kind);
        if (!string.IsNullOrWhiteSpace(rule)) { var k = DataRules.KindOf(rule); q = q.Where(t => t.Kind == k); }
        if (departmentId is { } dep) q = q.Where(t => t.DepartmentId == dep);
        var me = s.Me;
        if (mine) q = q.Where(t => t.AssigneeUserId == me);
        status = string.IsNullOrWhiteSpace(status) ? ControlTaskStatuses.Open : status;
        if (status != "all") q = q.Where(t => t.Status == status);
        if (Cursor.Parse(cursor) is { } c)
            q = q.Where(t => (t.DueOn ?? t.FirstSeenOn) > c.Date || ((t.DueOn ?? t.FirstSeenOn) == c.Date && t.Id.CompareTo(c.Id) > 0));
        limit = Math.Clamp(limit, 1, MaxLimit);
        var rows = await q.AsNoTracking().OrderBy(t => t.DueOn ?? t.FirstSeenOn).ThenBy(t => t.Id).Take(limit + 1).ToListAsync(ct);
        var next = rows.Count > limit ? Cursor.Format(rows[limit - 1].DueOn ?? rows[limit - 1].FirstSeenOn, rows[limit - 1].Id) : null;
        var items = await Items(rows.Take(limit).ToList(), me, ct);
        return new HrControlTaskPage(items, next);
    }

    public async Task<HrControlTaskCardDto> Card(bool military, Guid id, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var task = await Find(military, id, s, ct);
        return await Respond(military, task, s, ct);
    }

    public async Task<HrControlTaskCardDto> Claim(bool military, Guid id, uint? version, CancellationToken ct)
    {
        var (s, task) = await Load(military, id, version, ct);
        if (task.Status != ControlTaskStatuses.Open) throw new AppException("task_not_open", "Задача вже закрита.", 409);
        if (task.AssigneeUserId is { } a && a != s.Me) throw new AppException("task_claimed", "Задачу вже взяв інший виконавець.", 409);
        task.Claim(s.Me);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, time.GetUtcNow(), ControlEventKinds.Claimed, s.Me));
        await Save(task, ct);
        return await Respond(military, task, s, ct);
    }

    public async Task<HrControlTaskCardDto> Stage(bool military, Guid id, string? stage, uint? version, CancellationToken ct)
    {
        var (s, task) = await Load(military, id, version, ct);
        if (task.Kind != ControlTaskKinds.Reservation || task.Status != ControlTaskStatuses.Open)
            throw new AppException("task_stage_not_allowed", "Етап є лише в відкритої задачі строку бронювання.", 409);
        if (stage is null || !ControlTaskStages.All.Contains(stage)) throw new AppException("bad_stage", "Невідомий етап.", 400);
        TakeOverIfAssignedToOther(task, s.Me, time.GetUtcNow());
        task.SetStage(stage);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, time.GetUtcNow(), ControlEventKinds.Staged, s.Me, stage));
        await Save(task, ct);
        return await Respond(military, task, s, ct);
    }

    public async Task<HrControlTaskCardDto> Resolve(bool military, Guid id, string? resolution, string? note, uint? version, CancellationToken ct)
    {
        var (s, task) = await Load(military, id, version, ct);
        if (task.Status != ControlTaskStatuses.Open) throw new AppException("task_not_open", "Задача вже закрита.", 409);
        var allowed = ControlTaskRules.Resolutions(task.Area, task.Kind, task.Permission);
        resolution = string.IsNullOrWhiteSpace(resolution) && allowed.Count == 2 ? allowed[0] : resolution;
        if (resolution is null || !allowed.Contains(resolution)) throw new AppException("bad_resolution", "Резолюція недопустима для цієї задачі.", 400);
        var now = time.GetUtcNow();
        TakeOverIfAssignedToOther(task, s.Me, now);
        task.Resolve(resolution, s.Me, now);
        if (!string.IsNullOrWhiteSpace(note)) task.SetNote(crypto.ProtectNote(task.Id, note));
        if (task.DeadlineId is { } deadlineId && await db.Deadlines.FirstOrDefaultAsync(d => d.Id == deadlineId, ct) is { IsLive: true } deadline)
            deadline.Close(DeadlineCloseReasons.Resolved);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.Resolved, s.Me, resolution));
        await Save(task, ct);
        return await Respond(military, task, s, ct);
    }

    public async Task<HrControlTaskCardDto> Dismiss(bool military, Guid id, string? reason, string? note, uint? version, CancellationToken ct)
    {
        var (s, task) = await Load(military, id, version, ct);
        if (!ControlTaskRules.CanDismiss(task.Area)) throw new AppException("task_dismiss_not_allowed", "«Не помилка» доступно лише для помилок даних.", 409);
        if (task.Status != ControlTaskStatuses.Open) throw new AppException("task_not_open", "Задача вже закрита.", 409);
        if (reason is null || !ControlResolutions.DismissReasons.Contains(reason)) throw new AppException("bad_reason", "Вкажіть причину: correct_in_1c, not_applicable або other.", 400);
        var now = time.GetUtcNow();
        TakeOverIfAssignedToOther(task, s.Me, now);
        task.Dismiss(reason, s.Me, now);
        if (!string.IsNullOrWhiteSpace(note)) task.SetNote(crypto.ProtectNote(task.Id, note));
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.Dismissed, s.Me, reason));
        await Save(task, ct);
        return await Respond(military, task, s, ct);
    }

    public async Task<HrControlTaskCardDto> Reopen(bool military, Guid id, uint? version, CancellationToken ct)
    {
        var (s, task) = await Load(military, id, version, ct);
        if (task.Status is not (ControlTaskStatuses.Done or ControlTaskStatuses.Dismissed)) throw new AppException("task_not_closed", "Відкрити знову можна лише опрацьовану чи відхилену задачу.", 409);
        var today = Kyiv.Today(time);
        if (task.DeadlineId is { } deadlineId)
        {
            // Строк, закритий резолюцією задачі, оживає разом із нею: інакше джоба не вела б задачу (дата, кроки, автозакриття). Строк, якого вже
            // немає (ретенція) чи який закрито з іншої причини, задачу не повертає.
            var deadline = await db.Deadlines.FirstOrDefaultAsync(d => d.Id == deadlineId, ct);
            if (deadline is null || !(deadline.IsLive || deadline is { Status: DeadlineStatuses.Closed, ClosedReason: DeadlineCloseReasons.Resolved }))
                throw new AppException("task_reopen_not_allowed", "Строк цієї задачі вже закрито або замінено: відкрити її знову не можна.", 409);
            if (!deadline.IsLive) deadline.Reactivate(today);
        }
        task.Reopen(today);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, time.GetUtcNow(), ControlEventKinds.Reopened, s.Me));
        await Save(task, ct);
        return await Respond(military, task, s, ct);
    }

    // ---- Спільне ----

    /// <summary>
    /// Дія над задачею, яку взяв інший виконавець: дозволена кожному з дозволом задачі в її області (керівник групи, підміна на час відпустки), але
    /// задача переходить до нього, а в історії лишається подія <c>taken_over</c>.
    /// </summary>
    private void TakeOverIfAssignedToOther(ControlTask task, Guid me, DateTimeOffset now)
    {
        if (task.AssigneeUserId is not { } other || other == me) return;
        task.Claim(me);
        db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.TakenOver, me));
    }

    /// <summary>Картка у відповідь; картка військової задачі (і після дії) пишеться в <c>audit.access_log</c>.</summary>
    private async Task<HrControlTaskCardDto> Respond(bool military, ControlTask task, ControlScopes s, CancellationToken ct)
    {
        var card = await ToCard(task, s, ct);
        if (military) await accessLog.Record("military_task", task.Id, AccessActions.View, ct);
        return card;
    }

    private async Task<ControlTask> Find(bool military, Guid id, ControlScopes s, CancellationToken ct)
    {
        var q = military ? access.MilitaryTasks(s) : access.HrTasks(s);
        return await q.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw ControlAccess.TaskNotFound();
    }

    private async Task<(ControlScopes, ControlTask)> Load(bool military, Guid id, uint? version, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var task = await Find(military, id, s, ct);
        if (version is { } v) db.Entry(task).Property<uint>("xmin").OriginalValue = v;
        return (s, task);
    }

    private async Task Save(ControlTask task, CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new AppException("version_conflict", "Задачу вже змінено: оновіть сторінку.", 409); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new AppException("task_exists", "Для цієї знахідки вже є відкрита задача.", 409);
        }
    }

    private async Task<IReadOnlyList<HrControlTaskItemDto>> Items(IReadOnlyList<ControlTask> tasks, Guid me, CancellationToken ct)
    {
        var cards = (await people.GetCards(tasks.Where(t => t.PersonId != null).Select(t => t.PersonId!.Value).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId);
        var departments = await facts.GetDepartmentNames(tasks.Where(t => t.DepartmentId != null).Select(t => t.DepartmentId!.Value).Distinct().ToList(), ct);
        var users = (await directory.GetUsers(tasks.Where(t => t.AssigneeUserId != null).Select(t => t.AssigneeUserId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId);
        return tasks.Select(t =>
        {
            EmployeeCard? card = t.PersonId is { } p && cards.TryGetValue(p, out var c) ? c : null;
            return new HrControlTaskItemDto(t.Id, t.Area, t.Kind, ControlTaskKinds.Name(t.Kind), t.Status, t.Stage, t.Resolution, t.DepartmentId,
                t.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null, t.PersonId, card?.FullName, card?.PositionName, t.DueOn, t.FirstSeenOn, t.LastSeenOn,
                t.AssigneeUserId, t.AssigneeUserId is { } a && users.TryGetValue(a, out var u) ? u.Name : null, t.AssigneeUserId == me);
        }).ToList();
    }

    private async Task<HrControlTaskCardDto> ToCard(ControlTask t, ControlScopes s, CancellationToken ct)
    {
        var item = (await Items([t], s.Me, ct))[0];
        var events = await db.ControlTaskEvents.AsNoTracking().Where(e => e.TaskId == t.Id).OrderBy(e => e.At).ToListAsync(ct);
        var actors = (await directory.GetUsers(events.Where(e => e.ActorUserId != null).Select(e => e.ActorUserId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId);
        var history = events.Select(e => new HrControlTaskEventDto(e.Kind, e.Code, e.ActorUserId, e.ActorUserId is { } a && actors.TryGetValue(a, out var u) ? u.Name : null, e.At)).ToList();
        DateOnly? dueOn = null;
        bool? managerNotified = null;
        IReadOnlyList<HrControlStepDto> steps = [];
        if (t.DeadlineId is { } deadlineId)
        {
            var d = await db.Deadlines.AsNoTracking().FirstOrDefaultAsync(x => x.Id == deadlineId, ct);
            dueOn = d?.DueOn;
            managerNotified = d is null ? null : d.ManagerUserId != null;
            steps = (await db.DeadlineSteps.AsNoTracking().Where(x => x.DeadlineId == deadlineId).OrderByDescending(x => x.ThresholdDays).ToListAsync(ct))
                .Select(x => new HrControlStepDto(x.ThresholdDays, x.Status, x.Audiences, x.At)).ToList();
        }
        var open = t.Status == ControlTaskStatuses.Open;
        var allowed = ControlTaskRules.Resolutions(t.Area, t.Kind, t.Permission);
        var actions = new HrControlTaskActionsDto(open && (t.AssigneeUserId is null || t.AssigneeUserId == s.Me), open, open && ControlTaskRules.CanDismiss(t.Area),
            t.Status is ControlTaskStatuses.Done or ControlTaskStatuses.Dismissed, open && t.Kind == ControlTaskKinds.Reservation, allowed,
            ControlTaskRules.CanDismiss(t.Area) ? ControlResolutions.DismissReasons : []);
        var note = crypto.UnprotectNote(t.Id, t.Note);
        return new HrControlTaskCardDto(item, DataRules.RuleOf(t.Kind), dueOn, managerNotified, steps, note, history, actions, db.Entry(t).Property<uint>("xmin").CurrentValue);
    }
}

/// <summary>Курсор keyset «дата|id».</summary>
internal static class Cursor
{
    public sealed record Position(DateOnly Date, Guid Id);

    public static string Format(DateOnly date, Guid id) => $"{date:yyyy-MM-dd}|{id}";

    public static Position? Parse(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        var parts = cursor.Split('|');
        if (parts.Length != 2 || !DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || !Guid.TryParse(parts[1], out var id))
            throw new AppException("bad_cursor", "Невірний курсор.", 400);
        return new Position(date, id);
    }
}
