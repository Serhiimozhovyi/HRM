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

    public async Task<IReadOnlyList<PendingAction>> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0 || !await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct)) return [];
        var today = Kyiv.Today(time);
        var actions = new List<PendingAction>();
        actions.AddRange(await TaskApprovals(me, today, max, ct));
        actions.AddRange(await MyTasks(me, today, max, ct));
        if (await toggles.IsEnabled(OnboardingFeatureKeys.Probation, ct))
        {
            actions.AddRange(await CheckpointForms(me, today, max, ct));
            actions.AddRange(await ProbationDecisionActions(me, today, max, ct));
        }
        return actions;
    }

    private static PendingAction Make(string kind, Guid id, string title, string subject, string department, DateOnly? due, DateOnly today, string link) =>
        new($"{kind}:{id}", ModuleName, kind, title, subject, department, due, due is { } d && d < today, link);

    /// <summary>Погодження пункту: керівник справи; без керівника — кадровик справи (<c>onboarding.case.manage</c> і його область).</summary>
    private async Task<IEnumerable<PendingAction>> TaskApprovals(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TaskApprove)) return [];
        var manageScope = user.Has(OnboardingPermissions.CaseManage)
            ? await scope.DepartmentIds(OnboardingPermissions.CaseManage, ct) : DepartmentScope.None;
        var ids = manageScope.DepartmentIds.ToList();
        var rows = await (from t in db.Tasks.AsNoTracking()
                          join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                          where t.Status == TaskStatuses.PendingApproval && CaseStatuses.Active.Contains(c.Status)
                                && (c.NewcomerUserId == null || c.NewcomerUserId != me)
                                && (c.ManagerUserId == me || (c.ManagerUserId == null && (manageScope.Unrestricted || ids.Contains(c.DepartmentId))))
                          orderby t.DueDate == null, t.DueDate, t.Id
                          select new { t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate })
            .Take(max).ToListAsync(ct);
        return rows.Select(x => Make(OnboardingActionKinds.TaskApproval, x.Id, "Погодити пункт плану адаптації", x.Title, x.DepartmentName, x.DueDate, today, $"/onboarding/{x.CaseId}"));
    }

    /// <summary>Відкрита задача, призначена мені (керівник чи наставник справи, а також будь-яка з <c>assignee_user_id = я</c>).</summary>
    private async Task<IEnumerable<PendingAction>> MyTasks(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.TaskComplete)) return [];
        var rows = await (from t in db.Tasks.AsNoTracking()
                          join c in db.Cases.AsNoTracking() on t.CaseId equals c.Id
                          where t.Status == TaskStatuses.Open && t.AssigneeUserId == me && CaseStatuses.Active.Contains(c.Status)
                          orderby t.DueDate == null, t.DueDate, t.Id
                          select new { t.Id, t.CaseId, t.Title, c.DepartmentName, t.DueDate, IsNewcomer = c.NewcomerUserId == me })
            .Take(max).ToListAsync(ct);
        return rows.Select(x => Make(OnboardingActionKinds.Task, x.Id, "Задача адаптації", x.Title, x.DepartmentName, x.DueDate, today,
            x.IsNewcomer ? "/my" : $"/onboarding/{x.CaseId}"));
    }

    /// <summary>Точка <c>due</c> у моїй справі (я керівник чи наставник) з анкетою мого респондента без відповіді; строк — день точки + grace.</summary>
    private async Task<IEnumerable<PendingAction>> CheckpointForms(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.CheckpointRespond)) return [];
        var grace = await settings.Get(OnboardingSettings.CheckpointGraceDays, OnboardingSettings.DefaultCheckpointGraceDays, ct);
        var rows = await (from x in db.Checkpoints.AsNoTracking()
                          join c in db.Cases.AsNoTracking() on x.CaseId equals c.Id
                          where x.Status == CheckpointStatuses.Due && CaseStatuses.Active.Contains(c.Status) && c.Status != CaseStatuses.Preboarding
                                && (c.NewcomerUserId == null || c.NewcomerUserId != me)
                                && (c.ManagerUserId == me || c.MentorUserId == me)
                          orderby x.DueDate, x.Id
                          select new { x.Id, x.CaseId, x.Title, x.Day, x.DueDate, x.Forms, IsManager = c.ManagerUserId == me, IsMentor = c.MentorUserId == me, c.DepartmentName })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];

        var forms = (await db.Forms.AsNoTracking().Where(f => f.Active).Select(f => new { f.Code, f.Version, f.Respondent }).ToListAsync(ct))
            .GroupBy(f => f.Code).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.Version).First().Respondent);
        var checkpointIds = rows.Select(r => r.Id).ToList();
        var answered = (await db.Responses.AsNoTracking().Where(r => checkpointIds.Contains(r.CheckpointId))
                .Select(r => new { r.CheckpointId, r.FormCode }).ToListAsync(ct))
            .Select(r => (r.CheckpointId, r.FormCode)).ToHashSet();

        var result = new List<PendingAction>();
        foreach (var x in rows)
        {
            var pending = x.Forms.Any(code => forms.TryGetValue(code, out var respondent)
                && ((respondent == Respondents.Manager && x.IsManager) || (respondent == Respondents.Mentor && x.IsMentor))
                && !answered.Contains((x.Id, code)));
            if (!pending) continue;
            result.Add(Make(OnboardingActionKinds.CheckpointForm, x.Id, "Заповнити анкету контрольної точки", $"{x.Title} (день {x.Day})",
                x.DepartmentName, x.DueDate.AddDays(grace), today, $"/onboarding/{x.CaseId}"));
            if (result.Count == max) break;
        }
        return result;
    }

    /// <summary>Я керівник справи, до кінця ВТ лишилося не більше найбільшого порогу нагадування, остаточного рішення ще немає.</summary>
    private async Task<IEnumerable<PendingAction>> ProbationDecisionActions(Guid me, DateOnly today, int max, CancellationToken ct)
    {
        if (!user.Has(OnboardingPermissions.ProbationDecide)) return [];
        var maxRemind = OnboardingSettings.ParseDays(
            await settings.Get(OnboardingSettings.DecisionRemindDays, OnboardingSettings.DefaultDecisionRemindDays, ct), OnboardingSettings.DefaultDecisionRemindDays).Max();
        var horizon = today.AddDays(maxRemind);
        var rows = await (from c in db.Cases.AsNoTracking()
                          where c.ManagerUserId == me && (c.NewcomerUserId == null || c.NewcomerUserId != me)
                                && (c.Status == CaseStatuses.Probation || c.Status == CaseStatuses.Extended)
                                && c.ProbationEndDate != null && c.ProbationEndDate <= horizon
                                && !db.Decisions.Any(d => d.CaseId == c.Id && d.RevokedAt == null && d.Decision != ProbationDecisions.Extended)
                          orderby c.ProbationEndDate, c.Id
                          select new { c.Id, c.PositionName, c.DepartmentName, End = c.ProbationEndDate })
            .Take(max).ToListAsync(ct);
        return rows.Select(x => Make(OnboardingActionKinds.ProbationDecision, x.Id, "Рішення по випробувальному терміну", x.PositionName, x.DepartmentName, x.End, today, $"/onboarding/{x.Id}"));
    }
}
