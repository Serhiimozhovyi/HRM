using Hrm.Modules.Veterans.Contracts;
using Hrm.Modules.Veterans.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Чисті правила ветеранського напряму без БД (SDR-0001): переходи, підсумок, код картки, кроки нагадувань, версії й передача. Дані вигадані.</summary>
public class VeteransRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly Guid Coordinator = Guid.NewGuid();

    private static VeteranCase NewCase(string stage = VeteranStages.Active) =>
        VeteranCase.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), VeteranCategories.Veteran, stage, Coordinator, Today, Today, VeteranContactChannels.InPerson, null, false, "", VeteranCaseSources.Manual);

    private static SupportRequest NewRequest() => SupportRequest.Create(Guid.NewGuid(), Guid.NewGuid(), "workplace", "v1:x", Today, null);

    [Theory]
    [InlineData("new", "in_progress", true)]
    [InlineData("new", "done", true)]
    [InlineData("in_progress", "waiting", true)]
    [InlineData("waiting", "in_progress", true)]
    [InlineData("waiting", "cancelled", true)]
    [InlineData("in_progress", "new", false)]
    [InlineData("done", "in_progress", false)]
    [InlineData("cancelled", "new", false)]
    [InlineData("new", "new", false)]
    public void Request_status_transitions(string from, string to, bool allowed) => VeteranRules.CanMove(from, to).ShouldBe(allowed);

    [Fact]
    public void Done_needs_an_outcome_and_cancelled_defaults_to_withdrawn()
    {
        Should.Throw<AppException>(() => VeteranRules.OutcomeFor("done", null)).Code.ShouldBe("validation");
        Should.Throw<AppException>(() => VeteranRules.OutcomeFor("done", "wrong"));
        VeteranRules.OutcomeFor("done", "resolved").ShouldBe("resolved");
        VeteranRules.OutcomeFor("cancelled", null).ShouldBe("withdrawn");
        VeteranRules.OutcomeFor("in_progress", "resolved").ShouldBeNull();
    }

    [Theory]
    [InlineData("17", 17L)]
    [InlineData("В-017", 17L)]
    [InlineData("в-17", 17L)]
    [InlineData("B-5", 5L)]
    [InlineData("№ 8", 8L)]
    [InlineData("Іваненко", null)]
    [InlineData("В-", null)]
    [InlineData("", null)]
    [InlineData("12ab", null)]
    public void Search_parses_only_the_case_code(string q, long? expected) => VeteranRules.ParseCode(q).ShouldBe(expected);

    [Fact]
    public void Case_code_is_formatted_with_cyrillic_prefix() => VeteranCaseCode.Format(17).ShouldBe("В-017");

    [Fact]
    public void Reminder_goes_to_the_user_assignee_or_the_coordinator_for_a_text_role()
    {
        var user = Guid.NewGuid();
        VeteranRules.ReminderRecipient(user, Coordinator).ShouldBe(user);
        VeteranRules.ReminderRecipient(null, Coordinator).ShouldBe(Coordinator);
    }

    [Fact]
    public void Action_reminder_is_due_on_the_day_and_overdue_the_next_day_only()
    {
        VeteranRules.ActionReminderKind(Today, Today).ShouldBe("due");
        VeteranRules.ActionReminderKind(Today.AddDays(-1), Today).ShouldBe("overdue");
        VeteranRules.ActionReminderKind(Today.AddDays(-2), Today).ShouldBeNull();
        VeteranRules.ActionReminderKind(Today.AddDays(1), Today).ShouldBeNull();
    }

    [Theory]
    [InlineData(0, 2, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 2, false)]
    [InlineData(-1, 2, false)]
    public void Meeting_reminder_window(int offset, int days, bool due) => VeteranRules.MeetingReminderDue(Today.AddDays(offset), Today, days).ShouldBe(due);

    [Theory]
    [InlineData("a@example.test", true)]
    [InlineData("a@b", false)]
    [InlineData("a b@example.test", false)]
    [InlineData("@example.test", false)]
    [InlineData("a@@example.test", false)]
    public void Email_shape(string value, bool ok) => VeteranRules.LooksLikeEmail(value).ShouldBe(ok);

    [Fact]
    public void Stale_case_version_gives_409_with_current_version()
    {
        var c = NewCase();
        c.EnsureVersion(1);
        c.Bump();
        var e = Should.Throw<AppException>(() => c.EnsureVersion(1));
        e.Code.ShouldBe("veteran_case_version_conflict");
        e.Status.ShouldBe(409);
    }

    [Fact]
    public void Closed_case_cannot_be_edited_until_reopened()
    {
        var c = NewCase();
        c.Close(VeteranCloseReasons.GoalsMet, Today);
        c.IsClosed.ShouldBeTrue();
        c.ClosedOn.ShouldBe(Today);
        Should.Throw<AppException>(() => c.Edit("veteran", "active", "phone", null, false, "", Today)).Code.ShouldBe("veteran_case_closed");
        c.Reopen();
        c.IsClosed.ShouldBeFalse();
        c.Stage.ShouldBe(VeteranStages.Active);
        c.CloseReason.ShouldBeNull();
        Should.Throw<AppException>(() => c.Reopen()).Code.ShouldBe("veteran_case_not_closed");
    }

    [Fact]
    public void Handover_raises_one_event_with_ids_only()
    {
        var c = NewCase();
        var to = Guid.NewGuid();
        c.HandOver(to);
        c.CoordinatorUserId.ShouldBe(to);
        var e = c.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<VeteranCaseHandedOver>();
        e.CaseId.ShouldBe(c.Id);
        e.ToUserId.ShouldBe(to);
        e.FromUserId.ShouldBe(Coordinator);
        e.Version.ShouldBe(2, "передача піднімає версію, і подія несе її для дедуплікації сповіщення");
        c.Version.ShouldBe(2);
    }

    [Fact]
    public void Handover_clears_the_out_of_scope_mark_and_reopen_keeps_the_end_of_employment()
    {
        var c = NewCase();
        c.MarkCoordinatorScope(Today);
        c.CoordinatorOutOfScopeSince.ShouldBe(Today);
        c.HandOver(Guid.NewGuid());
        c.CoordinatorOutOfScopeSince.ShouldBeNull();

        var left = NewCase();
        left.SyncPlacement(null, Today);
        left.Close(VeteranCloseReasons.LeftCompany, Today);
        left.Reopen();
        left.EmploymentEndedOn.ShouldBe(Today, "позначку знімає лише синхронізація з Org з подією employment_resumed");
    }

    [Fact]
    public void Sync_marks_employment_end_without_closing_or_bumping_the_version()
    {
        var c = NewCase();
        c.SyncPlacement(null, Today);
        c.EmploymentEndedOn.ShouldBe(Today);
        c.IsClosed.ShouldBeFalse();
        c.Version.ShouldBe(1);
    }

    [Fact]
    public void Finishing_a_request_clears_the_next_action_and_is_final()
    {
        var r = NewRequest();
        r.SetNextAction("v1:t", null, "v1:l", Today.AddDays(2));
        r.HasNextAction.ShouldBeTrue();
        r.ChangeStatus("in_progress", null, Today).ShouldBeFalse();
        r.ChangeStatus("done", "resolved", Today).ShouldBeTrue();
        r.HasNextAction.ShouldBeFalse();
        r.Outcome.ShouldBe("resolved");
        Should.Throw<AppException>(() => r.ChangeStatus("in_progress", null, Today));
        Should.Throw<AppException>(() => r.SetNextAction("v1:t", null, "v1:l", Today)).Code.ShouldBe("veteran_request_closed");
    }

    [Fact]
    public void Handover_moves_only_the_previous_coordinators_actions()
    {
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var r = NewRequest();
        r.SetNextAction("v1:t", from, "", Today);
        r.ReassignAssignee(from, to).ShouldBeTrue();
        r.NextActionAssigneeUserId.ShouldBe(to);
        r.ReassignAssignee(from, Guid.NewGuid()).ShouldBeFalse();
    }

    [Fact]
    public void Required_and_one_of_validate_input()
    {
        VeteranRules.Required("  x ", 5, "поле").ShouldBe("x");
        Should.Throw<AppException>(() => VeteranRules.Required(" ", 5, "поле"));
        Should.Throw<AppException>(() => VeteranRules.Required("123456", 5, "поле"));
        VeteranRules.OneOf("phone", VeteranContactChannels.All, "канал").ShouldBe("phone");
        Should.Throw<AppException>(() => VeteranRules.OneOf("pigeon", VeteranContactChannels.All, "канал"));
    }
}
