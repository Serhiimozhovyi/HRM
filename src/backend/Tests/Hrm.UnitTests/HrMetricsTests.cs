using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Platform.Analytics;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// HR-метрики (TDD hr-metrics-payroll, «Перевірка → Юніт»): розрахунок знімка, формули на таблицях-прикладах, мапи виду звільнення, приховування над
/// лічильниками (збіг з рядковою версією), сітка чутливих метрик і військова ієрархія. Лише вигадані дані.
/// </summary>
public class HrMetricsTests
{
    private static readonly DateOnly Nov = new(2026, 11, 1);
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly Guid Enterprise = Guid.NewGuid();
    private static readonly Guid DeptA = Guid.NewGuid(), DeptB = Guid.NewGuid(), Position = Guid.NewGuid();
    private static readonly Guid UnitA = Guid.NewGuid(), UnitB = Guid.NewGuid();

    private static MetricSpan Span(Guid person, Guid unit, Guid dept, DateOnly start, DateOnly? end = null, decimal fte = 1, string? basis = null) =>
        new(Guid.NewGuid(), person, unit, dept, Position, Enterprise, fte, start, end, "main", basis);

    private static MonthDictionaries Dictionaries(params (Guid Unit, Guid Dept, decimal Rate)[] units) => new(
        units.ToDictionary(u => u.Unit, u => new StaffingRef(u.Dept, Position, u.Rate)),
        new Dictionary<Guid, DepartmentRef> { [DeptA] = new(Enterprise), [DeptB] = new(Enterprise) },
        new Dictionary<Guid, PositionRef> { [Position] = new("Фахівці", "sales") },
        new Dictionary<Guid, string?> { [Enterprise] = "agro" });

    private static readonly MonthDictionaries Org = Dictionaries((UnitA, DeptA, 2), (UnitB, DeptB, 1));

    private static MonthFacts Compute(IReadOnlyList<MetricSpan> spans, IReadOnlyList<Separation>? separations = null, MonthDictionaries? dictionaries = null,
        IReadOnlyDictionary<Guid, FrozenEmployment>? frozen = null, IReadOnlyDictionary<(Guid, DateOnly), AbsenceDays>? absences = null, DateOnly? month = null) =>
        SnapshotCalculator.Compute(month ?? Nov, Today, spans, frozen, dictionaries ?? Org, Org, separations ?? [], absences ?? new Dictionary<(Guid, DateOnly), AbsenceDays>(), [],
            ExitKindMaps.Default);

    // ---------------- Знімок ----------------

    [Fact]
    public void A_transfer_is_neither_an_exit_nor_a_hire()
    {
        var person = Guid.NewGuid();
        var spans = new[] { Span(person, UnitA, DeptA, new(2024, 1, 1), new(2026, 11, 14)), Span(person, UnitB, DeptB, new(2026, 11, 15)) };
        var rows = Compute(spans).Employments;
        rows.ShouldAllBe(r => r.LeftOn == null && r.HiredOn == null);
        MetricFormulas.Exits(rows).ShouldBe(0);
    }

    [Fact]
    public void A_real_hire_and_a_real_exit_are_recorded_with_the_exit_kind_from_the_onboarding_case()
    {
        var hired = Span(Guid.NewGuid(), UnitA, DeptA, new(2026, 11, 3));
        var left = Span(Guid.NewGuid(), UnitB, DeptB, new(2025, 1, 1), new(2026, 11, 20), basis: "kzpp-40-1");
        var rows = Compute([hired, left], [new Separation(left.EmploymentId, left.PersonId, new(2026, 11, 20), "voluntary", "relocation", null)]).Employments;
        rows.Single(r => r.EmploymentId == hired.EmploymentId).HiredOn.ShouldBe(new DateOnly(2026, 11, 3));
        var exit = rows.Single(r => r.EmploymentId == left.EmploymentId);
        exit.LeftOn.ShouldBe(new DateOnly(2026, 11, 20));
        exit.ExitKind.ShouldBe(ExitKinds.Voluntary, "категорія справи має пріоритет над підставою 1С");
        exit.ExitReason.ShouldBe("relocation");
        exit.ActiveEnd.ShouldBeFalse();
    }

    [Fact]
    public void Two_exits_of_one_person_on_the_same_day_count_once()
    {
        var person = Guid.NewGuid();
        var rows = Compute([Span(person, UnitA, DeptA, new(2025, 1, 1), new(2026, 11, 20), fte: 0.5m), Span(person, UnitB, DeptB, new(2025, 1, 1), new(2026, 11, 20), fte: 0.5m)]).Employments;
        rows.Count(r => r.LeftOn is not null).ShouldBe(2);
        MetricFormulas.Exits(rows).ShouldBe(1);
    }

