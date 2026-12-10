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
    string Title, string Subject, string Link, DateTimeOffset CreatedAt, bool Attention, bool CancelRequested);

/// <summary>Запуски BPMS, що потребують уваги: BPMS не прийняв запуск чи скасування після N спроб.</summary>
internal static class RunAttention
{
    public static IQueryable<ProcessRun> Of(IQueryable<ProcessRun> runs, int after) =>
        runs.Where(r => r.Engine == ProcessEngines.Bpms && r.Attempts >= after
            && (r.Status == ProcessRunStatuses.Starting || (r.Status == ProcessRunStatuses.Running && r.CancelRequestedAt != null)));

    public static bool Is(ProcessRun r, int after) =>
        r.Engine == ProcessEngines.Bpms && r.Attempts >= after
        && (r.Status == ProcessRunStatuses.Starting || (r.Status == ProcessRunStatuses.Running && r.CancelRequestedAt != null));

    public static ProcessRunDto Dto(ProcessRun r, bool attention) =>
        new(r.Id, r.ProcessKey, r.SourceModule, r.Engine, r.Status, r.Attempts, r.LastError, r.NextAttemptAt, r.Title, r.Subject, r.Link, r.CreatedAt, attention,
            r.CancelRequestedAt is not null);
}

public sealed record ListProcessRunsQuery(bool Attention) : IQuery<IReadOnlyList<ProcessRunDto>>;

/// <summary>Відкриті запуски BPMS; запуски, де користувач ініціатор чи виключений (суб'єкт), не показуються.</summary>
internal sealed class ListProcessRunsHandler(ProcessesDbContext db, ISettings settings, ICurrentUser user) : IQueryHandler<ListProcessRunsQuery, IReadOnlyList<ProcessRunDto>>
{
    public async Task<IReadOnlyList<ProcessRunDto>> Handle(ListProcessRunsQuery query, CancellationToken ct)
    {
        var me = user.UserId ?? throw new ForbiddenException();
        var after = Math.Max(1, await settings.Get(ProcessesSettings.BpmsAlertAfter, ProcessesSettings.DefaultBpmsAlertAfter, ct));
        var q = db.Runs.AsNoTracking().Where(r => r.Engine == ProcessEngines.Bpms && (r.Status == ProcessRunStatuses.Starting || r.Status == ProcessRunStatuses.Running)
            && r.InitiatorUserId != me && !r.ExcludedUserIds.Contains(me));
        if (query.Attention) q = RunAttention.Of(q, after);
        var rows = await q.OrderByDescending(r => r.Id).Take(100).ToListAsync(ct);
        return rows.Select(r => RunAttention.Dto(r, RunAttention.Is(r, after))).ToList();
    }
}

public sealed record FallbackManualCommand(Guid RunId) : ICommand<ProcessRunDto>;

/// <summary>Запасний шлях ADR-0011: запуск BPMS, що не стартував, переходить на ручне погодження (вхідні <c>processes.approval</c>).</summary>
internal sealed class FallbackManualHandler(ProcessesDbContext db, ICurrentUser user, TimeProvider time)
    : ICommandHandler<FallbackManualCommand, ProcessRunDto>
{
    public async Task<ProcessRunDto> Handle(FallbackManualCommand command, CancellationToken ct)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == command.RunId, ct);
        if (run is null || user.UserId is not { } me || run.Excludes(me)) throw ProcessErrors.NotFound();
        // Лише запуск, який BPMS ще не прийняв: прийнятий уже йде в BPMS, і друге (ручне) погодження дало б два рішення.
        if (run.Engine != ProcessEngines.Bpms || run.Status != ProcessRunStatuses.Starting)
            throw new AppException("run_not_starting", "Перевести на ручне погодження можна лише запуск, який BPMS ще не прийняв.", 409);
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
        return RunAttention.Dto(run, false);
    }
}

public sealed record StubCompleteCommand(Guid RunId, bool Approve, string? Comment) : ICommand<ProcessRunDto>;

/// <summary>Імітація відповіді BPMS (лише Local і Testing, коли клієнт — заглушка): те саме, що пізніше зробить вебхук, через <see cref="ProcessCallbackSink"/>.</summary>
internal sealed class StubCompleteHandler(ProcessesDbContext db, ProcessCallbackSink sink, ICurrentUser user) : ICommandHandler<StubCompleteCommand, ProcessRunDto>
{
    public async Task<ProcessRunDto> Handle(StubCompleteCommand command, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == command.RunId, ct);
        if (run is null || user.UserId is not { } me || run.ExcludedUserIds.Contains(me)) throw ProcessErrors.NotFound();
        if (run.Engine != ProcessEngines.Bpms || run.ExternalId is not { } external)
            throw new AppException("run_not_bpms", "Запуск не веде BPMS або ще не прийнятий ним.", 409);
        // Хто «погодив» у BPMS, HRM не знає: рішення без користувача (як і справжній вебхук).
        await sink.Complete(external, command.Approve ? ProcessOutcomes.Approved : ProcessOutcomes.Rejected, null, command.Comment, ct);
        db.ChangeTracker.Clear();
        var fresh = await db.Runs.AsNoTracking().FirstAsync(r => r.Id == command.RunId, ct);
        return RunAttention.Dto(fresh, false);
    }
}
