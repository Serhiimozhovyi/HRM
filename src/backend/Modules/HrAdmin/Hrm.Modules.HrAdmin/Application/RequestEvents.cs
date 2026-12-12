using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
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
        if (!workflow.Apply(r, type, evt.Outcome, evt.DecidedByUserId, evt.CompletedAt, info?.DecisionComment, evt.RunId, await workflow.HandoverOn(type, ct),
                await workflow.HrEventOn(r, type, evt.Outcome, ct))) return;
        db.Touch(r);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (DecisionRules.IsHrEventDuplicate(ex))
        {
            // Подію з цього запиту вже відкрив паралельний шлях (рішення в HRM, звірка): результат застосовано, повтор нічого не змінює.
            db.ChangeTracker.Clear();
        }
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

/// <summary>
/// Порт для Development (ADR-0018, TDD «Погоджені запити HR на навчання»). Кожен виклик зберігає окремо; ідемпотентний, закритий запит не змінює.
/// Зміст форми — лише назва, провайдер, формат і дати: мета й вартість назовні не йдуть.
/// </summary>
internal sealed class HrTrainingRequests(HrAdminDbContext db, RequestCrypto crypto, TimeProvider time) : IHrTrainingRequests
{
    public async Task<HrTrainingRequestInfo?> Get(Guid requestId, CancellationToken ct = default)
    {
        var r = await db.Requests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == requestId && x.TypeCode == HrRequestTypes.Training, ct);
        if (r is null || string.IsNullOrEmpty(r.Payload)) return null;
        var form = System.Text.Json.JsonSerializer.Deserialize<TrainingForm>(crypto.Unprotect(r.Id, "payload", r.Payload), System.Text.Json.JsonSerializerOptions.Web);
        if (form is null) return null;
        return new HrTrainingRequestInfo(r.Id, HrRequestNumber.Format(r.Number), r.SubjectPersonId, r.SubjectEmploymentId, r.DepartmentId, r.InitiatorUserId,
            (form.Program ?? "").Trim(), string.IsNullOrWhiteSpace(form.Provider) ? null : form.Provider.Trim(), form.Format ?? "external", form.DateFrom, form.DateTo, r.Status,
            r.Status == HrRequestStatuses.Approved && r.Handover == RequestHandovers.Development);
    }

    public async Task Complete(Guid requestId, Guid assignmentId, Guid byUserId, CancellationToken ct = default)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null) return;
        var now = time.GetUtcNow();
        if (!r.CompleteByDevelopment(now, byUserId)) return;
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.Done, HrRequestStatuses.Approved, HrRequestStatuses.Done, byUserId, now, new { handedOver = "development" }));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
    }

    public async Task Release(Guid requestId, Guid byUserId, CancellationToken ct = default)
    {
        var r = await db.Requests.FirstOrDefaultAsync(x => x.Id == requestId, ct);
        if (r is null || !r.ReturnHandover()) return;
        db.Events.Add(new HrRequestEvent(r.Id, RequestEventKinds.HandoverReturned, r.Status, r.Status, byUserId, time.GetUtcNow(), new { reason = "returned" }));
        db.Touch(r);
        await db.SaveChangesAsync(ct);
    }
}
