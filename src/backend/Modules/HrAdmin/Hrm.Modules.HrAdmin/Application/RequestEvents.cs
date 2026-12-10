using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Результат процесу (рішення ручного рушія чи BPMS) → запит. Ідемпотентно: запит, що вже має результат чи скасований, не змінюється.
/// Inbox-запис іде з єдиним <c>SaveChanges</c> цього обробника (HrAdminDbContext у конструкторі, правило власності IdempotencyScope).
/// Не залежить від тоглу <c>hr-requests</c>: запуск уже існує, його результат не має загубитися.
/// </summary>
internal sealed class ProcessCompletedHandler(HrAdminDbContext db, RequestWorkflow workflow, IProcessEngine engine)
    : IIntegrationEventHandler<ProcessCompleted>
{
    public async Task Handle(ProcessCompleted evt, CancellationToken ct)
    {
        if (evt.SourceModule != HrAdminProcess.SourceModule) return;
        if (evt.Outcome is not (ProcessOutcomes.Approved or ProcessOutcomes.Rejected)) return;
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == evt.CorrelationId, ct);
        if (r is null || (r.ProcessRunId is { } run && run != evt.RunId)) return;
        var type = await db.Types.AsNoTracking().FirstOrDefaultAsync(t => t.Code == r.TypeCode, ct);
        if (type is null) return;
        // Звільнення без процесу звільнення не погоджуємо: результат чекає на запуску, hr-requests-sync застосує його, коли тогли повернуть.
        if (await workflow.ApprovalBlocked(type, evt.Outcome, ct)) return;
        var info = (await engine.Get([evt.RunId], ct)).FirstOrDefault();
        if (!workflow.Apply(r, type, evt.Outcome, evt.DecidedByUserId, evt.CompletedAt, info?.DecisionComment, evt.RunId)) return;
        db.Touch(r);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Дані для повідомлень Notifications: без ПІБ суб'єкта, сум, причин і коментарів.</summary>
internal sealed class HrRequestNoticeDirectory(HrAdminDbContext db) : IHrRequestNoticeDirectory
{
    public async Task<HrRequestNotice?> Get(Guid requestId, CancellationToken ct = default)
    {
        var row = await db.Requests.AsNoTracking().Where(r => r.Id == requestId)
            .Join(db.Types, r => r.TypeCode, t => t.Code, (r, t) => new { r, t }).FirstOrDefaultAsync(ct);
        return row is null
            ? null
            : new HrRequestNotice(row.r.Id, HrRequestNumber.Format(row.r.Number), row.t.Code, row.t.Name, row.r.Status, row.t.DecidePermission, row.r.DepartmentId,
                row.r.DepartmentName, row.r.InitiatorUserId, row.r.HandlerUserId, row.t.IsRestricted, row.r.SubjectUserId, row.r.SubjectPersonId);
    }
}
