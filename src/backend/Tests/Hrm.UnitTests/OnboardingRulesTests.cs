using Shouldly;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Domain;

namespace Hrm.UnitTests;

/// <summary>Правила адаптації без БД: вибір шаблону, строки від дати виходу, ліміт продовження, точки, статуси задач.</summary>
public class OnboardingRulesTests
{
    private static readonly Guid Position = Guid.NewGuid();
    private static readonly Guid Root = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();
    private static readonly Guid East = Guid.NewGuid();
    private static readonly Guid[] Chain = [Root, Sales, East];

    private static TemplateKey Default => new(Guid.NewGuid(), null, null, true);

    [Fact]
    public void Most_specific_template_wins_position_and_department_then_position_then_department_then_default()
    {
        var byDefault = Default;
        var byDepartment = new TemplateKey(Guid.NewGuid(), null, Sales, false);
        var byPosition = new TemplateKey(Guid.NewGuid(), Position, null, false);
        var both = new TemplateKey(Guid.NewGuid(), Position, Sales, false);

        TemplateSelector.Select([byDefault], Position, Chain).ShouldBe(byDefault.Id);
        TemplateSelector.Select([byDefault, byDepartment], Position, Chain).ShouldBe(byDepartment.Id);
        TemplateSelector.Select([byDefault, byDepartment, byPosition], Position, Chain).ShouldBe(byPosition.Id);
        TemplateSelector.Select([byDefault, byDepartment, byPosition, both], Position, Chain).ShouldBe(both.Id);
    }

    [Fact]
    public void Department_template_applies_to_the_subtree_and_the_nearest_department_wins()
    {
        var root = new TemplateKey(Guid.NewGuid(), null, Root, false);
        var sales = new TemplateKey(Guid.NewGuid(), null, Sales, false);
        var other = new TemplateKey(Guid.NewGuid(), null, Guid.NewGuid(), false);

        TemplateSelector.Select([Default, root, other], null, Chain).ShouldBe(root.Id);
        TemplateSelector.Select([Default, root, sales, other], null, Chain).ShouldBe(sales.Id);
        TemplateSelector.Select([Default, other], null, Chain).ShouldNotBe(other.Id);
    }

    [Fact]
    public void Position_template_of_another_position_is_ignored_and_without_templates_nothing_is_selected()
    {
        var foreign = new TemplateKey(Guid.NewGuid(), Guid.NewGuid(), null, false);
        var def = Default;
        TemplateSelector.Select([foreign, def], Position, Chain).ShouldBe(def.Id);
        TemplateSelector.Select([], Position, Chain).ShouldBeNull();
        TemplateSelector.Select([foreign, def], null, Chain).ShouldBe(def.Id);
    }

    [Fact]
    public void Deadlines_count_from_the_start_date_and_the_start_day_is_day_one()
    {
        var start = new DateOnly(2027, 1, 11);
        Deadlines.TaskDue(start, -3).ShouldBe(new DateOnly(2027, 1, 8));
        Deadlines.TaskDue(start, 0).ShouldBe(start);
        Deadlines.CheckpointDue(start, 1).ShouldBe(start);
        Deadlines.CheckpointDue(start, 7).ShouldBe(new DateOnly(2027, 1, 17));
        Deadlines.ProbationEnd(start, 90).ShouldBe(new DateOnly(2027, 4, 10));
        // Строк з оферу: календарні місяці, 0 — без випробування, не вказано — типовий, не довше за найбільший дозволений.
        Deadlines.ProbationEnd(start, 3, 90, 180).ShouldBe(new DateOnly(2027, 4, 10));
        Deadlines.ProbationEnd(start, 1, 90, 180).ShouldBe(new DateOnly(2027, 2, 10));
        Deadlines.ProbationEnd(start, 0, 90, 180).ShouldBeNull();
        Deadlines.ProbationEnd(start, null, 30, 180).ShouldBe(new DateOnly(2027, 2, 9));
        Deadlines.ProbationEnd(start, 6, 90, 120).ShouldBe(Deadlines.ProbationEnd(start, 120));
        Deadlines.DayNumber(start, start).ShouldBe(1);
        Deadlines.DayNumber(start, new DateOnly(2027, 4, 10)).ShouldBe(90);
    }

