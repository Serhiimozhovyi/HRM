using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Infrastructure;

public static class OnboardingActionKinds
{
    public const string TaskApproval = "onboarding.task-approval";
    public const string Task = "onboarding.task";
    public const string CheckpointForm = "onboarding.checkpoint-form";
    public const string ProbationDecision = "onboarding.probation-decision";

    public const string TemplateProposal = "onboarding.template-proposal";

    // Звільнення (другий вид справи модуля).
    public const string ExitManagerConfirm = "offboarding.manager-confirm";
    public const string ExitTask = "offboarding.task";
    public const string ExitManagerForm = "offboarding.manager-form";
    public const string ExitHrAttention = "offboarding.hr-attention";
    public const string LeaveIntent = "offboarding.intent";
}

/// <summary>
/// Вхідні дії Onboarding: погодження пункту плану, задача керівника чи наставника, анкета точки, рішення по ВТ. Кожен вид
/// повторює правила відповідного ендпоінта (дозвіл, тогл, роль у справі), тож у вхідних лише те, що користувач може виконати.
/// Новачок власної справи не діє як керівник, кадровик чи погоджувач (як у <see cref="CaseAccess"/>).
/// </summary>
internal sealed class OnboardingActionSource(
    OnboardingDbContext db, ICurrentUser user, IDataScope scope, IFeatureToggles toggles, ISettings settings, TimeProvider time, HrEventOwnership hrEvents, LeaveIntents intents,
    TemplateProposals proposals)
    : IPendingActionSource
{
    public const string ModuleName = "Onboarding";

    public string Module => ModuleName;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0 || !await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct)) return PendingActionPage.Empty;
        var today = Kyiv.Today(time);
        // Ліміт — на джерело, не на вид дії: кожен вид дає свої перші max і справжні кількості, ліміт застосовується після об'єднання.
        var parts = new List<(IEnumerable<PendingAction> Items, int Total, int Overdue)>
        {
            await TaskApprovals(me, today, max, ct),
            await MyTasks(me, today, max, ct)
        };
        if (await toggles.IsEnabled(OnboardingFeatureKeys.Probation, ct))
        {
            parts.Add(await CheckpointForms(me, today, max, ct));
            parts.Add(await ProbationDecisionActions(me, today, max, ct));
        }
        if (await toggles.IsEnabled(OnboardingModule.TemplateProposalsFeature.Key, ct)) parts.Add(await PendingProposals(me, today, max, ct));
        if (await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct))
        {
            parts.Add(await ExitManagerConfirms(me, today, max, ct));
            parts.Add(await ExitTasks(me, today, max, ct));
            if (await toggles.IsEnabled(OnboardingFeatureKeys.ExitInterview, ct)) parts.Add(await ExitManagerForms(me, today, max, ct));
            parts.Add(await ExitHrAttention(me, today, max, ct));
            if (await toggles.IsEnabled(OnboardingFeatureKeys.LeaveIntent, ct)) parts.Add(await NewLeaveIntents(max, ct));
        }
        return PendingActionOrder.Merge(parts, max);
    }

    /// <summary>Підтвердження звільнення й рекомендація щодо повторного найму: керівник справи; без керівника — кадровик справи.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ExitManagerConfirms(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OffboardingPermissions.CaseRead)) return None;
        var manageScope = user.Has(OffboardingPermissions.CaseManage)
            ? await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct) : DepartmentScope.None;
        var ids = manageScope.DepartmentIds.ToList();
        var query = db.ExitCases.AsNoTracking().Where(c => (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated) && c.ManagerConfirmedAt == null
            && (c.LeaverUserId == null || c.LeaverUserId != me)
            && (c.ManagerUserId == me || (c.ManagerUserId == null && (manageScope.Unrestricted || ids.Contains(c.DepartmentId)))))
            .Select(c => new { c.Id, c.PositionName, c.DepartmentName, c.LastDay, c.LeaverName });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.LastDay < today, ct);
        var rows = await query.OrderBy(x => x.LastDay).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.ExitManagerConfirm, x.Id, "Підтвердити звільнення й повторний найм", x.PositionName, x.DepartmentName, x.LastDay, today, $"/offboarding/{x.Id}", x.LeaverName)),
            total, overdue);
    }

    /// <summary>Відкритий пункт обхідного листа, призначений мені. Працівник — «Мій вихід»; керівник справи — картка; виконавець за роллю — черга.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ExitTasks(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TaskComplete)) return None;
        var query = from t in db.ExitTasks.AsNoTracking()
                    join c in db.ExitCases.AsNoTracking() on t.CaseId equals c.Id
                    where t.Status == TaskStatuses.Open && t.AssigneeUserId == me && (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated)
                    select new { t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate, IsLeaver = c.LeaverUserId == me, IsManager = c.ManagerUserId == me, c.LeaverName };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.DueDate != null && x.DueDate < today, ct);
        var rows = await query.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        var canUseQueue = user.Has(OnboardingPermissions.TaskExecute);
        var canSeeCase = user.Has(OffboardingPermissions.CaseRead);
        return (rows.Select(x => Make(OnboardingActionKinds.ExitTask, x.Id, "Пункт обхідного листа", x.Title, x.DepartmentName, x.DueDate, today,
            x.IsLeaver ? "/my-exit" : x.IsManager && canSeeCase ? $"/offboarding/{x.CaseId}" : canUseQueue ? "/onboarding/tasks" : $"/offboarding/{x.CaseId}",
            x.IsLeaver ? null : x.LeaverName)), total, overdue);
    }

    /// <summary>Анкета керівника про звільнення: я керівник справи, анкету ще не подано.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ExitManagerForms(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OffboardingPermissions.InterviewRespond)) return None;
        var query = db.ExitCases.AsNoTracking().Where(c => c.Status == ExitStatuses.InProgress && c.ManagerUserId == me
                && (c.LeaverUserId == null || c.LeaverUserId != me)
                && !db.ExitInterviews.Any(i => i.CaseId == c.Id && i.FormCode == ExitFormCodes.Manager))
            .Select(c => new { c.Id, c.PositionName, c.DepartmentName, c.LastDay, c.LeaverName });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.LastDay < today, ct);
        var rows = await query.OrderBy(x => x.LastDay).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.ExitManagerForm, x.Id, "Заповнити анкету керівника про звільнення", x.PositionName, x.DepartmentName, x.LastDay, today, $"/offboarding/{x.Id}", x.LeaverName)),
            total, overdue);
    }

    /// <summary>
    /// Кадровику (область <c>offboarding.case.manage</c>): дата закінчення в Org розходиться з останнім днем (тогл звірки); у справі немає
    /// облікового запису працівника; після останнього дня доступ до HRM треба вимкнути вручну (немає облікового запису, тогл
    /// <c>offboarding.deactivate-account</c> вимкнено чи запис не знайдено в Access); не оформлено наказ, коли до останнього дня ≤ 3 днів; після
    /// останнього дня не проведено розрахунок. HRM в Org не пише: кадровик правильно виправляє дату в 1С.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ExitHrAttention(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OffboardingPermissions.CaseManage)) return None;
        var manageScope = await scope.DepartmentIds(OffboardingPermissions.CaseManage, ct);
        var ids = manageScope.DepartmentIds.ToList();
        var reconcile = await toggles.IsEnabled(OnboardingFeatureKeys.OrgReconcile, ct);
        var deactivate = await toggles.IsEnabled(OnboardingFeatureKeys.DeactivateAccount, ct);
        // Справа з кадровою подією (TDD «hr-events-orders», PR 4): наказ і дату з Org веде подія — «Оформити наказ…» і «Дата в Org розходиться…» тут не
        // показуються, поки подія жива (hr_event_done_at порожня) і ввімкнено hr-events і hr-events.onboarding. Вимкнули чи подію завершено — як до зрізу.
        var eventsOwn = await hrEvents.On(ct);
        var soon = today.AddDays(3);
        var query = db.ExitCases.AsNoTracking().Where(c => (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated)
                && (c.LeaverUserId == null || c.LeaverUserId != me) && (manageScope.Unrestricted || ids.Contains(c.DepartmentId))
                && ((reconcile && c.OrgEndDate != null && c.OrgEndDate != c.LastDay && !(eventsOwn && c.HrEventId != null && c.HrEventDoneAt == null))
                    || (c.LinkedRequestId != null && c.OrderAckAt == null)
                    || (c.OrderAckHrEventId != null && c.OrderAckAt == null)
                    || c.LeaverUserId == null
                    || (c.Status == ExitStatuses.Separated && c.AccountDeactivatedAt == null && (!deactivate || c.AccountIssue != null))
                    || (c.OrderAckAt == null && c.LastDay <= soon && !(eventsOwn && c.HrEventId != null && c.HrEventDoneAt == null))
                    || (c.Status == ExitStatuses.Separated && c.SettlementAckAt == null)))
            .Select(c => new { c.Id, c.PositionName, c.DepartmentName, c.LastDay, c.OrgEndDate, c.OrderAckAt, c.Status, c.LeaverUserId, c.AccountDeactivatedAt, c.AccountIssue, c.LinkedRequestId, c.LinkedRequestNumber, c.HrEventId, c.HrEventDoneAt, c.OrderAckHrEventId, c.LeaverName });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.LastDay < today, ct);
        var rows = await query.OrderBy(x => x.LastDay).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x =>
        {
            var manual = x.Status == ExitStatuses.Separated && x.AccountDeactivatedAt is null && (x.LeaverUserId is null || !deactivate || x.AccountIssue is not null);
            var owned = eventsOwn && x.HrEventId is not null && x.HrEventDoneAt is null;
            var title = x.LinkedRequestId is not null && x.OrderAckAt is null ? $"Запит HR {x.LinkedRequestNumber}: справа звільнення вже є"
                : x.OrderAckHrEventId is not null && x.OrderAckAt is null ? "Вкажіть категорію звільнення"
                : reconcile && !owned && x.OrgEndDate is { } org && org != x.LastDay ? "Дата звільнення в Org розходиться з останнім днем"
                : manual ? "Вимкніть доступ до HRM вручну"
                : x.LeaverUserId is null ? "Вкажіть обліковий запис працівника, що звільняється"
                : x.OrderAckAt is null && !owned ? "Оформити наказ про звільнення" : "Провести розрахунок зі звільненим";
            return Make(OnboardingActionKinds.ExitHrAttention, x.Id, title, x.PositionName, x.DepartmentName, x.LastDay, today, $"/offboarding/{x.Id}", x.LeaverName);
        }), total, overdue);
    }

    /// <summary>Нове конфіденційне звернення HRBP: без імені й підрозділу, вони лише на сторінці звернень під журналом доступу (ADR-0041).</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> NewLeaveIntents(int max, CancellationToken ct)
    {
        if (!user.Has(OffboardingPermissions.IntentRead)) return None;
        var query = (await intents.Visible(ct)).AsNoTracking().Where(i => i.Status == LeaveIntentStatuses.New);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(i => i.SubmittedAt).Take(max).Select(i => i.Id).ToListAsync(ct);
        return (rows.Select(id => new PendingAction($"{OnboardingActionKinds.LeaveIntent}:{id}", ModuleName, OnboardingActionKinds.LeaveIntent,
            "Конфіденційне звернення працівника", "Потрібна особиста розмова", null, null, false, $"/offboarding/intents?id={id}")), total, 0);
    }

    /// <summary>Пропозиції керівників до шаблонів, які може розглянути кадровик (власних немає).</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> PendingProposals(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TemplateManage)) return None;
        var managed = await proposals.Managed(ct);
        var ids = managed.DepartmentIds.ToList();
        var all = managed.Unrestricted;
        var query = db.TemplateProposals.AsNoTracking().Where(p => p.Status == ProposalStatuses.Pending && p.ProposedBy != me && (all || ids.Contains(p.DepartmentId)));
        var total = await query.CountAsync(ct);
        var rows = await proposals.Rows(await query.OrderBy(p => p.ProposedAt).Take(max).ToListAsync(ct), ct);
        return (rows.Select(p => Make(OnboardingActionKinds.TemplateProposal, p.Id, "Розглянути зміни до плану адаптації", p.PositionName ?? "Усі посади", p.DepartmentName, null,
            today, $"/onboarding/template-proposals/{p.Id}")), total, 0);
    }

    /// <summary>Наставник без права на картки справ працює з новачком на сторінці «Мої підопічні».</summary>
    private const string MenteesLink = "/my/mentees";

    private static readonly (IEnumerable<PendingAction> Items, int Total, int Overdue) None = ([], 0, 0);

    private static PendingAction Make(string kind, Guid id, string title, string subject, string department, DateOnly? due, DateOnly today, string link, string? person = null) =>
        new($"{kind}:{id}", ModuleName, kind, title, subject, department, due, due is { } d && d < today, link, person);

    /// <summary>Погодження пункту: керівник справи; без керівника — кадровик справи (<c>onboarding.case.manage</c> і його область).</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> TaskApprovals(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TaskApprove)) return None;
        var manageScope = user.Has(OnboardingPermissions.CaseManage)
            ? await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct) : DepartmentScope.None;
        var ids = manageScope.DepartmentIds.ToList();
        var query = from t in db.Tasks.AsNoTracking()
                    join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                    where t.Status == TaskStatuses.PendingApproval && CaseStatuses.Active.Contains(c.Status)
                          && (c.NewcomerUserId == null || c.NewcomerUserId != me)
                          && (c.ManagerUserId == me || (c.ManagerUserId == null && (manageScope.Unrestricted || ids.Contains(c.DepartmentId))))
                    select new { t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate, c.NewcomerName };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.DueDate != null && x.DueDate < today, ct);
        var rows = await query.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.TaskApproval, x.Id, "Погодити пункт плану адаптації", x.Title, x.DepartmentName, x.DueDate, today, $"/onboarding/{x.CaseId}", x.NewcomerName)),
            total, overdue);
    }

    /// <summary>
    /// Відкрита задача, призначена мені. Посилання: новачку — «Мій план», керівнику й наставнику справи — картка справи, а виконавцю
    /// за роллю (ІТ, АГВ), який не бачить справи, — черга «Мої задачі» (<c>/onboarding/tasks</c>).
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> MyTasks(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TaskComplete)) return None;
        var query = from t in db.Tasks.AsNoTracking()
                    join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                    where t.Status == TaskStatuses.Open && t.AssigneeUserId == me && CaseStatuses.Active.Contains(c.Status)
                    select new
                    {
                        t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate, IsNewcomer = c.NewcomerUserId == me,
                        IsCaseOwner = c.ManagerUserId == me || c.MentorUserId == me, IsMentor = c.MentorUserId == me, c.NewcomerName
                    };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.DueDate != null && x.DueDate < today, ct);
        var rows = await query.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        var canUseQueue = user.Has(OnboardingPermissions.TaskExecute);
        var canSeeCase = user.Has(OnboardingPermissions.CaseRead);
        return (rows.Select(x => Make(OnboardingActionKinds.Task, x.Id, "Задача адаптації", x.Title, x.DepartmentName, x.DueDate, today,
            x.IsNewcomer ? "/my" : x.IsMentor && !canSeeCase ? MenteesLink : x.IsCaseOwner || !canUseQueue ? $"/onboarding/{x.CaseId}" : "/onboarding/tasks",
            x.IsNewcomer ? null : x.NewcomerName)), total, overdue);
    }

    /// <summary>Точка <c>due</c> у моїй справі (я керівник чи наставник) з анкетою мого респондента без відповіді; строк — день точки + grace.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> CheckpointForms(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.CheckpointRespond)) return None;
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var rows = await (from x in db.Checkpoints.AsNoTracking()
                          join c in db.Cases.AsNoTracking() on x.CaseId equals c.Id
                          where x.Status == CheckpointStatuses.Due && CaseStatuses.Active.Contains(c.Status) && c.Status != CaseStatuses.Preboarding
                                && (c.NewcomerUserId == null || c.NewcomerUserId != me)
                                && (c.ManagerUserId == me || c.MentorUserId == me)
                          orderby x.DueDate, x.Id
                          select new { x.Id, x.CaseId, x.Title, x.Day, x.DueDate, x.Forms, IsManager = c.ManagerUserId == me, IsMentor = c.MentorUserId == me, c.DepartmentName, c.NewcomerName })
            .ToListAsync(ct);
        if (rows.Count == 0) return None;

        var forms = (await db.Forms.AsNoTracking().Where(f => f.Active).Select(f => new { f.Code, f.Version, f.Respondent }).ToListAsync(ct))
            .GroupBy(f => f.Code).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.Version).First().Respondent);
        var checkpointIds = rows.Select(r => r.Id).ToList();
        var answered = (await db.Responses.AsNoTracking().Where(r => checkpointIds.Contains(r.CheckpointId))
                .Select(r => new { r.CheckpointId, r.FormCode }).ToListAsync(ct))
            .Select(r => (r.CheckpointId, r.FormCode)).ToHashSet();

        // Анкети відфільтровуються в пам'яті (відповіді й довідник форм), тож кількість — з уже відфільтрованого набору моїх точок.
        var pending = rows.Where(x => x.Forms.Any(code => forms.TryGetValue(code, out var respondent)
                && ((respondent == Respondents.Manager && x.IsManager) || (respondent == Respondents.Mentor && x.IsMentor))
                && !answered.Contains((x.Id, code)))).ToList();
        var canSeeCase = user.Has(OnboardingPermissions.CaseRead);
        var items = pending.Select(x => Make(OnboardingActionKinds.CheckpointForm, x.Id, "Заповнити анкету контрольної точки", $"{x.Title} (день {x.Day})",
            x.DepartmentName, x.DueDate.AddDays(grace), today, x.IsMentor && !canSeeCase ? MenteesLink : $"/onboarding/{x.CaseId}", x.NewcomerName)).ToList();
        return (items.Take(max), items.Count, items.Count(i => i.Overdue));
    }

    /// <summary>Я керівник справи і за нею настав час рішення по ВТ (<see cref="ProbationDecisionRule"/>, те саме, що й <c>DecisionDue</c> у «Новачках»).</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ProbationDecisionActions(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.ProbationDecide)) return None;
        var horizon = await ProbationDecisionRule.Horizon(settings, today, ct);
        var query = db.Cases.AsNoTracking()
            .Where(c => c.ManagerUserId == me && (c.NewcomerUserId == null || c.NewcomerUserId != me))
            .DecisionDue(db, horizon)
            .Select(c => new { c.Id, c.PositionName, c.DepartmentName, End = c.ProbationEndDate, c.NewcomerName });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.End < today, ct);
        var rows = await query.OrderBy(x => x.End).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.ProbationDecision, x.Id, "Рішення по випробувальному терміну", x.PositionName, x.DepartmentName, x.End, today, $"/onboarding/{x.Id}", x.NewcomerName)),
            total, overdue);
    }
}
