using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Нічна перевірка даних (БВ-11): правила — чисті функції над фактами Org і копією військового обліку; кожне правило застосовується у власному
/// DI-scope. Правило, що впало, не закриває своїх задач (відсутність результату через збій не означає «виправлено»), інші правила працюють далі.
/// </summary>
internal sealed class DataCheckJobs(
    HrAdminDbContext db, IEmploymentFacts facts, IServiceScopeFactory scopes, IFeatureToggles toggles, ISettings settings, TimeProvider time, ILogger<DataCheckJobs> logger)
{
    public async Task<int> Run(bool manual, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrControlFeatureKeys.DataCheck, ct)) return 0;
        var militaryOn = await toggles.IsEnabled(HrControlFeatureKeys.Military, ct);
        var today = Kyiv.Today(time);
        var run = new CheckRun(CheckJobs.DataCheck, time.GetUtcNow(), manual);
        db.CheckRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var disabled = (await settings.Get(HrControlSettings.DisabledRules, "", ct)).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var maxFte = await settings.Get(HrControlSettings.MaxFte, HrControlSettings.DefaultMaxFte, ct);
        var returnLookback = Math.Clamp(await settings.Get(HrControlSettings.ReturnLookbackDays, HrControlSettings.DefaultReturnLookbackDays, ct), 1, 366);
        var grace = Math.Clamp(await settings.Get(HrControlSettings.ReservationGraceDays, HrControlSettings.DefaultReservationGraceDays, ct), 0, 366);

        List<EmploymentFact>? employment = null;
        async Task<List<EmploymentFact>> Employment()
        {
            if (employment is not null) return employment;
            var all = new List<EmploymentFact>();
            Guid? after = null;
            while (true)
            {
                var page = await facts.ListEmploymentFacts(after, 1000, ct);
                all.AddRange(page.Items);
                if (page.NextAfterPersonId is not { } next) break;
                after = next;
            }
            return employment = all;
        }
        List<DataRules.MilitaryFact>? military = null;
        async Task<List<DataRules.MilitaryFact>> Military() => military ??= await db.MilitaryRecords.AsNoTracking().Where(r => r.RemovedFromSourceAt == null)
            .Select(r => new DataRules.MilitaryFact(r.Id, r.PersonId, r.DepartmentId, r.RegistrationStatus, r.ServiceStatus, r.Reserved, r.ReservedUntil, r.MobilizedOn, r.DemobilizedOn))
            .ToListAsync(ct);

        int found = 0, opened = 0, closed = 0, failed = 0;
        foreach (var rule in DataRules.All)
        {
            if (rule.Military && !militaryOn) continue;
            var kind = DataRules.KindOf(rule.Code);
            if (disabled.Contains(rule.Code))
            {
                var (_, c, ok) = await Apply(kind, [], today, ControlResolutions.RuleDisabled, ct);
                closed += c;
                if (!ok) failed++;
                continue;
            }
            List<Finding> findings;
            try
            {
                findings = (await Evaluate(rule.Code)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                logger.LogError("Правило {Rule} не виконано ({ErrorType}): його задачі за цю ніч не закриваються", rule.Code, ex.GetType().Name);
                continue;
            }
            found += findings.Count;
            var (o, cl, applied) = await Apply(kind, findings, today, ControlResolutions.NoLongerFound, ct);
            opened += o;
            closed += cl;
            if (!applied) failed++;
        }

        db.ChangeTracker.Clear();
        var finish = await db.CheckRuns.FirstAsync(r => r.Id == run.Id, ct);
        finish.Finish(time.GetUtcNow(), found, opened, closed, failed, failed > 0 ? "rule_failed" : null);
        await db.SaveChangesAsync(ct);
        return opened + closed;

        async Task<IEnumerable<Finding>> Evaluate(string code)
        {
            switch (code)
            {
                case DataRules.NoManager: return DataRules.CheckNoManager(await Employment(), today);
                case DataRules.ManagerInactive: return DataRules.CheckManagerInactive(await Employment(), today);
                case DataRules.NoSalary: return DataRules.CheckNoSalary(await Employment(), today);
                case DataRules.FteOverLimit: return DataRules.CheckFteOverLimit(await Employment(), today, maxFte);
                case DataRules.StatusEndBeforeStart: return DataRules.CheckEndBeforeStart(await Employment());
                case DataRules.StatusAbsenceAfterEnd: return DataRules.CheckAbsenceAfterEnd(await facts.ListAbsencesAfterEnd(ct));
                case DataRules.MissingHireDate: return DataRules.CheckMissingHireDate(await facts.ListImportRejections(ct));
                case DataRules.ImportRejected: return DataRules.CheckImportRejected(await facts.ListImportRejections(ct));
                case DataRules.MaternityReturn: return DataRules.CheckMaternityReturn(await facts.ListMaternityReturns(today.AddDays(-returnLookback), today, ct));
                case DataRules.StatusMobilizedNoAbsence:
                {
                    var records = (await Military()).Where(r => r.ServiceStatus == DataRules.ServiceStatusMobilized).ToList();
                    var active = (await Employment()).Where(f => f.ActiveOn(today)).Select(f => f.PersonId).ToHashSet();
                    var absent = await facts.ListAbsentPersons(records.Select(r => r.PersonId).Distinct().ToList(), today, ct);
                    return DataRules.CheckMobilizedNoAbsence(records, active, absent);
                }
                case DataRules.MilitaryInconsistent: return DataRules.CheckMilitaryInconsistent(await Military());
                case DataRules.ReservationExpired:
                {
                    var withTask = (await db.ControlTasks.AsNoTracking().Where(t => t.Kind == ControlTaskKinds.Reservation && t.Status == ControlTaskStatuses.Open && t.MilitaryRecordId != null)
                        .Select(t => t.MilitaryRecordId!.Value).ToListAsync(ct)).ToHashSet();
                    return DataRules.CheckReservationExpired(await Military(), today, grace, withTask);
                }
                case DataRules.DemobilizedReturn:
                {
                    var active = (await Employment()).Where(f => f.ActiveOn(today)).Select(f => f.PersonId).ToHashSet();
                    return DataRules.CheckDemobilizedReturn(await Military(), today, returnLookback, active);
                }
                default: return [];
            }
        }
    }

    private async Task<(int Opened, int Closed, bool Ok)> Apply(string kind, IReadOnlyList<Finding> findings, DateOnly today, string resolution, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var (o, c) = await scope.ServiceProvider.GetRequiredService<DataRuleWorker>().Apply(kind, findings, today, resolution, ct);
            return (o, c, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Задачі правила {Kind} не застосовано ({ErrorType}); наступна перевірка спробує знову", kind, ex.GetType().Name);
            return (0, 0, false);
        }
    }
}

