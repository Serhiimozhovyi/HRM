using System.Text;
using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Контроль ФОП (TDD payroll-control): розбір файлу, чинники відхилення, приховування малих груп у зв'язаних таблицях, перевірка AI-аналізу, правило алерту. Дані вигадані.</summary>
public class PayrollControlTests
{
    private static readonly Guid E1 = Guid.NewGuid(), E2 = Guid.NewGuid(), Root = Guid.NewGuid(), D1 = Guid.NewGuid(), D2 = Guid.NewGuid(), D3 = Guid.NewGuid(), P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private static readonly DateOnly June = new(2017, 6, 1);

    private static PayrollFact Budget(Guid d, Guid? p, string article, decimal amount, decimal? rate = null, Guid? e = null) =>
        new(PayrollKinds.Budget, e ?? E1, d, p, article, amount, rate, null);

    private static PayrollFact Accrual(Guid d, Guid? p, string article, decimal amount, int people, Guid? e = null) =>
        new(PayrollKinds.Accrual, e ?? E1, d, p, article, amount, null, people);

    private static IEnumerable<PayrollStaff> Staff(Guid d, Guid p, int count, decimal salary, int longAbsent = 0, int raised = 0) =>
        Enumerable.Range(0, count).Select(i => new PayrollStaff(E1, Guid.NewGuid(), d, p, 1m, i < longAbsent, salary, true, 1m, i < raised ? salary - 1000m : salary));

    private static PayrollTree Tree(IReadOnlyCollection<PayrollFact> facts, IReadOnlyCollection<PayrollStaff>? staff = null, bool snapshot = true) =>
        PayrollCalculator.Build(facts, staff ?? [],
            [new PayrollDepartment(Root, E1, null), new PayrollDepartment(D1, E1, Root), new PayrollDepartment(D2, E1, Root), new PayrollDepartment(D3, E1, Root)],
            new Dictionary<Guid, string?> { [E1] = "Рослинництво", [E2] = null }, snapshot, snapshot, 5);

    [Fact]
    public void Drivers_add_up_to_the_deviation_and_split_the_salary_part()
    {
        // План: 10 ставок по 20 000. Працює 8, з них 5 довго відсутні; решта отримала 78 000 разом (3 × 26 000).
        var tree = Tree(
            [Budget(D1, P1, "salary", 200_000, 10), Accrual(D1, P1, "salary", 78_000, 8), Budget(D1, P1, "bonus", 10_000), Accrual(D1, P1, "bonus", 40_000, 6)],
            [.. Staff(D1, P1, 8, 20_000, longAbsent: 5, raised: 6)]);
        var cell = tree.Cell(PayrollNodes.Department(D1))!;
        cell.Suppressed.ShouldBeFalse();
        cell.Budget.ShouldBe(210_000);
        cell.Fact.ShouldBe(118_000);
        cell.Deviation.ShouldBe(-92_000);
        cell.DeviationPercent.ShouldBe(-43.8m);
        cell.VacantRate.ShouldBe(2);
        cell.People.ShouldBe(8);
        cell.LongAbsent.ShouldBe(5);
        cell.Raises.ShouldBe(6);
        cell.RaisesAmount.ShouldBe(6000);
        decimal? Driver(string code) => cell.Drivers.Single(d => d.Code == code).Amount;
        Driver(PayrollDrivers.Headcount).ShouldBe(-40_000);
        Driver(PayrollDrivers.LongAbsence).ShouldBe(-100_000);
        Driver(PayrollDrivers.SalaryLevel).ShouldBe(18_000);
        Driver(PayrollArticles.Bonus).ShouldBe(30_000);
        cell.Drivers.Sum(d => d.Amount).ShouldBe(cell.Deviation);
    }

