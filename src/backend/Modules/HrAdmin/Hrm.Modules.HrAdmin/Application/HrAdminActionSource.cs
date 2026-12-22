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

    /// <summary>Переведення з новим окладом чекає на перевірку окладу C&amp;B (БВ-2).</summary>
    public const string PayReview = "hr-requests.pay-review";

    /// <summary>Наказ про переведення зареєстровано: ІТ має змінити доступи працівника (БВ-2).</summary>
    public const string AccessChange = "hr-events.access-change";

    /// <summary>Строк трудових відносин, що закінчується (задача кадровику).</summary>
    public const string DeadlineTask = "hr-deadlines.task";

    /// <summary>Знахідка нічної перевірки даних (задача за дозволом правила).</summary>
    public const string DataIssue = "hr-data.issue";

    /// <summary>Задача військового обліку: назва нейтральна, без статусу, ПІБ і реквізитів.</summary>
    public const string MilitaryTask = "hr-military.task";

    /// <summary>Активний крок кадрової події: мій (я виконавець) або подія без виконавця в моїй області <c>hradmin.hr-event.handle</c>.</summary>
    public const string HrEventStep = "hr-events.step";

    /// <summary>Адаптер 1С чи DocNet не впорався з кроком (<c>failed</c>): повторити чи закрити вручну.</summary>
    public const string HrEventAdapterFailed = "hr-events.adapter-failed";

    /// <summary>Звірка з копією 1С знайшла розбіжність (дата чи посада): виправити наказ або закрити крок вручну з приміткою.</summary>
    public const string HrEventMismatch = "hr-events.mismatch";

    /// <summary>Справу Onboarding скасовано після внесення наказу в 1С: скасуйте наказ у 1С і подію (PR 4).</summary>
    public const string HrEventSourceCancelled = "hr-events.source-cancelled";

    /// <summary>Справу Onboarding — джерело події не знайдено (видалено, знеособлено): кадровик вирішує сам (PR 4).</summary>
    public const string HrEventSourceMissing = "hr-events.source-missing";
}

