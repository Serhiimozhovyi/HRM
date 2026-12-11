using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>SLA-поля найму за Києвом, стан листа й форма масової дії (TDD «API для інтерфейсу найму», PR 2).</summary>
public class SlaFieldsTests
{
    private static DateTimeOffset Utc(int y, int m, int d, int h, int min) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    [Fact]
    public void Due_date_is_the_entry_plus_calendar_days_and_a_stage_without_sla_has_none()
    {
        var entered = Utc(2026, 12, 10, 8, 0);

        SlaCalculator.DueAt(entered, 3).ShouldBe(Utc(2026, 12, 13, 8, 0));
        SlaCalculator.DueAt(entered, null).ShouldBeNull();
        SlaCalculator.DueAt(entered, 0).ShouldBeNull();
    }

    [Fact]
    public void Days_on_stage_are_kyiv_calendar_days_so_the_boundary_is_kyiv_midnight_not_utc()
    {
        // Зима: Київ = UTC+2. 22:30 UTC = 00:30 наступної доби за Києвом.
        var entered = Utc(2026, 12, 10, 21, 59);

        SlaCalculator.DaysOnStage(entered, Utc(2026, 12, 10, 21, 59)).ShouldBe(0);
        SlaCalculator.DaysOnStage(entered, Utc(2026, 12, 10, 22, 0)).ShouldBe(1);   // 00:00 11 грудня за Києвом
        SlaCalculator.DaysOnStage(entered, Utc(2026, 12, 11, 21, 59)).ShouldBe(1);
        SlaCalculator.DaysOnStage(entered, Utc(2026, 12, 11, 22, 0)).ShouldBe(2);
    }

    [Fact]
    public void Days_on_stage_never_go_negative()
    {
        SlaCalculator.DaysOnStage(Utc(2026, 12, 11, 12, 0), Utc(2026, 12, 10, 12, 0)).ShouldBe(0);
    }

    [Fact]
    public void Overdue_days_is_null_when_not_overdue_zero_on_the_same_kyiv_day_and_counts_dates_after_that()
    {
        var due = Utc(2026, 12, 10, 9, 0); // 11:00 за Києвом

        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 9, 0)).ShouldBeNull();  // рівно строк: ще не прострочено
        SlaCalculator.OverdueDays(null, Utc(2026, 12, 10, 9, 0)).ShouldBeNull();
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 9, 1)).ShouldBe(0);      // прострочено сьогодні
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 21, 59)).ShouldBe(0);    // 23:59 за Києвом
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 22, 0)).ShouldBe(1);     // 00:00 за Києвом
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 12, 8, 0)).ShouldBe(2);
    }

    [Fact]
    public void Kyiv_day_boundary_follows_the_summer_time_change()
    {
        // 29 березня 2026 о 03:00 за Києвом годинник іде на 04:00 (UTC+2 → UTC+3).
        var entered = Utc(2026, 3, 28, 22, 30);   // 00:30 29 березня (UTC+2)

        SlaCalculator.DaysOnStage(entered, Utc(2026, 3, 29, 20, 59)).ShouldBe(0);  // 23:59 29 березня (UTC+3)
        SlaCalculator.DaysOnStage(entered, Utc(2026, 3, 29, 21, 0)).ShouldBe(1);   // 00:00 30 березня (UTC+3)
    }

    [Fact]
    public void Overdue_follows_the_exact_instant_while_the_day_counters_follow_kyiv_dates()
    {
        var due = Utc(2026, 12, 10, 21, 0);      // 23:00 за Києвом

        SlaCalculator.IsOverdue(due, Utc(2026, 12, 10, 21, 1)).ShouldBeTrue();
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 21, 1)).ShouldBe(0);
        SlaCalculator.OverdueDays(due, Utc(2026, 12, 10, 22, 1)).ShouldBe(1);
    }
}

public class LetterStatusTests
{
    [Theory]
    [InlineData(false, true, "offer", true, "not_requested")]
    [InlineData(true, false, "offer", true, "toggle_off")]
    [InlineData(true, true, null, true, "no_template")]
    [InlineData(true, true, "offer", false, "no_email")]
    [InlineData(true, true, "offer", true, "queued")]
    public void Letter_status_names_the_first_reason_it_was_not_queued(bool requested, bool toggle, string? template, bool email, string expected)
    {
        var status = LetterStatuses.Of(requested, toggle, template, email);

        status.Status.ShouldBe(expected);
        status.Requested.ShouldBe(requested);
    }
}

public class BulkRequestRulesTests
{
    private static BulkSelection Ids(params Guid[] ids) => new(ids, null, null, null, null, null);

