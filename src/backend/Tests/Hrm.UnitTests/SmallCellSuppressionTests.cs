using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Платформний поріг малих груп (<see cref="SmallCellSuppression{TRow}"/>): ті самі випадки, що в Psychology (вона переходить на хелпер окремим PR),
/// плюс доповнення зрізу (фільтр за підрозділом) і ключі, що ніколи не показуються.
/// </summary>
public class SmallCellSuppressionTests
{
    private static readonly DateOnly Q1 = new(2027, 1, 1);

    private sealed record Row(Guid Subject, DateOnly Day, string Cell);

    private static IEnumerable<Row> Subjects(int count, DateOnly day, string cell = "voluntary") =>
        Enumerable.Range(0, count).Select(_ => new Row(Guid.NewGuid(), day, cell));

    private static SmallCellSuppression<Row> Rule(string period, DateOnly start) => new(period, start, 5, r => r.Subject, r => r.Day);

    [Fact]
    public void A_single_hidden_cell_hides_the_next_smallest_one_too()
    {
        var rows = Subjects(8, Q1.AddDays(3), "voluntary").Concat(Subjects(6, Q1.AddDays(4), "involuntary")).Concat(Subjects(2, Q1.AddDays(5), "mutual")).ToList();
        var cells = Rule("month", Q1).Cells(rows, r => r.Cell);
        cells["mutual"].Suppressed.ShouldBeTrue();
        cells["involuntary"].Suppressed.ShouldBeTrue();
        cells["voluntary"].Value.ShouldBe(8);
    }

    [Fact]
    public void Two_hidden_cells_need_no_extra_suppression_and_a_quarter_minus_visible_months_is_hidden()
    {
        var two = Subjects(8, Q1.AddDays(3), "a").Concat(Subjects(2, Q1.AddDays(4), "b")).Concat(Subjects(1, Q1.AddDays(5), "c")).ToList();
        var cells = Rule("month", Q1).Cells(two, r => r.Cell);
        cells["a"].Value.ShouldBe(8);
        cells["b"].Suppressed.ShouldBeTrue();
        cells["c"].Suppressed.ShouldBeTrue();

        var leaky = Subjects(6, Q1.AddDays(2)).Concat(Subjects(2, Q1.AddMonths(1).AddDays(2))).Concat(Subjects(6, Q1.AddMonths(2).AddDays(2))).ToList();
        Rule("quarter", Q1).Hidden(leaky).ShouldBeTrue();
        Rule("quarter", Q1).Hidden(Subjects(6, Q1.AddDays(2)).Concat(Subjects(7, Q1.AddMonths(2).AddDays(2))).ToList()).ShouldBeFalse();
    }

    [Fact]
    public void Threshold_counts_distinct_subjects_not_rows_and_periods_are_calendar_aligned()
    {
        var one = Guid.NewGuid();
        var rows = Enumerable.Range(0, 9).Select(_ => new Row(one, Q1, "x")).ToList();
        Rule("month", Q1).Hidden(rows).ShouldBeTrue();
        SmallCellSuppression.Suppressed(4, 5).ShouldBeTrue();
        SmallCellSuppression.Suppressed(5, 5).ShouldBeFalse();
        SmallCellSuppression.Period("quarter", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 4, 1), new DateOnly(2027, 7, 1)));
        Should.Throw<AppException>(() => SmallCellSuppression.Period("week", Q1));
    }

    [Fact]
    public void A_slice_is_hidden_when_its_complement_in_the_scope_is_small_so_it_cannot_be_derived_by_subtraction()
    {
        var slice = Subjects(6, Q1.AddDays(3)).ToList();
        var rule = Rule("month", Q1);
        rule.Hidden(slice, []).ShouldBeFalse();
        rule.Hidden(slice, Subjects(1, Q1.AddDays(4)).ToList()).ShouldBeTrue();
        rule.Hidden(slice, Subjects(5, Q1.AddDays(4)).ToList()).ShouldBeFalse();
        // Порожній зріз нічого не розкриває, навіть із малим доповненням.
        rule.Hidden([], Subjects(1, Q1.AddDays(4)).ToList()).ShouldBeFalse();
    }

    [Fact]
    public void A_cell_is_hidden_when_its_pair_in_the_complement_is_small()
    {
        var slice = Subjects(6, Q1.AddDays(3), "a").Concat(Subjects(7, Q1.AddDays(3), "b")).Concat(Subjects(8, Q1.AddDays(3), "c")).ToList();
        var complement = Subjects(2, Q1.AddDays(4), "a").Concat(Subjects(9, Q1.AddDays(4), "b")).ToList();
        var cells = Rule("month", Q1).Cells(slice, r => r.Cell, complement);
        cells["a"].Suppressed.ShouldBeTrue();
        // Одна прихована клітинка тягне наступну найменшу (b), c лишається.
        cells["b"].Suppressed.ShouldBeTrue();
        cells["c"].Value.ShouldBe(8);
    }

    [Fact]
    public void Undisclosed_keys_are_never_returned_and_already_pair_a_single_hidden_cell()
    {
        var rows = Subjects(8, Q1.AddDays(3), "pay").Concat(Subjects(1, Q1.AddDays(3), "career")).Concat(Subjects(2, Q1.AddDays(3), "")).ToList();
        var cells = Rule("month", Q1).Cells(rows, r => r.Cell, undisclosed: new HashSet<string> { "" });
        cells.ShouldNotContainKey("");
        cells["career"].Suppressed.ShouldBeTrue();
        cells["pay"].Value.ShouldBe(8);

        // Без невідомої групи одна прихована причина тягне наступну.
        var plain = Rule("month", Q1).Cells(rows.Where(r => r.Cell != "").ToList(), r => r.Cell, undisclosed: new HashSet<string> { "" });
        plain["career"].Suppressed.ShouldBeTrue();
        plain["pay"].Suppressed.ShouldBeTrue();
    }
}