/// <summary>
/// Вхідні дії HR Admin. Ті самі правила видимості, що й у списку запитів (<see cref="RequestAccess"/>); без ПІБ суб'єкта й змісту:
/// номер, вид і підрозділ. Крок погодження ручного рушія показує Processes (<c>processes.approval</c>), тут його немає.
/// </summary>
internal sealed class HrAdminActionSource(
    HrAdminDbContext db, RequestAccess access, ICurrentUser user, IFeatureToggles toggles, ISettings settings, IAccessDirectory directory, TimeProvider time,
    ControlAccess control, Hrm.Modules.Org.Contracts.IEmploymentFacts facts, HrEventAccess hrEvents, AccessChanges accessChanges)
    : IPendingActionSource
{
    private const int UnroutedCheckLimit = 50;

    public string Module => "HrAdmin";

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        var today = Kyiv.Today(time);
        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>();
        if (await toggles.IsEnabled(HrAdminFeatureKeys.Module, ct)) await RequestParts(parts, me, today, max, ct);
        await ControlParts(parts, me, today, max, ct);
        if (user.Has(HrEventPermissionCodes.Handle) && await toggles.IsEnabled(HrEventFeatureKeys.Module, ct))
        {
            parts.Add(await HrEventPart(me, today, max, await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct), ct));
            // «Скасуйте наказ у 1С» і «джерело не знайдено» дає лише стрічка Onboarding: вимкнули hr-events.onboarding — таких дій немає (ревʼю PR 4).
            if (await toggles.IsEnabled(HrEventFeatureKeys.Onboarding, ct)) parts.Add(await HrEventSourcePart(me, today, max, ct));
        }
        // Задача ІТ. Кадровик має той самий дозвіл, але веде саму подію: йому стан видно в картці, а вхідна була б зайвою.
        if (user.Has(AccessChanges.Permission) && !user.Has(HrEventPermissionCodes.Handle) && await toggles.IsEnabled(HrEventFeatureKeys.Module, ct)
            && await toggles.IsEnabled(HrEventFeatureKeys.AccessChanges, ct))
            parts.Add(await AccessPart(today, max, ct));
        return parts.Count == 0 ? PendingActionPage.Empty : PendingActionOrder.Merge(parts, max);
    }

    private async Task RequestParts(List<(IEnumerable<PendingAction> Items, int Total, int Overdue)> parts, Guid me, DateOnly today, int max, CancellationToken ct)
    {
        var s = await access.Scopes(ct);

        // Запити, які користувач сам надіслав і від яких чекають відповіді.
        var mine = db.Requests.AsNoTracking().Where(r => r.InitiatorUserId == me && r.Awaiting == RequestAwaiting.Initiator
            && (r.Status == HrRequestStatuses.Submitted || r.Status == HrRequestStatuses.InApproval || r.Status == HrRequestStatuses.Approved));
        parts.Add(await Part(mine, HrAdminActionKinds.Clarification, "Відповісти на питання HR", s, today, max, ct));

        var handleAll = s.Handle.Unrestricted;
        var handleIds = s.Handle.DepartmentIds.ToList();
        var queue = access.Queue(s).AsNoTracking();

        var fulfilDays = await settings.Get(HrAdminSettings.FulfilDays, HrAdminSettings.DefaultFulfilDays, ct);
        var overdueBefore = Kyiv.StartOf(today.AddDays(-fulfilDays));
        // Запит, переданий у кадрову подію, веде подія (вхідна hr-events.step); вимкнули тогли — він знову в кадровика, як до зрізу.
        var eventsOff = !(await toggles.IsEnabled(HrEventFeatureKeys.Module, ct) && await toggles.IsEnabled(HrEventFeatureKeys.Requests, ct));
        var fulfil = queue.Where(r => r.Status == HrRequestStatuses.Approved && (r.Handover == null || (eventsOff && r.Handover == RequestHandovers.HrEvent))
            && (r.HandlerUserId == me || (r.HandlerUserId == null && (handleAll || handleIds.Contains(r.DepartmentId)))));
        parts.Add(await Part(fulfil, HrAdminActionKinds.Fulfil, "Виконати запит", s, today, max, ct, fulfilDays, overdueBefore));

        var reply = queue.Where(r => r.Awaiting == RequestAwaiting.Handler && (r.HandlerUserId == me || r.HandlerUserId == null));
        parts.Add(await Part(reply, HrAdminActionKinds.Reply, "Є відповідь на питання", s, today, max, ct));

        if (await toggles.IsEnabled(HrAdminFeatureKeys.PayReview, ct) && (s.PayReview.Unrestricted || s.PayReview.DepartmentIds.Count > 0))
        {
            var payAll = s.PayReview.Unrestricted;
            var payIds = s.PayReview.DepartmentIds.ToList();
            var review = queue.Where(r => r.Status == HrRequestStatuses.InApproval && r.Engine == ProcessEngines.Manual && r.PayReview == PayReviewStates.Pending
                && (payAll || payIds.Contains(r.DepartmentId)));
            parts.Add(await Part(review, HrAdminActionKinds.PayReview, "Перевірити новий оклад", s, today, max, ct));
        }

        if (user.Has(HrAdminPermissionCodes.RequestHandle) && (s.Handle.Unrestricted || s.Handle.DepartmentIds.Count > 0)) parts.Add(await Unrouted(s, today, max, ct));
    }

    /// <summary>
    /// Задачі зрізу «строки, військовий облік і перевірка даних» (TDD «Вхідні й задачі»): ті самі правила видимості, що й у списках задач. Лише назви
    /// й підрозділ: ні ПІБ, ні статусу військового обліку. Взяту задачу бачить лише виконавець.
    /// </summary>
    private async Task ControlParts(List<(IEnumerable<PendingAction> Items, int Total, int Overdue)> parts, Guid me, DateOnly today, int max, CancellationToken ct)
    {
        var s = await control.Scopes(ct);
        if (!s.Features.Deadlines && !s.Features.DataCheck && !s.Features.Military) return;
        var fixDays = Math.Clamp(await settings.Get(HrControlSettings.FixDays, HrControlSettings.DefaultFixDays, ct), 1, 365);
        var fixBefore = today.AddDays(-fixDays);

        if (s.Features.Deadlines)
        {
            var q = control.HrTasks(s).AsNoTracking().Where(t => t.Area == ControlAreas.Deadline && t.Status == ControlTaskStatuses.Open && (t.AssigneeUserId == null || t.AssigneeUserId == me));
            parts.Add(await ControlPart(q, HrAdminActionKinds.DeadlineTask, today, max, fixDays, fixBefore, ct));
        }
        if (s.Features.DataCheck)
        {
            var q = control.HrTasks(s).AsNoTracking().Where(t => t.Area == ControlAreas.Data && t.Status == ControlTaskStatuses.Open && (t.AssigneeUserId == null || t.AssigneeUserId == me));
            parts.Add(await ControlPart(q, HrAdminActionKinds.DataIssue, today, max, fixDays, fixBefore, ct));
        }
        if (s.Features.Military)
        {
            var q = control.MilitaryTasks(s).AsNoTracking().Where(t => t.Status == ControlTaskStatuses.Open && (t.AssigneeUserId == null || t.AssigneeUserId == me));
            parts.Add(await ControlPart(q, HrAdminActionKinds.MilitaryTask, today, max, fixDays, fixBefore, ct));
        }
    }

    private async Task<(IEnumerable<PendingAction>, int, int)> ControlPart(
        IQueryable<ControlTask> query, string kind, DateOnly today, int max, int fixDays, DateOnly fixBefore, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(t => t.DueOn != null ? t.DueOn < today : t.FirstSeenOn < fixBefore, ct);
        var rows = await query.OrderBy(t => t.DueOn ?? t.FirstSeenOn).ThenBy(t => t.Id).Take(max)
            .Select(t => new { t.Id, t.Kind, t.DepartmentId, t.DueOn, t.FirstSeenOn }).ToListAsync(ct);
        var departments = await facts.GetDepartmentNames(rows.Where(r => r.DepartmentId != null).Select(r => r.DepartmentId!.Value).Distinct().ToList(), ct);
        var items = rows.Select(r =>
        {
            var due = r.DueOn ?? r.FirstSeenOn.AddDays(fixDays);
            var name = ControlTaskKinds.Name(r.Kind);
            var (title, subject) = kind switch
            {
                HrAdminActionKinds.DeadlineTask => (DeadlineTitle(name, due, today), name),
                HrAdminActionKinds.MilitaryTask => ($"Військовий облік: {ControlTaskKinds.NeutralMilitaryName(r.Kind)}", "Військовий облік"),
                _ => ($"Дані 1С: {name}", name)
            };
            var link = kind == HrAdminActionKinds.MilitaryTask ? $"/military/tasks/{r.Id}" : $"/hr-control/tasks/{r.Id}";
            return new PendingAction($"{kind}:{r.Id}", "HrAdmin", kind, title, subject, r.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null, due, due < today, link);
        });
        return (items, total, overdue);
    }

    /// <summary>
    /// Кадрові події (TDD «Вхідні»): активні кроки, де я виконавець, і кроки подій без виконавця в моїй області, зокрема кроки, з якими не впорався адаптер
    /// (<c>hr-events.adapter-failed</c>), і розбіжності з копією 1С (<c>hr-events.mismatch</c>). Лише номер, вид, крок і підрозділ — без ПІБ.
    /// Подія з запиту HR дає вхідну, лише поки ввімкнено <c>hr-events.requests</c>: вимкнено — той самий процес веде вхідна запиту <c>hr-requests.fulfil</c>
    /// (ніколи обидві).
    /// </summary>
    private async Task<(IEnumerable<PendingAction>, int, int)> HrEventPart(Guid me, DateOnly today, int max, bool requestsOn, CancellationToken ct)
    {
        var s = await hrEvents.Scopes(ct);
        // Крок, що чекає відповіді адаптера (waiting_adapter), дії кадровика не потребує.
        var current = new[] { HrEventStepStatuses.Active, HrEventStepStatuses.Failed };
        var query = hrEvents.Visible(s.Handle).AsNoTracking()
            .Where(e => (e.Status == HrEventStatuses.Open || e.Status == HrEventStatuses.InProgress || e.Status == HrEventStatuses.AwaitingConfirmation)
                        && (e.HandlerUserId == me || e.HandlerUserId == null) && (requestsOn || e.Origin != HrEventOrigins.Request))
            .SelectMany(e => e.Steps.Where(x => current.Contains(x.Status)),
                (e, x) => new { e.Id, e.Number, e.Kind, e.DepartmentId, e.MismatchCode, x.Code, x.Status, x.DueOn });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(r => r.DueOn < today, ct);
        var rows = await query.OrderBy(r => r.DueOn).ThenBy(r => r.Number).Take(max).ToListAsync(ct);
        var departments = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        // Одна дія на подію; вид — за станом кроку: адаптер не впорався, розбіжність з копією 1С чи звичайний активний крок.
        var items = rows.Select(r =>
        {
            var (kind, title) = r.Status == HrEventStepStatuses.Failed
                ? (HrAdminActionKinds.HrEventAdapterFailed, $"Адаптер не впорався: {HrEventCatalog.StepName(r.Code)}: {HrEventNumber.Format(r.Number)}")
                : r.Code == HrEventSteps.Confirm && r.MismatchCode is HrEventMismatchCodes.DateDiffers or HrEventMismatchCodes.PositionDiffers
                    ? (HrAdminActionKinds.HrEventMismatch, $"Розбіжність з копією 1С: {HrEventNumber.Format(r.Number)}")
                    : (HrAdminActionKinds.HrEventStep, $"{HrEventCatalog.StepName(r.Code)}: {HrEventNumber.Format(r.Number)}");
            return new PendingAction($"{kind}:{r.Id}", "HrAdmin", kind, title, HrEventCatalog.KindName(r.Kind), departments.GetValueOrDefault(r.DepartmentId), r.DueOn,
                r.DueOn is { } d && d < today, $"/hr-events/{r.Id}");
        });
        return (items, total, overdue);
    }

    /// <summary>
    /// Кадрові події, джерело яких у Onboarding скасовано після наказу в 1С («скасуйте наказ у 1С») чи не знайдено («джерело події не знайдено»): живі події
    /// моєї області <c>handle</c>, де я виконавець або виконавця немає. Окрема дія поряд з дією кроку (ключ з видом). Лише номер, вид і підрозділ.
    /// </summary>
    private async Task<(IEnumerable<PendingAction>, int, int)> HrEventSourcePart(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        var s = await hrEvents.Scopes(ct);
        var query = hrEvents.Visible(s.Handle).AsNoTracking()
            .Where(e => (e.Status == HrEventStatuses.Open || e.Status == HrEventStatuses.InProgress || e.Status == HrEventStatuses.AwaitingConfirmation)
                        && (e.HandlerUserId == me || e.HandlerUserId == null)
                        && (e.SourceStatus == HrEventSourceStatuses.Cancelled || e.SourceStatus == HrEventSourceStatuses.Missing))
            .Select(e => new { e.Id, e.Number, e.Kind, e.DepartmentId, e.SourceStatus });
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(r => r.Number).Take(max).ToListAsync(ct);
        var departments = await facts.GetDepartmentNames(rows.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        var items = rows.Select(r =>
        {
            var (kind, title) = r.SourceStatus == HrEventSourceStatuses.Cancelled
                ? (HrAdminActionKinds.HrEventSourceCancelled, $"Справу скасовано — скасуйте наказ у 1С: {HrEventNumber.Format(r.Number)}")
                : (HrAdminActionKinds.HrEventSourceMissing, $"Джерело події не знайдено: {HrEventNumber.Format(r.Number)}");
            return new PendingAction($"{kind}:{r.Id}", "HrAdmin", kind, title, HrEventCatalog.KindName(r.Kind), departments.GetValueOrDefault(r.DepartmentId), null, false,
                $"/hr-events/{r.Id}");
        });
        return (items, total, 0);
    }

    /// <summary>Задачі ІТ «змінити доступи»: номер події й підрозділ, без ПІБ.</summary>
    private async Task<(IEnumerable<PendingAction>, int, int)> AccessPart(DateOnly today, int max, CancellationToken ct)
    {
        var query = (await accessChanges.Visible(ct)).AsNoTracking().Where(e => e.AccessStatus == HrEventAccessStates.Open);
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(e => e.AccessDueOn < today, ct);
        var rows = await query.OrderBy(e => e.AccessDueOn).ThenBy(e => e.Id).Take(max)
            .Select(e => new { e.Id, e.Number, Department = e.TargetDepartmentId ?? e.DepartmentId, e.AccessDueOn }).ToListAsync(ct);
        var departments = await facts.GetDepartmentNames(rows.Select(r => r.Department).Distinct().ToList(), ct);
        var items = rows.Select(r => new PendingAction($"{HrAdminActionKinds.AccessChange}:{r.Id}", "HrAdmin", HrAdminActionKinds.AccessChange,
            $"Змінити доступи після переведення {HrEventNumber.Format(r.Number)}", HrEventCatalog.KindName(HrEventKinds.Transfer),
            departments.GetValueOrDefault(r.Department), r.AccessDueOn, r.AccessDueOn < today, "/hr-events/access"));
        return (items, total, overdue);
    }

    private static string DeadlineTitle(string kindName, DateOnly due, DateOnly today)
    {
        var days = due.DayNumber - today.DayNumber;
        return days >= 0 ? $"Закінчується {kindName} · {days} дн" : $"Строк минув: {kindName} · {-days} дн";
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
            .Select(r => new { r.Id, r.Number, r.TypeCode, r.DepartmentId, r.DepartmentName, r.DueOn, r.InitiatorUserId, r.SubjectUserId, r.SubjectPersonId, r.PayReview })
            .ToListAsync(ct);
        var payReview = await toggles.IsEnabled(HrAdminFeatureKeys.PayReview, ct);
        var items = new List<PendingAction>();
        foreach (var r in candidates)
        {
            if (!s.Types.TryGetValue(r.TypeCode, out var type)) continue;
            var excluded = new HashSet<Guid> { r.InitiatorUserId };
            if (r.SubjectUserId is { } subjectUser) excluded.Add(subjectUser);
            else if (r.SubjectPersonId is { } person && await directory.FindUserByEmployee(person, ct) is { } linked) excluded.Add(linked);
            var canDecide = (await directory.FindUsersByPermission(type.DecidePermission, r.DepartmentId, ct)).Any(u => !excluded.Contains(u.UserId));
            // Крок C&B теж може не мати виконавця: тоді запит не зрушить, тож кадровик має це побачити.
            var canReview = !payReview || r.PayReview != PayReviewStates.Pending
                || (await directory.FindUsersByPermission(HrControlPermissionCodes.DataCheckPay, r.DepartmentId, ct)).Any(u => !excluded.Contains(u.UserId));
            if (canDecide && canReview) continue;
            items.Add(new PendingAction($"{HrAdminActionKinds.Unrouted}:{r.Id}", "HrAdmin", HrAdminActionKinds.Unrouted,
                $"{(canDecide ? "Немає кому перевірити оклад у запиті" : "Немає кому погодити запит")} {HrRequestNumber.Format(r.Number)}", type.Name, r.DepartmentName, r.DueOn,
                r.DueOn is { } d && d < today, $"/hr-requests/{r.Id}"));
        }
        return (items.Take(max).ToList(), items.Count, items.Count(i => i.Overdue));
    }
}
