using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Компенсації (TDD hr-metrics-payroll, PR 2, «Перевірка → Юніт»): округлення до 100 грн, приховування клітинок статистики окладів, перевірка рядків
/// діапазону, детермінована заглушка, перевірка адаптера. Лише вигадані суми.
/// </summary>
public class CompensationTests
{
    [Theory]
    [InlineData(12349.99, 12300)]
    [InlineData(12350, 12400)]
    [InlineData(12351, 12400)]
    [InlineData(49.99, 0)]
    [InlineData(50, 100)]
    [InlineData(100, 100)]
    [InlineData(23456.78, 23500)]
    public void Salary_amounts_are_rounded_to_100_uah_half_away_from_zero_like_postgres(decimal value, decimal expected) =>
        SalaryStatsRules.Round100(value).ShouldBe(expected);

    [Fact]
    public void A_small_group_cell_is_hidden_entirely_including_n_and_min_max()
    {
        var hidden = SalaryStatsRules.Cell(4, 15000m, 14800m, 12000m, 19000m, 1, minGroup: 5);
        hidden.Suppressed.ShouldBeTrue();
        hidden.N.ShouldBeNull();
        hidden.Mean.ShouldBeNull();
        hidden.Median.ShouldBeNull();
        hidden.Min.ShouldBeNull();
        hidden.Max.ShouldBeNull();
        hidden.BelowRange.ShouldBeNull();
    }

    [Fact]
    public void A_cell_at_the_threshold_shows_rounded_values()
    {
        var cell = SalaryStatsRules.Cell(5, 15049.40m, 14851m, 12010m, 19050m, 2, minGroup: 5);
        cell.Suppressed.ShouldBeFalse();
        cell.N.ShouldBe(5);
        cell.Mean.ShouldBe(15000m);
        cell.Median.ShouldBe(14900m);
        cell.Min.ShouldBe(12000m);
        cell.Max.ShouldBe(19100m);
        cell.BelowRange.ShouldBe(2);
        cell.ToString().ShouldNotContain("15000");
    }

    [Theory]
    [InlineData("P-1", "", "", "2026-01-01", "10000", "12000", "15000", null)]
    [InlineData("", "G3", "E1", "01.01.2026", "10 000,50", "", "15000", null)]
    [InlineData("", "", "", "2026-01-01", "10000", "", "15000", SalaryRangeErrorCodes.MissingKey)]
    [InlineData("P-1", "G3", "", "2026-01-01", "10000", "", "15000", SalaryRangeErrorCodes.BothKeys)]
    [InlineData("P-1", "", "", "2026-13-01", "10000", "", "15000", SalaryRangeErrorCodes.BadDate)]
    [InlineData("P-1", "", "", "2026-01-01", "десять", "", "15000", SalaryRangeErrorCodes.BadAmount)]
    [InlineData("P-1", "", "", "2026-01-01", "", "", "15000", SalaryRangeErrorCodes.BadAmount)]
    [InlineData("P-1", "", "", "2026-01-01", "16000", "", "15000", SalaryRangeErrorCodes.RangeOrder)]
    [InlineData("P-1", "", "", "2026-01-01", "10000", "16000", "15000", SalaryRangeErrorCodes.RangeOrder)]
    [InlineData("P-1", "", "", "2026-01-01", "0", "", "15000", SalaryRangeErrorCodes.RangeOrder)]
    [InlineData("P-1", "", "", "2026-01-01", "10000", "", "1000000000", SalaryRangeErrorCodes.RangeOrder)]
    [InlineData("P-1", "", "", "2026-01-01", "1.2e4", "1.5E4", "18000", null)]
    [InlineData("P-1", "", "", "2026-01-01", "-1e4", "", "18000", SalaryRangeErrorCodes.RangeOrder)]
    public void Range_rows_are_validated(string position, string grade, string enterprise, string from, string min, string mid, string max, string? error)
    {
        var (row, code) = SalaryRangeRules.Parse(7, position, grade, enterprise, from, min, mid, max);
        code.ShouldBe(error);
        if (error is null)
        {
            row.ShouldNotBeNull();
            row.Row.ShouldBe(7);
        }
        else row.ShouldBeNull();
    }

    [Fact]
    public void A_parsed_row_keeps_amounts_and_the_key_without_sums_in_text()
    {
        var (row, _) = SalaryRangeRules.Parse(2, "", "G3", "E1", "01.01.2026", "10 000,50", "", "15000");
        row!.Min.ShouldBe(10000.50m);
        row.Mid.ShouldBeNull();
        row.Grade.ShouldBe("G3");
        row.EnterpriseExtRef.ShouldBe("E1");
        row.Key.ShouldBe("G3");
        row.ToString().ShouldNotContain("10000");
    }

