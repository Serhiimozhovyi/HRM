using Shouldly;
using Hrm.Modules.ManagerCabinet.Application;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Work;

namespace Hrm.UnitTests;

/// <summary>Метрики кабінету керівника (TDD «Визначення метрик»): чисті функції на вигаданих даних.</summary>
public class OrgMetricsTests
{
    private static readonly Guid Unit = Guid.NewGuid();
    private static readonly Guid Dept = Guid.NewGuid();
    private static DateOnly D(string s) => DateOnly.Parse(s);

    private static EmploymentSpan Span(Guid person, string start, string? end = null, decimal fte = 1m, Guid? unit = null) =>
        new(person, unit ?? Unit, Dept, fte, D(start), end is null ? null : D(end));

    [Fact]
    public void Filled_rate_is_capped_by_the_unit_rate_so_an_overfilled_unit_does_not_hide_a_vacant_one()
    {
        OrgMetrics.FilledFte(1m, [1m, 1m]).ShouldBe(1m);
        OrgMetrics.FilledFte(2m, [1m, 0.5m]).ShouldBe(1.5m);
        OrgMetrics.FilledFte(1m, []).ShouldBe(0m);
    }

    [Fact]
    public void Employment_activity_on_a_date_excludes_future_start_and_includes_end_today()
    {
        var today = D("2026-12-09");
        OrgMetrics.IsActive(Span(Guid.NewGuid(), "2026-12-10"), today).ShouldBeFalse();
        OrgMetrics.IsActive(Span(Guid.NewGuid(), "2026-12-09"), today).ShouldBeTrue();
        OrgMetrics.IsActive(Span(Guid.NewGuid(), "2020-01-01", "2026-12-09"), today).ShouldBeTrue();
        OrgMetrics.IsActive(Span(Guid.NewGuid(), "2020-01-01", "2026-12-08"), today).ShouldBeFalse();
        OrgMetrics.IsActive(Span(Guid.NewGuid(), "2020-01-01"), today).ShouldBeTrue();
    }

    [Fact]
    public void Transfer_is_not_a_leaving_but_a_gap_is()
    {
        var person = Guid.NewGuid();
        var first = Span(person, "2024-01-01", "2026-03-31");
        var transfer = Span(person, "2026-04-01", unit: Guid.NewGuid());
        OrgMetrics.IsLeaving(first, [first, transfer]).ShouldBeFalse();

        var afterGap = Span(person, "2026-04-02");
        OrgMetrics.IsLeaving(first, [first, afterGap]).ShouldBeTrue();
        OrgMetrics.IsLeaving(first, [first]).ShouldBeTrue();
        OrgMetrics.IsLeaving(Span(person, "2024-01-01"), []).ShouldBeFalse(); // відносини тривають
    }

    [Fact]
    public void Month_ends_inside_a_twelve_month_window_are_exactly_twelve()
    {
        foreach (var today in new[] { "2026-12-09", "2026-12-31", "2028-02-29", "2027-03-01" })
        {
            var to = D(today);
            var from = to.AddMonths(-12).AddDays(1);
            OrgMetrics.MonthEnds(from, to).Count.ShouldBe(12, today);
        }
        OrgMetrics.MonthEnds(D("2026-12-10"), D("2026-12-20")).ShouldBeEmpty();
    }

    [Fact]
    public void Average_headcount_is_the_mean_of_month_end_counts()
    {
        // Період 2026-01-01..2026-03-31: кінці місяців 31.01, 28.02, 31.03.
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var spans = new[]
        {
            Span(a, "2020-01-01"),                    // на кінці всіх трьох місяців: 1, 1, 1
            Span(b, "2026-02-15"),                    // з 15.02: 0, 1, 1
            Span(c, "2020-01-01", "2026-02-27")       // звільнена до 28.02: 1, 0, 0
        };
        // 31.01: a, c = 2; 28.02: a, b = 2; 31.03: a, b = 2 → середнє 2.
        OrgMetrics.AverageHeadcount(spans, D("2026-01-01"), D("2026-03-31")).ShouldBe(2m);

        var spans2 = new[] { Span(a, "2020-01-01"), Span(b, "2026-03-31") };
        // 31.01: 1, 28.02: 1, 31.03: 2 → 4/3.
        Math.Round(OrgMetrics.AverageHeadcount(spans2, D("2026-01-01"), D("2026-03-31")), 4).ShouldBe(1.3333m);
        // Людина, що працює два штатні місця, рахується один раз.
        var twice = new[] { Span(a, "2020-01-01"), Span(a, "2020-01-01", unit: Guid.NewGuid()) };
        OrgMetrics.Headcount(twice, D("2026-03-31")).ShouldBe(1);
    }

