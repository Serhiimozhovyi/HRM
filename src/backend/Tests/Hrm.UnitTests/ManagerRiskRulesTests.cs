using Hrm.Modules.ManagerCabinet.Application;
using Hrm.Modules.Org.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Правила HR-ризиків (БВ-7): пороги, приховування малих груп, відсутні дані. Дані вигадані.</summary>
public class ManagerRiskRulesTests
{
    private static readonly RiskThresholdsDto T = new(25, 10, 3, 3, 3, 85, 28, 30, 3, 20, 20, 2, 5, 20, 20);

    private static readonly RiskFacts Calm = new(20m, 1, 0, 12, 1, 0, 20m, 19m, 19, 0, 19, 0);

    private static RiskDto Of(RiskFacts f, string kind, RiskThresholdsDto? t = null) => RiskRules.Evaluate(f, t ?? T).Single(r => r.Kind == kind);
    private static RiskSignalDto Signal(RiskDto r, string code) => r.Signals.Single(s => s.Code == code);

    [Fact]
    public void A_calm_department_has_no_risks_and_overtime_is_never_a_zero()
    {
        RiskRules.Evaluate(Calm, T).ShouldAllBe(r => r.State == RiskStates.Ok);
        var overtime = Signal(Of(Calm, RiskKinds.Burnout), RiskSignals.Overtime);
        overtime.State.ShouldBe(RiskStates.NoData);
        overtime.Value.ShouldBeNull();
    }

    [Fact]
    public void Overtime_counts_as_a_burnout_signal_only_when_the_timesheet_is_loaded()
    {
        var tired = Calm with { FrequentSick = 5, OvertimePeople = 19, OvertimeAbove = 5 };          // 26 %
        Of(tired, RiskKinds.Burnout).State.ShouldBe(RiskStates.Fired);
        Of(tired with { OvertimePeople = null }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Ok);
        Of(tired with { OvertimeAbove = 0 }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Ok);
        // Прихована мала група: висновок теж прихований, бо сам відкрив би її.
        Of(tired with { OvertimeAbove = 2 }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Hidden);
    }

    [Fact]
    public void Timesheet_rows_are_checked()
    {
        var current = new DateOnly(2026, 12, 1);
        string? Error(string who, string month, string hours) => OvertimeRules.Parse(2, who, month, hours, current).Error;
        OvertimeRules.Parse(2, " E1 ", "11.2026", "8,255", current).Row.ShouldBe(new OvertimeRow(2, "E1", new DateOnly(2026, 11, 1), 8.26m));
        OvertimeRules.Parse(2, "E1", "2026-12-15", "0", current).Row!.Month.ShouldBe(current);
        Error("", "2026-11", "1").ShouldBe(OvertimeErrorCodes.MissingPerson);
        Error("E1", "2027-01", "1").ShouldBe(OvertimeErrorCodes.BadMonth);
        Error("E1", "2026-11", "-1").ShouldBe(OvertimeErrorCodes.BadHours);
        Error("E1", "2026-11", "600").ShouldBe(OvertimeErrorCodes.BadHours);
        new OvertimeRow(2, "E1", current, 77m).ToString().ShouldNotContain("77");
    }

    [Fact]
    public void Turnover_fires_by_year_or_recent_months_but_not_for_one_or_two_people()
    {
        Of(Calm with { Exits = 5 }, RiskKinds.Turnover).State.ShouldBe(RiskStates.Fired);                       // 25 %
        Of(Calm with { Exits = 4 }, RiskKinds.Turnover).State.ShouldBe(RiskStates.Ok);
        Of(Calm with { Exits = 4, ExitsRecent = 3 }, RiskKinds.Turnover).State.ShouldBe(RiskStates.Fired);      // 15 % за 3 місяці
        Of(Calm with { AverageHeadcount = 6m, Exits = 2, ExitsRecent = 2 }, RiskKinds.Turnover).State.ShouldBe(RiskStates.Ok);
    }

    [Fact]
    public void Small_group_is_hidden_without_any_number()
    {
        var r = Of(Calm with { AverageHeadcount = 4.9m, Exits = 4 }, RiskKinds.Turnover);
        r.State.ShouldBe(RiskStates.Hidden);
        r.Signals.ShouldAllBe(s => s.Value == null && s.Count == null && s.Of == null);
    }

    [Fact]
    public void Understaffing_needs_consecutive_months_and_history()
    {
        Of(Calm with { Streak = 3, MonthsBelow = 4 }, RiskKinds.Understaffing).State.ShouldBe(RiskStates.Fired);
        Of(Calm with { Streak = 2, MonthsBelow = 7 }, RiskKinds.Understaffing).State.ShouldBe(RiskStates.Ok);
        Of(Calm with { StaffingMonths = 0 }, RiskKinds.Understaffing).State.ShouldBe(RiskStates.NoData);
    }

    [Fact]
    public void Burnout_needs_two_visible_signals()
    {
        Of(Calm with { BalanceAbove = 8 }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Ok);
        var fired = Of(Calm with { BalanceAbove = 8, FrequentSick = 5 }, RiskKinds.Burnout);
        fired.State.ShouldBe(RiskStates.Fired);
        Signal(fired, RiskSignals.VacationBalance).Count.ShouldBe(8);
        Of(Calm with { BalanceAbove = 8, FilledFte = 15m }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Fired);
    }

    [Fact]
    public void A_few_people_with_the_sign_are_hidden_and_the_conclusion_does_not_depend_on_how_many()
    {
        // 1…4 людини з ознакою: висновок однаковий, інакше він відкрив би приховане число.
        var states = Enumerable.Range(1, 4).Select(n => Of(Calm with { StrainPeople = 10, FrequentSick = n, BalanceAbove = 8 }, RiskKinds.Burnout)).ToList();
        states.Select(r => r.State).Distinct().ShouldBe([RiskStates.Hidden]);
        states.ShouldAllBe(r => Signal(r, RiskSignals.SickLeaves).Count == null && Signal(r, RiskSignals.SickLeaves).Value == null);
        // Двох видимих ознак досить і без прихованої.
        Of(Calm with { FrequentSick = 2, BalanceAbove = 8, FilledFte = 10m }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Fired);
    }

    [Fact]
    public void Missing_absences_do_not_become_no_risk()
    {
        Of(Calm with { StrainPeople = null, BalanceKnown = 0 }, RiskKinds.Burnout).State.ShouldBe(RiskStates.NoData);
        Of(Calm with { BalanceKnown = 0 }, RiskKinds.Burnout).State.ShouldBe(RiskStates.Ok); // одна відсутня ознака з двох потрібних висновку не змінює
    }

    [Fact]
    public void Continued_sick_note_is_one_episode()
    {
        static (DateOnly, DateOnly) D(string a, string b) => (DateOnly.Parse(a), DateOnly.Parse(b));
        AbsenceMetrics.Episodes([D("2026-03-10", "2026-03-14"), D("2026-03-15", "2026-03-20"), D("2026-05-01", "2026-05-03"), D("2026-05-02", "2026-05-02")]).ShouldBe(2);
        AbsenceMetrics.Episodes([]).ShouldBe(0);
    }
}
