using Hrm.Modules.Org.Application.Absences;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Метрики відсутностей (TDD «Визначення метрик»): пріоритет видів, конфлікти графіка, межі порога. Вигадані дані.</summary>
public class AbsenceMetricsTests
{
    private static DateOnly D(string s) => DateOnly.Parse(s);
    private static readonly AbsenceOverlapRule Rule = new(3, 30);
    private static readonly DateOnly From = D("2027-07-01");
    private static readonly DateOnly To = D("2027-07-31");

    private static List<GroupMember> Group(int size, string start = "2020-01-01", string? end = null) =>
        Enumerable.Range(0, size).Select(_ => new GroupMember(Guid.NewGuid(), D(start), end is null ? null : D(end))).ToList();

    private static AbsenceSpan Leave(GroupMember m, string start, string end, string kind = AbsenceKinds.AnnualLeave, bool planned = true) =>
        new(m.MemberId, kind, planned, D(start), D(end));

    [Fact]
    public void Kind_priority_is_maternity_sick_annual_unpaid_other()
    {
        AbsenceMetrics.TopKind([AbsenceKinds.Other, AbsenceKinds.UnpaidLeave, AbsenceKinds.AnnualLeave]).ShouldBe(AbsenceKinds.AnnualLeave);
        AbsenceMetrics.TopKind([AbsenceKinds.AnnualLeave, AbsenceKinds.SickLeave]).ShouldBe(AbsenceKinds.SickLeave);
        AbsenceMetrics.TopKind([AbsenceKinds.SickLeave, AbsenceKinds.MaternityLeave, AbsenceKinds.AnnualLeave]).ShouldBe(AbsenceKinds.MaternityLeave);
        AbsenceMetrics.TopKind([AbsenceKinds.Other, AbsenceKinds.UnpaidLeave]).ShouldBe(AbsenceKinds.UnpaidLeave);
        AbsenceMetrics.TopKind([]).ShouldBeNull();
        AbsenceMetrics.ByKind([AbsenceKinds.AnnualLeave, AbsenceKinds.AnnualLeave, AbsenceKinds.SickLeave, AbsenceKinds.Other, "невідомий"])
            .ShouldBe(new PresenceByKind(2, 0, 1, 0, 2));
    }

    [Fact]
    public void Threshold_is_max_of_two_and_ceiling_of_thirty_percent()
    {
        Rule.Threshold(3).ShouldBe(2);   // ⌈0,9⌉ = 1 → мінімум 2
        Rule.Threshold(7).ShouldBe(3);   // ⌈2,1⌉
        Rule.Threshold(10).ShouldBe(3);  // рівно 3,0 — без округлення вгору
        Rule.Threshold(11).ShouldBe(4);  // ⌈3,3⌉
        Rule.Threshold(20).ShouldBe(6);
    }

    [Fact]
    public void A_group_of_two_never_conflicts_even_when_everyone_is_away()
    {
        var group = Group(2);
        AbsenceMetrics.Overlaps(group, group.Select(m => Leave(m, "2027-07-05", "2027-07-10")).ToList(), From, To, Rule).ShouldBeEmpty();
    }

    [Fact]
    public void A_group_of_three_conflicts_when_two_are_away_but_not_when_one_is()
    {
        var group = Group(3);
        AbsenceMetrics.Overlaps(group, [Leave(group[0], "2027-07-05", "2027-07-10")], From, To, Rule).ShouldBeEmpty();
        var runs = AbsenceMetrics.Overlaps(group, [Leave(group[0], "2027-07-05", "2027-07-10"), Leave(group[1], "2027-07-08", "2027-07-12")], From, To, Rule);
        runs.ShouldBe([new OverlapRun(D("2027-07-08"), D("2027-07-10"), 2, 3)]);
    }

    [Fact]
    public void Threshold_boundary_at_seven_people_needs_three_absent()
    {
        var group = Group(7);
        AbsenceMetrics.Overlaps(group, group.Take(2).Select(m => Leave(m, "2027-07-05", "2027-07-06")).ToList(), From, To, Rule).ShouldBeEmpty();
        var runs = AbsenceMetrics.Overlaps(group, group.Take(3).Select(m => Leave(m, "2027-07-05", "2027-07-06")).ToList(), From, To, Rule);
        runs.Count.ShouldBe(1);
        runs[0].PeakAbsent.ShouldBe(3);
        runs[0].GroupSize.ShouldBe(7);
    }