    [Fact]
    public void Extension_must_move_the_end_forward_and_stay_within_the_limit()
    {
        var start = new DateOnly(2027, 1, 11);
        var end = Deadlines.ProbationEnd(start, 90);
        ProbationRules.ValidateExtension(start, end, end, 180).ShouldNotBeNull();
        ProbationRules.ValidateExtension(start, end, end.AddDays(-1), 180).ShouldNotBeNull();
        ProbationRules.ValidateExtension(start, end, end.AddDays(30), 180).ShouldBeNull();
        ProbationRules.ValidateExtension(start, end, Deadlines.ProbationEnd(start, 180), 180).ShouldBeNull();
        ProbationRules.ValidateExtension(start, end, Deadlines.ProbationEnd(start, 181), 180).ShouldNotBeNull();
    }

    [Fact]
    public void Checkpoint_is_done_when_all_forms_are_submitted_and_the_meeting_if_any_was_held()
    {
        CheckpointRules.IsDone(["a", "b"], ["a", "b"], false, false).ShouldBeTrue();
        CheckpointRules.IsDone(["a", "b"], ["a"], false, false).ShouldBeFalse();
        CheckpointRules.IsDone([], [], true, false).ShouldBeFalse();
        CheckpointRules.IsDone([], [], true, true).ShouldBeTrue();
        CheckpointRules.IsDone(["a"], ["a"], true, false).ShouldBeFalse();
    }

    [Fact]
    public void Checkpoint_status_goes_scheduled_due_missed_after_the_grace_and_done_is_final()
    {
        var due = new DateOnly(2027, 2, 10);
        CheckpointRules.StatusFor(CheckpointStatuses.Scheduled, due, due.AddDays(-1), 5).ShouldBe(CheckpointStatuses.Scheduled);
        CheckpointRules.StatusFor(CheckpointStatuses.Scheduled, due, due, 5).ShouldBe(CheckpointStatuses.Due);
        CheckpointRules.StatusFor(CheckpointStatuses.Due, due, due.AddDays(5), 5).ShouldBe(CheckpointStatuses.Due);
        CheckpointRules.StatusFor(CheckpointStatuses.Due, due, due.AddDays(6), 5).ShouldBe(CheckpointStatuses.Missed);
        CheckpointRules.StatusFor(CheckpointStatuses.Done, due, due.AddDays(60), 5).ShouldBe(CheckpointStatuses.Done);
    }

    private static OnboardingCase NewCase(DateOnly? start)
    {
        var c = OnboardingCase.Create(CaseSources.Manual, null, null, null, "Вигаданий Тест", null, Guid.NewGuid(), "Відділ", null, null, "Посада",
            Guid.NewGuid(), Guid.NewGuid(), false);
        c.SetSchedule(start, null, null, null);
        return c;
    }

    private static CaseTask NewTask(OnboardingCase c, int? offset, bool approval, DateOnly today) =>
        CaseTask.Create(c, null, Phases.Preboarding, Categories.Access, "Доступ", null, AssigneeKinds.Role, "it_admin", offset, null, false, approval, 1, null, today);

    [Fact]
    public void Changing_the_probation_end_date_resets_decision_reminders_and_keeping_it_does_not()
    {
        var c = NewCase(new DateOnly(2027, 1, 11));
        c.SetProbationEnd(new DateOnly(2027, 4, 9));
        c.MarkDecisionReminded(14);
        c.MarkDecisionReminded(3);

        c.SetProbationEnd(new DateOnly(2027, 4, 9));
        c.WasDecisionReminded(14).ShouldBeTrue();

        c.SetProbationEnd(new DateOnly(2027, 5, 9));
        c.WasDecisionReminded(14).ShouldBeFalse();
        c.WasDecisionReminded(3).ShouldBeFalse();
    }

