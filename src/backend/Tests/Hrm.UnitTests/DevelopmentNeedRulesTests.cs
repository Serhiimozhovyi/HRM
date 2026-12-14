using Hrm.Modules.Development.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Розвиток персоналу, зріз 3 (ТЗ 8), PR 2: правила річної потреби — потреба за періодичністю й останнім фактом, охоплення. Дані вигадані.</summary>
public class DevelopmentNeedRulesTests
{
    private static readonly Guid Pos = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid OtherPos = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid Enterprise = Guid.Parse("00000000-0000-0000-0000-0000000000b1");

    [Fact]
    public void No_fact_always_needs_training()
    {
        NeedRules.Verdict(12, null, 2027).ShouldBe(new NeedVerdict(true, null));
        NeedRules.Verdict(null, null, 2027).ShouldBe(new NeedVerdict(true, null));
    }

    [Fact]
    public void One_time_type_with_any_fact_never_needs_training_again()
    {
        NeedRules.Verdict(null, new DateOnly(2001, 1, 1), 2027).ShouldBe(new NeedVerdict(false, null));
    }

    [Theory]
    [InlineData("2026-12-31", 12, 2027, true)]    // строк спливає рівно 31.12.2027 — потребує
    [InlineData("2027-01-01", 12, 2027, false)]   // 01.01.2028 — вже наступного року
    [InlineData("2025-01-01", 12, 2027, true)]    // строк минув
    [InlineData("2026-06-30", 6, 2026, true)]     // 30.12.2026
    [InlineData("2026-07-01", 6, 2026, false)]    // 01.01.2027
    public void Periodic_type_needs_training_when_the_term_ends_by_year_end(string last, int months, int year, bool needs)
    {
        var v = NeedRules.Verdict(months, DateOnly.Parse(last), year);
        v.Needs.ShouldBe(needs);
        v.ValidUntil.ShouldBe(DateOnly.Parse(last).AddMonths(months));
    }

    [Fact]
    public void Empty_coverage_means_everyone_and_filled_criteria_narrow_each_other()
    {
        var all = Course();
        NeedRules.Covered(all, Pos, null, null, Enterprise).ShouldBeTrue();

        var narrow = Course();
        narrow.SetMandatory(true, 12, null, [Pos], ["Робітники"], [], [Enterprise]);
        NeedRules.Covered(narrow, Pos, "робітники", null, Enterprise).ShouldBeTrue();
        NeedRules.Covered(narrow, OtherPos, "Робітники", null, Enterprise).ShouldBeFalse();
        NeedRules.Covered(narrow, Pos, null, null, Enterprise).ShouldBeFalse();
        NeedRules.Covered(narrow, Pos, "Робітники", null, Guid.NewGuid()).ShouldBeFalse();
    }

    private static Course Course() => Hrm.Modules.Development.Domain.Course.NewHrm("Вигаданий курс", null, "safety", "online", null, null, null, null);
}