/// <summary>Застосування знахідок одного правила до задач (власний scope). Конфлікт унікальності при паралельному запуску — задача вже є.</summary>
internal sealed class DataRuleWorker(HrAdminDbContext db, TimeProvider time)
{
    public async Task<(int Opened, int Closed)> Apply(string kind, IReadOnlyList<Finding> findings, DateOnly today, string disappeared, CancellationToken ct)
    {
        var live = await db.ControlTasks.Where(t => t.Kind == kind && (t.Status == ControlTaskStatuses.Open || t.Status == ControlTaskStatuses.Dismissed)).ToListAsync(ct);
        var subjects = findings.Select(f => f.SubjectKey).Distinct().ToList();
        var doneRows = subjects.Count == 0 ? [] : await db.ControlTasks.Where(t => t.Kind == kind && t.Status == ControlTaskStatuses.Done && subjects.Contains(t.SubjectKey))
            .OrderByDescending(t => t.ClosedAt).ToListAsync(ct);
        var ops = TaskLifecycle.Plan(findings, live.Select(t => new LiveTask(t.Id, t.SubjectKey, t.Status)).ToList(),
            doneRows.Select(t => new DoneTask(t.Id, t.SubjectKey)).ToList(), disappeared);
        var byId = live.Concat(doneRows).ToDictionary(t => t.Id);
        var now = time.GetUtcNow();
        int opened = 0, closed = 0;
        foreach (var op in ops)
        {
            switch (op)
            {
                case TaskOp.Open open:
                {
                    var f = open.Finding;
                    var task = new ControlTask(f.Area, f.Kind, f.SubjectKey, f.Permission, f.DepartmentId, f.PersonId, f.EmploymentId, f.MilitaryRecordId, null, f.DueOn, today);
                    db.ControlTasks.Add(task);
                    db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.Opened, null));
                    opened++;
                    break;
                }
                case TaskOp.Touch touch:
                    byId[touch.TaskId].Seen(today, touch.Finding.DepartmentId);
                    break;
                case TaskOp.Reopen reopen:
                {
                    var task = byId[reopen.TaskId];
                    task.Reopen(today);
                    task.Seen(today, reopen.Finding.DepartmentId);
                    db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.ReopenedByCheck, null));
                    opened++;
                    break;
                }
                case TaskOp.AutoClose close:
                {
                    var task = byId[close.TaskId];
                    task.AutoClose(close.Resolution, now);
                    db.ControlTaskEvents.Add(new ControlTaskEvent(task.Id, now, ControlEventKinds.AutoClosed, null, close.Resolution));
                    closed++;
                    break;
                }
            }
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return (0, 0);
        }
        return (opened, closed);
    }
}
