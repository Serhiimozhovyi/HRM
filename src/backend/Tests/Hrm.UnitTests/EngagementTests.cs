using Hrm.Modules.Engagement.Domain;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class EngagementTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);

    private static EnpsNode Node(Guid? id, Guid? parent, int votes) => new(id, parent, "x", votes, new EnpsCounts(votes, 0, 0));

    [Theory]
    [InlineData(0, 0, 0, 1)]
    [InlineData(6, 0, 0, 1)]
    [InlineData(7, 0, 1, 0)]
    [InlineData(8, 0, 1, 0)]
    [InlineData(9, 1, 0, 0)]
    [InlineData(10, 1, 0, 0)]
    public void Score_belongs_to_one_group(int score, int promoters, int passives, int detractors) =>
        EnpsCounts.Of(score).ShouldBe(new EnpsCounts(promoters, passives, detractors));

    [Fact]
    public void Enps_is_promoters_minus_detractors()
    {
        EnpsCounts.Score(5, 2, 10).ShouldBe(30);
        EnpsCounts.Score(0, 3, 3).ShouldBe(-100);
        EnpsCounts.Score(1, 0, 8).ShouldBe(13);
    }

    [Fact]
    public void Small_department_and_what_would_reveal_it_are_hidden()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var root = Node(null, null, 0);
        var shown = EnpsTree.Compute([Node(a, null, 10), Node(b, null, 8), Node(c, null, 3)], root, 5).ToDictionary(r => r.Node.Id ?? Guid.Empty, r => r.Shown?.Total);
        shown[Guid.Empty].ShouldBe(21);
        shown[c].ShouldBeNull();
        // Якби видно було і A, і B, то 21 − 10 − 8 = 3 розкрило б C.
        new[] { shown[a], shown[b] }.Count(x => x is null).ShouldBe(1);
    }

    [Fact]
    public void Company_below_threshold_hides_everything() =>
        EnpsTree.Compute([Node(Guid.NewGuid(), null, 4)], Node(null, null, 0), 5).ShouldAllBe(r => r.Shown == null);

    [Fact]
    public void No_shown_numbers_reveal_a_group_below_the_threshold()
    {
        const int min = 5;
        var random = new Random(20261222);
        for (var run = 0; run < 500; run++)
        {
            var root = Node(null, null, random.Next(0, 9));
            var nodes = new List<EnpsNode>();
            for (var i = 0; i < random.Next(1, 12); i++)
                nodes.Add(Node(Guid.NewGuid(), nodes.Count == 0 || random.Next(3) == 0 ? null : nodes[random.Next(nodes.Count)].Id, random.Next(0, 13)));
            var results = EnpsTree.Compute(nodes, root, min);
            results.Count.ShouldBe(nodes.Count + 1);
            foreach (var r in results)
            {
                var children = results.Where(x => x.Node != root && x != r && x.Node.ParentId == r.Node.Id).ToList();
                if (r.Shown is not { } total) { children.ShouldAllBe(x => x.Shown == null); continue; }
                total.Total.ShouldBeGreaterThanOrEqualTo(min);
                var rest = total.Total - children.Sum(x => x.Shown?.Total ?? 0);
                (rest == 0 || rest >= min).ShouldBeTrue($"залишок {rest}");
            }
        }
    }

    [Theory]
    [InlineData(PlanStatuses.Done, -10, Lights.Green)]
    [InlineData(PlanStatuses.Cancelled, -10, Lights.Grey)]
    [InlineData(PlanStatuses.Planned, -1, Lights.Red)]
    [InlineData(PlanStatuses.InProgress, -1, Lights.Red)]
    [InlineData(PlanStatuses.Planned, 0, Lights.Yellow)]
    [InlineData(PlanStatuses.Planned, 14, Lights.Yellow)]
    [InlineData(PlanStatuses.Planned, 15, Lights.Green)]
    [InlineData(PlanStatuses.InProgress, 7, Lights.Yellow)]
    [InlineData(PlanStatuses.InProgress, 8, Lights.Green)]
    public void Plan_light_follows_status_and_due_date(string status, int days, string light) => PlanAction.LightOf(status, Today.AddDays(days), Today).ShouldBe(light);

    [Fact]
    public void Kpi_percent_depends_on_direction_and_stays_within_bounds()
    {
        KpiRules.Percent(KpiDirections.Up, 200, 150).ShouldBe(75);
        KpiRules.Percent(KpiDirections.Up, 1, 1000).ShouldBe(KpiRules.MaxPercent);
        KpiRules.Percent(KpiDirections.Down, 2, 2).ShouldBe(100);
        KpiRules.Percent(KpiDirections.Down, 2, 4)!.Value.ShouldBeLessThan(100);
        KpiRules.Percent(KpiDirections.Down, 2, 0)!.Value.ShouldBeGreaterThanOrEqualTo(100);
        KpiRules.Percent(KpiDirections.Up, 200, null).ShouldBeNull();
    }

    [Fact]
    public void Kpi_total_ignores_goals_without_fact_and_does_not_let_one_goal_cover_another()
    {
        KpiRules.Total([(50, 200m), (50, 50m)]).ShouldBe(75);
        KpiRules.Total([(50, 80m), (50, null)]).ShouldBe(80);
        KpiRules.Total([(50, null)]).ShouldBeNull();
        KpiRules.Light(null, 80).ShouldBe(Lights.Grey);
        KpiRules.Light(100, 80).ShouldBe(Lights.Green);
        KpiRules.Light(80, 80).ShouldBe(Lights.Yellow);
        KpiRules.Light(79, 80).ShouldBe(Lights.Red);
    }

    [Fact]
    public void Withdrawn_leave_intent_keeps_no_text_and_cannot_change()
    {
        var i = new LeaveIntent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [], Today, DateTimeOffset.UnixEpoch);
        i.SetMessage("шифротекст");
        i.Take(Guid.NewGuid());
        i.Withdraw(DateTimeOffset.UnixEpoch);
        (i.Message, i.PlannedOn, i.Open).ShouldBe(("", null, false));
        Should.Throw<AppException>(() => i.Close(Guid.NewGuid(), LeaveIntentOutcomes.Stayed, "", DateTimeOffset.UnixEpoch)).Code.ShouldBe("leave_intent_closed");
    }
}
