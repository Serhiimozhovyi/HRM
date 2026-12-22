using Hrm.Modules.Recruiting.Application;
using Shouldly;

namespace Hrm.UnitTests;

public class RecruitingAnalyticsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, int> Order = new() { ["received"] = 0, ["screening"] = 1, ["hr_interview"] = 2, ["offer"] = 3, ["hired"] = 4 };

    [Fact]
    public void Visits_close_each_stage_and_withdrawal_is_not_a_stage()
    {
        var id = Guid.NewGuid();
        AnalyticsMath.Visits(id, [("screening", Start.AddDays(2)), ("received", Start), ("withdrawn", Start.AddDays(5))])
            .ShouldBe([new(id, "received", Start, Start.AddDays(2)), new(id, "screening", Start.AddDays(2), Start.AddDays(5))]);
        AnalyticsMath.Visits(id, [("received", Start)]).ShouldBe([new(id, "received", Start, null)]);
    }

    [Fact]
    public void Furthest_counts_skipped_stages_and_ignores_rejection_and_steps_back()
    {
        AnalyticsMath.Furthest(["received", "offer", "screening", "rejected"], Order).ShouldBe(3);
        AnalyticsMath.Furthest([], Order).ShouldBe(-1);
    }

    [Fact]
    public void Share_and_average_of_nothing_are_unknown_not_zero()
    {
        AnalyticsMath.Percent(0, 0).ShouldBeNull();
        AnalyticsMath.Percent(1, 3).ShouldBe(33.3);
        AnalyticsMath.Average([]).ShouldBeNull();
        AnalyticsMath.Average([1, 2]).ShouldBe(1.5);
    }
}
