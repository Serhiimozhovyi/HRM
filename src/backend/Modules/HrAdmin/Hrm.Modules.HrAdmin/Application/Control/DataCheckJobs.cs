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
    HrAdminDbContext db, IEmploymentFacts facts, IServiceScopeFactory scopes, IFeatureToggles toggles, MilitaryGate military, ISettings settings, TimeProvider time,
    ILogger<DataCheckJobs> logger)
{
    /// <summary>Ключ advisory-блокування: нічна перевірка й кнопка «Перевірити зараз» не йдуть паралельно (у т. ч. між Web і Worker).</summary>
    private const string LockKey = "hradmin.data-check";

    /// <summary>Нічний запуск: якщо перевірка вже йде (кнопка чи інша репліка), тік пропускається.</summary>
    public async Task<int> Run(bool manual, CancellationToken ct)
    {
        var result = await TryRun(manual, ct);
        if (result is null) logger.LogInformation("Перевірка даних уже виконується: запуск пропущено");
        return result ?? 0;
    }

    /// <summary>Перевірка під session-level advisory lock; <c>null</c> — блокування тримає інший запуск.</summary>
    public async Task<int?> TryRun(bool manual, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(HrControlFeatureKeys.DataCheck, ct)) return 0;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var locked = await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock(hashtext({LockKey})) as \"Value\"").SingleAsync(ct);
            if (!locked) return null;
            try { return await Check(manual, ct); }
            finally { await db.Database.SqlQuery<bool>($"select pg_advisory_unlock(hashtext({LockKey})) as \"Value\"").SingleAsync(CancellationToken.None); }
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private sealed class Tally
    {
        public int Found, Opened, Closed, Failed;
    }

    private async Task<int> Check(bool manual, CancellationToken ct)
    {
        var militaryOn = await military.IsOn(ct);
        var today = Kyiv.Today(time);
        // Військові правила пишуть свій рядок check_run: їхні кількості не потрапляють у шапку екрана HR (hr_admin не бачить військового обліку).
        var run = new CheckRun(CheckJobs.DataCheck, time.GetUtcNow(), manual);
        db.CheckRuns.Add(run);
        CheckRun? militaryRun = null;
        if (militaryOn) db.CheckRuns.Add(militaryRun = new CheckRun(CheckJobs.DataCheckMilitary, time.GetUtcNow(), manual));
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
        List<DataRules.MilitaryFact>? militaryFacts = null;
        async Task<List<DataRules.MilitaryFact>> Military() => militaryFacts ??= await db.MilitaryRecords.AsNoTracking().Where(r => r.RemovedFromSourceAt == null)
            .Select(r => new DataRules.MilitaryFact(r.Id, r.PersonId, r.DepartmentId, r.RegistrationStatus, r.ServiceStatus, r.Reserved, r.ReservedUntil, r.MobilizedOn, r.DemobilizedOn))
            .ToListAsync(ct);

        var hr = new Tally();
        var mil = new Tally();
        foreach (var rule in DataRules.All)
        {
            if (rule.Military && !militaryOn) continue;
            var t = rule.Military ? mil : hr;
            var kind = DataRules.KindOf(rule.Code);
            if (disabled.Contains(rule.Code))
            {
                var (_, c, ok) = await Apply(kind, [], today, ControlResolutions.RuleDisabled, ct);
                t.Closed += c;
                if (!ok) t.Failed++;
                continue;
            }
            List<Finding> findings;
            try
            {
                findings = (await Evaluate(rule.Code)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                t.Failed++;
                logger.LogError("Правило {Rule} не виконано ({ErrorType}): його задачі за цю ніч не закриваються", rule.Code, ex.GetType().Name);
                continue;
            }
            t.Found += findings.Count;
            var (o, cl, applied) = await Apply(kind, findings, today, ControlResolutions.NoLongerFound, ct);
            t.Opened += o;
            t.Closed += cl;
            if (!applied) t.Failed++;
        }

        db.ChangeTracker.Clear();
        var finish = await db.CheckRuns.FirstAsync(r => r.Id == run.Id, ct);
        finish.Finish(time.GetUtcNow(), hr.Found, hr.Opened, hr.Closed, hr.Failed, hr.Failed > 0 ? "rule_failed" : null);
        if (militaryRun is not null)
        {
            var m = await db.CheckRuns.FirstAsync(r => r.Id == militaryRun.Id, ct);
            m.Finish(time.GetUtcNow(), mil.Found, mil.Opened, mil.Closed, mil.Failed, mil.Failed > 0 ? "rule_failed" : null);
        }
        await db.SaveChangesAsync(ct);
        return hr.Opened + hr.Closed + mil.Opened + mil.Closed;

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
                    // Демобілізацію з імпорту вже веде задача military.demobilized (будь-який її стан): правило її не дублює.
                    var imported = (await db.ControlTasks.AsNoTracking().Where(t => t.Kind == ControlTaskKinds.MilitaryDemobilized && t.MilitaryRecordId != null)
                        .Select(t => t.MilitaryRecordId!.Value).ToListAsync(ct)).ToHashSet();
                    return DataRules.CheckDemobilizedReturn(await Military(), today, returnLookback, active, imported);
                }
                default: return [];
            }
        }
    }

    /// <summary>
    /// Застосовує знахідки правила у власному scope. Конфлікт унікальності (задачу щойно створив інший запуск) — одна повторна спроба з чистим
    /// станом; друга невдача рахується як збій правила (<c>failed</c>), а не мовчки губиться.
    /// </summary>
    private async Task<(int Opened, int Closed, bool Ok)> Apply(string kind, IReadOnlyList<Finding> findings, DateOnly today, string resolution, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var (o, c) = await scope.ServiceProvider.GetRequiredService<DataRuleWorker>().Apply(kind, findings, today, resolution, ct);
                return (o, c, true);
            }
            catch (DbUpdateException ex) when (attempt == 1 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                logger.LogInformation("Задачі правила {Kind}: конфлікт унікальності, повторна спроба", kind);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Задачі правила {Kind} не застосовано ({ErrorType}); наступна перевірка спробує знову", kind, ex.GetType().Name);
                return (0, 0, false);
            }
        }
    }
}

/// <summary>Застосування знахідок одного правила до задач (власний scope).</summary>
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
        await db.SaveChangesAsync(ct);   // конфлікт унікальності обробляє виклик (повтор із чистим scope)
        return (opened, closed);
    }
}