    [Fact]
    public void A_position_missing_from_the_budget_is_headcount_above_the_plan()
    {
        var tree = Tree([Budget(D1, P1, "salary", 100_000, 5), Accrual(D1, P1, "salary", 100_000, 5), Accrual(D1, P2, "salary", 60_000, 6)],
            [.. Staff(D1, P1, 5, 20_000), .. Staff(D1, P2, 6, 10_000)]);
        var cell = tree.Cell(PayrollNodes.Department(D1))!;
        cell.Drivers.Single(d => d.Code == PayrollDrivers.Headcount).Amount.ShouldBe(60_000);
        cell.Drivers.Single(d => d.Code == PayrollDrivers.SalaryLevel).Amount.ShouldBe(0);
        // Рядок бюджету без посади охоплює весь підрозділ: «незапланованих» посад немає.
        var whole = Tree([Budget(D1, null, "salary", 160_000, 11), Accrual(D1, P1, "salary", 100_000, 5), Accrual(D1, P2, "salary", 60_000, 6)],
            [.. Staff(D1, P1, 5, 20_000), .. Staff(D1, P2, 6, 10_000)]).Cell(PayrollNodes.Department(D1))!;
        whole.Drivers.Where(d => d.Amount != 0).ShouldBeEmpty();
    }

    [Fact]
    public void Without_a_salary_snapshot_the_salary_part_is_not_split()
    {
        var cell = Tree([Budget(D1, P1, "salary", 100_000, 5), Accrual(D1, P1, "salary", 90_000, 5)], snapshot: false).Cell(PayrollNodes.Department(D1))!;
        cell.Drivers.Single(d => d.Code == PayrollDrivers.SalaryLevel).Amount.ShouldBe(-10_000);
        cell.VacantRate.ShouldBeNull();
        cell.Raises.ShouldBeNull();
        cell.LongAbsent.ShouldBeNull();
    }

    [Fact]
    public void A_small_group_is_hidden_together_with_the_row_that_would_reveal_it()
    {
        var tree = Tree([Accrual(D1, P1, "salary", 30_000, 3), Accrual(D2, P1, "salary", 90_000, 9), Accrual(D3, P1, "salary", 120_000, 12)]);
        tree.Cell(PayrollNodes.Department(D1))!.Suppressed.ShouldBeTrue();
        tree.Cell(PayrollNodes.Department(D1))!.Fact.ShouldBeNull();
        // Без цього 3 людей дало б «разом − D2 − D3». Прихований вузол прихований і тоді, коли його відкривають окремо.
        tree.Cell(PayrollNodes.Department(D2))!.Suppressed.ShouldBeTrue();
        tree.Cell(PayrollNodes.Department(D3))!.Suppressed.ShouldBeFalse();
        tree.Cell(PayrollNodes.Company)!.Fact.ShouldBe(240_000);
        // Рядок самого кореня порожній: дані лише в дочірніх.
        tree.Rows(PayrollNodes.Department(Root)).Count.ShouldBe(3);
    }

    [Fact]
    public void A_small_driver_is_hidden_with_another_driver_of_the_same_row()
    {
        var tree = Tree([Accrual(D1, P1, "salary", 200_000, 20), Accrual(D1, P1, "bonus", 50_000, 2), Accrual(D1, P1, "vacation", 20_000, 6)]);
        var drivers = tree.Cell(PayrollNodes.Department(D1))!.Drivers;
        drivers.Where(d => d.Suppressed).Select(d => d.Code).Order().ShouldBe(["bonus", "vacation"]);
        drivers.Where(d => d.Suppressed).ShouldAllBe(d => d.Amount == null);
    }

    [Fact]
    public void Lines_of_a_moved_department_stay_in_their_enterprise()
    {
        // D1 нині в E2, а рядок завантажено, коли був в E1.
        var root2 = Guid.NewGuid();
        var tree = PayrollCalculator.Build(
            [Accrual(D1, P1, "salary", 100_000, 8), Accrual(D2, P1, "salary", 70_000, 7), Accrual(root2, P1, "salary", 5_000_000, 50, E2)], [],
            [new PayrollDepartment(D2, E1, null), new PayrollDepartment(root2, E2, null), new PayrollDepartment(D1, E2, root2)],
            new Dictionary<Guid, string?> { [E1] = null, [E2] = null }, false, false, 5);
        tree.Cell(PayrollNodes.Enterprise(E1))!.Fact.ShouldBe(170_000);
        tree.Rows(PayrollNodes.Enterprise(E1)).Select(r => r.Key).ShouldBe([PayrollNodes.Department(D2), PayrollNodes.Moved(E1)], ignoreOrder: true);
        tree.Cell(PayrollNodes.Moved(E1))!.Fact.ShouldBe(100_000);
        tree.Cell(PayrollNodes.Enterprise(E2))!.Fact.ShouldBe(5_000_000);
        tree.Rows(PayrollNodes.Enterprise(E2)).Select(r => r.Key).ShouldBe([PayrollNodes.Department(root2)]);
    }