    [Fact]
    public void Percent_has_one_decimal_and_is_null_for_empty_denominator()
    {
        OrgMetrics.Percent(1, 3).ShouldBe(33.3m);
        OrgMetrics.Percent(2, 3).ShouldBe(66.7m);
        OrgMetrics.Percent(1, 0).ShouldBeNull();
    }

    [Fact]
    public void Tenure_years_have_one_decimal()
    {
        OrgMetrics.Years(365.25 * 2.04).ShouldBe(2.0m);
        OrgMetrics.Years(365.25 * 2.06).ShouldBe(2.1m);
    }
}

public class CabinetMetricsTests
{
    [Fact]
    public void Empty_plan_gives_no_percent_instead_of_a_misleading_number()
    {
        CabinetMetrics.FillPercent(0m, 0m).ShouldBeNull();
        CabinetMetrics.FillPercent(0m, 2m).ShouldBeNull();
        CabinetMetrics.BelowThreshold(null, 85m).ShouldBeFalse();
    }

    [Fact]
    public void Fill_percent_deviation_and_threshold()
    {
        CabinetMetrics.FillPercent(8m, 6.5m).ShouldBe(81.3m);
        CabinetMetrics.Deviation(8m, 6.5m).ShouldBe(-1.5m);
        CabinetMetrics.BelowThreshold(81.3m, 85m).ShouldBeTrue();
        CabinetMetrics.BelowThreshold(85m, 85m).ShouldBeFalse();
    }

    [Fact]
    public void Uncovered_vacant_rates_exclude_rates_that_already_have_a_vacancy()
    {
        CabinetMetrics.UncoveredVacantRates(10m, 6m, 3m).ShouldBe(1m);
        CabinetMetrics.UncoveredVacantRates(10m, 6m, 6m).ShouldBe(0m);
        CabinetMetrics.UncoveredVacantRates(10m, 10m, 2m).ShouldBe(0m); // ніколи не від'ємне
        CabinetMetrics.RatesToClose([(3, 1), (2, 2), (1, 5)]).ShouldBe(2m);
    }

    [Fact]
    public void Vacancy_age_is_counted_in_kyiv_calendar_days_and_buckets_use_thresholds()
    {
        var today = new DateOnly(2026, 12, 9);
        // 2026-10-08 21:30 UTC = 2026-10-09 00:30 за Києвом (літній час скінчився 25.10, тож UTC+3) → 61 день.
        CabinetMetrics.AgeDays(today, new DateTimeOffset(2026, 10, 8, 21, 30, 0, TimeSpan.Zero)).ShouldBe(61);
        CabinetMetrics.AgeDays(today, new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)).ShouldBe(0);
        CabinetMetrics.AgeDays(today, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)).ShouldBe(0);

        var ages = new[] { 10, 60, 61, 90, 120 };
        CabinetMetrics.OlderThan(ages, [60, 90]).ShouldBe([(60, 4), (90, 2)]);
        CabinetMetrics.Average(ages).ShouldBe(68.2m);
        CabinetMetrics.Average([]).ShouldBeNull();
    }

    [Fact]
    public void Tenure_from_the_earliest_start()
    {
        CabinetMetrics.Years(new DateOnly(2024, 12, 9), new DateOnly(2026, 12, 9)).ShouldBe(2.0m);
        CabinetMetrics.Years(new DateOnly(2027, 1, 1), new DateOnly(2026, 12, 9)).ShouldBeNull();
    }
}

public class InboxOrderTests
{
    private static PendingAction Action(string key, string module, string? due, bool overdue) =>
        new(key, module, key.Split(':')[0], "t", "s", "d", due is null ? null : DateOnly.Parse(due), overdue, "/x");

    [Fact]
    public void Overdue_first_then_by_due_date_then_undated_and_duplicates_are_merged()
    {
        var merged = InboxOrder.Sort(
        [
            Action("a:3", "Recruiting", "2026-12-20", false),
            Action("b:1", "Onboarding", null, false),
            Action("a:1", "Recruiting", "2026-12-12", true),
            Action("c:1", "Onboarding", "2026-12-10", true),
            Action("a:2", "Recruiting", "2026-12-11", false),
            Action("a:2", "Recruiting", "2026-12-11", false)
        ]);
        merged.Select(a => a.Key).ShouldBe(["c:1", "a:1", "a:2", "a:3", "b:1"]);
    }
}
