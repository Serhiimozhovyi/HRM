using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Розвиток персоналу, зріз 2, PR 3: стани ІПР, повторне ознайомлення, строки перегляду, попередження про резерв, дії й прогрес. Дані вигадані.</summary>
public class DevelopmentPlanTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly Guid Other = Guid.Parse("00000000-0000-0000-0000-0000000000b2");

    private static Idp Draft() => new(Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), null, "План на рік", Today, Today.AddMonths(12), Owner);

    [Fact]
    public void State_machine_draft_active_closed_and_cancelled()
    {
        var p = Draft();
        p.Status.ShouldBe(IdpStatuses.Draft);
        Should.Throw<AppException>(() => p.Close(Now, Owner)).Code.ShouldBe("idp_status_invalid");
        Should.Throw<AppException>(() => p.Review(Owner, Today.AddMonths(3))).Code.ShouldBe("idp_status_invalid");
        p.Activate(Now, Today.AddMonths(3));
        p.Status.ShouldBe(IdpStatuses.Active);
        p.NextReviewOn.ShouldBe(Today.AddMonths(3));
        p.IntegrationEvents.OfType<DevelopmentPlanActivated>().Count().ShouldBe(1);
        Should.Throw<AppException>(() => p.Activate(Now, Today)).Code.ShouldBe("idp_status_invalid");
        p.Close(Now, Owner);
        p.Status.ShouldBe(IdpStatuses.Closed);
        p.ClosedByUserId.ShouldBe(Owner);
        Should.Throw<AppException>(() => p.Cancel(Now, Owner, IdpCancelReasons.ByUser)).Code.ShouldBe("idp_status_invalid");
        Should.Throw<AppException>(() => p.Update("x", Today, Today)).Code.ShouldBe("idp_status_invalid");

        var d = Draft();
        d.Cancel(Now, null, IdpCancelReasons.EmploymentEnded);
        d.Status.ShouldBe(IdpStatuses.Cancelled);
        d.CancelReason.ShouldBe(IdpCancelReasons.EmploymentEnded);
        IdpStatuses.IsOpen(d.Status).ShouldBeFalse();
    }

    [Fact]
    public void Content_change_resets_acknowledgment_and_notifies_at_most_once_a_day()
    {
        var p = Draft();
        p.ContentChanged(Now, Today);
        p.ContentChangedAt.ShouldBeNull("чернетка — без повторного ознайомлення");
        p.Activate(Now, Today.AddMonths(3));
        p.ChangedSinceAcknowledged.ShouldBeTrue();
        p.Acknowledge(Now);
        p.ChangedSinceAcknowledged.ShouldBeFalse();
        p.ContentChanged(Now.AddHours(1), Today);
        p.AcknowledgedAt.ShouldBeNull();
        p.ChangedSinceAcknowledged.ShouldBeTrue();
        p.Acknowledge(Now.AddHours(2));
        p.ContentChanged(Now.AddHours(3), Today);
        p.AcknowledgedAt.ShouldBeNull();
        p.IntegrationEvents.OfType<DevelopmentPlanUpdated>().Count().ShouldBe(1, "не частіше разу на день");
        p.ContentChanged(Now.AddDays(1), Today.AddDays(1));
        p.IntegrationEvents.OfType<DevelopmentPlanUpdated>().Select(e => e.Day).ShouldBe([Today, Today.AddDays(1)]);
    }

    [Fact]
    public void Fingerprint_changes_with_content_but_not_with_completion()
    {
        var g = Guid.NewGuid();
        var a = Guid.NewGuid();
        IdpContentGoal Goal(string title = "Ціль", DateOnly? due = null, bool dropped = false, string? actionTitle = "Дія", bool actionDropped = false) =>
            new(g, title, due, false, [new IdpContentAction(a, IdpActionKinds.Task, actionTitle, null, null, due, actionDropped)]) { };
        var baseline = IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal()]);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal()]).ShouldBe(baseline);
        IdpRules.Fingerprint("План 2", Today, Today.AddMonths(6), [Goal()]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(7), [Goal()]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal(title: "Інша ціль")]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal(due: Today.AddDays(5))]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal(actionTitle: "Інша дія")]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), [Goal(actionDropped: true)]).ShouldNotBe(baseline);
        IdpRules.Fingerprint("План", Today, Today.AddMonths(6), []).ShouldNotBe(baseline);
    }

    [Fact]
    public void Review_due_dates_and_notice_once_per_review_date()
    {
        IdpRules.NextReview(Today, 3, null).ShouldBe(Today.AddMonths(3));
        IdpRules.NextReview(Today, 3, Today.AddDays(1)).ShouldBe(Today.AddDays(1));
        IdpRules.NextReview(Today, 3, Today).ShouldBeNull();
        IdpRules.NextReview(Today, 3, Today.AddMonths(12).AddDays(1)).ShouldBeNull();
        var next = Today.AddDays(7);
        IdpRules.ReviewNoticeDue(next, Today.AddDays(-1), 7, null).ShouldBeFalse();
        IdpRules.ReviewNoticeDue(next, Today, 7, null).ShouldBeTrue();
        IdpRules.ReviewNoticeDue(next, Today.AddDays(30), 7, null).ShouldBeTrue("прострочений перегляд теж нагадується, якщо ще ні");
        IdpRules.ReviewNoticeDue(next, Today, 7, next).ShouldBeFalse("про цю дату вже нагадали");
        IdpRules.ReviewNoticeDue(next.AddMonths(3), next.AddMonths(3), 7, next).ShouldBeTrue("нова дата — нове нагадування");
        IdpRules.ReviewNoticeDue(null, Today, 7, null).ShouldBeFalse();
        IdpRules.ReviewDue(next, Today, 7).ShouldBeTrue();
        IdpRules.ReviewDue(next.AddDays(1), Today, 7).ShouldBeFalse();

        var p = Draft();
        p.Activate(Now, next);
        p.ReviewNotified(Owner, next);
        p.ReviewNotifiedFor.ShouldBe(next);
        p.IntegrationEvents.OfType<DevelopmentPlanReviewDue>().Single().ShouldBe(new DevelopmentPlanReviewDue(p.Id, Owner, next));
        p.Review(Other, next.AddMonths(3));
        p.OwnerUserId.ShouldBe(Other, "хто провів перегляд, стає власником");
    }

    [Theory]
    [InlineData("Підготовка до кадрового резерву", true)]
    [InlineData("Наступник головного агронома", true)]
    [InlineData("РЕЗЕРВ керівників", true)]
    [InlineData("Робота на ключову посаду", true)]
    [InlineData("Розвиток навичок обліку", false)]
    [InlineData("", false)]
    public void Reserve_words_give_a_non_blocking_warning(string text, bool warns)
    {
        IdpRules.MentionsReserve([text]).ShouldBe(warns);
        IdpRules.Warnings(["Звичайна назва", text, null]).ShouldBe(warns ? ["idp_text_mentions_reserve"] : []);
    }

    [Fact]
    public void Period_is_at_most_24_months_and_not_reversed()
    {
        IdpRules.PeriodValid(Today, Today).ShouldBeTrue();
        IdpRules.PeriodValid(Today, Today.AddMonths(24)).ShouldBeTrue();
        IdpRules.PeriodValid(Today, Today.AddMonths(24).AddDays(1)).ShouldBeFalse();
        IdpRules.PeriodValid(Today, Today.AddDays(-1)).ShouldBeFalse();
        IdpRules.CourseDue(null, Today.AddMonths(6)).ShouldBe(Today.AddMonths(6));
        IdpRules.CourseDue(Today.AddDays(10), Today.AddMonths(6)).ShouldBe(Today.AddDays(10));
    }

    [Fact]
    public void Actions_complete_reopen_and_progress_ignores_dropped()
    {
        var idp = Guid.NewGuid();
        var goal = Guid.NewGuid();
        var task = new IdpAction(Guid.NewGuid(), idp, goal, 0, IdpActionKinds.Task, "", null, null, null);
        var course = new IdpAction(Guid.NewGuid(), idp, goal, 1, IdpActionKinds.Course, "", Guid.NewGuid(), null, null);
        Should.Throw<AppException>(() => course.CompleteByUser(Owner, Today)).Code.ShouldBe("idp_action_not_completable");
        Should.Throw<AppException>(() => task.Reopen()).Code.ShouldBe("idp_action_not_reopenable");
        task.CompleteByUser(Owner, Today);
        task.DoneBy.ShouldBe(IdpDoneBy.User);
        Should.Throw<AppException>(() => task.CompleteByUser(Owner, Today)).Code.ShouldBe("idp_action_not_completable");
        course.CompleteByLearning(Today);
        Should.Throw<AppException>(() => course.Reopen()).Code.ShouldBe("idp_action_not_reopenable", "дію, закриту навчанням, не повертають");
        IdpRules.Progress([task.Status, course.Status, IdpItemStatuses.Dropped]).ShouldBe((2, 2));
        IdpRules.GoalStatus(IdpItemStatuses.Open, [task.Status, course.Status]).ShouldBe(IdpItemStatuses.Done);
        task.Reopen();
        task.Status.ShouldBe(IdpItemStatuses.Open);
        task.DoneByUserId.ShouldBeNull();
        IdpRules.GoalStatus(IdpItemStatuses.Done, [task.Status, course.Status]).ShouldBe(IdpItemStatuses.Open);
        IdpRules.GoalStatus(IdpItemStatuses.Open, [IdpItemStatuses.Dropped]).ShouldBe(IdpItemStatuses.Open);
        IdpRules.GoalStatus(IdpItemStatuses.Dropped, [IdpItemStatuses.Done]).ShouldBe(IdpItemStatuses.Dropped);
    }

    [Fact]
    public void Action_due_lies_within_the_period_and_a_new_one_is_not_in_the_past()
    {
        var from = Today.AddDays(-30);
        var to = Today.AddMonths(3);
        IdpRules.ActionDueValid(null, from, to, Today, isNew: true).ShouldBeTrue();
        IdpRules.ActionDueValid(Today, from, to, Today, isNew: true).ShouldBeTrue();
        IdpRules.ActionDueValid(to, from, to, Today, isNew: true).ShouldBeTrue();
        IdpRules.ActionDueValid(to.AddDays(1), from, to, Today, isNew: true).ShouldBeFalse();
        IdpRules.ActionDueValid(Today.AddDays(-1), from, to, Today, isNew: true).ShouldBeFalse("нова дія — не в минулому");
        IdpRules.ActionDueValid(Today.AddDays(-1), from, to, Today, isNew: false).ShouldBeTrue("наявна дія — лише в межах періоду");
        IdpRules.ActionDueValid(from.AddDays(-1), from, to, Today, isNew: false).ShouldBeFalse();
    }

    [Fact]
    public void Learning_action_is_blocked_when_its_assignment_or_enrolment_is_cancelled_or_the_course_or_program_is_archived()
    {
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Course, AssignmentStatuses.Cancelled, null, CourseStatuses.Active, null).ShouldBeTrue();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Course, AssignmentStatuses.Assigned, null, CourseStatuses.Active, null).ShouldBeFalse();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Course, AssignmentStatuses.Assigned, null, CourseStatuses.Archived, null).ShouldBeTrue();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Course, AssignmentStatuses.Completed, null, CourseStatuses.Archived, null).ShouldBeFalse();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Program, null, EnrolmentStatuses.Cancelled, null, ProgramStatuses.Active).ShouldBeTrue();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Program, null, EnrolmentStatuses.Active, null, ProgramStatuses.Archived).ShouldBeTrue();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Program, null, EnrolmentStatuses.Active, null, ProgramStatuses.Active).ShouldBeFalse();
        IdpRules.Blocked(IdpItemStatuses.Done, IdpActionKinds.Course, AssignmentStatuses.Cancelled, null, CourseStatuses.Archived, null).ShouldBeFalse("виконана дія не блокується");
        IdpRules.Blocked(IdpItemStatuses.Dropped, IdpActionKinds.Course, AssignmentStatuses.Cancelled, null, null, null).ShouldBeFalse();
        IdpRules.Blocked(IdpItemStatuses.Open, IdpActionKinds.Task, null, null, null, null).ShouldBeFalse();
    }
}
