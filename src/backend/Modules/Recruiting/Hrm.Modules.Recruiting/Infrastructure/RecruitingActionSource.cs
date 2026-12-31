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
    public const string RequisitionRework = "recruiting.requisition-rework";
    public const string OfferApproval = "recruiting.offer-approval";
    public const string OfferSalary = "recruiting.offer-salary";
}

/// <summary>
/// Вхідні дії Recruiting: рішення керівника за кандидатом, погодження заявки на підбір і кроки погодження оферу. Джерело саме перевіряє дозвіл, область і
/// тогл, так само як ендпоінт дії (<c>DecideHandler</c>, <c>ApproveRequisitionHandler</c>): показується лише те, що можна виконати.
/// </summary>
internal sealed class RecruitingActionSource(
    RecruitingDbContext db, ICurrentUser user, IDataScope scope, IFeatureToggles toggles, ISettings settings, OfferApprovals approvals, TimeProvider time) : IPendingActionSource
{
    public const string ModuleName = "Recruiting";
    public const string RequisitionApprovalDays = "recruiting.requisition-approval-days";
    public const int DefaultRequisitionApprovalDays = 2;

    public const string OfferApprovalDays = "recruiting.offer-approval-days";
    public const int DefaultOfferApprovalDays = 2;

    public string Module => ModuleName;

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (user.UserId is not { } me || max <= 0) return PendingActionPage.Empty;
        // Ліміт — на джерело, не на вид дії: кожен вид дає свої перші max і справжні кількості, ліміт застосовується після об'єднання.
        return PendingActionOrder.Merge([await ManagerDecisions(me, max, ct), await RequisitionApprovals(me, max, ct), await RequisitionRework(me, max, ct), await OfferApprovals(me, max, ct), await OfferSalaries(max, ct)], max);
    }

    private static DateOnly ToKyivDate(DateTimeOffset at) => KyivCalendar.DateOf(at);

    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> ManagerDecisions(Guid me, int max, CancellationToken ct)
    {
        if (!user.Has(RecruitingPermissions.DecisionWrite) || !await toggles.IsEnabled(RecruitingFeatureKeys.Candidates, ct)) return ([], 0, 0);
        var allowed = await scope.DepartmentIds(RecruitingPermissions.DecisionWrite, ct);
        var ids = allowed.DepartmentIds.ToList();
        var now = time.GetUtcNow();
        var person = user.EmployeeId;

        // Заявка на етапі з notify_manager; керівник вакансії — як у Visibility.ManagesVacancy: автор заявки на підбір або керівник штатної одиниці. Мого рішення після входу на етап ще немає.
        var query = from a in db.Applications.AsNoTracking()
                    join s in db.Stages.AsNoTracking() on a.StageCode equals s.Code
                    join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                    join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                    where a.Status == ApplicationStatus.Active && s.NotifyManager && s.IsActive
                          && v.Status == VacancyStatus.Open
                          && (r.CreatedBy == me || (person != null && r.ManagerPersonId == person))
                          && (allowed.Unrestricted || ids.Contains(a.DepartmentId))
                          && !db.Decisions.Any(d => d.ApplicationId == a.Id && d.CreatedBy == me && d.CreatedAt >= a.StageEnteredAt)
                    orderby a.SlaDueAt == null, a.SlaDueAt, a.Id
                    select new { a.Id, v.Title, v.DepartmentName, a.SlaDueAt, a.CandidateId, a.DepartmentId, a.CreatedBy };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.SlaDueAt != null && x.SlaDueAt < now, ct);
        var rows = await query.Take(max).ToListAsync(ct);
        // Ім'я — лише там, де картка найму за посиланням відкриється саме цьому користувачеві (область, як у Visibility.Allows), а не за самою наявністю дозволу.
        var readable = await scope.DepartmentIds(RecruitingPermissions.CandidateRead, ct);
        var candidateIds = rows.Where(r => readable.Allows(r.DepartmentId) || (readable.Own && r.CreatedBy == me)).Select(r => r.CandidateId).Distinct().ToList();
        var names = await db.Candidates.AsNoTracking().Where(c => candidateIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.FullName, ct);
        return (rows.Select(x => new PendingAction(
            $"{RecruitingActionKinds.ManagerDecision}:{x.Id}", ModuleName, RecruitingActionKinds.ManagerDecision,
            "Рішення по кандидату", x.Title, x.DepartmentName,
            x.SlaDueAt is { } due ? ToKyivDate(due) : null, x.SlaDueAt is { } d && d < now, $"/recruiting/applications/{x.Id}", names.GetValueOrDefault(x.CandidateId))), total, overdue);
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
            .Where(r => r.Status == RequisitionStatus.Submitted && r.SubmittedAt != null && r.CreatedBy != me && r.EditedBy != me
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

    /// <summary>Повернуті на доопрацювання заявки автора: строк той самий, що на погодження, від дня повернення.</summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> RequisitionRework(Guid me, int max, CancellationToken ct)
    {
        if (!user.Has(RecruitingPermissions.RequisitionSubmit) || !await toggles.IsEnabled(RecruitingFeatureKeys.Requisitions, ct)) return ([], 0, 0);
        var days = Math.Max(0, await settings.Get(RequisitionApprovalDays, DefaultRequisitionApprovalDays, ct));
        var today = ToKyivDate(time.GetUtcNow());
        var overdueBefore = KyivCalendar.StartOf(today.AddDays(-days));
        var query = db.Requisitions.AsNoTracking().Where(r => r.Status == RequisitionStatus.Draft && r.ReturnedAt != null && r.CreatedBy == me);
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(r => r.ReturnedAt < overdueBefore, ct);
        var rows = await query.OrderBy(r => r.ReturnedAt).ThenBy(r => r.Id).Take(max)
            .Select(r => new { r.Id, r.PositionName, r.DepartmentName, ReturnedAt = r.ReturnedAt!.Value }).ToListAsync(ct);
        return (rows.Select(x =>
        {
            var due = ToKyivDate(x.ReturnedAt).AddDays(days);
            return new PendingAction($"{RecruitingActionKinds.RequisitionRework}:{x.Id}", ModuleName, RecruitingActionKinds.RequisitionRework,
                "Доопрацювати заявку на підбір", x.PositionName, x.DepartmentName, due, due < today, $"/recruiting/requisitions/{x.Id}");
        }), total, overdue);
    }

    /// <summary>
    /// Кроки погодження оферу, які може вирішити саме цей користувач (ті самі правила, що <c>Application.OfferApprovals.CanDecide</c>): запуски
    /// Processes про вакансію керівника не знають, тож показуємо їх звідси, а не як <c>processes.approval</c>.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> OfferApprovals(Guid me, int max, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(RecruitingFeatureKeys.Candidates, ct) || !await toggles.IsEnabled(RecruitingFeatureKeys.Offer, ct)) return ([], 0, 0);
        var manager = await scope.DepartmentIds(RecruitingPermissions.OfferApprove, ct);
        var salary = await scope.DepartmentIds(RecruitingPermissions.OfferApproveSalary, ct);
        var salaryRead = await SalaryScope.Load(scope, ct);
        var hrbp = await scope.DepartmentIds(RecruitingPermissions.OfferApproveHrbp, ct);
        bool asManager = user.Has(RecruitingPermissions.OfferApprove), asCnb = user.Has(RecruitingPermissions.OfferApproveSalary),
            asHrbp = user.Has(RecruitingPermissions.OfferApproveHrbp);
        if (!asManager && !asCnb && !asHrbp) return ([], 0, 0);
        List<Guid> managerIds = manager.DepartmentIds.ToList(), salaryIds = salary.DepartmentIds.ToList(), salaryReadIds = salaryRead.DepartmentIds.ToList(),
            hrbpIds = hrbp.DepartmentIds.ToList();
        var person = user.EmployeeId;
        var days = Math.Max(0, await settings.Get(OfferApprovalDays, DefaultOfferApprovalDays, ct));
        var today = ToKyivDate(time.GetUtcNow());

        // Оклад вніс я сам, а в області є інший C&B (Q-340): крок не мій, тож і в кількості його немає.
        var blocked = new List<Guid>();
        if (asCnb)
            foreach (var x in await (from s in db.OfferSteps.AsNoTracking()
                                     join o in db.Offers.AsNoTracking() on s.OfferId equals o.Id
                                     join a in db.Applications.AsNoTracking() on o.ApplicationId equals a.Id
                                     where s.Status == OfferStepStatuses.Pending && s.Kind == OfferStepKinds.Salary && o.Status == OfferStatuses.OnApproval && o.SalarySetBy == me
                                     select new { s.Id, Offer = o, a.VacancyId }).ToListAsync(ct))
                if (await approvals.BlockedAsSalaryAuthor(OfferStepKinds.Salary, x.Offer, x.VacancyId, ct)) blocked.Add(x.Id);

        var query = from s in db.OfferSteps.AsNoTracking()
                    join o in db.Offers.AsNoTracking() on s.OfferId equals o.Id
                    join a in db.Applications.AsNoTracking() on o.ApplicationId equals a.Id
                    join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                    join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                    where s.Status == OfferStepStatuses.Pending && o.Status == OfferStatuses.OnApproval && o.SubmittedAt != null && o.SubmittedBy != me
                          && a.Status == ApplicationStatus.Active && a.StageCode == StageCodes.Offer && !blocked.Contains(s.Id)
                          && ((asManager && s.Kind == OfferStepKinds.Manager && (manager.Unrestricted || managerIds.Contains(a.DepartmentId))
                               && (r.CreatedBy == me || (person != null && r.ManagerPersonId == person)))
                              || (asCnb && s.Kind == OfferStepKinds.Salary && (salary.Unrestricted || salaryIds.Contains(a.DepartmentId))
                                  && (salaryRead.Unrestricted || salaryReadIds.Contains(a.DepartmentId)))
                              || (asHrbp && s.Kind == OfferStepKinds.Hrbp && (hrbp.Unrestricted || hrbpIds.Contains(a.DepartmentId))))
                    select new { s.Id, o.ApplicationId, o.PositionName, v.DepartmentName, o.SubmittedAt };
        var overdueBefore = KyivCalendar.StartOf(today.AddDays(-days));
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.SubmittedAt < overdueBefore, ct);
        var rows = await query.OrderBy(x => x.SubmittedAt).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x =>
        {
            var due = ToKyivDate(x.SubmittedAt!.Value).AddDays(days);
            return new PendingAction($"{RecruitingActionKinds.OfferApproval}:{x.Id}", ModuleName, RecruitingActionKinds.OfferApproval,
                "Погодити офер", x.PositionName, x.DepartmentName, due, due < today, OfferProcess.Link(x.ApplicationId));
        }), total, overdue);
    }

    /// <summary>
    /// Чернетки оферів, які чекають окладу від C&amp;B (Q-340): лише там, де він може його внести (<c>OfferAccess.SalaryWritable</c>). Строк — як на
    /// погодження, від створення чернетки. Без ПІБ кандидата й суми.
    /// </summary>
    private async Task<(IEnumerable<PendingAction> Items, int Total, int Overdue)> OfferSalaries(int max, CancellationToken ct)
    {
        if (!user.Has(RecruitingPermissions.OfferSalary) || !user.Has(RecruitingPermissions.OfferRead)
            || !await toggles.IsEnabled(RecruitingFeatureKeys.Candidates, ct) || !await toggles.IsEnabled(RecruitingFeatureKeys.Offer, ct)) return ([], 0, 0);
        var write = await scope.DepartmentIds(RecruitingPermissions.OfferSalary, ct);
        var offers = await scope.DepartmentIds(RecruitingPermissions.OfferRead, ct);
        var read = await SalaryScope.Load(scope, ct);
        List<Guid> writeIds = write.DepartmentIds.ToList(), offerIds = offers.DepartmentIds.ToList(), readIds = read.DepartmentIds.ToList();
        var days = Math.Max(0, await settings.Get(OfferApprovalDays, DefaultOfferApprovalDays, ct));
        var today = ToKyivDate(time.GetUtcNow());
        var overdueBefore = KyivCalendar.StartOf(today.AddDays(-days));
        var query = from o in db.Offers.AsNoTracking()
                    join a in db.Applications.AsNoTracking() on o.ApplicationId equals a.Id
                    join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                    where o.Status == OfferStatuses.Draft && o.SalaryAmount == null && a.Status == ApplicationStatus.Active
                          && (write.Unrestricted || writeIds.Contains(a.DepartmentId)) && (offers.Unrestricted || offerIds.Contains(a.DepartmentId))
                          && (read.Unrestricted || readIds.Contains(a.DepartmentId))
                    select new { o.Id, o.ApplicationId, o.PositionName, v.DepartmentName, o.CreatedAt };
        var total = await query.CountAsync(ct);
        var overdue = await query.CountAsync(x => x.CreatedAt < overdueBefore, ct);
        var rows = await query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).Take(max).ToListAsync(ct);
        return (rows.Select(x =>
        {
            var due = ToKyivDate(x.CreatedAt).AddDays(days);
            return new PendingAction($"{RecruitingActionKinds.OfferSalary}:{x.Id}", ModuleName, RecruitingActionKinds.OfferSalary,
                "Внести оклад в офер", x.PositionName, x.DepartmentName, due, due < today, OfferProcess.Link(x.ApplicationId));
        }), total, overdue);
    }
}