    private static BulkSelection Filter(int expected) => new(null, null, null, new CandidateFilter(Overdue: true), expected, null);

    private static string[] Fields(CandidateBulkRequest request) => BulkRequestRules.Validate(request).Select(e => e.PropertyName).ToArray();

    [Fact]
    public void A_valid_request_by_ids_and_by_filter_has_no_errors()
    {
        var vacancy = Guid.NewGuid();
        BulkRequestRules.Validate(new("add_to_vacancy", Ids(Guid.NewGuid()), new(vacancy, null, null, null, null, null))).ShouldBeEmpty();
        BulkRequestRules.Validate(new("move_stage", Filter(137), new(vacancy, "screening", null, null, true, null))).ShouldBeEmpty();
        BulkRequestRules.Validate(new("move_to_reserve", Ids(Guid.NewGuid()), new(null, null, null, null, null, "keep_applications"))).ShouldBeEmpty();
    }

    [Fact]
    public void Unknown_action_and_missing_selection_are_rejected()
    {
        Fields(new("delete_all", Ids(Guid.NewGuid()), null)).ShouldContain("action");
        Fields(new("add_to_vacancy", null, new(Guid.NewGuid(), null, null, null, null, null))).ShouldContain("selection");
    }

    [Fact]
    public void Selection_is_either_ids_or_a_condition_with_expected_total_never_both()
    {
        var p = new BulkParams(Guid.NewGuid(), null, null, null, null, null);

        Fields(new("add_to_vacancy", new(null, null, null, new CandidateFilter(), null, null), p)).ShouldContain("selection.expectedTotal");
        Fields(new("add_to_vacancy", new(null, null, null, null, -1, null), p)).ShouldContain("selection.expectedTotal");
        Fields(new("add_to_vacancy", Ids(), p)).ShouldContain("selection.ids");
        Fields(new("add_to_vacancy", new([Guid.NewGuid()], null, null, new CandidateFilter(), 3, null), p)).ShouldContain("selection");
    }

    [Fact]
    public void Exclusions_are_capped_by_the_hard_bulk_limit()
    {
        var p = new BulkParams(Guid.NewGuid(), null, null, null, null, null);
        BulkSelection Excluding(int count) =>
            new(null, null, null, new CandidateFilter(), 10, Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList());

        Fields(new("add_to_vacancy", Excluding(BulkSettings.HardMax), p)).ShouldNotContain("selection.excludeIds");
        Fields(new("add_to_vacancy", Excluding(BulkSettings.HardMax + 1), p)).ShouldContain("selection.excludeIds");
    }

    [Fact]
    public void Filter_of_the_selection_is_validated_like_the_search_filter()
    {
        var bad = new BulkSelection(null, null, null, new CandidateFilter(ApplicationStatuses: ["zzz"]), 1, null);

        Fields(new("add_to_vacancy", bad, new(Guid.NewGuid(), null, null, null, null, null))).ShouldContain("selection.filter.applicationStatuses");
    }

    [Fact]
    public void Move_stage_needs_vacancy_stage_and_a_reason_for_rejection()
    {
        Fields(new("move_stage", Ids(Guid.NewGuid()), new(null, null, null, null, null, null))).ShouldBe(["params.vacancyId", "params.stage"], ignoreOrder: true);
        Fields(new("move_stage", Ids(Guid.NewGuid()), new(Guid.NewGuid(), "rejected", null, null, null, null))).ShouldBe(["params.rejectReason"]);
        Fields(new("move_stage", Ids(Guid.NewGuid()), new(Guid.NewGuid(), "rejected", "Не підійшов", null, null, null))).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("close")]
    public void Reserve_requires_an_explicit_mode_without_a_default(string? mode)
    {
        // Q-117: що робити з активними наймами, обирає людина; тому режиму за замовчуванням немає.
        var request = new CandidateBulkRequest("move_to_reserve", Ids(Guid.NewGuid()), new(null, null, null, null, null, mode));

        Fields(request).ShouldBe(["params.reserveMode"]);
        Fields(request with { Params = null }).ShouldBe(["params.reserveMode"]);
    }

    [Fact]
    public void Search_text_and_reason_never_reach_the_log_through_to_string()
    {
        var selection = new BulkSelection(null, null, "Секретний Запит", null, 5, null);
        var p = new BulkParams(null, "rejected", "Приватна причина", "Приватний коментар", null, null);

        selection.ToString().ShouldNotContain("Секретний");
        $"{new CandidateBulkRequest("move_stage", selection, p)}".ShouldNotContain("Секретний");
        $"{new CandidateBulkRequest("move_stage", selection, p)}".ShouldNotContain("Приватн");
    }
}