    [Fact]
    public void Maternity_is_excluded_from_the_group_size_and_never_counted_as_absent()
    {
        // Троє, один у декреті: працівників не в декреті двоє, тобто група менша за 3 — конфліктів немає.
        var three = Group(3);
        var maternity = Leave(three[0], "2027-06-01", "2027-12-31", AbsenceKinds.MaternityLeave, planned: false);
        AbsenceMetrics.Overlaps(three, [maternity, Leave(three[1], "2027-07-05", "2027-07-10"), Leave(three[2], "2027-07-05", "2027-07-10")], From, To, Rule)
            .ShouldBeEmpty();

        // Четверо, один у декреті: розмір 3, відсутні двоє — конфлікт «2 з 3», декрет у відсутніх не рахується.
        var four = Group(4);
        var runs = AbsenceMetrics.Overlaps(four,
            [Leave(four[0], "2027-06-01", "2027-12-31", AbsenceKinds.MaternityLeave, planned: false), Leave(four[1], "2027-07-05", "2027-07-10"),
             Leave(four[2], "2027-07-05", "2027-07-10")], From, To, Rule);
        runs.ShouldBe([new OverlapRun(D("2027-07-05"), D("2027-07-10"), 2, 3)]);

        // Лише декрет у трьох з чотирьох: «відсутніх» немає.
        AbsenceMetrics.Overlaps(four, four.Take(2).Select(m => Leave(m, "2027-06-01", "2027-12-31", AbsenceKinds.MaternityLeave, planned: false)).ToList(), From, To, Rule)
            .ShouldBeEmpty();
    }

    [Fact]
    public void Planned_and_confirmed_records_of_one_person_count_once_and_all_non_maternity_kinds_count()
    {
        var group = Group(3);
        var spans = new List<AbsenceSpan>
        {
            Leave(group[0], "2027-07-05", "2027-07-10", planned: true),
            Leave(group[0], "2027-07-05", "2027-07-10", planned: false),
            Leave(group[1], "2027-07-07", "2027-07-08", AbsenceKinds.SickLeave, planned: false)
        };
        var runs = AbsenceMetrics.Overlaps(group, spans, From, To, Rule);
        runs.ShouldBe([new OverlapRun(D("2027-07-07"), D("2027-07-08"), 2, 3)]);
    }

    [Fact]
    public void Adjacent_conflict_days_merge_into_one_period_and_a_gap_splits_it()
    {
        var group = Group(3);
        var spans = new List<AbsenceSpan>
        {
            Leave(group[0], "2027-07-05", "2027-07-20"),
            Leave(group[1], "2027-07-05", "2027-07-09"),
            Leave(group[2], "2027-07-10", "2027-07-12"),
            Leave(group[1], "2027-07-14", "2027-07-16")
        };
        var runs = AbsenceMetrics.Overlaps(group, spans, From, To, Rule);
        // 5–9: двоє; 10–12: лише група[0] і група[2] → двоє, тож 5–12 один період; 13: один — розрив; 14–16: двоє.
        runs.Select(r => (r.From, r.To)).ShouldBe([(D("2027-07-05"), D("2027-07-12")), (D("2027-07-14"), D("2027-07-16"))]);
    }

    [Fact]
    public void Dismissed_people_and_not_yet_hired_people_are_not_in_the_group_on_that_day()
    {
        var hired = Group(2);
        var newcomer = new GroupMember(Guid.NewGuid(), D("2027-07-15"), null);
        var group = hired.Append(newcomer).ToList();
        var spans = hired.Select(m => Leave(m, "2027-07-05", "2027-07-06")).ToList();
        // До 15 липня в групі двоє (менше 3) — конфлікту немає, навіть коли обоє у відпустці.
        AbsenceMetrics.Overlaps(group, spans, From, To, Rule).ShouldBeEmpty();
        // Після виходу третього той самий збіг уже конфлікт.
        AbsenceMetrics.Overlaps(group, hired.Select(m => Leave(m, "2027-07-16", "2027-07-17")).ToList(), From, To, Rule)
            .ShouldBe([new OverlapRun(D("2027-07-16"), D("2027-07-17"), 2, 3)]);
    }

