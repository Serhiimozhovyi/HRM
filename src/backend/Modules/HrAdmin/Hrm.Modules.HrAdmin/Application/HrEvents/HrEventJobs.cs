using Hrm.Modules.Access.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// <c>hr-events-daily</c> (07:20 за Києвом): прострочені активні кроки — подія <c>hr-events.step-overdue</c> раз на крок і активацію (не для
/// подій наздоганяння), прострочений <c>confirm</c> — <c>mismatch_code = not_found_after_days</c>. Кожен крок — у власному DI-scope, вибірка
/// сторінками за keyset, підсумок — рядок <c>check_run</c>. Тогл <c>hr-events</c> вимкнено — нічого.
/// </summary>
internal sealed class HrEventJobs(
    HrAdminDbContext db, IServiceScopeFactory scopes, IFeatureToggles toggles, TimeProvider time, ILogger<HrEventJobs> logger) : IHrEventJobs
{
    private const int Batch = 200;

    public async Task<int> RunDaily(CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(HrEventFeatureKeys.Module, ct)) return 0;
        var today = Kyiv.Today(time);
        var run = new CheckRun(CheckJobs.HrEventsDaily, time.GetUtcNow(), false);
        int found = 0, done = 0, failed = 0;
        string? error = null;
        var current = HrEventStepStatuses.Current.ToList();
        var live = HrEventStatuses.Live.ToList();
        try
        {
            var after = Guid.Empty;
            while (true)
            {
                var page = await db.HrEventSteps.AsNoTracking()
                    .Where(s => s.Id.CompareTo(after) > 0 && current.Contains(s.Status) && s.DueOn < today && s.OverdueNotifiedOn == null
                                && db.HrEvents.Any(e => e.Id == s.EventId && live.Contains(e.Status)))
                    .OrderBy(s => s.Id).Select(s => s.Id).Take(Batch).ToListAsync(ct);
                foreach (var stepId in page)
                {
                    found++;
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        if (await scope.ServiceProvider.GetRequiredService<HrEventWorker>().Overdue(stepId, today, ct)) done++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failed++;
                        logger.LogWarning("Крок кадрової події {StepId} не оброблено ({ErrorType}); наступний запуск спробує знову", stepId, ex.GetType().Name);
                    }
                }
                if (page.Count < Batch) break;
                after = page[^1];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "job_failed";
            logger.LogError("Джоба hr-events-daily не завершилась ({ErrorType})", ex.GetType().Name);
        }
        run.Finish(time.GetUtcNow(), found, done, 0, failed, error ?? (failed > 0 ? "item_failed" : null));
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return done;
    }
}

/// <summary>Обробка одного кроку джобою (власний scope = власний <see cref="HrAdminDbContext"/>).</summary>
internal sealed class HrEventWorker(HrAdminDbContext db, TimeProvider time)
{
    public async Task<bool> Overdue(Guid stepId, DateOnly today, CancellationToken ct)
    {
        var eventId = await db.HrEventSteps.AsNoTracking().Where(s => s.Id == stepId).Select(s => s.EventId).FirstOrDefaultAsync(ct);
        var e = await db.HrEvents.Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        var step = e?.Steps.FirstOrDefault(s => s.Id == stepId);
        if (e is null || step is null || !e.IsLive || !step.IsOverdue(today) || step.OverdueNotifiedOn is not null) return false;
        step.MarkOverdueNotified(today);
        if (!e.Backfilled) e.RaiseOverdue(step);
        if (step.Code == HrEventSteps.Confirm) e.FlagMismatch(HrEventMismatchCodes.NotFoundAfterDays, time.GetUtcNow());
        db.TrackNewLog(e);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>Дані для повідомлень Notifications: номер, вид, активний крок і термін, підрозділ, адресати. Без ПІБ, сум і приміток.</summary>
internal sealed class HrEventNoticeDirectory(HrAdminDbContext db, IEmploymentFacts facts, IAccessDirectory directory) : IHrEventNoticeDirectory
{
    public async Task<HrEventNotice?> Get(Guid eventId, CancellationToken ct = default)
    {
        var e = await db.HrEvents.AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == eventId, ct);
        if (e is null || e.PurgedAt is not null) return null;
        var name = (await facts.GetDepartmentNames([e.DepartmentId], ct)).GetValueOrDefault(e.DepartmentId, "");
        var handlers = (await directory.FindUsersByPermission(HrEventPermissionCodes.Handle, e.DepartmentId, ct)).Select(u => u.UserId).ToList();
        if (e.TargetDepartmentId is { } target && target != e.DepartmentId)
            handlers.AddRange((await directory.FindUsersByPermission(HrEventPermissionCodes.Handle, target, ct)).Select(u => u.UserId));
        var steps = e.Steps.OrderBy(s => s.Seq).Select(s => new HrEventNoticeStep(s.Code, HrEventCatalog.StepName(s.Code), s.DueOn)).ToList();
        return new HrEventNotice(e.Id, HrEventNumber.Format(e.Number), e.Kind, HrEventCatalog.KindName(e.Kind), e.CurrentStep, steps, name, $"/hr-events/{e.Id}", e.Backfilled, e.CreatedBy, e.HandlerUserId,
            handlers.Distinct().ToList());
    }
}