    [Fact]
    public void Two_hidden_singles_do_not_leave_their_common_sum()
    {
        var tree = Tree([Accrual(D1, P1, "salary", 60_000, 1), Accrual(D2, P1, "salary", 70_000, 1), Accrual(D3, P1, "salary", 200_000, 10)]);
        tree.Rows(PayrollNodes.Department(Root)).ShouldAllBe(r => r.Suppressed);
        tree.Cell(PayrollNodes.Company)!.Fact.ShouldBe(330_000);
        // Те саме серед чинників: одна премія й одне «інше».
        var drivers = Tree([Accrual(D1, P1, "salary", 200_000, 10), Accrual(D1, P1, "bonus", 50_000, 1), Accrual(D1, P1, "other", 7_000, 1)], snapshot: false)
            .Cell(PayrollNodes.Department(D1))!.Drivers;
        drivers.Where(d => d.Suppressed).Select(d => d.Code).ShouldContain(PayrollDrivers.SalaryLevel);
    }

    [Fact]
    public void A_budget_without_recipients_has_the_size_of_its_planned_rates()
    {
        var tree = Tree([Budget(D1, P1, "salary", 90_000, 1), Budget(D2, P2, "salary", 200_000, 10), Budget(D3, P2, "salary", 300_000, 12), Budget(D3, P2, "bonus", 1_000)]);
        tree.Cell(PayrollNodes.Department(D1))!.Suppressed.ShouldBeTrue();
        tree.Cell(PayrollNodes.Position(E1, P1))!.Suppressed.ShouldBeTrue();
        tree.Cell(PayrollNodes.Department(D3))!.Budget.ShouldBe(301_000);
        // Без ставок розмір групи невідомий: ховається.
        Tree([Budget(D1, null, "bonus", 90_000)]).Cell(PayrollNodes.Department(D1))!.Suppressed.ShouldBeTrue();
    }

    [Fact]
    public void A_position_of_one_department_does_not_reveal_the_rest_of_that_department()
    {
        var tree = Tree([Accrual(D1, P1, "salary", 100_000, 8), Accrual(D1, P2, "salary", 30_000, 1), Accrual(D2, Guid.NewGuid(), "salary", 400_000, 20)]);
        var department = tree.Cell(PayrollNodes.Department(D1))!;
        var position = tree.Cell(PayrollNodes.Position(E1, P1))!;
        (department.Suppressed || position.Suppressed).ShouldBeTrue();
        tree.Cells.Keys.ShouldNotContain(k => k.StartsWith("cross:"));
    }

    [Fact]
    public void People_of_a_line_without_a_position_are_not_counted_twice()
    {
        var tree = Tree([Accrual(D1, P1, "salary", 90_000, 3), Accrual(D1, null, "bonus", 10_000, 3), Accrual(D2, P1, "salary", 90_000, 9)]);
        tree.Cell(PayrollNodes.Department(D1))!.Suppressed.ShouldBeTrue();
        tree.Cell(PayrollNodes.Department(Root))!.People.ShouldBe(12);
    }

    [Fact]
    public void A_hidden_long_absence_hides_the_rates_that_show_it()
    {
        var cell = Tree([Budget(D1, P1, "salary", 160_000, 8), Accrual(D1, P1, "salary", 140_000, 7)], [.. Staff(D1, P1, 8, 20_000, longAbsent: 1)]).Cell(PayrollNodes.Department(D1))!;
        cell.Suppressed.ShouldBeFalse();
        cell.LongAbsent.ShouldBeNull();
        cell.FactFte.ShouldBeNull();
        cell.VacantRate.ShouldBeNull();
    }

