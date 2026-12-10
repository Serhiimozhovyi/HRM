using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Processes.Domain;
using Hrm.Modules.Processes.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Processes.Application;

/// <summary>Запуск у списку адміністратора: без змісту процесу (лише тема без ПІБ, коди помилок).</summary>
public sealed record ProcessRunDto(
    Guid Id, string ProcessKey, string SourceModule, string Engine, string Status, int Attempts, string? LastError, DateTimeOffset? NextAttemptAt,
    string Title, string Subject, string Link, DateTimeOffset CreatedAt, bool Attention);

public sealed record ListProcessRunsQuery(bool Attention) : IQuery<IReadOnlyList<ProcessRunDto>>;

internal sealed class ListProcessRunsHandler(ProcessesDbContext db, ISettings settings) : IQueryHandler<ListProcessRunsQuery, IReadOnlyList<ProcessRunDto>>
{
    public async Task<IReadOnlyList<ProcessRunDto>> Handle(ListProcessRunsQuery query, CancellationToken ct)
    {
        var after = Math.Max(1, await settings.Get(ProcessesSettings.BpmsAlertAfter, ProcessesSettings.DefaultBpmsAlertAfter, ct));
        var q = db.Runs.AsNoTracking().Where(r => r.Engine == ProcessEngines.Bpms && (r.Status == ProcessRunStatuses.Starting || r.Status == ProcessRunStatuses.Running));
        if (query.Attention) q = q.Where(r => r.Status == ProcessRunStatuses.Starting && r.Attempts >= after);
        var rows = await q.OrderByDescending(r => r.Id).Take(100).ToListAsync(ct);
        return rows.Select(r => new ProcessRunDto(r.Id, r.ProcessKey, r.SourceModule, r.Engine, r.Status, r.Attempts, r.LastError, r.NextAttemptAt, r.Title,
            r.Subject, r.Link, r.CreatedAt, r.Status == ProcessRunStatuses.Starting && r.Attempts >= after)).ToList();
    }
}

public sealed record FallbackManualCommand(Guid RunId) : ICommand<ProcessRunDto>;

/// <summary>Запасний шлях ADR-0011: запуск BPMS, що не стартував, переходить на ручне погодження (вхідні <c>processes.approval</c>).</summary>
internal sealed class FallbackManualHandler(ProcessesDbContext db, ICurrentUser user, TimeProvider time)
    : ICommandHandler<FallbackManualCommand, ProcessRunDto>
{
    public async Task<ProcessRunDto> Handle(FallbackManualCommand command, CancellationToken ct)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == command.RunId, ct) ?? throw ProcessErrors.NotFound();
        if (run.Engine != ProcessEngines.Bpms || !run.IsOpen)
            throw new AppException("run_not_bpms", "Перевести на ручне погодження можна лише відкритий запуск BPMS.", 409);
        run.FallbackToManual();
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.FallbackManual, user.UserId, time.GetUtcNow()));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new AppException("concurrent_update", "Запуск змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
        return new ProcessRunDto(run.Id, run.ProcessKey, run.SourceModule, run.Engine, run.Status, run.Attempts, run.LastError, run.NextAttemptAt, run.Title,
            run.Subject, run.Link, run.CreatedAt, false);
    }
}

public sealed record StubCompleteCommand(Guid RunId, bool Approve, string? Comment) : ICommand<ProcessRunDto>;

/// <summary>Імітація відповіді BPMS (лише Local і Testing, коли клієнт — заглушка): те саме, що пізніше зробить вебхук, через <see cref="ProcessCallbackSink"/>.</summary>
internal sealed class StubCompleteHandler(ProcessesDbContext db, ProcessCallbackSink sink) : ICommandHandler<StubCompleteCommand, ProcessRunDto>
{
    public async Task<ProcessRunDto> Handle(StubCompleteCommand command, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == command.RunId, ct) ?? throw ProcessErrors.NotFound();
        if (run.Engine != ProcessEngines.Bpms || run.ExternalId is not { } external)
            throw new AppException("run_not_bpms", "Запуск не веде BPMS або ще не прийнятий ним.", 409);
        // Хто «погодив» у BPMS, HRM не знає: рішення без користувача (як і справжній вебхук).
        await sink.Complete(external, command.Approve ? ProcessOutcomes.Approved : ProcessOutcomes.Rejected, null, command.Comment, ct);
        db.ChangeTracker.Clear();
        var fresh = await db.Runs.AsNoTracking().FirstAsync(r => r.Id == command.RunId, ct);
        return new ProcessRunDto(fresh.Id, fresh.ProcessKey, fresh.SourceModule, fresh.Engine, fresh.Status, fresh.Attempts, fresh.LastError, fresh.NextAttemptAt,
            fresh.Title, fresh.Subject, fresh.Link, fresh.CreatedAt, false);
    }
}
