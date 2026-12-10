using System.Text.Json;
using Hrm.Modules.Processes.Contracts;
using Hrm.Modules.Processes.Domain;
using Hrm.Modules.Processes.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Processes.Application;

public static class ProcessesSettings
{
    public const string BpmsKeys = "processes.bpms-keys";
    public const string BpmsAlertAfter = "processes.bpms-alert-after";
    public const int DefaultBpmsAlertAfter = 5;
    public const string RetentionDays = "processes.retention-days";
    public const int DefaultRetentionDays = 1095;
}

/// <summary>Вибір рушія (ADR-0016): BPMS лише коли тогл увімкнено, ключ є в Settings <c>processes.bpms-keys</c> і клієнт BPMS зареєстровано.</summary>
public static class EngineChoice
{
    public static string Choose(bool toggleOn, string keysSetting, string processKey, bool clientAvailable)
    {
        if (!toggleOn || !clientAvailable) return ProcessEngines.Manual;
        var keys = keysSetting.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return keys.Contains(processKey, StringComparer.Ordinal) ? ProcessEngines.Bpms : ProcessEngines.Manual;
    }
}

internal static class RunCrypto
{
    public static string Context(Guid runId) => $"proc.process_run:{runId}:decision_comment";
}

internal static class ProcessErrors
{
    public static NotFoundException NotFound() => new("run_not_found", "Запуск процесу не знайдено.");
}

/// <summary>
/// <see cref="IProcessEngine"/> для модулів-власників: ручний рушій і BPMS за одним входом. Рушій фіксується в запуску на все його життя.
/// Власник зберігає свій стан першим, потім кличе порт (ADR-0016): <c>Start</c> і <c>Cancel</c> ідемпотентні.
/// </summary>
internal sealed class ProcessEngine(
    ProcessesDbContext db, IFeatureToggles toggles, ISettings settings, IFieldProtector protector, IEnumerable<IBpmsClient> bpms, TimeProvider time,
    ILogger<ProcessEngine> logger) : IProcessEngine
{
    private IBpmsClient? Client => bpms.FirstOrDefault();

    public async Task<ProcessStarted> Start(ProcessStart start, CancellationToken ct = default)
    {
        Validate(start);
        var existing = await Find(start, ct);
        if (existing is not null) return new ProcessStarted(existing.Id, existing.Engine, existing.Status);

        var engine = EngineChoice.Choose(await toggles.IsEnabled(ProcessesFeatureKeys.Bpms, ct), await settings.Get(ProcessesSettings.BpmsKeys, "", ct),
            start.ProcessKey, Client is not null);
        var run = ProcessRun.Create(start, engine);
        var now = time.GetUtcNow();
        db.Runs.Add(run);
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Started, start.InitiatorUserId, now, new { engine }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Паралельний Start тієї самої пари (джерело, кореляція): ідемпотентність.
            db.ChangeTracker.Clear();
            var raced = await Find(start, ct);
            if (raced is null) throw;
            return new ProcessStarted(raced.Id, raced.Engine, raced.Status);
        }
        if (engine == ProcessEngines.Bpms) await TryStartBpms(run, ct);
        return new ProcessStarted(run.Id, run.Engine, run.Status);
    }

    /// <summary>Спроба запуску в BPMS. Збій лишає запуск у <c>starting</c>: повторює джоба <c>processes-sync</c> (без тексту відповіді в журналі).</summary>
    public async Task TryStartBpms(ProcessRun run, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var client = Client;
        try
        {
            if (client is null) throw new InvalidOperationException("bpms_client_missing");
            var data = JsonSerializer.Deserialize<Dictionary<string, string>>(run.DataJson, JsonSerializerOptions.Web) ?? [];
            var result = await client.Start(new BpmsStartRequest(run.ProcessKey, run.Id, run.CorrelationId, data), ct);
            run.BpmsStarted(result.ExternalId);
            db.Events.Add(new RunEvent(run.Id, RunEventKinds.BpmsStarted, null, now, new { attempt = run.Attempts + 1 }));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            run.BpmsFailed("bpms_unavailable", now);
            db.Events.Add(new RunEvent(run.Id, RunEventKinds.BpmsError, null, now, new { code = run.LastError, attempts = run.Attempts }));
            logger.LogWarning("Запуск {RunId} не прийнято BPMS ({ErrorType}); повтор {Next:O}", run.Id, ex.GetType().Name, run.NextAttemptAt);
        }
        db.Touch(run);
        await db.SaveChangesAsync(ct);
    }

    public async Task Cancel(Guid runId, CancellationToken ct = default)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || !run.IsOpen) return;
        var now = time.GetUtcNow();
        if (run.Engine == ProcessEngines.Bpms && run.ExternalId is { } external && Client is { } client)
        {
            try { await client.Cancel(external, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Скасування в BPMS не вдалося: запуск лишається відкритим, повтор — джоба власника (hr-requests-sync).
                logger.LogWarning("Скасування запуску {RunId} у BPMS не вдалося ({ErrorType})", run.Id, ex.GetType().Name);
                throw;
            }
        }
        run.Complete(ProcessOutcomes.Cancelled, null, null, now);
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Cancelled, null, now));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Паралельно завершили (рішення): скасовувати вже нічого.
            db.ChangeTracker.Clear();
        }
    }

    public async Task<IReadOnlyList<ProcessRunInfo>> Get(IReadOnlyCollection<Guid> runIds, CancellationToken ct = default)
    {
        if (runIds.Count == 0) return [];
        var rows = await db.Runs.AsNoTracking().Where(r => runIds.Contains(r.Id)).ToListAsync(ct);
        return rows.Select(r => new ProcessRunInfo(r.Id, r.Engine, r.Status, r.Outcome, r.AssigneeUserId, r.ClaimedAt, r.DecidedByUserId, r.DecidedAt,
            string.IsNullOrEmpty(r.DecisionComment) ? null : protector.Unprotect(r.DecisionComment, RunCrypto.Context(r.Id)), r.CompletedAt)).ToList();
    }

    public async Task Purge(Guid runId, CancellationToken ct = default)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.PurgedAt is not null) return;
        run.Purge(time.GetUtcNow());
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Purged, null, time.GetUtcNow()));
        await db.SaveChangesAsync(ct);
    }

    private Task<ProcessRun?> Find(ProcessStart start, CancellationToken ct) =>
        db.Runs.FirstOrDefaultAsync(r => r.SourceModule == start.SourceModule && r.CorrelationId == start.CorrelationId, ct);

    private static void Validate(ProcessStart start)
    {
        if (string.IsNullOrWhiteSpace(start.ProcessKey) || start.ProcessKey.Length > 100) throw new AppException("invalid_process_start", "Ключ процесу некоректний.");
        if (string.IsNullOrWhiteSpace(start.SourceModule) || start.SourceModule.Length > 50) throw new AppException("invalid_process_start", "Модуль-власник некоректний.");
        if (string.IsNullOrWhiteSpace(start.DecidePermission) || start.DecidePermission.Length > 100)
            throw new AppException("invalid_process_start", "Дозвіл на рішення некоректний.");
        if (string.IsNullOrWhiteSpace(start.Title) || start.Title.Length > 300 || start.Subject.Length > 500)
            throw new AppException("invalid_process_start", "Назва чи тема запуску некоректні.");
        if (!start.Link.StartsWith('/') || start.Link.Length > 300) throw new AppException("invalid_process_start", "Посилання має бути маршрутом застосунку.");
        if (ProcessStartRules.Check(start.Data) is { Count: > 0 } errors) throw new AppException("invalid_process_data", errors[0]);
    }
}