    /// <summary>
    /// Уся видима картина (підрозділи, посади, підсумки) — лінійні рівняння над перетинами «підрозділ × посада». Сума малої групи (вузла чи перетину) не
    /// повинна бути їхньою лінійною комбінацією.
    /// </summary>
    [Fact]
    public void No_small_group_is_a_linear_combination_of_what_is_shown()
    {
        var random = new Random(20170616);
        var leaks = new List<string>();
        for (var round = 0; round < 400; round++)
        {
            var departments = Enumerable.Range(0, random.Next(2, 7)).Select(_ => Guid.NewGuid()).ToList();
            var tree = departments.Select((d, i) => new PayrollDepartment(d, E1, i == 0 || random.Next(3) == 0 ? null : departments[random.Next(i)])).ToList();
            var positions = Enumerable.Range(0, random.Next(1, 6)).Select(_ => Guid.NewGuid()).ToList();
            var facts = (from d in departments from p in positions where random.Next(5) < 2 select Accrual(d, p, "salary", random.Next(1, 90) * 1000, random.Next(1, 14))).ToList();
            if (facts.Count == 0) continue;
            var result = PayrollCalculator.Build(facts, [], tree, new Dictionary<Guid, string?> { [E1] = null }, false, false, 5);
            var parent = tree.ToDictionary(d => d.Id, d => d.ParentId);
            bool Within(Guid d, Guid top) { for (Guid? x = d; x is { } id; x = parent[id]) if (id == top) return true; return false; }
            double[] Vector(string key) => [.. facts.Select(f => key.Split(':') switch
            {
                ["department", var id] => Within(f.DepartmentId, Guid.Parse(id)),
                ["own", var id] => f.DepartmentId == Guid.Parse(id),
                ["position", _, var id] => f.PositionId == Guid.Parse(id),
                _ => true
            } ? 1d : 0d)];
            var basis = new List<(int Pivot, double[] Row)>();
            double[] Reduce(double[] v)
            {
                v = [.. v];
                foreach (var (pivot, row) in basis)
                    if (Math.Abs(v[pivot]) > 1e-9) { var k = v[pivot] / row[pivot]; for (var i = 0; i < v.Length; i++) v[i] -= k * row[i]; }
                return v;
            }
            foreach (var cell in result.Cells.Values.Where(c => !c.Suppressed))
            {
                var v = Reduce(Vector(cell.Key));
                var pivot = Array.FindIndex(v, x => Math.Abs(x) > 1e-9);
                if (pivot >= 0) basis.Add((pivot, v));
            }
            foreach (var key in result.Cells.Keys)
            {
                var v = Vector(key);
                if (facts.Where((_, i) => v[i] > 0).Sum(f => f.People) < 5 && Reduce(v).All(x => Math.Abs(x) < 1e-9)) leaks.Add($"{round}: {key}");
            }
            for (var i = 0; i < facts.Count; i++)
                if (facts[i].People < 5 && Reduce([.. facts.Select((_, n) => n == i ? 1d : 0d)]).All(x => Math.Abs(x) < 1e-9)) leaks.Add($"{round}: cross {i}");
        }
        leaks.ShouldBeEmpty();
    }

    /// <summary>Велике підприємство рахується за частку секунди, а приховане не з'їдає всю картину.</summary>
    [Fact]
    public void A_large_enterprise_is_counted_fast_and_stays_readable()
    {
        var random = new Random(7);
        var departments = Enumerable.Range(0, 400).Select(_ => Guid.NewGuid()).ToList();
        var tree = departments.Select((d, i) => new PayrollDepartment(d, E1, i == 0 ? null : departments[(i - 1) / 8])).ToList();
        var positions = Enumerable.Range(0, 200).Select(_ => Guid.NewGuid()).ToList();
        var facts = departments.SelectMany(d => Enumerable.Range(0, 6).Select(_ => positions[random.Next(200)]).Distinct()
            .SelectMany(p => { var n = random.Next(1, 16); return new[] { Accrual(d, p, "salary", 20_000 * n, n), Accrual(d, p, "bonus", 1_000 * n, Math.Max(1, n / 2)) }; })).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = PayrollCalculator.Build(facts, [], tree, new Dictionary<Guid, string?> { [E1] = null }, false, false, 5);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
        var share = (double)result.Cells.Values.Count(c => c.Suppressed) / result.Cells.Count;
        TestContext.Current.TestOutputHelper?.WriteLine($"{watch.ElapsedMilliseconds} мс, приховано {share:P0}");
        share.ShouldBeLessThan(0.3);
    }

