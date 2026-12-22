using Hrm.Modules.Development.Domain;

namespace Hrm.UnitTests;

public class TrainingRatingRulesTests
{
    [Theory]
    [InlineData(9, 2, null)]
    [InlineData(13, 3, 4.3)]
    [InlineData(0, 0, null)]
    public void Average_appears_only_from_the_minimum(int sum, int count, double? expected) =>
        Assert.Equal((decimal?)expected, RatingRules.Average(sum, count, 3));

    [Fact]
    public void Type_average_is_hidden_when_it_would_reveal_a_small_event()
    {
        // 5 оцінок мінус показані 3 дають приховані 2.
        Assert.Null(RatingRules.TypeAverage([(15, 3), (2, 2)], 3));
        Assert.Equal(3.7m, RatingRules.TypeAverage([(15, 3), (2, 2), (5, 1)], 3));
        Assert.Equal(5m, RatingRules.TypeAverage([(15, 3), (0, 0)], 3));
        Assert.Null(RatingRules.TypeAverage([(5, 1)], 3));
    }
}