    [Fact]
    public void Two_part_time_jobs_in_one_cell_do_not_double_the_average_headcount()
    {
        var person = Guid.NewGuid();
        var rows = Compute([Span(person, UnitA, DeptA, new(2025, 1, 1), fte: 0.5m), Span(person, UnitA, DeptA, new(2025, 6, 1), fte: 0.5m)]).Employments;
        MetricFormulas.AverageHeadcount(rows, 30).ShouldBe(1m);
        MetricFormulas.UnionDays([(new(2026, 11, 1), new(2026, 11, 10)), (new(2026, 11, 5), new(2026, 11, 20)), (new(2026, 11, 25), new(2026, 11, 30))]).ShouldBe(26);
    }

    [Fact]
    public void A_late_hire_in_a_closed_month_without_its_staffing_unit_is_late_mapped_to_the_current_org()
    {
        var newUnit = Guid.NewGuid();
        var span = Span(Guid.NewGuid(), newUnit, DeptB, new(2026, 11, 25));
        var facts = Compute([span], dictionaries: Org, frozen: new Dictionary<Guid, FrozenEmployment>());
        facts.LateMapped.ShouldBe(1);
        var row = facts.Employments.Single();
        row.LateMapped.ShouldBeTrue();
        row.DepartmentId.ShouldBe(DeptB);
    }

    [Fact]
    public void Frozen_staffing_unit_and_fte_win_over_the_current_org()
    {
        var span = Span(Guid.NewGuid(), UnitB, DeptB, new(2025, 1, 1), fte: 1);
        var facts = Compute([span], frozen: new Dictionary<Guid, FrozenEmployment> { [span.EmploymentId] = new(UnitA, 0.5m, "main") });
        var row = facts.Employments.Single();
        row.StaffingUnitId.ShouldBe(UnitA);
        row.DepartmentId.ShouldBe(DeptA);
        row.Fte.ShouldBe(0.5m);
        facts.Staffing.Single(s => s.StaffingUnitId == UnitA).FilledFte.ShouldBe(0.5m);
    }

    [Fact]
    public void Absence_days_are_clamped_to_active_days_and_the_current_month_ends_today()
    {
        var span = Span(Guid.NewGuid(), UnitA, DeptA, new(2026, 12, 8));
        var month = new DateOnly(2026, 12, 1);
        var facts = Compute([span], absences: new Dictionary<(Guid, DateOnly), AbsenceDays> { [(span.EmploymentId, month)] = new(10, true) }, month: month);
        var row = facts.Employments.Single();
        row.ActiveTo.ShouldBe(Today);
        row.AbsentDays.ShouldBe(4);
        row.LongAbsenceEnd.ShouldBeTrue();
        SnapshotCalculator.EffectiveEnd(month, Today).ShouldBe(Today);
        SnapshotCalculator.EffectiveEnd(Nov, Today).ShouldBe(new DateOnly(2026, 11, 30));
    }

    [Fact]
    public void The_facts_hash_changes_only_with_the_facts()
    {
        var spans = new[] { Span(Guid.NewGuid(), UnitA, DeptA, new(2025, 1, 1)) };
        Compute(spans).FactsHash.ShouldBe(Compute(spans).FactsHash);
        Compute([spans[0] with { End = new DateOnly(2026, 11, 20) }]).FactsHash.ShouldNotBe(Compute(spans).FactsHash);
        SnapshotCalculator.Depth("/a/").ShouldBe(0);
        SnapshotCalculator.Depth("/a/b/c/").ShouldBe(2);
    }

    // ---------------- Формули ----------------

    [Fact]
    public void Staffing_rate_is_filled_over_planned_and_an_overfilled_unit_counts_at_its_rate()
    {
        MetricFormulas.StaffingRate([new StaffingMonth { Rate = 10, FilledFte = 8.5m }]).ShouldBe(85.0m);
        MetricFormulas.StaffingRate([new StaffingMonth { Rate = 0, FilledFte = 0 }]).ShouldBeNull();
        var person = Guid.NewGuid();
        var facts = Compute([Span(person, UnitB, DeptB, new(2025, 1, 1)), Span(Guid.NewGuid(), UnitB, DeptB, new(2025, 1, 1))]);
        facts.Staffing.Single(s => s.StaffingUnitId == UnitB).FilledFte.ShouldBe(1m);
    }

    [Fact]
    public void Turnover_split_matches_the_acceptance_example()
    {
        // Середня чисельність 200, 30 звільнень: 18 / 9 / 3.
        MetricFormulas.Percent(30, 200).ShouldBe(15.0m);
        MetricFormulas.Percent(18, 200).ShouldBe(9.0m);
        MetricFormulas.Percent(9, 200).ShouldBe(4.5m);
        MetricFormulas.Percent(3, 200).ShouldBe(1.5m);
    }

