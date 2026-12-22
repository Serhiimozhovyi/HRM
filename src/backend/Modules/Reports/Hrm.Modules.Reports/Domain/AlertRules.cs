using System.Globalization;
using Hrm.Modules.Reports.Contracts;

namespace Hrm.Modules.Reports.Domain;

/// <summary>Умова алерту, що виконується зараз: суб'єкт, числа (відсотки чи кількість) і деталі (коди й числа).</summary>
public sealed record AlertCandidate(
    string Code, string SubjectKey, Guid EnterpriseId, Guid? DepartmentId, decimal Value, decimal Threshold, IReadOnlyDictionary<string, string> Details)
{
    /// <summary>Місяць умови, якщо це не поточний місяць знімка (ФОП відомий лише за завершений місяць).</summary>
    public DateOnly? Month { get; init; }
}

/// <summary>Пороги правил (Settings, TDD «Алерти»).</summary>
public sealed record AlertThresholds(
    decimal StaffingMinPct, decimal StaffingMinRate, decimal EarlyTurnoverPct, decimal TurnoverDeltaPp, decimal TurnoverMinHeadcount, int MinGroup,
    decimal PayrollOverPct = 0);

public sealed record StaffingFact(Guid EnterpriseId, string Function, decimal Filled, decimal Rate);

public sealed record EarlyTurnoverFact(Guid EnterpriseId, int Cohort, int Early);

public sealed record DepartmentTurnoverFact(Guid DepartmentId, Guid EnterpriseId, decimal AverageHeadcount, decimal? Rate);

public sealed record BelowRangeFact(Guid DepartmentId, Guid EnterpriseId, int Count);

/// <summary>Перевищення ФОП підрозділу в десятих відсотка бюджету.</summary>
public sealed record PayrollOverFact(Guid DepartmentId, Guid EnterpriseId, int OverPermille);