/// <summary>
/// Крок ручного рушія: «погоджено / відхилено». Дозвіл і область — <c>DecidePermission</c> і підрозділ запуску через <see cref="IDataScope"/>
/// поточного користувача; ініціатор свій запуск не вирішує (принцип чотирьох очей); відхилення потребує коментаря.
/// </summary>
internal sealed class ManualApprovals(ProcessesDbContext db, ICurrentUser user, IDataScope scope, IFieldProtector protector, TimeProvider time)
    : IManualApprovals
{
    public async Task<bool> CanDecide(Guid runId, CancellationToken ct = default)
    {
        var run = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Engine != ProcessEngines.Manual || run.Status != ProcessRunStatuses.Running) return false;
        if (user.UserId is not { } me || me == run.InitiatorUserId) return false;
        return await InScope(run, ct) && (run.AssigneeUserId is null || run.AssigneeUserId == me);
    }

    public async Task<ManualStepResult> Claim(Guid runId, CancellationToken ct = default)
    {
        var (run, me) = await Load(runId, ct);
        var now = time.GetUtcNow();
        var previous = run.AssigneeUserId;
        run.Claim(me, now);
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Claimed, me, now, previous is { } p && p != me ? new { from = p } : null));
        await Save(ct);
        return Result(run);
    }

    public async Task<ManualStepResult> Decide(Guid runId, bool approve, string? comment, CancellationToken ct = default)
    {
        var (run, me) = await Load(runId, ct);
        if (run.AssigneeUserId is { } assignee && assignee != me)
            throw new AppException("claimed_by_other", "Запит узяв у роботу інший кадровик: спершу візьміть його собі.", 409);
        var text = comment?.Trim();
        if (!approve && string.IsNullOrEmpty(text)) throw new AppException("comment_required", "Відхилення потребує коментаря.");
        var outcome = approve ? ProcessOutcomes.Approved : ProcessOutcomes.Rejected;
        var now = time.GetUtcNow();
        run.Complete(outcome, me, string.IsNullOrEmpty(text) ? null : protector.Protect(text, RunCrypto.Context(run.Id)), now);
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Decided, me, now, new { outcome }));
        await Save(ct);
        return Result(run);
    }

    private async Task<(ProcessRun Run, Guid Me)> Load(Guid runId, CancellationToken ct)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        // Чужий запуск не відрізняється від неіснуючого: 404.
        if (run is null || user.UserId is not { } me || !await InScope(run, ct)) throw ProcessErrors.NotFound();
        if (run.Engine != ProcessEngines.Manual) throw new AppException("external_process", "Запуск веде AI BPMS: рішення приймається там.", 409);
        if (run.Status != ProcessRunStatuses.Running) throw new AppException("run_closed", "Запуск уже завершено.", 409);
        if (me == run.InitiatorUserId) throw new AppException("self_approval", "Власний запит вирішувати не можна: це має зробити інша людина.", 409);
        return (run, me);
    }

    private async Task<bool> InScope(ProcessRun run, CancellationToken ct) =>
        user.Has(run.DecidePermission) && (await scope.DepartmentIds(run.DecidePermission, ct)).Allows(run.DepartmentId);

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            throw new AppException("concurrent_update", "Запуск змінено паралельно. Оновіть сторінку й повторіть дію.", 409);
        }
    }

    private static ManualStepResult Result(ProcessRun run) => new(run.Id, run.Status, run.Outcome, run.AssigneeUserId, run.DecidedAt);
}