    [Fact]
    public void Early_turnover_belongs_to_the_hire_cell_even_after_a_transfer()
    {
        var person = Guid.NewGuid();
        var hire = new EmploymentMonth { PersonId = person, DepartmentId = DeptA, HiredOn = new(2026, 3, 2) };
        var exitElsewhere = new EmploymentMonth { PersonId = person, DepartmentId = DeptB, LeftOn = new(2026, 4, 30) };
        var stayer = new EmploymentMonth { PersonId = Guid.NewGuid(), DepartmentId = DeptA, HiredOn = new(2026, 4, 1) };
        var all = new[] { hire, exitElsewhere, stayer };
        var (cohort, early) = MetricFormulas.EarlyTurnover(all.Where(r => r.DepartmentId == DeptA), all, new DateOnly(2026, 11, 30), 90);
        cohort.ShouldBe(2);
        early.ShouldBe(1);
        MetricFormulas.EarlyTurnover(all.Where(r => r.DepartmentId == DeptB), all, new DateOnly(2026, 11, 30), 90).Cohort.ShouldBe(0);
    }

    // ---------------- Мапи виду звільнення ----------------

    [Theory]
    [InlineData("voluntary", "kzpp-40-1", null, ExitKinds.Voluntary)]
    [InlineData("probation_failed", null, null, ExitKinds.Involuntary)]
    [InlineData("other", "kzpp-40-2", null, ExitKinds.Involuntary)]
    [InlineData(null, null, "KZPP-38", ExitKinds.Voluntary)]
    [InlineData(null, null, "kzpp-99", ExitKinds.Unknown)]
    [InlineData("other", null, null, ExitKinds.Unknown)]
    [InlineData(null, null, null, ExitKinds.Unknown)]
    public void Exit_kind_follows_the_case_category_then_the_legal_basis(string? category, string? caseBasis, string? orgBasis, string expected) =>
        ExitKindMaps.Default.Kind(category, caseBasis, orgBasis).ShouldBe(expected);

    [Fact]
    public void Exit_kind_maps_are_validated()
    {
        ExitKindMaps.IsValid(ExitKindMaps.DefaultCategoryMap).ShouldBeTrue();
        ExitKindMaps.IsValid(ExitKindMaps.DefaultBasisMap).ShouldBeTrue();
        ExitKindMaps.IsValid("voluntary:maybe").ShouldBeFalse();
        ExitKindMaps.IsValid("voluntary").ShouldBeFalse();
    }

    // ---------------- Приховування над лічильниками ----------------

    private sealed record Row(Guid Subject, DateOnly Day, string Cell);

    private static SubjectCounts CountsOf(IEnumerable<Row> rows)
    {
        var list = rows.ToList();
        return new SubjectCounts(list.Select(r => r.Subject).Distinct().Count(),
            list.GroupBy(r => new DateOnly(r.Day.Year, r.Day.Month, 1)).ToDictionary(g => g.Key, g => g.Select(r => r.Subject).Distinct().Count()),
            list.GroupBy(r => new DateOnly(r.Day.Year, (r.Day.Month - 1) / 3 * 3 + 1, 1)).ToDictionary(g => g.Key, g => g.Select(r => r.Subject).Distinct().Count()));
    }

    [Theory]
    [InlineData("month")]
    [InlineData("quarter")]
    [InlineData("year")]
    public void Count_based_suppression_hides_at_least_what_the_row_version_hides(string period)
    {
        var random = new Random(20261211);
        var start = new DateOnly(2027, 1, 1);
        var days = period switch { "month" => 31, "quarter" => 90, _ => 365 };
        for (var run = 0; run < 300; run++)
        {
            var subjects = Enumerable.Range(0, random.Next(1, 40)).Select(_ => Guid.NewGuid()).ToList();
            var cells = new[] { "a", "b", "c", "d" }.Take(random.Next(1, 5)).ToList();
            var rows = Enumerable.Range(0, random.Next(1, 80))
                .Select(_ => new Row(subjects[random.Next(subjects.Count)], start.AddDays(random.Next(days)), cells[random.Next(cells.Count)])).ToList();
            var complement = Enumerable.Range(0, random.Next(0, 20)).Select(_ => new Row(Guid.NewGuid(), start.AddDays(random.Next(days)), cells[random.Next(cells.Count)])).ToList();

            var rowVersion = new SmallCellSuppression<Row>(period, start, 5, r => r.Subject, r => r.Day).Cells(rows, r => r.Cell, complement);
            var hiddenByRows = rowVersion.Where(c => c.Value.Suppressed).Select(c => c.Key).ToHashSet();
            var hiddenByCounts = SmallCellSuppression.HiddenCells(period, start, 5,
                rows.GroupBy(r => r.Cell).ToDictionary(g => g.Key, g => CountsOf(g)),
                complement.GroupBy(r => r.Cell).ToDictionary(g => g.Key, g => CountsOf(g)));
            hiddenByCounts.IsSupersetOf(hiddenByRows).ShouldBeTrue($"прохід {run}: рядкова версія ховає {string.Join(",", hiddenByRows)}, лічильники — {string.Join(",", hiddenByCounts)}");
        }
    }

