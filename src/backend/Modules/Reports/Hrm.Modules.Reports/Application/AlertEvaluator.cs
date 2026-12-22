using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Reports.Application;

internal static class AlertsGate
{
    /// <summary>Алерти працюють лише з тоглами <c>reports</c>, <c>reports.hr-metrics</c> і <c>reports.alerts</c>.</summary>
    public static async Task<bool> IsOn(IFeatureToggles toggles, CancellationToken ct) =>
        await ReportsGate.IsOn(toggles, ct) && await toggles.IsEnabled(ReportsFeatureKeys.Alerts, ct);
}

/// <summary>
/// Оцінка правил алертів над поточним місяцем знімка (TDD «Алерти»). Агрегати рахує SQL знімка (<see cref="MetricSql"/>, без імен і сум), оклади — лише
/// лічильники й відсотки <see cref="ICompensationSignals"/>. Кожне правило — окремо (у власній точці збереження транзакції): збій одного не закриває його алертів.
/// Оцінка правил і зміни алертів — однією транзакцією під <c>pg_advisory_xact_lock</c>: паралельні оцінки (нічна джоба й подія знімка) не відкривають
/// дублів і не закривають алертів за застарілими результатами. Конфлікт версії з паралельним «узято до відома» — одна повторна спроба з нуля.
/// </summary>
internal sealed class AlertEvaluator(
    ReportsDbContext db, MetricSql sql, SnapshotBuilder builder, ReportsSettings settings, ICompensationSignals compensation, IFeatureToggles toggles,
    TimeProvider time, ILogger<AlertEvaluator> log)
{
    private const string LockKey = "reports.metric_alert";

    public async Task<int> Run(CancellationToken ct)
    {
        if (!await AlertsGate.IsOn(toggles, ct)) return 0;
        try
        {
            return await Attempt(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Алерт змінився між читанням і збереженням (паралельне «узято до відома»): ще раз з чистим трекером — правила й плани заново.
            db.ChangeTracker.Clear();
            log.LogWarning("Алерти HR-метрик: конфлікт версії, повторна оцінка");
            return await Attempt(ct);
        }
    }

    private Task<int> Attempt(CancellationToken ct) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        var today = builder.Today();
        var current = SnapshotBuilder.MonthOf(today);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({LockKey}))", ct);
        var states = await builder.States(ct);
        if (!states.ContainsKey(current))
        {
            await tx.CommitAsync(ct);
            return 0;
        }

        var config = await settings.Read(ct);
        var alerts = await settings.ReadAlerts(ct);
        var outcomes = new List<RuleOutcome>
        {
            await Rule(tx, HrMetricAlertCodes.StaffingCritical, alerts, () => StaffingCritical(current, alerts, ct), ct),
            await Rule(tx, HrMetricAlertCodes.EarlyTurnover, alerts, () => EarlyTurnover(current, today, config.EarlyLeaveDays, alerts, ct), ct),
            await Rule(tx, HrMetricAlertCodes.TurnoverAboveAverage, alerts, () => TurnoverAboveAverage(current, today, states, alerts, ct), ct),
            await Rule(tx, HrMetricAlertCodes.BelowSalaryRange, alerts, () => BelowSalaryRange(current, ct), ct),
            await Rule(tx, HrMetricAlertCodes.PayrollOverBudget, alerts, () => PayrollOverBudget(alerts, ct), ct)
        };

        var active = await db.Alerts.Where(a => a.Status != AlertStatuses.Closed).ToListAsync(ct);
        var plan = AlertLifecycle.Plan(active.Select(a => new ActiveAlert(a.Id, a.Code, a.SubjectKey)).ToList(), outcomes);
        var byId = active.ToDictionary(a => a.Id);
        var now = time.GetUtcNow();
        var count = 0;
        foreach (var c in plan.Open)
        {
            db.Alerts.Add(new MetricAlert(c, current, today));
            count++;
        }
        foreach (var (id, c) in plan.Refresh)
            if (byId[id].Refresh(c, current, today)) count++;
        foreach (var (id, reason) in plan.Close)
        {
            byId[id].Close(reason, now);
            count++;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (plan.Open.Count + plan.Close.Count > 0)
            log.LogInformation("Алерти HR-метрик: відкрито {Opened}, закрито {Closed}, триває {Refreshed}", plan.Open.Count, plan.Close.Count, plan.Refresh.Count);
        return count;
    });

    /// <summary>Правило в точці збереження: збій SQL не обриває транзакції оцінки, решта правил і зміни алертів ідуть далі.</summary>
    private async Task<RuleOutcome> Rule(IDbContextTransaction tx, string code, AlertConfig alerts, Func<Task<RuleOutcome>> evaluate, CancellationToken ct)
    {
        if (alerts.Disabled.Contains(code)) return RuleOutcome.Off(code);
        var savepoint = "rule_" + code.Replace('-', '_');
        await tx.CreateSavepointAsync(savepoint, ct);
        try
        {
            var outcome = await evaluate();
            await tx.ReleaseSavepointAsync(savepoint, ct);
            return outcome;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await tx.RollbackToSavepointAsync(savepoint, ct);
            // Лише тип винятку: повідомлення може містити значення параметрів.
            log.LogError("Алерти HR-метрик: збій правила {Code} ({Error}), його алерти без змін", code, ex.GetType().Name);
            return RuleOutcome.Error(code);
        }
    }

    private static RowSet Set(MetricBase b, IReadOnlyList<DateOnly> months, string cut, MetricFilters? filters = null, IReadOnlyList<DepartmentCell>? cells = null) =>
        new(b, months, true, Array.Empty<Guid>(), filters ?? new MetricFilters(), cut, cells);

    private static Guid? Id(string cell) => Guid.TryParse(cell, out var id) ? id : null;

    private async Task<RuleOutcome> StaffingCritical(DateOnly current, AlertConfig alerts, CancellationToken ct)
    {
        // Порожній список критичних функцій — правило вимкнено (Q-161): його відкриті алерти закриваються з rule_disabled.
        if (alerts.CriticalFunctions.Count == 0) return RuleOutcome.Off(HrMetricAlertCodes.StaffingCritical);
        var facts = new List<StaffingFact>();
        foreach (var function in alerts.CriticalFunctions.Order(StringComparer.Ordinal))
            foreach (var (cell, filled, rate, _) in await sql.Staffing(Set(MetricBase.Staffing, [current], "enterprise", new MetricFilters(Function: function)), current, ct))
                if (Id(cell) is { } enterprise) facts.Add(new StaffingFact(enterprise, function, filled, rate));
        return RuleOutcome.Of(HrMetricAlertCodes.StaffingCritical, AlertRules.StaffingCritical(facts, alerts.CriticalFunctions, alerts.Thresholds));
    }

    /// <summary>Те саме вікно, що й метрика <c>early_turnover</c> поточного місяця: когорта прийомів за 12 місяців до (сьогодні − early-leave-days).</summary>
    private async Task<RuleOutcome> EarlyTurnover(DateOnly current, DateOnly today, int earlyLeaveDays, AlertConfig alerts, CancellationToken ct)
    {
        var asOf = SnapshotCalculator.EffectiveEnd(current, today);
        var cohortTo = asOf.AddDays(-earlyLeaveDays);
        var cohortFrom = cohortTo.AddMonths(-12);
        var months = new List<DateOnly>();
        for (var m = SnapshotBuilder.MonthOf(cohortFrom); m <= SnapshotBuilder.MonthOf(cohortTo); m = m.AddMonths(1)) months.Add(m);
        var rows = await sql.EarlyTurnover(Set(MetricBase.Employment, months, "enterprise"), cohortFrom, cohortTo, SnapshotBuilder.MonthOf(cohortFrom), current,
            earlyLeaveDays, ct);
        var facts = rows.Select(r => Id(r.Cell) is { } e ? new EarlyTurnoverFact(e, r.Cohort, r.Early) : null).OfType<EarlyTurnoverFact>();
        return RuleOutcome.Of(HrMetricAlertCodes.EarlyTurnover, AlertRules.EarlyTurnover(facts, alerts.Thresholds));
    }

    /// <summary>
    /// Плинність за 12 місяців (внутрішнє r12): звільнення / середня чисельність за місяці знімка від (поточний − 11) до поточного. Клітинки — підрозділи
    /// глибини <c>reports.alert.department-depth</c> з піддеревом, як розріз <c>department</c> метрик.
    /// </summary>
    private async Task<RuleOutcome> TurnoverAboveAverage(
        DateOnly current, DateOnly today, IReadOnlyDictionary<DateOnly, MonthState> states, AlertConfig alerts, CancellationToken ct)
    {
        var months = Enumerable.Range(0, 12).Select(i => current.AddMonths(-11 + i)).Where(states.ContainsKey).ToList();
        var asOf = SnapshotCalculator.EffectiveEnd(current, today);
        // Знаменник середньої чисельності — дні лише наявних місяців знімка (пропуск у середині вікна не роздуває знаменника).
        var days = AlertWindow.Days(months, current, asOf);

        async Task<Dictionary<string, (decimal Avg, decimal? Rate)>> Rates(RowSet set)
        {
            var personDays = await sql.PersonDays(set, ct);
            var exits = (await sql.SubjectCounts(set, "exit_kind", ct)).Where(r => r.AllComps).ToDictionary(r => r.Cell, r => r.Extra, StringComparer.Ordinal);
            return personDays.ToDictionary(x => x.Cell, x =>
            {
                var avg = (decimal)x.Days / days;
                return (avg, avg > 0 ? MetricFormulas.Percent(exits.GetValueOrDefault(x.Cell), avg) : null);
            }, StringComparer.Ordinal);
        }

        var enterprises = (await Rates(Set(MetricBase.Employment, months, "enterprise")))
            .Where(x => x.Value.Rate is not null && Id(x.Key) is not null).ToDictionary(x => Id(x.Key)!.Value, x => x.Value.Rate!.Value);
        var cells = await db.DepartmentMonths.AsNoTracking().Where(d => d.Month == current && d.Depth == alerts.DepartmentDepth)
            .Select(d => new { d.DepartmentId, d.EnterpriseId }).ToListAsync(ct);
        if (cells.Count == 0) return RuleOutcome.Of(HrMetricAlertCodes.TurnoverAboveAverage, []);
        var departments = await Rates(Set(MetricBase.Employment, months, "department", cells: cells.Select(c => new DepartmentCell(c.DepartmentId)).ToList()));
        var facts = cells.Select(c => departments.TryGetValue(c.DepartmentId.ToString(), out var r)
            ? new DepartmentTurnoverFact(c.DepartmentId, c.EnterpriseId, r.Avg, r.Rate) : null).OfType<DepartmentTurnoverFact>();
        return RuleOutcome.Of(HrMetricAlertCodes.TurnoverAboveAverage, AlertRules.TurnoverAboveAverage(facts, enterprises, alerts.Thresholds));
    }

    private async Task<RuleOutcome> PayrollOverBudget(AlertConfig alerts, CancellationToken ct)
    {
        if (await compensation.PayrollOverBudget(alerts.DepartmentDepth, ct) is not { } result) return RuleOutcome.Off(HrMetricAlertCodes.PayrollOverBudget);
        return RuleOutcome.Of(HrMetricAlertCodes.PayrollOverBudget, result.Month is { } month
            ? AlertRules.PayrollOverBudget(month, result.Items.Select(i => new PayrollOverFact(i.DepartmentId, i.EnterpriseId, i.OverPermille)), alerts.Thresholds)
            : []);
    }

    private async Task<RuleOutcome> BelowSalaryRange(DateOnly current, CancellationToken ct)
    {
        // Compensation вимкнено — правило вимкнено (а не «умова зникла»): відкриті алерти закриваються з rule_disabled.
        if (!await toggles.IsEnabled(CompensationFeatureKeys.Module, ct) || !await toggles.IsEnabled(CompensationFeatureKeys.Salary, ct))
            return RuleOutcome.Off(HrMetricAlertCodes.BelowSalaryRange);
        // Місяця ще немає в знімку окладів (новий місяць до нічної побудови) — «даних немає», не «умова зникла»: алерти без змін.
        var counts = await compensation.BelowRangeCounts(current, ct);
        if (counts is null)
        {
            log.LogWarning("Алерти HR-метрик: знімка окладів місяця {Month} ще немає, правило {Code} пропущено", current.ToString("yyyy-MM"), HrMetricAlertCodes.BelowSalaryRange);
            return RuleOutcome.Error(HrMetricAlertCodes.BelowSalaryRange);
        }
        return RuleOutcome.Of(HrMetricAlertCodes.BelowSalaryRange,
            AlertRules.BelowSalaryRange(counts.Select(c => new BelowRangeFact(c.DepartmentId, c.EnterpriseId, c.Count))));
    }
}
