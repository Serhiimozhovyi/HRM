using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Алерти HR-метрик (TDD hr-metrics-payroll, PR 2, «Перевірка → Юніт»): чотири правила над агрегатами, життєвий цикл (дедуплікація, закриття, вимкнене
/// правило, збій правила), білий список моделі шаблонів. Лише вигадані числа.
/// </summary>
public class HrMetricAlertsTests
{
    private static readonly AlertThresholds T = new(StaffingMinPct: 85, StaffingMinRate: 5, EarlyTurnoverPct: 5, TurnoverDeltaPp: 5, TurnoverMinHeadcount: 10, MinGroup: 5);
    private static readonly Guid E1 = Guid.NewGuid(), E2 = Guid.NewGuid(), D1 = Guid.NewGuid(), D2 = Guid.NewGuid(), D3 = Guid.NewGuid();

    [Fact]
    public void Staffing_critical_fires_below_the_threshold_only_for_critical_functions_with_enough_rates()
    {
        var functions = AlertRules.ParseFunctions(" Mech , agro ,");
        functions.ShouldBe(new HashSet<string> { "mech", "agro" }, ignoreOrder: true);
        var result = AlertRules.StaffingCritical(
        [
            new StaffingFact(E1, "mech", 8.1m, 10m),     // 81 % < 85 → алерт
            new StaffingFact(E2, "mech", 8.5m, 10m),     // рівно 85 % — ні
            new StaffingFact(E1, "agro", 1m, 4m),        // Σ ставок 4 < 5 — ні
            new StaffingFact(E1, "sales", 1m, 10m),      // не критична функція — ні
            new StaffingFact(Guid.Empty, "mech", 0m, 10m) // без підприємства — ні
        ], functions, T);
        var alert = result.ShouldHaveSingleItem();
        alert.Code.ShouldBe(HrMetricAlertCodes.StaffingCritical);
        alert.SubjectKey.ShouldBe($"enterprise:{E1}:function:mech");
        alert.EnterpriseId.ShouldBe(E1);
        alert.DepartmentId.ShouldBeNull();
        alert.Value.ShouldBe(81m);
        alert.Threshold.ShouldBe(85m);
        alert.Details["function"].ShouldBe("mech");
    }

    [Fact]
    public void Early_turnover_fires_above_the_threshold_when_the_cohort_is_not_small()
    {
        var result = AlertRules.EarlyTurnover(
        [
            new EarlyTurnoverFact(E1, 20, 2),  // 10 % > 5 → алерт
            new EarlyTurnoverFact(E2, 4, 4),   // когорта 4 < 5 — ні (мала група)
            new EarlyTurnoverFact(Guid.NewGuid(), 20, 1) // 5 % — не більше порогу
        ], T);
        var alert = result.ShouldHaveSingleItem();
        alert.SubjectKey.ShouldBe($"enterprise:{E1}");
        alert.Value.ShouldBe(10m);
        alert.Details["cohort"].ShouldBe("20");
    }

    [Fact]
    public void Turnover_above_average_compares_the_department_with_its_enterprise()
    {
        var result = AlertRules.TurnoverAboveAverage(
        [
            new DepartmentTurnoverFact(D1, E1, 12m, 18m),  // 18 − 10 = 8 ≥ 5 → алерт
            new DepartmentTurnoverFact(D2, E1, 9.9m, 40m), // середня чисельність < 10 — ні
            new DepartmentTurnoverFact(D3, E1, 30m, 14.9m) // 4,9 п. п. — ні
        ], new Dictionary<Guid, decimal> { [E1] = 10m }, T);
        var alert = result.ShouldHaveSingleItem();
        alert.Code.ShouldBe(HrMetricAlertCodes.TurnoverAboveAverage);
        alert.SubjectKey.ShouldBe($"department:{D1}");
        alert.DepartmentId.ShouldBe(D1);
        alert.Value.ShouldBe(18m);
        alert.Threshold.ShouldBe(15m);
        alert.Details["enterpriseRate"].ShouldBe("10");
    }

    [Fact]
    public void Below_salary_range_counts_people_per_department_without_sums()
    {
        var result = AlertRules.BelowSalaryRange([new BelowRangeFact(D1, E1, 3), new BelowRangeFact(D2, E1, 0)]);
        var alert = result.ShouldHaveSingleItem();
        alert.Value.ShouldBe(3m);
        alert.Threshold.ShouldBe(0m);
        alert.Details.ShouldBeEmpty();
    }

    [Fact]
    public void Disabled_rules_parse_only_known_codes()
    {
        AlertRules.ParseDisabled("early-turnover, nonsense ,BELOW-SALARY-RANGE").ShouldBe(
            new HashSet<string> { HrMetricAlertCodes.EarlyTurnover, HrMetricAlertCodes.BelowSalaryRange }, ignoreOrder: true);
        AlertRules.ParseDisabled(null).ShouldBeEmpty();
    }

    private static AlertCandidate C(string code, string key, decimal value = 1) =>
        new(code, key, E1, null, value, 0, new Dictionary<string, string>());

    [Fact]
    public void Lifecycle_opens_new_refreshes_lasting_and_closes_cleared_conditions_without_duplicates()
    {
        var lasting = Guid.NewGuid();
        var cleared = Guid.NewGuid();
        var plan = AlertLifecycle.Plan(
            [new ActiveAlert(lasting, HrMetricAlertCodes.EarlyTurnover, "enterprise:a"), new ActiveAlert(cleared, HrMetricAlertCodes.EarlyTurnover, "enterprise:b")],
            [RuleOutcome.Of(HrMetricAlertCodes.EarlyTurnover, [C(HrMetricAlertCodes.EarlyTurnover, "enterprise:a", 7), C(HrMetricAlertCodes.EarlyTurnover, "enterprise:c"),
                C(HrMetricAlertCodes.EarlyTurnover, "enterprise:c")])]);
        plan.Open.Select(c => c.SubjectKey).ShouldBe(["enterprise:c"]);
        plan.Refresh.ShouldHaveSingleItem().Id.ShouldBe(lasting);
        plan.Refresh[0].Candidate.Value.ShouldBe(7m);
        plan.Close.ShouldBe([(cleared, AlertCloseReasons.ConditionCleared)]);
    }

    [Fact]
    public void Lifecycle_closes_disabled_rules_and_leaves_failed_rules_untouched()
    {
        var disabled = Guid.NewGuid();
        var failed = Guid.NewGuid();
        var plan = AlertLifecycle.Plan(
            [new ActiveAlert(disabled, HrMetricAlertCodes.StaffingCritical, "k1"), new ActiveAlert(failed, HrMetricAlertCodes.BelowSalaryRange, "k2")],
            [RuleOutcome.Off(HrMetricAlertCodes.StaffingCritical), RuleOutcome.Error(HrMetricAlertCodes.BelowSalaryRange)]);
        plan.Open.ShouldBeEmpty();
        plan.Refresh.ShouldBeEmpty();
        plan.Close.ShouldBe([(disabled, AlertCloseReasons.RuleDisabled)]);
    }

    [Fact]
    public void Turnover_window_days_count_only_present_months_and_the_current_month_up_to_today()
    {
        var current = new DateOnly(2026, 12, 1);
        var today = new DateOnly(2026, 12, 10);
        // Повне вікно: 11 повних місяців (2026-01…2026-11 = 334 дні) + 10 днів грудня.
        var all = Enumerable.Range(0, 12).Select(i => current.AddMonths(-11 + i)).ToList();
        AlertWindow.Days(all, current, today).ShouldBe(334 + 10);
        // Пропуск у середині (немає червня й липня 2026) — без їхніх 61 дня, а не від першого місяця до сьогодні.
        var gaps = all.Where(m => m.Month is not (6 or 7) || m.Year != 2026).ToList();
        AlertWindow.Days(gaps, current, today).ShouldBe(334 + 10 - 61);
        AlertWindow.Days([current], current, today).ShouldBe(10);
    }

    [Fact]
    public void Same_subject_of_another_rule_is_a_separate_alert()
    {
        var existing = Guid.NewGuid();
        var plan = AlertLifecycle.Plan([new ActiveAlert(existing, HrMetricAlertCodes.TurnoverAboveAverage, "department:x")],
            [RuleOutcome.Of(HrMetricAlertCodes.BelowSalaryRange, [C(HrMetricAlertCodes.BelowSalaryRange, "department:x")])]);
        plan.Open.ShouldHaveSingleItem().Code.ShouldBe(HrMetricAlertCodes.BelowSalaryRange);
        plan.Close.ShouldBeEmpty("правила, якого немає в оцінці, не чіпаємо");
    }

    [Fact]
    public void Alert_entity_raises_opened_once_and_closed_once()
    {
        var alert = new MetricAlert(C(HrMetricAlertCodes.EarlyTurnover, "enterprise:x", 9), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 11));
        alert.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<HrMetricAlertOpened>().Code.ShouldBe(HrMetricAlertCodes.EarlyTurnover);
        alert.ClearEvents();
        alert.Refresh(C(HrMetricAlertCodes.EarlyTurnover, "enterprise:x", 9), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 11)).ShouldBeFalse();
        alert.Refresh(C(HrMetricAlertCodes.EarlyTurnover, "enterprise:x", 11), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12)).ShouldBeTrue();
        alert.Acknowledge(Guid.NewGuid(), DateTimeOffset.UtcNow);
        alert.Status.ShouldBe(AlertStatuses.Acknowledged);
        alert.IntegrationEvents.ShouldBeEmpty("оновлення й «узято до відома» без повідомлень");
        alert.Close(AlertCloseReasons.ConditionCleared, DateTimeOffset.UtcNow);
        alert.Close(AlertCloseReasons.RuleDisabled, DateTimeOffset.UtcNow);
        alert.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<HrMetricAlertClosed>();
        alert.ClosedReason.ShouldBe(AlertCloseReasons.ConditionCleared);
    }

    [Fact]
    public void Alert_details_accept_only_whitelisted_keys()
    {
        Should.Throw<ArgumentException>(() => AlertDetails.Write(new Dictionary<string, string> { ["fullName"] = "Вигаданий" }));
        AlertDetails.Read(AlertDetails.Write(new Dictionary<string, string> { ["function"] = "mech" }))["function"].ShouldBe("mech");
    }

    [Fact]
    public void Template_model_of_alerts_is_a_whitelist_without_names_or_sums()
    {
        foreach (var code in HrMetricAlertCodes.All)
            ReportsTemplateCodes.All.ShouldContain(ReportsTemplateCodes.ForAlert(code));
        Should.NotThrow(() => ReportsTemplateCodes.EnsureModel(ReportsTemplateCodes.BelowSalaryRange, ["department", "enterprise", "count", "month", "link"]));
        Should.Throw<ArgumentException>(() => ReportsTemplateCodes.EnsureModel(ReportsTemplateCodes.BelowSalaryRange, ["salary"]));
        Should.Throw<ArgumentException>(() => ReportsTemplateCodes.EnsureModel(ReportsTemplateCodes.StaffingCritical, ["fullName"]));
        ReportsTemplateCodes.AllowedModelKeys.ShouldNotContain(k => k.Contains("salary") || k.Contains("name", StringComparison.OrdinalIgnoreCase));
    }
}