    [Fact]
    public void Custom_rule_changes_threshold_and_minimum_group()
    {
        var group = Group(4);
        var spans = group.Take(2).Select(m => Leave(m, "2027-07-05", "2027-07-06")).ToList();
        AbsenceMetrics.Overlaps(group, spans, From, To, new AbsenceOverlapRule(3, 60)).ShouldBeEmpty();   // ⌈2,4⌉ = 3
        AbsenceMetrics.Overlaps(group, spans, From, To, new AbsenceOverlapRule(5, 30)).ShouldBeEmpty();   // група менша за 5
        AbsenceMetrics.Overlaps(group, spans, From, To, new AbsenceOverlapRule(3, 50)).Count.ShouldBe(1); // ⌈2,0⌉ = 2
    }
}

/// <summary>Детерміновані дані заглушки й перевірка її конфігурації: заглушка лише в Local, CI і Testing.</summary>
public class StubAbsenceTests
{
    private static readonly DateOnly Today = DateOnly.Parse("2026-12-10");

    private static List<StubEmployment> People(int count, Guid department, Guid position) =>
        Enumerable.Range(1, count).Select(i => new StubEmployment($"M{i:D3}", department, position, Today.AddDays(-500), null)).ToList();

    [Fact]
    public void Generation_is_deterministic_and_stays_inside_the_window_with_known_kinds_and_unique_refs()
    {
        var dept = Guid.NewGuid();
        var people = People(12, dept, Guid.NewGuid());
        var from = Today.AddDays(-31);
        var to = Today.AddDays(366);

        var a = StubAbsenceData.Generate(people, Today, from, to);
        var b = StubAbsenceData.Generate(people, Today, from, to);

        a.Absences.ShouldBe(b.Absences);
        a.Balances.ShouldBe(b.Balances);
        a.Absences.ShouldNotBeEmpty();
        a.Absences.ShouldAllBe(r => r.Start >= from && r.Start <= to && r.End >= r.Start);
        a.Absences.ShouldAllBe(r => AbsenceKinds.IsKnown(r.KindCode));
        a.Absences.Select(r => r.ExtRef).ShouldBeUnique();
        a.BalancesAsOf.ShouldBe(Today);
        a.Balances!.Count.ShouldBe(12);
        a.Absences.Count(r => r.KindCode == AbsenceKinds.MaternityLeave).ShouldBe(1);
        a.Absences.Any(r => !r.Planned && r.KindCode == AbsenceKinds.AnnualLeave).ShouldBeTrue();
        a.Absences.Any(r => r.Planned).ShouldBeTrue();
    }

    [Fact]
    public void Generated_data_contains_a_visible_schedule_conflict_in_a_group_of_three_or_more()
    {
        var dept = Guid.NewGuid();
        var position = Guid.NewGuid();
        var batch = StubAbsenceData.Generate(People(5, dept, position), Today, Today.AddDays(-31), Today.AddDays(366));
        var members = Enumerable.Range(1, 5).Select(i => new GroupMember(Guid.NewGuid(), Today.AddDays(-500), null)).ToList();
        var byRef = Enumerable.Range(1, 5).ToDictionary(i => $"M{i:D3}", i => members[i - 1].MemberId);
        var spans = batch.Absences.Select(r => new AbsenceSpan(byRef[r.EmploymentExtRef], r.KindCode, r.Planned, r.Start, r.End)).ToList();

        AbsenceMetrics.Overlaps(members, spans, Today, Today.AddDays(120), new AbsenceOverlapRule(3, 30)).ShouldNotBeEmpty();
    }