/// <summary>
/// Точка прийому результату BPMS (внутрішня): її кликатиме вебхук <c>/hooks/bpms</c>, а в Local і Testing — <c>stub-complete</c>.
/// Ідемпотентна: завершений запуск не змінюється.
/// </summary>
internal sealed class ProcessCallbackSink(ProcessesDbContext db, IFieldProtector protector, TimeProvider time)
{
    public async Task<bool> Complete(string externalId, string outcome, Guid? decidedBy, string? comment, CancellationToken ct)
    {
        if (outcome is not (ProcessOutcomes.Approved or ProcessOutcomes.Rejected))
            throw new AppException("invalid_outcome", "Результат має бути approved або rejected.", 400);
        var run = await db.Runs.FirstOrDefaultAsync(r => r.ExternalId == externalId, ct);
        if (run is null) throw ProcessErrors.NotFound();
        if (run.Status is ProcessRunStatuses.Completed or ProcessRunStatuses.Cancelled) return false;
        var now = time.GetUtcNow();
        var text = comment?.Trim();
        run.Complete(outcome, decidedBy, string.IsNullOrEmpty(text) ? null : protector.Protect(text, RunCrypto.Context(run.Id)), now);
        db.Events.Add(new RunEvent(run.Id, RunEventKinds.Callback, decidedBy, now, new { outcome }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
        return true;
    }
}

/// <summary>Повтор запусків BPMS у <c>starting</c> (<c>processes-sync</c>); кожен запуск у власному DI-скоупі, збій одного не зачіпає інших.</summary>
internal sealed class ProcessJobs(ProcessesDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, TimeProvider time, ILogger<ProcessJobs> logger)
    : IProcessJobs
{
    private const int Batch = 50;

    public async Task<int> Sync(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(ProcessesFeatureKeys.Bpms, ct)) return 0;
        var now = time.GetUtcNow();
        var ids = await db.Runs.AsNoTracking()
            .Where(r => r.Engine == ProcessEngines.Bpms && r.Status == ProcessRunStatuses.Starting && (r.NextAttemptAt == null || r.NextAttemptAt <= now))
            .OrderBy(r => r.Id).Select(r => r.Id).Take(Batch).ToListAsync(ct);
        var done = 0;
        foreach (var id in ids)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var worker = scope.ServiceProvider.GetRequiredService<ProcessRetry>();
                if (await worker.Retry(id, ct)) done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Запуск {RunId} не повторено; наступний запуск джоби спробує знову", id);
            }
        }
        return done;
    }
}

internal sealed class ProcessRetry(ProcessesDbContext db, ProcessEngine engine, TimeProvider time)
{
    public async Task<bool> Retry(Guid runId, CancellationToken ct)
    {
        var run = await db.Runs.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != ProcessRunStatuses.Starting || run.Engine != ProcessEngines.Bpms) return false;
        if (run.NextAttemptAt is { } next && next > time.GetUtcNow()) return false;
        await engine.TryStartBpms(run, ct);
        return run.Status == ProcessRunStatuses.Running;
    }
}
