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
}

/// <summary>
/// Вхідні дії Onboarding: погодження пункту плану, задача керівника чи наставника, анкета точки, рішення по ВТ. Кожен вид
/// повторює правила відповідного ендпоінта (дозвіл, тогл, роль у справі), тож у вхідних лише те, що користувач може виконати.
/// Новачок власної справи не діє як керівник, кадровик чи погоджувач (як у <see cref="CaseAccess"/>).
/// </summary>
internal sealed class OnboardingActionSource(
    OnboardingDbContext db, ICurrentUser user, IDataScope scope, IFeatureToggles toggles, ISettings settings, TimeProvider time) : IPendingActionSource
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
        return PendingActionOrder.Merge(parts, max);
    }

    private static readonly (IEnumerable<PendingAction> Items, int Total, int Overdue) None = ([], 0, 0);

    private static PendingAction Make(string kind, Guid id, string title, string subject, string department, DateOnly? due, DateOnly today, string link) =>
        new($"{kind}:{id}", ModuleName, kind, title, subject, department, due, due is { } d && d < today, link);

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
                    select new { t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.DueDate != null && x.DueDate < today, ct);
        var rows = await query.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.TaskApproval, x.Id, "Погодити пункт плану адаптації", x.Title, x.DepartmentName, x.DueDate, today, $"/onboarding/{x.CaseId}")),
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
                        IsCaseOwner = c.ManagerUserId == me || c.MentorUserId == me
                    };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.DueDate != null && x.DueDate < today, ct);
        var rows = await query.OrderBy(x => x.DueDate == null).ThenBy(x => x.DueDate).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        var canUseQueue = user.Has(OnboardingPermissions.TaskExecute);
        return (rows.Select(x => Make(OnboardingActionKinds.Task, x.Id, "Задача адаптації", x.Title, x.DepartmentName, x.DueDate, today,
            x.IsNewcomer ? "/my" : x.IsCaseOwner || !canUseQueue ? $"/onboarding/{x.CaseId}" : "/onboarding/tasks")), total, overdue);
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
                          select new { x.Id, x.CaseId, x.Title, x.Day, x.DueDate, x.Forms, IsManager = c.ManagerUserId == me, IsMentor = c.MentorUserId == me, c.DepartmentName })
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
        var items = pending.Select(x => Make(OnboardingActionKinds.CheckpointForm, x.Id, "Заповнити анкету контрольної точки", $"{x.Title} (день {x.Day})",
            x.DepartmentName, x.DueDate.AddDays(grace), today, $"/onboarding/{x.CaseId}")).ToList();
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
            .Select(c => new { c.Id, c.PositionName, c.DepartmentName, End = c.ProbationEndDate });
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.End < today, ct);
        var rows = await query.OrderBy(x => x.End).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x => Make(OnboardingActionKinds.ProbationDecision, x.Id, "Рішення по випробувальному терміну", x.PositionName, x.DepartmentName, x.End, today, $"/onboarding/{x.Id}")),
            total, overdue);
    }
}