    [Fact]
    public void A_cell_is_hidden_when_its_complement_is_small()
    {
        var hidden = SmallCellSuppression.HiddenCells("month", Nov,
            5, new Dictionary<string, SubjectCounts> { ["a"] = SubjectCounts.Single(20), ["b"] = SubjectCounts.Single(30) },
            new Dictionary<string, SubjectCounts> { ["a"] = SubjectCounts.Single(2) });
        hidden.ShouldContain("a");
        hidden.ShouldContain("b", "друга найменша теж ховається");
    }

    [Fact]
    public void A_small_month_inside_a_quarter_hides_the_quarter()
    {
        var q = new DateOnly(2027, 1, 1);
        var counts = new SubjectCounts(22, new Dictionary<DateOnly, int> { [q] = 10, [q.AddMonths(1)] = 10, [q.AddMonths(2)] = 2 }, new Dictionary<DateOnly, int>());
        SmallCellSuppression.Hidden("quarter", q, 5, counts).ShouldBeTrue();
        var safe = new SubjectCounts(30, new Dictionary<DateOnly, int> { [q] = 10, [q.AddMonths(1)] = 10, [q.AddMonths(2)] = 10 }, new Dictionary<DateOnly, int>());
        SmallCellSuppression.Hidden("quarter", q, 5, safe).ShouldBeFalse();
    }

    [Fact]
    public void Turnover_kinds_hide_the_small_kind_and_the_next_smallest_one()
    {
        // Критерій 4: у клітинці «підрозділ А» 3 звільнення за власним бажанням.
        var grid = new Dictionary<string, IReadOnlyDictionary<string, SubjectCounts>>
        {
            ["A"] = new Dictionary<string, SubjectCounts> { ["voluntary"] = SubjectCounts.Single(3), ["involuntary"] = SubjectCounts.Single(7), ["unknown"] = SubjectCounts.Single(9) },
            ["B"] = new Dictionary<string, SubjectCounts> { ["voluntary"] = SubjectCounts.Single(12), ["involuntary"] = SubjectCounts.Single(8), ["unknown"] = SubjectCounts.Single(6) }
        };
        var total = new Dictionary<string, SubjectCounts> { ["voluntary"] = SubjectCounts.Single(15), ["involuntary"] = SubjectCounts.Single(15), ["unknown"] = SubjectCounts.Single(15) };
        var hidden = GridSuppression.Hide("month", Nov, 5, grid, total, null, additive: true);
        hidden.ShouldContain(("A", "voluntary"));
        hidden.ShouldContain(("A", "involuntary"), "у клітинці А друга найменша складова теж прихована");
        // Між клітинками: стовпець voluntary має прихований А — ховається й В.
        hidden.ShouldContain(("B", "voluntary"));
        foreach (var comp in new[] { "voluntary", "involuntary", "unknown" })
            new[] { "A", "B" }.Count(c => hidden.Contains((c, comp)) && grid[c][comp].Period > 0).ShouldNotBe(1, comp);
        foreach (var cell in new[] { "A", "B" })
            grid[cell].Keys.Count(k => hidden.Contains((cell, k))).ShouldNotBe(1, cell);
    }

    [Fact]
    public void Military_counters_follow_the_enterprise_segment_total_hierarchy()
    {
        Guid e1 = Guid.NewGuid(), e2 = Guid.NewGuid(), e3 = Guid.NewGuid(), e4 = Guid.NewGuid();
        var hidden = GridSuppression.HideMilitary(5, new Dictionary<Guid, (string, int)>
        {
            [e1] = ("agro", 3), [e2] = ("agro", 20), [e3] = ("retail", 0), [e4] = ("retail", 40)
        });
        hidden.ShouldContain(e1.ToString());
        hidden.ShouldContain(e2.ToString(), "у сегменті прихований рівно один — ховається наступне найменше");
        hidden.ShouldNotContain(e3.ToString(), "0 показується");
        hidden.ShouldNotContain(e4.ToString());
        hidden.ShouldNotContain(GridSuppression.Total);

        var segments = GridSuppression.HideMilitary(5, new Dictionary<Guid, (string, int)> { [e1] = ("agro", 2), [e2] = ("retail", 30), [e3] = ("food", 50) });
        segments.ShouldContain("segment:agro");
        segments.ShouldContain("segment:retail", "щодо «разом» прихований рівно один сегмент — ховається ще найменший");
        segments.ShouldNotContain("segment:food");
    }
}
