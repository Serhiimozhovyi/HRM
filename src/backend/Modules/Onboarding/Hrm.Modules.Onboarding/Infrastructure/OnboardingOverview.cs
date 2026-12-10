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
        // Чинне рішення: останнє, не скинуте. Продовження не закриває наступного рішення (новий кінець — нове рішення).
        var finalDecided = (await db.Decisions.AsNoTracking().Where(d => caseIds.Contains(d.CaseId) && d.RevokedAt == null)
                .Select(d => new { d.CaseId, d.Id, d.Decision }).ToListAsync(ct))
            .GroupBy(d => d.CaseId).Where(g => g.OrderByDescending(d => d.Id).First().Decision != ProbationDecisions.Extended)
            .Select(g => g.Key).ToHashSet();
        var remind = OnboardingSettings.ParseDays(
            await settings.Get(OnboardingSettings.DecisionRemindDays, OnboardingSettings.DefaultDecisionRemindDays, ct), OnboardingSettings.DefaultDecisionRemindDays);
        var maxRemind = remind.Max();

        return rows.Select(c =>
        {
            var own = tasks[c.Id].ToList();
            var next = checkpoints[c.Id].Where(x => x.Status is CheckpointStatuses.Scheduled or CheckpointStatuses.Due)
                .OrderBy(x => x.DueDate).ThenBy(x => x.Day).FirstOrDefault();
            var decisionDue = c.Status is CaseStatuses.Probation or CaseStatuses.Extended
                              && c.ProbationEndDate is { } end && end.DayNumber - today.DayNumber <= maxRemind
                              && !finalDecided.Contains(c.Id);
            return new NewcomerOverview(c.Id, c.NewcomerName, c.PositionName, c.DepartmentId, c.DepartmentName, c.Status, c.StartDate,
                c.ProbationEndDate, c.MentorUserId, own.Count(t => t.Status == TaskStatuses.Done), own.Count,
                own.Count(t => t.Status != TaskStatuses.Done && t.DueDate is { } due && due < today),
                next?.Day, next?.DueDate, checkpoints[c.Id].Count(x => x.Status == CheckpointStatuses.Missed), decisionDue)
            {
                PersonId = c.PersonId
            };
        }).ToList();
    }
}
