using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Infrastructure;

public static class RecruitingActionKinds
{
    public const string ManagerDecision = "recruiting.manager-decision";
    public const string RequisitionApproval = "recruiting.requisition-approval";
}

/// <summary>
/// Вхідні дії Recruiting: рішення керівника за кандидатом і погодження заявки на підбір. Джерело саме перевіряє дозвіл, область і
/// тогл, так само як ендпоінт дії (<c>DecideHandler</c>, <c>ApproveRequisitionHandler</c>): показується лише те, що можна виконати.
/// </summary>
internal sealed class RecruitingActionSource(
    RecruitingDbContext db, ICurrentUser user, IDataScope scope, IFeatureToggles toggles, ISettings settings, TimeProvider time) : IPendingActionSource
{
    public const string ModuleName = "Recruiting";
    public const string RequisitionApprovalDays = "recruiting.requisition-approval-days";
    public const int DefaultRequisitionApprovalDays = 2;

    public string Module => ModuleName;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        // Ліміт — на джерело, не на вид дії: кожен вид дає свої перші max і справжні кількості, ліміт застосовується після об'єднання.
        return PendingActionOrder.Merge([await ManagerDecisions(me, max, ct), await RequisitionApprovals(me, max, ct)], max);
    }

    private static DateOnly ToKyivDate(DateTimeOffset at) => KyivCalendar.DateOf(at);

    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ManagerDecisions(Guid me, int max, CancellationToken ct)
    {
        if (!user.Has(RecruitingPermissions.DecisionWrite) || !await toggles.IsEnabled(RecruitingFeatureKeys.Candidates, ct)) return ([], 0, 0);
        var allowed = await scope.DepartmentIds(RecruitingPermissions.DecisionWrite, ct);
        var ids = allowed.DepartmentIds.ToList();
        var now = time.GetUtcNow();

        // Заявка на етапі з notify_manager, вакансія — за моєю заявкою на підбір, мого рішення після входу на етап ще немає.
        var query = from a in db.Applications.AsNoTracking()
                    join s in db.Stages.AsNoTracking() on a.StageCode equals s.Code
                    join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                    join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                    where a.Status == ApplicationStatus.Active && s.NotifyManager && s.IsActive
                          && v.Status == VacancyStatus.Open && r.CreatedBy == me
                          && (allowed.Unrestricted || ids.Contains(a.DepartmentId))
                          && !db.Decisions.Any(d => d.ApplicationId == a.Id && d.CreatedBy == me && d.CreatedAt >= a.StageEnteredAt)
                    orderby a.SlaDueAt == null, a.SlaDueAt, a.Id
                    select new { a.Id, v.Title, v.DepartmentName, a.SlaDueAt };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.SlaDueAt != null && x.SlaDueAt < now, ct);
        var rows = await query.Take(max).ToListAsync(ct);
        return (rows.Select(x => new PendingAction(
            $"{RecruitingActionKinds.ManagerDecision}:{x.Id}", ModuleName, RecruitingActionKinds.ManagerDecision,
            "Рішення по кандидату", x.Title, x.DepartmentName,
            x.SlaDueAt is { } due ? ToKyivDate(due) : null, x.SlaDueAt is { } d && d < now, $"/recruiting/applications/{x.Id}")), total, overdue);
    }

    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> RequisitionApprovals(Guid me, int max, CancellationToken ct)
    {
        if (!user.Has(RecruitingPermissions.RequisitionApprove) || !await toggles.IsEnabled(RecruitingFeatureKeys.Requisitions, ct)) return ([], 0, 0);
        var allowed = await scope.DepartmentIds(RecruitingPermissions.RequisitionApprove, ct);
        var ids = allowed.DepartmentIds.ToList();
        var days = Math.Max(0, await settings.Get(RequisitionApprovalDays, DefaultRequisitionApprovalDays, ct));
        var today = ToKyivDate(time.GetUtcNow());

        // Область рішення — лише підрозділи (власна область не погоджує); власну заявку погодити не можна.
        var query = db.Requisitions.AsNoTracking()
            .Where(r => r.Status == RequisitionStatus.Submitted && r.SubmittedAt != null && r.CreatedBy != me
                        && (allowed.Unrestricted || ids.Contains(r.DepartmentId)));
        // Строк — київський день подання + days: прострочено, коли він раніше за сьогодні, тобто подано до початку київської доби (today − days).
        var overdueBefore = KyivCalendar.StartOf(today.AddDays(-days));
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(r => r.SubmittedAt < overdueBefore, ct);
        var rows = await query.OrderBy(r => r.SubmittedAt).ThenBy(r => r.Id).Take(max)
            .Select(r => new { r.Id, r.PositionName, r.DepartmentName, SubmittedAt = r.SubmittedAt!.Value })
            .ToListAsync(ct);
        return (rows.Select(x =>
        {
            var due = ToKyivDate(x.SubmittedAt).AddDays(days);
            return new PendingAction(
                $"{RecruitingActionKinds.RequisitionApproval}:{x.Id}", ModuleName, RecruitingActionKinds.RequisitionApproval,
                "Погодити заявку на підбір", x.PositionName, x.DepartmentName, due, due < today, $"/recruiting/requisitions/{x.Id}");
        }), total, overdue);
    }
}