    [Fact]
    public void Json_numbers_in_exponent_notation_are_amounts()
    {
        SalaryRangeRules.TryAmount("1.25e4", out var v).ShouldBeTrue();
        v.ShouldBe(12500m);
        SalaryRangeRules.TryAmount("12 500,5", out var w).ShouldBeTrue();
        w.ShouldBe(12500.5m);
    }

    [Theory]
    [InlineData("P-1", "P-1")]
    [InlineData("ПОС/12.А_3", "ПОС/12.А_3")]
    [InlineData("000123-A", "000123-A")]
    [InlineData("25000", "")]
    [InlineData("25000.50", "")]
    [InlineData("25000,50", "")]
    [InlineData("1.2e4", "")]
    [InlineData("12 000", "")]
    [InlineData("код з пробілом", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Error_keys_are_kept_only_when_they_look_like_a_code_and_not_like_an_amount(string? key, string expected) =>
        SalaryRangeRules.SafeExtRef(key).ShouldBe(expected);

    [Fact]
    public void Error_key_longer_than_64_characters_is_dropped() =>
        SalaryRangeRules.SafeExtRef(new string('A', 65)).ShouldBe("");

    [Fact]
    public void Stub_ranges_are_deterministic_ordered_and_fictional()
    {
        var a = StubSalaryRanges.Generate(["P-B", "P-A", "P-A", ""]);
        var b = StubSalaryRanges.Generate(["P-A", "P-B"]);
        a.Select(r => (r.PositionExtRef, r.Min, r.Mid, r.Max)).ShouldBe(b.Select(r => (r.PositionExtRef, r.Min, r.Mid, r.Max)));
        a.Select(r => r.PositionExtRef).ShouldBe(["P-A", "P-B"]);
        foreach (var r in a)
        {
            r.Min.ShouldBeInRange(8000m, 27500m);
            (r.Min % 500m).ShouldBe(0m);
            SalaryRangeRules.InOrder(r.Min, r.Mid, r.Max).ShouldBeTrue();
            r.ValidFrom.ShouldBe(StubSalaryRanges.ValidFrom);
            r.Grade.ShouldBeNull();
            r.EnterpriseExtRef.ShouldBeNull();
        }
    }

    [Theory]
    [InlineData("", "Production", false)]
    [InlineData("file", "Production", false)]
    [InlineData("stub", "Local", true)]
    [InlineData("stub", "CI", true)]
    [InlineData("stub", "Testing", true)]
    public void Allowed_adapters_pass_the_startup_check(string adapter, string environment, bool allowStub) =>
        Should.NotThrow(() => CompAdapters.Validate(adapter, environment, allowStub));

    [Theory]
    [InlineData("stub", "Production", true)]
    [InlineData("stub", "PredProd", true)]
    [InlineData("stub", "Local", false)]
    [InlineData("onec", "Local", true)]
    [InlineData("excel", "Local", true)]
    public void Stub_outside_dev_or_without_the_flag_and_unknown_adapters_stop_the_host(string adapter, string environment, bool allowStub) =>
        Should.Throw<InvalidOperationException>(() => CompAdapters.Validate(adapter, environment, allowStub));

    [Theory]
    [InlineData("T-1", "2026", "Bonus", "Річна премія", "12345,678", null)]
    [InlineData("", "2026", "bonus", "Премія", "1", "missing_person")]
    [InlineData("T-1", "2027", "bonus", "Премія", "1", "bad_year")]
    [InlineData("T-1", "2026", "salary", "Премія", "1", "unknown_article")]
    [InlineData("T-1", "2026", "benefit", " ", "1", "bad_name")]
    [InlineData("T-1", "2026", "benefit", "Абонемент", "0", "bad_amount")]
    [InlineData("T-1", "2026", "benefit", "Абонемент", "", "bad_amount")]
    public void Reward_rows_are_checked(string person, string year, string article, string name, string amount, string? expected)
    {
        var (row, error) = RewardRowRules.Parse(2, person, year, article, name, amount, 2026);
        error.ShouldBe(expected);
        if (expected is null) (row!.Article, row.Amount).ShouldBe((RewardArticles.Bonus, 12345.68m));
        else row.ShouldBeNull();
    }

    [Fact]
    public void Kyiv_month_helpers()
    {
        Kyiv.MonthOf(new DateOnly(2026, 12, 11)).ShouldBe(new DateOnly(2026, 12, 1));
        Kyiv.EndOf(new DateOnly(2026, 2, 1)).ShouldBe(new DateOnly(2026, 2, 28));
    }
}
