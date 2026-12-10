using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Onboarding.Application;

/// <summary>
/// HR Admin → Onboarding: погоджений запит на звільнення (<c>hr-requests.dismissal-approved</c>) створює справу звільнення
/// (<c>source = hradmin</c>). Ідемпотентно за <c>request_id</c> (унікальний індекс). Якщо на ці трудові відносини вже є активна справа,
/// нова не створюється: до наявної пишеться <c>request_linked</c>, а кадровик отримує дію «запит HR: справа звільнення вже є».
/// Керівник справи — ініціатор запиту, якщо він не HRBP підрозділу; інакше керівник штатної одиниці (як у ручному створенні).
/// Inbox-запис іде з єдиним <c>SaveChanges</c> цього обробника (OnboardingDbContext у конструкторі).
/// </summary>
internal sealed class HrDismissalApprovedHandler(
    OnboardingDbContext db, ExitBuilder exitBuilder, CaseBuilder builder, IFeatureToggles toggles, IEmployeeDirectory employees, IOrgDirectory org,
    IAccessDirectory directory, IHrRequestNoticeDirectory requests, TimeProvider time, ILogger<HrDismissalApprovedHandler> logger)
    : IIntegrationEventHandler<HrDismissalApproved>
{
    public async Task Handle(HrDismissalApproved evt, CancellationToken ct)
    {
        // Без процесу звільнення справу створити нікуди. Не кидаємо (outbox після 10 спроб поклав би подію в dead-letter) і нічого не пишемо:
        // HR Admin не погоджує звільнення, поки процес вимкнено, а якщо тогл вимкнули між погодженням і доставкою, hr-requests-sync побачить
        // через IDismissalCaseLookup, що справи немає, і надішле подію знову, коли тогли повернуть.
        if (!await toggles.IsEnabled(OnboardingModule.ModuleFeature.Key, ct) || !await toggles.IsEnabled(OnboardingModule.OffboardingFeature.Key, ct))
        {
            logger.LogWarning("Запит HR {RequestId}: процес звільнення вимкнено, справу не створено (повтор — hr-requests-sync)", evt.RequestId);
            return;
        }
        if (await db.ExitCases.AnyAsync(c => c.RequestId == evt.RequestId, ct)) return;

        var employment = await employees.GetEmployment(evt.EmploymentId, ct);
        if (employment is null)
        {
            logger.LogWarning("Запит HR {RequestId}: трудові відносини не знайдено, справу звільнення не створено", evt.RequestId);
            return;
        }
        var notice = await requests.Get(evt.RequestId, ct);
        var now = time.GetUtcNow();

        var active = await db.ExitCases.FirstOrDefaultAsync(c => c.EmploymentId == employment.EmploymentId && (c.Status == ExitStatuses.InProgress || c.Status == ExitStatuses.Separated), ct);
        if (active is not null)
        {
            if (active.LinkedRequestId is null) active.LinkRequest(evt.RequestId, notice?.Number ?? "");
            ExitLog.Add(db, active.Id, "request_linked", null, now, new { requestId = evt.RequestId });
            db.Touch(active);
            await db.SaveChangesAsync(ct);
            return;
        }

        var today = Kyiv.Today(time);
        var lastDay = evt.LastDay < today ? today : evt.LastDay;
        if (ExitRules.ValidateLastDay(lastDay, today) is not null) lastDay = today;

        var info = await employees.GetCard(employment.PersonId, ct);
        var leaverUser = await directory.FindUserByEmployee(employment.PersonId, ct);
        var manager = await Manager(evt, employment, leaverUser, ct);
        var templateId = await ExitRulesHelper.SelectTemplate(db, builder, employment.PositionId, employment.DepartmentId, ct);
        var c = ExitCase.Create(ExitSources.HrAdmin, null, employment.PersonId, employment.EmploymentId, info?.FullName ?? "—", leaverUser, employment.DepartmentId,
            employment.DepartmentName, employment.PositionId, employment.PositionName, manager, templateId, lastDay, null, null);
        c.FromRequest(evt.RequestId);
        db.ExitCases.Add(c);
        await exitBuilder.AddTasks(c, templateId, ct);
        if (await toggles.IsEnabled(OnboardingFeatureKeys.ExitInterview, ct)) c.RaiseInterviewInvited();
        ExitLog.Add(db, c.Id, "created", null, now, new { source = c.Source, requestId = evt.RequestId, templateId, lastDay });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельна доставка події (чи ручне створення) вже дала справу.
            db.ChangeTracker.Clear();
        }
    }

    private async Task<Guid?> Manager(HrDismissalApproved evt, EmploymentInfo employment, Guid? leaverUser, CancellationToken ct)
    {
        var initiatorIsHrbp = (await directory.FindUsersByRole("hrbp", employment.DepartmentId, ct)).Any(u => u.UserId == evt.InitiatorUserId);
        Guid? manager = initiatorIsHrbp ? null : evt.InitiatorUserId;
        if (manager is null)
        {
            var unit = await org.GetStaffingUnit(employment.StaffingUnitId, ct);
            if (unit?.ManagerPersonId is { } managerPerson && managerPerson != employment.PersonId) manager = await directory.FindUserByEmployee(managerPerson, ct);
        }
        return manager is { } m && m == leaverUser ? null : manager;
    }
}

/// <summary>
/// Порт HR Admin (<see cref="IDismissalCaseLookup"/>): запити, для яких справа звільнення вже є — створена за запитом (<c>request_id</c>), пов'язана з
/// наявною (<c>linked_request_id</c>) або позначена подією <c>request_linked</c> (справа вже мала інший пов'язаний запит).
/// </summary>
internal sealed class DismissalCaseLookup(OnboardingDbContext db) : IDismissalCaseLookup
{
    public async Task<IReadOnlyCollection<Guid>> WithCase(IReadOnlyCollection<Guid> requestIds, CancellationToken ct = default)
    {
        if (requestIds.Count == 0) return [];
        var ids = requestIds.Distinct().ToList();
        var found = new HashSet<Guid>();
        foreach (var c in await db.ExitCases.AsNoTracking().Where(c => (c.RequestId != null && ids.Contains(c.RequestId.Value)) || (c.LinkedRequestId != null && ids.Contains(c.LinkedRequestId.Value)))
                     .Select(c => new { c.RequestId, c.LinkedRequestId }).ToListAsync(ct))
        {
            if (c.RequestId is { } r) found.Add(r);
            if (c.LinkedRequestId is { } l) found.Add(l);
        }
        var rest = ids.Where(i => !found.Contains(i)).Select(i => i.ToString()).ToArray();
        if (rest.Length > 0)
            foreach (var linked in await db.Database.SqlQuery<Guid>(
                         $"select distinct (data->>'requestId')::uuid as \"Value\" from onboard.exit_case_event where kind = 'request_linked' and data->>'requestId' = any({rest})").ToListAsync(ct))
                found.Add(linked);
        return found.Where(ids.Contains).ToList();
    }
}