    /// <summary>Випадкові дерева: у жодній таблиці й жодному рядку приховане разом не менше порога (або прихований і підсумок), а мала видима клітинка неможлива.</summary>
    [Fact]
    public void No_table_or_row_lets_a_single_hidden_cell_be_computed()
    {
        var random = new Random(20170615);
        for (var round = 0; round < 300; round++)
        {
            var people = new Dictionary<string, int[]>();
            var tables = new List<PayrollSuppression.Table>();
            int[] Node(string key, int depth)
            {
                if (depth == 0)
                {
                    var drivers = Enumerable.Range(0, 3).Select(_ => random.Next(4) == 0 ? 0 : random.Next(1, 14)).ToArray();
                    return people[key] = [.. drivers, drivers.Max(), random.Next(7)];
                }
                var rows = Enumerable.Range(0, random.Next(1, 5)).Select(i => $"{key}/{i}").ToList();
                var values = rows.Select(r => Node(r, depth - 1)).ToList();
                tables.Add(new PayrollSuppression.Table(key, rows));
                return people[key] = Enumerable.Range(0, 5).Select(c => values.Sum(v => v[c])).ToArray();
            }
            Node("r", 3);
            var hidden = PayrollSuppression.Hidden(tables, people, 3, 5);
            foreach (var (key, counts) in people)
                for (var c = 0; c < counts.Length; c++)
                    if (counts[c] is > 0 and < 5) hidden[key][c].ShouldBeTrue();
            foreach (var t in tables)
                for (var c = 0; c < 5; c++)
                {
                    var unknown = t.Rows.Append(t.Total).Where(k => people[k][c] > 0 && hidden[k][c]).ToList();
                    unknown.Count.ShouldNotBe(1);
                    if (unknown.Count > 0 && !hidden[t.Total][c]) unknown.Sum(k => people[k][c]).ShouldBeGreaterThanOrEqualTo(5);
                }
            foreach (var (key, counts) in people)
            {
                if (hidden[key][3]) hidden[key].ShouldAllBe(x => x);
                else Enumerable.Range(0, 4).Where(c => counts[c] > 0).Count(c => hidden[key][c]).ShouldNotBe(1);
            }
        }
    }

    [Theory]
    [InlineData("budget", "2017-06", "D-1", "salary", "1000", "2", "", null)]
    [InlineData("budget", "2017-13", "D-1", "salary", "1000", "", "", "bad_month")]
    [InlineData("budget", "2017-06", "", "salary", "1000", "", "", "missing_department")]
    [InlineData("budget", "2017-06", "D-1", "прем'я", "1000", "", "", "unknown_article")]
    [InlineData("budget", "2017-06", "D-1", "salary", "-1", "", "", "bad_amount")]
    [InlineData("budget", "2017-06", "D-1", "bonus", "1000", "2", "", "bad_rate")]
    [InlineData("accrual", "2017-06", "D-1", "bonus", "-500,50", "", "3", null)]
    [InlineData("accrual", "2017-06", "D-1", "bonus", "500", "", "", "bad_people")]
    [InlineData("accrual", "2017-07", "D-1", "bonus", "500", "", "3", "future_month")]
    [InlineData("budget", "2017-07", "D-1", "bonus", "500", "", "", null)]
    public void Rows_are_parsed_strictly(string kind, string month, string department, string article, string amount, string rate, string people, string? error)
    {
        var (row, code) = PayrollRowRules.Parse(kind, 2, month, department, "", article, amount, rate, people, June);
        code.ShouldBe(error);
        (row is null).ShouldBe(error is not null);
    }

    [Fact]
    public void Json_and_the_template_are_read_with_the_same_columns()
    {
        var json = """{"budget":[{"month":"2017-06","departmentExtRef":"D-1","article":"salary","amount":1000.5,"rate":1}],"accruals":[{"month":"2017-06","departmentExtRef":"D-1","article":"salary","amount":1}]}""";
        var batch = PayrollFiles.ReadJson(new MemoryStream(Encoding.UTF8.GetBytes(json)), June);
        batch.Rows.ShouldHaveSingleItem().Amount.ShouldBe(1000.5m);
        batch.Errors.ShouldHaveSingleItem().ShouldBe(new PayrollRowError("accruals", 1, "D-1", "bad_people"));
        Should.Throw<Hrm.Platform.Domain.AppException>(() => PayrollFiles.ReadXlsx(new MemoryStream(PayrollFiles.Template()), June)).Code.ShouldBe("comp_import_bad_file");
    }