    [Fact]
    public void Dismissed_long_ago_people_get_no_data()
    {
        var gone = new StubEmployment("M001", Guid.NewGuid(), Guid.NewGuid(), Today.AddDays(-900), Today.AddDays(-100));
        StubAbsenceData.Generate([gone], Today, Today.AddDays(-31), Today.AddDays(366)).Absences.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("CI")]
    [InlineData("Testing")]
    public void Stub_is_allowed_in_local_ci_and_testing_with_the_explicit_flag(string environment) =>
        Should.NotThrow(() => AbsenceAdapters.Validate("stub", environment, syncEnabled: true, allowStubFlag: true));

    [Theory]
    [InlineData("Local")]
    [InlineData("CI")]
    [InlineData("Testing")]
    public void Stub_is_refused_without_the_AllowStub_flag_even_in_an_allowed_environment(string environment) =>
        Should.Throw<InvalidOperationException>(() => AbsenceAdapters.Validate("stub", environment, syncEnabled: true)).Message.ShouldContain("AllowStub");

    [Theory]
    [InlineData("Production")]
    [InlineData("Astarta_Prod")]
    [InlineData("Astarta_PredProd")]
    [InlineData("Development")]
    [InlineData("")]
    public void Stub_is_refused_elsewhere(string environment) =>
        Should.Throw<InvalidOperationException>(() => AbsenceAdapters.Validate("stub", environment, syncEnabled: false, allowStubFlag: true)).Message.ShouldContain("stub");

    [Fact]
    public void Onec_adapter_is_refused_only_while_the_sync_toggle_is_on_and_unknown_adapters_always()
    {
        Should.NotThrow(() => AbsenceAdapters.Validate("onec", "Astarta_Prod", syncEnabled: false));
        Should.Throw<InvalidOperationException>(() => AbsenceAdapters.Validate("onec", "Astarta_Prod", syncEnabled: true));
        Should.Throw<InvalidOperationException>(() => AbsenceAdapters.Validate("magic", "Local", syncEnabled: false));
        Should.NotThrow(() => AbsenceAdapters.Validate(null, "Astarta_Prod", syncEnabled: true));
        Should.NotThrow(() => AbsenceAdapters.Validate("  ", "Astarta_Prod", syncEnabled: true));
    }

    [Fact]
    public async Task Startup_check_stops_the_host_with_the_stub_outside_allowed_environments()
    {
        static AbsenceAdapterStartupCheck Check(string environment, string? adapter, bool allowStub = true)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Org:Absences:Adapter"] = adapter, ["Org:Absences:AllowStub"] = allowStub ? "true" : null }).Build();
            var env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return new AbsenceAdapterStartupCheck(config, env, Substitute.For<IServiceProvider>());
        }

        await Should.ThrowAsync<InvalidOperationException>(() => Check("Astarta_Prod", "stub").StartAsync(CancellationToken.None));
        await Check("Local", "stub").StartAsync(CancellationToken.None);
        await Should.ThrowAsync<InvalidOperationException>(() => Check("Local", "stub", allowStub: false).StartAsync(CancellationToken.None));
        await Check("Astarta_Prod", null).StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Startup_check_does_not_fail_the_host_when_the_database_is_down_for_the_onec_adapter()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Org:Absences:Adapter"] = "onec" }).Build();
        var env = Substitute.For<IHostEnvironment>();
        env.EnvironmentName.Returns("Astarta_Prod");
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory)).Throws(new InvalidOperationException("database is down"));

        // Хост стартує (помилка йде в журнал); перевірку повторить запуск джоби.
        await new AbsenceAdapterStartupCheck(config, env, services).StartAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData(5, 10, false)]      // мало видалень: відсотковий поріг не діє
    [InlineData(10, 20, false)]
    [InlineData(11, 50, true)]      // понад 20 % і понад мінімум
    [InlineData(11, 100, false)]    // 11 % — нижче порога
    [InlineData(201, 5000, true)]   // понад абсолютний ліміт
    [InlineData(200, 5000, false)]
    [InlineData(0, 0, false)]
    public void Mass_delete_threshold_is_rows_or_percent(int deleted, int existing, bool exceeds) =>
        OrgAbsenceSettings.ExceedsMassDelete(deleted, existing, maxRows: 200, maxPercent: 20).ShouldBe(exceeds);
}
