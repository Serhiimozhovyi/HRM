using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Org.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Shouldly;

namespace Hrm.UnitTests;

internal sealed class ClockAt(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>Кадрові строки: пороги, наздоганяння одним кроком, ідемпотентність, межі доби за Києвом. Вигадані дані.</summary>
public class DeadlinePlannerTests
{
    private static readonly DateOnly Due = new(2027, 3, 31);
    private static readonly IReadOnlyList<ChainStep> Chain =
        [new(30, ["hr", "manager"]), new(14, ["hr", "manager"]), new(7, ["hr"])];

    private static IReadOnlySet<int> Done(params int[] t) => t.ToHashSet();

    [Theory]
    [InlineData(31, false)]
    [InlineData(30, true)]
    [InlineData(29, true)]
    public void A_threshold_fires_on_the_day_and_after_it(int daysLeft, bool fires)
    {
        var plan = DeadlinePlanner.Plan(Due.AddDays(-daysLeft), Due, Chain, Done(), true);
        (plan is not null).ShouldBe(fires);
        if (plan is not null) plan.Sent.ShouldBe(30);
    }

    [Fact]
    public void A_deadline_first_seen_late_is_caught_up_with_one_step_and_the_union_of_audiences()
    {
        var plan = DeadlinePlanner.Plan(Due.AddDays(-5), Due, Chain, Done(), true)!;
        plan.Sent.ShouldBe(7);
        plan.Skipped.Order().ShouldBe([14, 30]);
        plan.Audiences.Order().ShouldBe(["hr", "manager"]);
    }

    [Fact]
    public void A_repeat_on_the_same_day_does_nothing_and_each_threshold_fires_once()
    {
        var day = Due.AddDays(-14);
        var first = DeadlinePlanner.Plan(day, Due, Chain, Done(), true)!;
        first.Sent.ShouldBe(14);
        first.Skipped.ShouldBe([30]);
        DeadlinePlanner.Plan(day, Due, Chain, Done(30, 14), true).ShouldBeNull();
        DeadlinePlanner.Plan(day.AddDays(1), Due, Chain, Done(30, 14), true).ShouldBeNull();
        DeadlinePlanner.Plan(Due.AddDays(-7), Due, Chain, Done(30, 14), true)!.Sent.ShouldBe(7);
        DeadlinePlanner.Plan(Due.AddDays(-7), Due, Chain, Done(30, 14, 7), true).ShouldBeNull();
    }

    [Fact]
    public void The_expired_step_needs_an_overdue_deadline_and_an_open_task()
    {
        IReadOnlyList<ChainStep> chain = [new(7, ["lead"]), new(0, ["expired"], RequiresOverdue: true)];
        DeadlinePlanner.Plan(Due, Due, chain, Done(7), true).ShouldBeNull();
        DeadlinePlanner.Plan(Due.AddDays(1), Due, chain, Done(7), false).ShouldBeNull();
        var plan = DeadlinePlanner.Plan(Due.AddDays(1), Due, chain, Done(7), true)!;
        plan.Sent.ShouldBe(0);
        plan.Audiences.ShouldBe(["expired"]);
    }

    [Fact]
    public void An_empty_chain_never_fires()
    {
        DeadlinePlanner.Plan(Due, Due, [], Done(), true).ShouldBeNull();
    }

    [Theory]
    [InlineData("2027-01-15T21:59:00Z", "2027-01-15")]   // 23:59 за Києвом узимку (UTC+2)
    [InlineData("2027-01-15T22:01:00Z", "2027-01-16")]   // 00:01 наступної доби
    [InlineData("2027-07-15T20:59:00Z", "2027-07-15")]   // 23:59 улітку (UTC+3)
    [InlineData("2027-07-15T21:01:00Z", "2027-07-16")]
    [InlineData("2027-03-27T21:59:00Z", "2027-03-27")]   // переведення годинника: ніч 27-28 березня 2027 (Київ UTC+2 до 03:00)
    [InlineData("2027-03-27T22:01:00Z", "2027-03-28")]
    [InlineData("2027-10-30T20:59:00Z", "2027-10-30")]   // перехід на зимовий час у ніч на 31 жовтня 2027
    [InlineData("2027-10-30T21:01:00Z", "2027-10-31")]
    public void Kyiv_day_boundaries_follow_the_local_calendar_across_dst(string utc, string expected) =>
        Kyiv.Today(new ClockAt(DateTimeOffset.Parse(utc))).ShouldBe(DateOnly.Parse(expected));

    [Fact]
    public void The_same_utc_moment_is_two_different_kyiv_days_depending_on_the_season()
    {
        Kyiv.DateOf(DateTimeOffset.Parse("2027-01-15T22:30:00Z")).ShouldBe(new DateOnly(2027, 1, 16));
        Kyiv.DateOf(DateTimeOffset.Parse("2027-07-15T22:30:00Z")).ShouldBe(new DateOnly(2027, 7, 16));
        Kyiv.DateOf(DateTimeOffset.Parse("2027-07-15T20:30:00Z")).ShouldBe(new DateOnly(2027, 7, 15));
    }

    [Theory]
    [InlineData("30,14,7", new[] { 30, 14, 7 }, true)]
    [InlineData(" 30 , 7 ", new[] { 30, 7 }, true)]
    [InlineData("", new int[0], true)]
    [InlineData("7,14", new[] { 30, 14, 7 }, false)]
    [InlineData("14,14", new[] { 30, 14, 7 }, false)]
    [InlineData("30,abc", new[] { 30, 14, 7 }, false)]
    [InlineData("-5", new[] { 30, 14, 7 }, false)]
    [InlineData("367", new[] { 30, 14, 7 }, false)]
    [InlineData("366,0", new[] { 366, 0 }, true)]
    public void Thresholds_are_descending_numbers_from_0_to_366_and_bad_values_fall_back(string text, int[] expected, bool valid)
    {
        var result = ThresholdParser.Parse(text, ThresholdParser.DefaultThresholds);
        result.Values.ShouldBe(expected);
        result.Valid.ShouldBe(valid);
    }

    [Fact]
    public void The_reservation_chain_is_parsed_and_falls_back_to_the_default_when_broken()
    {
        var (steps, valid) = ReservationChain.Parse(HrControlSettings.DefaultReservationSteps);
        valid.ShouldBeTrue();
        steps.Select(s => s.Threshold).ShouldBe([60, 30, 14, 7, 0]);
        steps.Select(s => s.Audiences.Single()).ShouldBe(["task", "repeat", "manager", "lead", "expired"]);
        steps[^1].RequiresOverdue.ShouldBeTrue();
        ReservationChain.Parse("60:task,70:repeat").Valid.ShouldBeFalse();
        ReservationChain.Parse("60:nonsense").Steps.Select(s => s.Threshold).ShouldBe([60, 30, 14, 7, 0]);
        ReservationChain.Parse("").Steps.ShouldBeEmpty();
    }
}

/// <summary>Правила нічної перевірки (БВ-11) над таблицями фактів: позитив, негатив, межа. Без БД.</summary>
public class DataRulesTests
{
    private static readonly DateOnly Today = new(2027, 5, 10);
    private static readonly Guid Dept = Guid.NewGuid();

    private static EmploymentFact Fact(
        Guid? person = null, decimal fte = 1m, string start = "2024-01-01", string? end = null, Guid? manager = null, bool managerActive = true, bool head = false, bool salary = true) =>
        new(Guid.NewGuid(), person ?? Guid.NewGuid(), Dept, fte, DateOnly.Parse(start), end is null ? null : DateOnly.Parse(end), manager, managerActive, head, salary, "file:x");

    [Fact]
    public void No_manager_ignores_department_heads_and_ended_employments()
    {
        var boss = Guid.NewGuid();
        var facts = new[] { Fact(), Fact(head: true), Fact(manager: boss), Fact(end: "2027-01-01") };
        DataRules.CheckNoManager(facts, Today).Select(f => f.SubjectKey).ShouldBe([$"employment:{facts[0].EmploymentId}"]);
    }

    [Fact]
    public void Manager_inactive_needs_a_manager_without_active_employments()
    {
        var facts = new[] { Fact(manager: Guid.NewGuid(), managerActive: false), Fact(manager: Guid.NewGuid()), Fact() };
        DataRules.CheckManagerInactive(facts, Today).Select(f => f.SubjectKey).ShouldBe([$"employment:{facts[0].EmploymentId}"]);
    }

    [Fact]
    public void No_salary_goes_to_the_pay_permission()
    {
        var findings = DataRules.CheckNoSalary([Fact(salary: false), Fact()], Today).ToList();
        findings.Count.ShouldBe(1);
        findings[0].Permission.ShouldBe(HrControlPermissionCodes.DataCheckPay);
    }

    [Theory]
    [InlineData("1.0", 0)]
    [InlineData("1.01", 1)]
    [InlineData("1.5", 1)]
    public void Fte_over_the_limit_is_the_sum_over_active_employments(string fte, int expected)
    {
        var person = Guid.NewGuid();
        var facts = new[] { Fact(person, 0.5m), Fact(person, decimal.Parse(fte, System.Globalization.CultureInfo.InvariantCulture) - 0.5m) };
        DataRules.CheckFteOverLimit(facts, Today, 1.0m).Count().ShouldBe(expected);
    }

    [Fact]
    public void Fte_ignores_ended_employments_and_counts_a_person_once()
    {
        var person = Guid.NewGuid();
        var facts = new[] { Fact(person, 1m), Fact(person, 0.6m), Fact(person, 1m, "2020-01-01", "2021-01-01") };
        DataRules.CheckFteOverLimit(facts, Today, 1.0m).Count().ShouldBe(1);
        DataRules.CheckFteOverLimit(facts.Take(1), Today, 1.0m).ShouldBeEmpty();
    }

    [Fact]
    public void End_before_start_is_strict()
    {
        DataRules.CheckEndBeforeStart([Fact(start: "2024-05-01", end: "2024-04-30"), Fact(start: "2024-05-01", end: "2024-05-01"), Fact()]).Count().ShouldBe(1);
    }

    [Fact]
    public void Rejections_split_between_missing_hire_date_and_other_rows()
    {
        var rejections = new[]
        {
            new ImportRejectionFact("file:x", "E-1", "employees", 3, "missing_hire_date", Dept), new ImportRejectionFact("file:x", "E-2", "employees", 4, "bad_fte", null)
        };
        DataRules.CheckMissingHireDate(rejections).Single().SubjectKey.ShouldBe("rejection:file:x:E-1");
        DataRules.CheckImportRejected(rejections).Single().DepartmentId.ShouldBeNull();
    }

    [Fact]
    public void Maternity_return_and_absence_after_end_map_one_to_one()
    {
        var person = Guid.NewGuid();
        DataRules.CheckMaternityReturn([new MaternityReturn(Guid.NewGuid(), person, Guid.NewGuid(), Dept, Today.AddDays(-3))]).Single().SubjectKey.ShouldBe($"person:{person}");
        DataRules.CheckAbsenceAfterEnd([new AbsenceAfterEnd(Guid.NewGuid(), Guid.NewGuid(), person, Dept)]).Count().ShouldBe(1);
    }

    private static DataRules.MilitaryFact Mil(
        string registration = "liable", string service = "none", bool reserved = false, string? until = null, string? mobilized = null, string? demobilized = null, Guid? person = null) =>
        new(Guid.NewGuid(), person ?? Guid.NewGuid(), Dept, registration, service, reserved, until is null ? null : DateOnly.Parse(until),
            mobilized is null ? null : DateOnly.Parse(mobilized), demobilized is null ? null : DateOnly.Parse(demobilized));

    [Fact]
    public void Mobilized_without_an_absence_needs_an_active_employment()
    {
        var withAbsence = Mil(service: "mobilized");
        var without = Mil(service: "mobilized");
        var gone = Mil(service: "mobilized");
        var active = new HashSet<Guid> { withAbsence.PersonId, without.PersonId };
        var absent = new HashSet<Guid> { withAbsence.PersonId };
        DataRules.CheckMobilizedNoAbsence([withAbsence, without, gone, Mil()], active, absent).Single().SubjectKey.ShouldBe($"military_record:{without.RecordId}");
    }

    [Theory]
    [InlineData("not_registered", "none", true, null, null, 1)]
    [InlineData("removed", "none", true, null, null, 1)]
    [InlineData("liable", "mobilized", true, null, null, 1)]
    [InlineData("liable", "none", false, "2027-01-01", "2027-01-02", 1)]
    [InlineData("liable", "none", false, "2027-01-01", "2027-01-01", 0)]
    [InlineData("liable", "none", true, null, null, 0)]
    public void Military_inconsistency_boundaries(string registration, string service, bool reserved, string? demobilized, string? mobilized, int expected)
    {
        var record = Mil(registration, service, reserved, demobilized: demobilized, mobilized: mobilized);
        DataRules.CheckMilitaryInconsistent([record]).Count().ShouldBe(expected);
    }

    [Theory]
    [InlineData(-3, 0)]    // межа пільгових днів: рівно сьогодні − 3 ще не прострочено
    [InlineData(-4, 1)]
    [InlineData(5, 0)]
    public void Reservation_expired_respects_the_grace_days_and_an_open_task(int offset, int expected)
    {
        var record = Mil(reserved: true, until: Today.AddDays(offset).ToString("yyyy-MM-dd"));
        DataRules.CheckReservationExpired([record], Today, 3, new HashSet<Guid>()).Count().ShouldBe(expected);
        DataRules.CheckReservationExpired([record], Today, 3, new HashSet<Guid> { record.RecordId }).ShouldBeEmpty();
    }

    [Fact]
    public void Demobilized_return_uses_the_lookback_window_and_active_persons()
    {
        var recent = Mil(service: "demobilized", demobilized: Today.AddDays(-30).ToString("yyyy-MM-dd"));
        var old = Mil(service: "demobilized", demobilized: Today.AddDays(-31).ToString("yyyy-MM-dd"));
        var active = new HashSet<Guid> { recent.PersonId, old.PersonId };
        var none = new HashSet<Guid>();
        DataRules.CheckDemobilizedReturn([recent, old], Today, 30, active, none).Single().SubjectKey.ShouldBe($"military_record:{recent.RecordId}");
        DataRules.CheckDemobilizedReturn([recent], Today, 30, new HashSet<Guid>(), none).ShouldBeEmpty();
    }

    [Fact]
    public void Demobilized_return_skips_records_that_already_have_an_import_demobilization_task()
    {
        var recent = Mil(service: "demobilized", demobilized: Today.AddDays(-3).ToString("yyyy-MM-dd"));
        var other = Mil(service: "demobilized", demobilized: Today.AddDays(-3).ToString("yyyy-MM-dd"));
        var active = new HashSet<Guid> { recent.PersonId, other.PersonId };
        DataRules.CheckDemobilizedReturn([recent, other], Today, 30, active, new HashSet<Guid> { recent.RecordId })
            .Single().MilitaryRecordId.ShouldBe(other.RecordId);
    }

    [Fact]
    public void Military_rules_are_executed_by_the_military_permission_and_the_rest_is_not()
    {
        DataRules.All.Where(r => r.Military).Select(r => r.Code).Order().ShouldBe(
            new[] { DataRules.DemobilizedReturn, DataRules.MilitaryInconsistent, DataRules.ReservationExpired, DataRules.StatusMobilizedNoAbsence }.Order());
        DataRules.All.Where(r => r.Military).ShouldAllBe(r => r.Permission == HrControlPermissionCodes.MilitaryHandle);
        DataRules.All.Where(r => !r.Military).ShouldAllBe(r => !r.Permission.StartsWith("hradmin.military."));
        DataRules.All.Count.ShouldBe(13);
    }
}

/// <summary>Цикл задачі за знахідкою: open, auto_closed, повторне open; «не помилка» тримається; «виправлено» відкривається знову.</summary>
public class TaskLifecycleTests
{
    private static Finding F(string key) => new("data.no-manager", key, HrControlPermissionCodes.DataCheckHandle, Guid.NewGuid());

    [Fact]
    public void A_new_finding_opens_a_task_and_a_known_one_is_only_touched()
    {
        var id = Guid.NewGuid();
        var ops = TaskLifecycle.Plan([F("a"), F("b")], [new LiveTask(id, "a", "open")], []);
        ops.OfType<TaskOp.Touch>().Single().TaskId.ShouldBe(id);
        ops.OfType<TaskOp.Open>().Single().Finding.SubjectKey.ShouldBe("b");
    }

    [Fact]
    public void A_vanished_finding_closes_the_task_and_a_dismissed_one_too()
    {
        var open = new LiveTask(Guid.NewGuid(), "a", "open");
        var dismissed = new LiveTask(Guid.NewGuid(), "b", "dismissed");
        var ops = TaskLifecycle.Plan([], [open, dismissed], []);
        ops.OfType<TaskOp.AutoClose>().Select(o => o.TaskId).ShouldBe([open.Id, dismissed.Id]);
        ops.OfType<TaskOp.AutoClose>().ShouldAllBe(o => o.Resolution == "no_longer_found");
    }

    [Fact]
    public void A_dismissed_task_holds_while_the_finding_exists_and_never_opens_a_second_one()
    {
        var dismissed = new LiveTask(Guid.NewGuid(), "a", "dismissed");
        var ops = TaskLifecycle.Plan([F("a")], [dismissed], []);
        ops.ShouldHaveSingleItem().ShouldBeOfType<TaskOp.Touch>();
    }

    [Fact]
    public void After_auto_close_the_same_finding_opens_a_new_task()
    {
        TaskLifecycle.Plan([F("a")], [], []).ShouldHaveSingleItem().ShouldBeOfType<TaskOp.Open>();
    }

    [Fact]
    public void A_done_task_is_reopened_when_the_next_night_finds_the_same_thing()
    {
        var done = new DoneTask(Guid.NewGuid(), "a");
        var ops = TaskLifecycle.Plan([F("a"), F("a")], [], [done]);
        ops.ShouldHaveSingleItem().ShouldBeOfType<TaskOp.Reopen>().TaskId.ShouldBe(done.Id);
    }

    [Fact]
    public void A_disabled_rule_closes_with_its_own_resolution()
    {
        var ops = TaskLifecycle.Plan([], [new LiveTask(Guid.NewGuid(), "a", "open")], [], ControlResolutions.RuleDisabled);
        ops.OfType<TaskOp.AutoClose>().Single().Resolution.ShouldBe("rule_disabled");
    }
}

/// <summary>Військовий облік: валідація рядка файлу, заглушка, адаптери, білий список ключів шаблонів. Вигадані дані.</summary>
public class MilitaryRulesTests
{
    private static MilitaryRow Row(
        string registration = "liable", string service = "none", bool reserved = false, string? from = null, string? until = null, string? mobilized = null,
        string? demobilized = null, string ext = "m-1", string person = "p-1") =>
        new(ext, person, registration, service, reserved, from is null ? null : DateOnly.Parse(from), until is null ? null : DateOnly.Parse(until),
            mobilized is null ? null : DateOnly.Parse(mobilized), demobilized is null ? null : DateOnly.Parse(demobilized), null, null);

    [Fact]
    public void A_valid_row_passes_and_each_rule_names_its_code()
    {
        MilitaryRowValidator.Validate(Row()).ShouldBeNull();
        MilitaryRowValidator.Validate(Row(ext: "")).ShouldBe("missing_ext_ref");
        MilitaryRowValidator.Validate(Row(person: "")).ShouldBe("missing_person_ext_ref");
        MilitaryRowValidator.Validate(Row(registration: "other")).ShouldBe("bad_registration_status");
        MilitaryRowValidator.Validate(Row(service: "other")).ShouldBe("bad_service_status");
        MilitaryRowValidator.Validate(Row(reserved: true)).ShouldBe("reserved_until_required");
        MilitaryRowValidator.Validate(Row(reserved: true, until: "2027-06-30")).ShouldBeNull();
        MilitaryRowValidator.Validate(Row(mobilized: "2027-02-02", demobilized: "2027-02-01")).ShouldBe("demobilized_before_mobilized");
        MilitaryRowValidator.Validate(Row(mobilized: "2027-02-02", demobilized: "2027-02-02")).ShouldBeNull();
    }

    [Theory]
    [InlineData("так", true, true)]
    [InlineData("Ні", false, true)]
    [InlineData("", false, true)]
    [InlineData("true", true, true)]
    [InlineData("можливо", false, false)]
    public void Yes_no_values(string text, bool value, bool ok)
    {
        MilitaryRowValidator.TryYesNo(text, out var result).ShouldBe(ok);
        result.ShouldBe(value);
    }

    [Theory]
    [InlineData("2027-02-03", true, "2027-02-03")]
    [InlineData("03.02.2027", true, "2027-02-03")]
    [InlineData("", true, null)]
    [InlineData("03/02/2027", false, null)]
    [InlineData("не дата", false, null)]
    public void Dates(string text, bool ok, string? expected)
    {
        MilitaryRowValidator.TryDate(text, out var date).ShouldBe(ok);
        date.ShouldBe(expected is null ? null : DateOnly.Parse(expected));
    }

    private static List<StubPerson> People(int count) =>
        Enumerable.Range(1, count).Select(i => new StubPerson($"E-{i:000}", true, new DateOnly(2020, 1, 1).AddDays(i))).ToList();

    [Fact]
    public void The_stub_is_deterministic_and_covers_every_threshold_and_special_case()
    {
        var today = new DateOnly(2027, 5, 10);
        var a = StubMilitaryData.Generate(People(60), today);
        var b = StubMilitaryData.Generate(People(60), today);
        a.Rows.ShouldBe(b.Rows);
        a.Rows.Count.ShouldBe(59);   // новоприйнятий без запису
        a.Rows.Select(r => r.ExtRef).Distinct().Count().ShouldBe(a.Rows.Count);
        a.Rows.ShouldAllBe(r => MilitaryRowValidator.Validate(r) == null);
        a.Rows.Count(r => r.ServiceStatus == ServiceStatuses.Mobilized).ShouldBe(2);
        a.Rows.Count(r => r.ServiceStatus == ServiceStatuses.Demobilized).ShouldBe(1);
        a.Rows.Count(r => r.Reserved && r.ReservedUntil < today).ShouldBe(1);
        var offsets = a.Rows.Where(r => r.Reserved && r.ReservedUntil >= today).Select(r => r.ReservedUntil!.Value.DayNumber - today.DayNumber).Distinct().Order().ToList();
        offsets.ShouldBe(StubMilitaryData.ReservationPoints.Order());
        a.Rows.ShouldAllBe(r => r.Tcc == null || r.Tcc.StartsWith("ТЦК-"));
    }

    [Fact]
    public void The_stub_assigns_the_same_record_to_the_same_person_regardless_of_the_order_of_the_input()
    {
        var today = new DateOnly(2027, 5, 10);
        var people = People(30);
        var shuffled = people.AsEnumerable().Reverse().ToList();
        StubMilitaryData.Generate(people, today).Rows.ShouldBe(StubMilitaryData.Generate(shuffled, today).Rows);
    }

    [Theory]
    [InlineData("Local", true, true)]
    [InlineData("CI", true, true)]
    [InlineData("Testing", true, true)]
    [InlineData("Production", true, false)]
    [InlineData("PredProd", true, false)]
    [InlineData("Local", false, false)]
    public void The_stub_is_allowed_only_in_local_ci_and_testing_with_the_flag(string environment, bool flag, bool allowed)
    {
        if (allowed) Should.NotThrow(() => MilitaryAdapters.Validate("stub", environment, false, flag));
        else Should.Throw<InvalidOperationException>(() => MilitaryAdapters.Validate("stub", environment, false, flag));
    }

    [Fact]
    public void Onec_fails_only_with_sync_enabled_and_an_unknown_adapter_always()
    {
        Should.NotThrow(() => MilitaryAdapters.Validate("onec", "Production", false));
        Should.Throw<InvalidOperationException>(() => MilitaryAdapters.Validate("onec", "Production", true));
        Should.Throw<InvalidOperationException>(() => MilitaryAdapters.Validate("mystery", "Local", false));
        Should.NotThrow(() => MilitaryAdapters.Validate(null, "Production", true));
        Should.NotThrow(() => MilitaryAdapters.Validate("", "Production", true));
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    [Fact]
    public async Task The_startup_check_stops_the_host_with_the_stub_in_production()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["HrAdmin:Military:Adapter"] = "stub", ["HrAdmin:Military:AllowStub"] = "true" }).Build();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();
        await Should.ThrowAsync<InvalidOperationException>(() => new MilitaryAdapterStartupCheck(config, new Env("Production"), services).StartAsync(CancellationToken.None));
        await new MilitaryAdapterStartupCheck(config, new Env("Local"), services).StartAsync(CancellationToken.None);
    }

    [Fact]
    public void Military_templates_accept_only_the_whitelisted_model_keys()
    {
        MilitaryTemplateCodes.AllowedModelKeys.ShouldBe(["department", "date", "days", "kind", "link"]);
        Should.NotThrow(() => MilitaryTemplateCodes.EnsureModel("hr-military.task", ["department", "date", "days", "kind", "link"]));
        Should.Throw<ArgumentException>(() => MilitaryTemplateCodes.EnsureModel("hr-military.task", ["department", "name"]));
        Should.Throw<ArgumentException>(() => MilitaryTemplateCodes.EnsureModel("hr-military.event", ["status"]));
        Should.NotThrow(() => MilitaryTemplateCodes.EnsureModel("hr-deadlines.hr", ["anything"]));
    }

    [Fact]
    public void The_domain_status_lists_match_the_adr()
    {
        RegistrationStatuses.All.ShouldBe(["conscript", "liable", "reservist", "not_registered", "removed"]);
        ServiceStatuses.All.ShouldBe(["none", "mobilized", "demobilized"]);
    }
}
