using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Правила звільнення без БД: шаблон за процесом, строки від останнього дня, перехід у «звільнено» за Києвом, статуси, перепризначення, малі групи.</summary>
public class OffboardingRulesTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly Guid Position = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static ExitCase NewCase(DateOnly lastDay, Guid? manager = null, Guid? leaver = null) =>
        ExitCase.Create(ExitSources.Manual, null, Guid.NewGuid(), Guid.NewGuid(), "Вигаданий Працівник", leaver ?? Guid.NewGuid(), Root, "Відділ", Position,
            "Посада", manager ?? Guid.NewGuid(), Guid.NewGuid(), lastDay, null, null);

    private static ExitTask Task(ExitCase c, string kind, int? offset, string role = "it_admin", bool approval = false) =>
        ExitTask.Create(c, null, ExitPhases.BeforeLastDay, Categories.Handover, "Пункт", null, kind, kind == AssigneeKinds.Role ? role : null, offset, null, false,
            approval, 1, null, Today);

    [Fact]
    public void Templates_are_selected_within_their_own_process_and_defaults_never_cross()
    {
        var onboardingDefault = new TemplateKey(Guid.NewGuid(), null, null, true);
        var exitDefault = new TemplateKey(Guid.NewGuid(), null, null, true, TemplateProcesses.Offboarding);
        var exitByPosition = new TemplateKey(Guid.NewGuid(), Position, null, false, TemplateProcesses.Offboarding);
        var onboardingByPosition = new TemplateKey(Guid.NewGuid(), Position, null, false);
        TemplateKey[] all = [onboardingDefault, exitDefault, exitByPosition, onboardingByPosition];

        TemplateSelector.Select(all, Position, [Root]).ShouldBe(onboardingByPosition.Id);
        TemplateSelector.Select(all, Position, [Root], TemplateProcesses.Offboarding).ShouldBe(exitByPosition.Id);
        TemplateSelector.Select(all, Guid.NewGuid(), [Root], TemplateProcesses.Offboarding).ShouldBe(exitDefault.Id);
        TemplateSelector.Select([onboardingDefault, onboardingByPosition], Position, [Root], TemplateProcesses.Offboarding).ShouldBeNull();
        TemplateSelector.Select([exitDefault], Position, [Root]).ShouldBeNull();
    }

    [Fact]
    public void Task_deadlines_count_from_the_last_day_and_move_with_it_unless_set_by_hand()
    {
        var c = NewCase(new DateOnly(2026, 12, 20));
        var before = Task(c, AssigneeKinds.Role, -2);
        var onDay = Task(c, AssigneeKinds.Role, 0);
        var after = Task(c, AssigneeKinds.Role, 1);
        before.DueDate.ShouldBe(new DateOnly(2026, 12, 18));
        onDay.DueDate.ShouldBe(new DateOnly(2026, 12, 20));
        after.DueDate.ShouldBe(new DateOnly(2026, 12, 21));

        c.SetLastDay(new DateOnly(2026, 12, 31)).ShouldBeTrue();
        foreach (var t in new[] { before, onDay, after }) t.Recalculate(c);
        before.DueDate.ShouldBe(new DateOnly(2026, 12, 29));
        after.DueDate.ShouldBe(new DateOnly(2027, 1, 1));
        c.SetLastDay(new DateOnly(2026, 12, 31)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("2026-12-10T22:14:00Z", false)]   // зима, UTC+2: 00:14 за Києвом
    [InlineData("2026-12-10T22:15:00Z", true)]    // 00:15 за Києвом
    [InlineData("2026-12-10T21:59:00Z", false)]   // ще останній день
    [InlineData("2026-12-11T09:00:00Z", true)]
    public void Separation_happens_at_0015_kyiv_time_the_day_after_the_last_day_in_winter(string utc, bool due) =>
        ExitRules.SeparationDue(new DateOnly(2026, 12, 10), new TimeOnly(0, 15), DateTimeOffset.Parse(utc), Kyiv).ShouldBe(due);

    [Theory]
    [InlineData("2027-07-10T21:14:00Z", false)]   // літо, UTC+3: 00:14
    [InlineData("2027-07-10T21:15:00Z", true)]
    public void Separation_follows_summer_time_too(string utc, bool due) =>
        ExitRules.SeparationDue(new DateOnly(2027, 7, 10), new TimeOnly(0, 15), DateTimeOffset.Parse(utc), Kyiv).ShouldBe(due);

    [Fact]
    public void Separation_on_the_dst_change_night_uses_the_local_clock()
    {
        // Перехід на літній час: 28.03.2027 о 03:00 → 04:00; 00:15 цієї доби ще за київським UTC+2.
        var last = new DateOnly(2027, 3, 27);
        ExitRules.SeparationDue(last, new TimeOnly(0, 15), DateTimeOffset.Parse("2027-03-27T22:14:00Z"), Kyiv).ShouldBeFalse();
        ExitRules.SeparationDue(last, new TimeOnly(0, 15), DateTimeOffset.Parse("2027-03-27T22:15:00Z"), Kyiv).ShouldBeTrue();
    }

    [Fact]
    public void Last_day_window_and_org_date_difference()
    {
        ExitRules.ValidateLastDay(Today, Today).ShouldBeNull();
        ExitRules.ValidateLastDay(Today.AddDays(-91), Today).ShouldNotBeNull();
        ExitRules.ValidateLastDay(Today.AddDays(366), Today).ShouldNotBeNull();
        ExitRules.OrgDateDiffers(null, Today).ShouldBeFalse();
        ExitRules.OrgDateDiffers(Today, Today).ShouldBeFalse();
        ExitRules.OrgDateDiffers(Today.AddDays(1), Today).ShouldBeTrue();
    }

    [Fact]
    public void Case_moves_in_progress_to_separated_to_closed_and_cancel_is_only_before_the_last_day()
    {
        var c = NewCase(Today);
        c.Status.ShouldBe(ExitStatuses.InProgress);
        Should.Throw<AppException>(() => c.Close(DateTimeOffset.UtcNow)).Code.ShouldBe("exit_not_separated");
        c.Separate(2).ShouldBeTrue();
        c.Separate(2).ShouldBeFalse();
        c.Status.ShouldBe(ExitStatuses.Separated);
        Should.Throw<AppException>(() => c.Cancel("помилка", DateTimeOffset.UtcNow)).Code.ShouldBe("exit_not_cancellable");
        c.Reopen().ShouldBeTrue();
        c.Status.ShouldBe(ExitStatuses.InProgress);
        c.Separate(0);
        c.Close(DateTimeOffset.UtcNow);
        c.Status.ShouldBe(ExitStatuses.Closed);
        Should.Throw<AppException>(() => c.AckSettlement(Guid.NewGuid(), DateTimeOffset.UtcNow)).Code.ShouldBe("case_closed");

        var cancelled = NewCase(Today);
        cancelled.Cancel("не звільняється", DateTimeOffset.UtcNow);
        cancelled.Status.ShouldBe(ExitStatuses.Cancelled);
        cancelled.IsActive.ShouldBeFalse();
    }

    [Fact]
    public void Order_needs_a_reason_category_and_the_manager_must_explain_a_no_to_rehire()
    {
        var c = NewCase(Today);
        Should.Throw<AppException>(() => c.AckOrder(Guid.NewGuid(), DateTimeOffset.UtcNow)).Code.ShouldBe("reason_required");
        Should.Throw<AppException>(() => c.ConfirmByManager(Guid.NewGuid(), ExitRehire.No, " ", DateTimeOffset.UtcNow, true)).Code.ShouldBe("rehire_comment_required");
        c.ConfirmByManager(Guid.NewGuid(), ExitRehire.No, "Вигаданий коментар", DateTimeOffset.UtcNow, true);
        c.SetReason(ExitReasonCategories.Voluntary, "pay", null, "Вигадано");
        c.AckOrder(Guid.NewGuid(), DateTimeOffset.UtcNow);
        // Після наказу підтвердження вже не змінюється.
        Should.Throw<AppException>(() => c.ConfirmByManager(Guid.NewGuid(), ExitRehire.Yes, null, DateTimeOffset.UtcNow, true)).Code.ShouldBe("exit_order_acked");
    }

    [Fact]
    public void Open_tasks_of_the_leaver_move_to_the_manager_and_finished_ones_stay()
    {
        var manager = Guid.NewGuid();
        var c = NewCase(Today, manager);
        var open = Task(c, AssigneeKinds.Leaver, -1);
        var done = Task(c, AssigneeKinds.Leaver, -1);
        var it = Task(c, AssigneeKinds.Role, 0);
        open.AssigneeUserId.ShouldBe(c.LeaverUserId);
        done.Complete(c.LeaverUserId!.Value, DateTimeOffset.UtcNow, null);

        foreach (var t in new[] { open, done, it }) t.ReassignLeaverToManager(c);

        open.AssigneeKind.ShouldBe(AssigneeKinds.Manager);
        open.AssigneeUserId.ShouldBe(manager);
        done.AssigneeKind.ShouldBe(AssigneeKinds.Leaver);
        it.AssigneeKind.ShouldBe(AssigneeKinds.Role);
    }

    // ---- Малі групи: ті самі випадки, що в Psychology (вони тепер на спільному Platform-хелпері) ----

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
}