    [Fact]
    public void Task_without_start_date_has_no_due_and_gets_it_when_the_date_is_set_or_changed()
    {
        var today = new DateOnly(2027, 1, 4);
        var c = NewCase(null);
        var task = NewTask(c, -3, false, today);
        task.DueDate.ShouldBeNull();

        c.SetSchedule(new DateOnly(2027, 1, 11), null, null, null).ShouldBeTrue();
        task.Recalculate(c);
        task.DueDate.ShouldBe(new DateOnly(2027, 1, 8));

        c.SetSchedule(new DateOnly(2027, 1, 18), null, null, null);
        task.Recalculate(c);
        task.DueDate.ShouldBe(new DateOnly(2027, 1, 15));
    }

    [Fact]
    public void Done_and_manually_dated_tasks_are_not_recalculated()
    {
        var today = new DateOnly(2027, 1, 4);
        var c = NewCase(new DateOnly(2027, 1, 11));
        var done = NewTask(c, -3, false, today);
        done.Complete(Guid.NewGuid(), DateTimeOffset.UtcNow, null);
        var dueBefore = done.DueDate;

        c.SetSchedule(new DateOnly(2027, 1, 25), null, null, null);
        done.Recalculate(c);
        done.DueDate.ShouldBe(dueBefore);
    }

    [Fact]
    public void Task_requiring_approval_cannot_be_completed_before_it_is_approved()
    {
        var c = NewCase(new DateOnly(2027, 1, 11));
        var today = new DateOnly(2027, 1, 4);
        var task = NewTask(c, -1, true, today);
        task.Status.ShouldBe(TaskStatuses.PendingApproval);
        Should.Throw<AppException>(() => task.Complete(Guid.NewGuid(), DateTimeOffset.UtcNow, null));

        task.Approve(Guid.NewGuid(), DateTimeOffset.UtcNow, c);
        task.Status.ShouldBe(TaskStatuses.Open);
        task.Complete(Guid.NewGuid(), DateTimeOffset.UtcNow, "Готово");
        task.Status.ShouldBe(TaskStatuses.Done);
        Should.Throw<AppException>(() => task.Skip(Guid.NewGuid(), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Rejected_approval_cannot_be_approved_again_without_edit_and_closed_task_cannot_be_edited()
    {
        var c = NewCase(new DateOnly(2027, 1, 11));
        var task = NewTask(c, -1, true, new DateOnly(2027, 1, 4));
        task.Reject(Guid.NewGuid(), DateTimeOffset.UtcNow, "Не потрібно");
        task.Status.ShouldBe(TaskStatuses.Rejected);
        Should.Throw<AppException>(() => task.Approve(Guid.NewGuid(), DateTimeOffset.UtcNow, c));
        Should.Throw<AppException>(() => task.Complete(Guid.NewGuid(), DateTimeOffset.UtcNow, null));
    }

    [Fact]
    public void Case_goes_to_probation_only_from_preboarding_with_a_start_date_and_closed_case_rejects_changes()
    {
        var noDate = NewCase(null);
        noDate.StartProbation();
        noDate.Status.ShouldBe(CaseStatuses.Preboarding);

        var c = NewCase(new DateOnly(2027, 1, 11));
        c.StartProbation();
        c.Status.ShouldBe(CaseStatuses.Probation);

        c.ApplyDecision(ProbationDecisions.Passed, null);
        c.Status.ShouldBe(CaseStatuses.Completed);
        Should.Throw<AppException>(() => c.EnsureActive()).Status.ShouldBe(409);
    }

    [Fact]
    public void Extended_decision_moves_the_end_date_and_keeps_the_case_active()
    {
        var c = NewCase(new DateOnly(2027, 1, 11));
        c.StartProbation();
        c.ApplyDecision(ProbationDecisions.Extended, new DateOnly(2027, 6, 1));
        c.Status.ShouldBe(CaseStatuses.Extended);
        c.ProbationEndDate.ShouldBe(new DateOnly(2027, 6, 1));
        c.IsActive.ShouldBeTrue();
    }
}