    private static PayrollFiguresDto Figures()
    {
        PayrollRowDto Row(string key, string label, decimal? bonus) => new(key, "department", null, label, false, false, 100_400, 130_600, 30_200, 30.1m, 5, 5, 0, 6, 0, 0, 0, null,
            [new PayrollDriverDto("bonus", bonus, bonus is null), new PayrollDriverDto("sick", 0, false)]);
        return new PayrollFiguresDto("2017-06", "Вигадане підприємство", 5, true, true, true, new PayrollFigureDto("t", Row("e", "Вигадане підприємство", 30_200)),
            [new PayrollFigureDto("d01", Row("d", "Відділ", null))], [], 1, 0);
    }

    [Fact]
    public void Ai_input_has_rounded_sums_without_hidden_values_or_absences()
    {
        var input = PayrollAnalysisInput.Of(Figures());
        input["total"]!["fact"]!.GetValue<decimal>().ShouldBe(131_000);
        input["departments"]![0]!["drivers"]!["bonus"].ShouldBeNull();
        var text = input.ToJsonString();
        text.ShouldNotContain("130600");
        text.ShouldNotContain("longAbsent\"");
        text.ShouldNotContain("people");
    }

    [Fact]
    public void Ai_result_must_point_to_visible_drivers_and_contain_no_numbers()
    {
        static PayrollAnalysisFinding F(string @ref, string driver, string text = "Премії вищі за план.", string severity = "high") =>
            new() { Ref = @ref, Driver = driver, Severity = severity, Explanation = text };
        IReadOnlyList<string> Check(string summary, params PayrollAnalysisFinding[] findings) =>
            PayrollAnalysisValidation.Validate(new PayrollAnalysisResult { Summary = summary, Findings = [.. findings] }, Figures());

        Check("Перевищення дали премії.", F("t", "bonus")).ShouldBeEmpty();
        Check("Перевищення на 30 тисяч.").ShouldHaveSingleItem().ShouldContain("без цифр");
        Check("").ShouldNotBeEmpty();
        Check("Так.", F("d77", "bonus")).ShouldHaveSingleItem().ShouldContain("ref");
        Check("Так.", F("d01", "bonus")).ShouldHaveSingleItem().ShouldContain("приховано");
        Check("Так.", F("t", "sick")).ShouldHaveSingleItem();
        Check("Так.", F("t", "bonus"), F("t", "bonus")).ShouldHaveSingleItem().ShouldContain("повторюється");
        Check("Так.", F("t", "bonus", "<b>жирно</b>")).ShouldHaveSingleItem().ShouldContain("простий текст");
        Check("Так.", F("t", "bonus", severity: "critical")).ShouldHaveSingleItem().ShouldContain("severity");
    }

    [Fact]
    public void Alert_is_per_month_and_above_the_threshold()
    {
        var t = new AlertThresholds(85, 5, 5, 5, 10, 5, 3);
        var alert = AlertRules.PayrollOverBudget(June, [new PayrollOverFact(D1, E1, 31), new PayrollOverFact(D2, E1, 30)], t).ShouldHaveSingleItem();
        alert.Code.ShouldBe(HrMetricAlertCodes.PayrollOverBudget);
        alert.Value.ShouldBe(3.1m);
        alert.Month.ShouldBe(June);
        alert.SubjectKey.ShouldBe($"department:{D1}:2017-06");
        HrMetricAlertCodes.ReadPermission(alert.Code).ShouldBe("reports.alert.pay");
    }

    [Fact]
    public void A_published_report_never_changes_and_a_human_summary_survives_new_figures()
    {
        var at = new DateTimeOffset(2017, 6, 15, 7, 0, 0, TimeSpan.Zero);
        var report = new PayrollReport(June, E1);
        report.Build("{}", "a", at);
        report.AnalysisQueued(Guid.NewGuid());
        report.AnalysisDone("{}", "Текст AI", "модель");
        report.Summary.ShouldBe("Текст AI");
        report.Edit("Текст людини");
        report.Build("{}", "b", at);
        report.AnalysisStatus.ShouldBe(PayrollAnalysisStatuses.None);
        report.AnalysisDone("{}", "Новий текст AI", null);
        report.Summary.ShouldBe("Текст людини");
        report.Publish(null, at);
        Should.Throw<InvalidOperationException>(() => report.Edit("інше"));
        Should.Throw<InvalidOperationException>(() => report.Build("{}", "c", at));
    }
}
