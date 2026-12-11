using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Infrastructure;

/// <summary>Огляд новачків для кабінету керівника: прав не перевіряє, відповідей анкет, оцінок і коментарів не читає.</summary>
internal sealed class OnboardingOverview(OnboardingDbContext db, ISettings settings, TimeProvider time) : IOnboardingOverview
{
    public async Task<IReadOnlyList<NewcomerOverview>> ListActiveCases(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var cases = db.Cases.AsNoTracking().Where(c => CaseStatuses.Active.Contains(c.Status) && ids.Contains(c.DepartmentId));
        if (managerUserId is { } manager) cases = cases.Where(c => c.ManagerUserId == manager);
        var rows = await cases.OrderBy(c => c.StartDate == null).ThenBy(c => c.StartDate).ThenBy(c => c.Id)
            .Select(c => new
            {
                c.Id, c.NewcomerName, c.PositionName, c.DepartmentId, c.DepartmentName, c.Status, c.StartDate, c.ProbationEndDate, c.MentorUserId, c.PersonId
            })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];

        var today = Kyiv.Today(time);
        var caseIds = rows.Select(c => c.Id).ToList();
        var tasks = (await db.Tasks.AsNoTracking()
                .Where(t => caseIds.Contains(t.CaseId) && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval || t.Status == TaskStatuses.Done))
                .Select(t => new { t.CaseId, t.Status, t.DueDate }).ToListAsync(ct))
            .ToLookup(t => t.CaseId);
        var checkpoints = (await db.Checkpoints.AsNoTracking().Where(x => caseIds.Contains(x.CaseId))
                .Select(x => new { x.CaseId, x.Day, x.DueDate, x.Status }).ToListAsync(ct))
            .ToLookup(x => x.CaseId);
        // «Настав час рішення» — те саме визначення, що й у вхідних діях (ProbationDecisionRule).
        var horizon = await ProbationDecisionRule.Horizon(settings, today, ct);
        var decisionDue = (await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id)).DecisionDue(db, horizon).Select(c => c.Id).ToListAsync(ct))
            .ToHashSet();

        return rows.Select(c =>
        {
            var own = tasks[c.Id].ToList();
            var next = checkpoints[c.Id].Where(x => x.Status is CheckpointStatuses.Scheduled or CheckpointStatuses.Due)
                .OrderBy(x => x.DueDate).ThenBy(x => x.Day).FirstOrDefault();
            return new NewcomerOverview(c.Id, c.NewcomerName, c.PositionName, c.DepartmentId, c.DepartmentName, c.Status, c.StartDate,
                c.ProbationEndDate, c.MentorUserId, own.Count(t => t.Status == TaskStatuses.Done), own.Count,
                own.Count(t => t.Status != TaskStatuses.Done && t.DueDate is { } due && due < today),
                next?.Day, next?.DueDate, checkpoints[c.Id].Count(x => x.Status == CheckpointStatuses.Missed), decisionDue.Contains(c.Id))
            {
                PersonId = c.PersonId
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<Guid>> ListAdaptationPersonIds(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, IReadOnlyCollection<Guid> personIds, CancellationToken ct = default)
    {
        if (personIds.Count == 0) return [];
        var ids = departmentIds.ToList();
        var people = personIds.ToList();
        var cases = db.Cases.AsNoTracking().Where(c => CaseStatuses.Active.Contains(c.Status) && ids.Contains(c.DepartmentId)
                                                      && c.PersonId != null && people.Contains(c.PersonId.Value));
        if (managerUserId is { } manager) cases = cases.Where(c => c.ManagerUserId == manager);
        return await cases.Select(c => c.PersonId!.Value).Distinct().ToListAsync(ct);
    }

    public async Task<IReadOnlyList<UpcomingExit>> ListUpcomingExits(
        IReadOnlyCollection<Guid> departmentIds, Guid? managerUserId, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var cases = db.ExitCases.AsNoTracking().Where(c => c.Status == ExitStatuses.InProgress && c.LastDay >= from && c.LastDay <= to && ids.Contains(c.DepartmentId));
        if (managerUserId is { } manager) cases = cases.Where(c => c.ManagerUserId == manager);
        return await cases.OrderBy(c => c.LastDay).ThenBy(c => c.Id)
            .Select(c => new UpcomingExit(c.Id, c.PersonId, c.PositionName, c.DepartmentId, c.LastDay, c.LeaverName, c.DepartmentName)).ToListAsync(ct);
    }
}

internal sealed class LeaverContactDirectory(OnboardingDbContext db) : ILeaverContactDirectory
{
    public async Task<LeaverContact?> Get(Guid caseId, CancellationToken ct = default) =>
        await db.ExitCases.AsNoTracking().Where(c => c.Id == caseId)
            .Select(c => new LeaverContact(c.Id, c.DepartmentId, c.LeaverName, c.PositionName, c.DepartmentName, c.LastDay, c.LeaverUserId, c.ManagerUserId))
            .FirstOrDefaultAsync(ct);

    public async Task<LeaverTaskInfo?> GetTask(Guid taskId, CancellationToken ct = default) =>
        await db.ExitTasks.AsNoTracking().Where(t => t.Id == taskId)
            .Select(t => new LeaverTaskInfo(t.Id, t.CaseId, t.Title, t.Category, t.DueDate, t.ItemId != null)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<LeaverTaskInfo>> OpenTasks(Guid caseId, IReadOnlyCollection<Guid> taskIds, CancellationToken ct = default) =>
        await db.ExitTasks.AsNoTracking().Where(t => t.CaseId == caseId && taskIds.Contains(t.Id) && t.Status == TaskStatuses.Open)
            .OrderBy(t => t.SortOrder).Select(t => new LeaverTaskInfo(t.Id, t.CaseId, t.Title, t.Category, t.DueDate, t.ItemId != null)).ToListAsync(ct);

    public async Task<IReadOnlyList<LeaverTaskAssignee>> OpenAssignees(Guid caseId, CancellationToken ct = default) =>
        (await db.ExitTasks.AsNoTracking()
            .Where(t => t.CaseId == caseId && (t.Status == TaskStatuses.Open || t.Status == TaskStatuses.PendingApproval))
            .Select(t => new { t.AssigneeKind, t.AssigneeRole, t.AssigneeUserId }).Distinct().ToListAsync(ct))
        .Select(t => new LeaverTaskAssignee(t.AssigneeKind, t.AssigneeRole, t.AssigneeUserId)).ToList();
}
