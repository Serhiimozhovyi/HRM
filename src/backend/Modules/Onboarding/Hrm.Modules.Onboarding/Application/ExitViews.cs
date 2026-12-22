using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>Збирає картку справи звільнення (рівні видимості причини й відповідей), список і «Мій вихід».</summary>
internal sealed class ExitViews(
    OnboardingDbContext db, IAccessDirectory directory, ExitAccess access, ICurrentUser user, TimeProvider time,
    IEnumerable<Hrm.Modules.HrAdmin.Contracts.IHrEventLinks> hrEvents)
{
    public static uint VersionOf(OnboardingDbContext db, ExitCase c) => db.Entry(c).Property<uint>("xmin").CurrentValue;

    public async Task<List<ExitInterviewStatusDto>> InterviewStatuses(Guid caseId, CancellationToken ct)
    {
        var rows = await db.ExitInterviews.AsNoTracking().Where(i => i.CaseId == caseId)
            .Select(i => new { i.FormCode, i.Respondent, i.Declined, i.Mode, i.SubmittedAt }).ToListAsync(ct);
        return ExitFormCodes.All.Select(code =>
        {
            var row = rows.FirstOrDefault(r => r.FormCode == code);
            return new ExitInterviewStatusDto(code, code == ExitFormCodes.Manager ? Respondents.Manager : Respondents.Leaver, row is not null,
                row?.Declined ?? false, row?.Mode, row?.SubmittedAt);
        }).ToList();
    }

    public async Task<ExitCardDto> Card(ExitCase c, CancellationToken ct)
    {
        var today = Kyiv.Today(time);
        var tasks = await db.ExitTasks.AsNoTracking().Where(t => t.CaseId == c.Id).ToListAsync(ct);
        tasks = tasks.OrderBy(t => Array.IndexOf(ExitPhases.All.ToArray(), t.Phase)).ThenBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
        var users = await UserNames.Load(directory, tasks.SelectMany(t => new[] { t.AssigneeUserId, t.DoneBy }).Concat([c.ManagerUserId, c.LeaverUserId, c.SettlementAckBy, c.ArchiveAckBy]), ct);
        var counted = tasks.Where(CaseViews.Counts).ToList();
        var canReason = await access.CanReadReason(c, ct);
        // Рекомендацію щодо повторного найму бачить і керівник, що її дав.
        var canRehire = canReason || (access.IsManager(c) && c.ManagerConfirmedBy == user.UserId);
        var canManage = await access.CanManage(c, ct);
        var interviews = await InterviewStatuses(c.Id, ct);
        return new ExitCardDto(
            c.Id, c.Source, c.OnboardingCaseId, c.PersonId, c.LeaverName, c.PositionName, c.DepartmentId, c.DepartmentName, c.ManagerUserId,
            c.ManagerUserId is { } m && users.TryGetValue(m, out var manager) ? manager.Name : null, c.LastDay, c.NoticeDate, c.Status,
            c.ReasonCategory, canReason ? c.ReasonCode : null, canReason ? c.LegalBasis : null, canReason ? c.ReasonComment : null,
            canRehire ? c.Rehire : null, canRehire ? c.RehireComment : null, c.ManagerConfirmedAt, c.OrderAckAt, c.SettlementAckAt,
            c.AccountDeactivatedAt, c.OrgEndDate, ExitRules.OrgDateDiffers(c.OrgEndDate, c.LastDay), c.TemplateId,
            counted.Count(t => t.Status == TaskStatuses.Done), counted.Count, Steps(c, tasks), tasks.Select(t => CaseViews.ToDto(t, today, users)).ToList(),
            interviews, VersionOf(db, c), c.ManagerUserId is null, canManage, await access.CanEditPlan(c, ct), await access.CanApprove(c, ct),
            canReason, await access.CanReadInterview(c, ct), c.ClosedAt, c.LeaverUserId,
            c.LeaverUserId is { } l && users.TryGetValue(l, out var leaver) ? leaver.Name : null, c.AccountIssue)
        {
            SettledOn = canManage ? c.SettledOn : null, SettlementRef = canManage ? c.SettlementRef : null,
            SettlementAckByName = c.SettlementAckBy is { } s && users.TryGetValue(s, out var settled) ? settled.Name : null,
            ArchiveAckAt = c.ArchiveAckAt, ArchiveRef = canManage ? c.ArchiveRef : null,
            ArchiveAckByName = c.ArchiveAckBy is { } a && users.TryGetValue(a, out var archived) ? archived.Name : null,
            DocumentsMissing = tasks.Count(CaseControl.ExitDocumentMissing.Compile()),
            HrEvent = await CaseViews.HrEventOf(hrEvents, c.HrEventId, ct),
            OrderAckFromHrEventNumber = c.OrderAckedByHrEvent ? (await CaseViews.HrEventOf(hrEvents, c.OrderAckHrEventId, ct))?.Number : null
        };
    }

    /// <summary>5 кроків процесу: заява, підтвердження керівника, наказ, обхідний лист, розрахунок.</summary>
    private static List<ProcessStepDto> Steps(ExitCase c, IReadOnlyList<ExitTask> tasks)
    {
        string TaskStep(int step)
        {
            var own = tasks.Where(t => t.ProcessStep == step && t.Status != TaskStatuses.Cancelled).ToList();
            if (own.Count == 0) return "unknown";
            if (own.All(t => t.Status is TaskStatuses.Done or TaskStatuses.NotNeeded)) return "done";
            return own.Any(t => t.Status is TaskStatuses.Done) ? "in_progress" : "pending";
        }

        var rest = tasks.Where(t => t.Status != TaskStatuses.Cancelled && t.ProcessStep is null).ToList();
        var clearance = rest.Count == 0 ? "unknown" : rest.All(t => t.Status is TaskStatuses.Done or TaskStatuses.NotNeeded) ? "done"
            : rest.Any(t => t.Status == TaskStatuses.Done) ? "in_progress" : "pending";
        return
        [
            new(1, "Заява працівника", TaskStep(1)),
            new(2, "Підтвердження керівника", c.ManagerConfirmedAt is null ? "pending" : "done"),
            new(3, "Наказ про звільнення", c.OrderAckAt is null ? "pending" : "done"),
            new(4, "Обхідний лист", clearance),
            new(5, "Розрахунок", c.SettlementAckAt is null ? TaskStep(5) is "unknown" ? "pending" : TaskStep(5) : "done")
        ];
    }
}