/// <summary>Чисті правила алертів над агрегатами (без БД): кожне повертає умови, що виконуються зараз.</summary>
public static class AlertRules
{
    private static string N(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    public static string EnterpriseKey(Guid enterpriseId) => $"enterprise:{enterpriseId}";

    public static string FunctionKey(Guid enterpriseId, string function) => $"enterprise:{enterpriseId}:function:{function}";

    public static string DepartmentKey(Guid departmentId) => $"department:{departmentId}";

    /// <summary>
    /// <c>staffing-critical</c>: функція з <paramref name="functions"/> на підприємстві — укомплектованість &lt; порогу при Σ ставок ≥ мінімуму. Рядки без
    /// підприємства (<see cref="Guid.Empty"/>) пропускаються.
    /// </summary>
    public static IReadOnlyList<AlertCandidate> StaffingCritical(IEnumerable<StaffingFact> facts, IReadOnlySet<string> functions, AlertThresholds t) =>
        facts.Where(f => f.EnterpriseId != Guid.Empty && functions.Contains(f.Function) && f.Rate > 0 && f.Rate >= t.StaffingMinRate)
            .Select(f => (Fact: f, Pct: MetricFormulas.Percent(f.Filled, f.Rate)!.Value))
            .Where(x => x.Pct < t.StaffingMinPct)
            .Select(x => new AlertCandidate(HrMetricAlertCodes.StaffingCritical, FunctionKey(x.Fact.EnterpriseId, x.Fact.Function), x.Fact.EnterpriseId, null,
                x.Pct, t.StaffingMinPct,
                new Dictionary<string, string> { ["function"] = x.Fact.Function, ["plannedRate"] = N(Math.Round(x.Fact.Rate, 2)) }))
            .OrderBy(c => c.SubjectKey, StringComparer.Ordinal).ToList();

    /// <summary><c>early-turnover</c>: рання плинність підприємства &gt; порогу і когорта ≥ порогу малих груп.</summary>
    public static IReadOnlyList<AlertCandidate> EarlyTurnover(IEnumerable<EarlyTurnoverFact> facts, AlertThresholds t) =>
        facts.Where(f => f.EnterpriseId != Guid.Empty && f.Cohort >= t.MinGroup && f.Cohort > 0)
            .Select(f => (Fact: f, Pct: MetricFormulas.Percent(f.Early, f.Cohort)!.Value))
            .Where(x => x.Pct > t.EarlyTurnoverPct)
            .Select(x => new AlertCandidate(HrMetricAlertCodes.EarlyTurnover, EnterpriseKey(x.Fact.EnterpriseId), x.Fact.EnterpriseId, null, x.Pct,
                t.EarlyTurnoverPct, new Dictionary<string, string> { ["cohort"] = N(x.Fact.Cohort) }))
            .OrderBy(c => c.SubjectKey, StringComparer.Ordinal).ToList();

    /// <summary>
    /// <c>turnover-above-avg</c>: підрозділ із середньою чисельністю ≥ мінімуму, плинність якого за 12 місяців вища за плинність підприємства щонайменше на
    /// <see cref="AlertThresholds.TurnoverDeltaPp"/> п. п. <c>value</c> — плинність підрозділу, <c>threshold</c> — плинність підприємства + різниця.
    /// </summary>
    public static IReadOnlyList<AlertCandidate> TurnoverAboveAverage(
        IEnumerable<DepartmentTurnoverFact> departments, IReadOnlyDictionary<Guid, decimal> enterpriseRates, AlertThresholds t) =>
        departments.Where(d => d.Rate is not null && d.AverageHeadcount >= t.TurnoverMinHeadcount && d.AverageHeadcount > 0
                               && enterpriseRates.ContainsKey(d.EnterpriseId))
            .Select(d => (Dept: d, Avg: enterpriseRates[d.EnterpriseId]))
            .Where(x => x.Dept.Rate!.Value - x.Avg >= t.TurnoverDeltaPp)
            .Select(x => new AlertCandidate(HrMetricAlertCodes.TurnoverAboveAverage, DepartmentKey(x.Dept.DepartmentId), x.Dept.EnterpriseId, x.Dept.DepartmentId,
                x.Dept.Rate!.Value, x.Avg + t.TurnoverDeltaPp,
                new Dictionary<string, string>
                {
                    ["enterpriseRate"] = N(x.Avg), ["avgHeadcount"] = N(Math.Round(x.Dept.AverageHeadcount, 1, MidpointRounding.AwayFromZero))
                }))
            .OrderBy(c => c.SubjectKey, StringComparer.Ordinal).ToList();

    /// <summary><c>below-salary-range</c>: у підрозділі є оклади нижче мінімуму діапазону; <c>value</c> — кількість.</summary>
    public static IReadOnlyList<AlertCandidate> BelowSalaryRange(IEnumerable<BelowRangeFact> facts) =>
        facts.Where(f => f.Count > 0)
            .GroupBy(f => f.DepartmentId)
            .Select(g => new AlertCandidate(HrMetricAlertCodes.BelowSalaryRange, DepartmentKey(g.Key), g.First().EnterpriseId, g.Key, g.Sum(f => f.Count), 0,
                new Dictionary<string, string>()))
            .OrderBy(c => c.SubjectKey, StringComparer.Ordinal).ToList();

    /// <summary>
    /// <c>payroll-over-budget</c>: ФОП підрозділу за місяць вищий за бюджет більш ніж на поріг; <c>value</c> — перевищення, %. Місяць — у ключі суб'єкта: нове
    /// перевищення наступного місяця — новий алерт, навіть якщо попередній узято до відома.
    /// </summary>
    public static IReadOnlyList<AlertCandidate> PayrollOverBudget(DateOnly month, IEnumerable<PayrollOverFact> facts, AlertThresholds t) =>
        facts.Select(f => (Fact: f, Pct: f.OverPermille / 10m))
            .Where(x => x.Pct > t.PayrollOverPct)
            .Select(x => new AlertCandidate(HrMetricAlertCodes.PayrollOverBudget, $"{DepartmentKey(x.Fact.DepartmentId)}:{month:yyyy-MM}", x.Fact.EnterpriseId, x.Fact.DepartmentId,
                x.Pct, t.PayrollOverPct, new Dictionary<string, string>()) { Month = month })
            .OrderBy(c => c.SubjectKey, StringComparer.Ordinal).ToList();

    /// <summary>Вимкнені правила з <c>reports.alert.disabled</c> (коди через кому; невідомі ігноруються).</summary>
    public static IReadOnlySet<string> ParseDisabled(string? raw) =>
        (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant()).Where(c => HrMetricAlertCodes.All.Contains(c)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Критичні функції з <c>reports.critical-functions</c> (коди через кому, нижній регістр).</summary>
    public static IReadOnlySet<string> ParseFunctions(string? raw) =>
        (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToLowerInvariant()).Where(c => c.Length is > 0 and <= 64).ToHashSet(StringComparer.Ordinal);
}

/// <summary>Вікно плинності r12 для алертів.</summary>
public static class AlertWindow
{
    /// <summary>
    /// Дні наявних місяців вікна: повні місяці, а поточний <paramref name="current"/> — до <paramref name="asOf"/> включно. Місяці без знімка (пропуск)
    /// у знаменник середньої чисельності не входять.
    /// </summary>
    public static int Days(IEnumerable<DateOnly> months, DateOnly current, DateOnly asOf) =>
        months.Sum(m => m == current ? asOf.DayNumber - m.DayNumber + 1 : DateTime.DaysInMonth(m.Year, m.Month));
}

/// <summary>Результат оцінки одного правила: вимкнено, збій (алерти не чіпаємо) або умови, що виконуються.</summary>
public sealed record RuleOutcome(string Code, bool Disabled, bool Failed, IReadOnlyList<AlertCandidate> Candidates)
{
    public static RuleOutcome Off(string code) => new(code, true, false, []);
    public static RuleOutcome Error(string code) => new(code, false, true, []);
    public static RuleOutcome Of(string code, IReadOnlyList<AlertCandidate> candidates) => new(code, false, false, candidates);
}

/// <summary>Активний (не закритий) алерт для планувальника.</summary>
public sealed record ActiveAlert(Guid Id, string Code, string SubjectKey);

public sealed record AlertPlan(
    IReadOnlyList<AlertCandidate> Open, IReadOnlyList<(Guid Id, AlertCandidate Candidate)> Refresh, IReadOnlyList<(Guid Id, string Reason)> Close);

/// <summary>
/// Життєвий цикл алертів (дедуплікація): умова вперше — відкрити; умова триває — оновити числа (без повідомлень, і для «узято до відома»); умова зникла —
/// закрити (<c>condition_cleared</c>); правило вимкнено — закрити (<c>rule_disabled</c>); збій правила — його алерти без змін.
/// </summary>
public static class AlertLifecycle
{
    public static AlertPlan Plan(IReadOnlyList<ActiveAlert> active, IReadOnlyList<RuleOutcome> outcomes)
    {
        var open = new List<AlertCandidate>();
        var refresh = new List<(Guid, AlertCandidate)>();
        var close = new List<(Guid, string)>();
        foreach (var outcome in outcomes)
        {
            var mine = active.Where(a => a.Code == outcome.Code).ToList();
            if (outcome.Failed) continue;
            if (outcome.Disabled)
            {
                close.AddRange(mine.Select(a => (a.Id, AlertCloseReasons.RuleDisabled)));
                continue;
            }
            var bySubject = mine.GroupBy(a => a.SubjectKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in outcome.Candidates)
            {
                if (!seen.Add(c.SubjectKey)) continue;
                if (bySubject.TryGetValue(c.SubjectKey, out var existing)) refresh.Add((existing.Id, c));
                else open.Add(c);
            }
            close.AddRange(mine.Where(a => !seen.Contains(a.SubjectKey)).Select(a => (a.Id, AlertCloseReasons.ConditionCleared)));
        }
        return new AlertPlan(open, refresh, close);
    }
}
