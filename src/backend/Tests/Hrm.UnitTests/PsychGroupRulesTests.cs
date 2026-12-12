using Hrm.Modules.Psychology.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Групові заняття, PR 1 (TDD «Психологія, зріз 3», «Перевірка», юніт): правила створення й зміни, стани заняття й реєстрації. Доступність,
/// просування й анкета — у PR 3–5.
/// </summary>
public class PsychGroupRulesTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static GroupSession Session(string kind = GroupKinds.Training, int capacity = 8)
    {
        var session = new GroupSession(kind, Guid.NewGuid(), capacity);
        session.SetTimeAndPlace(Now.AddDays(2), Now.AddDays(2).AddHours(2), Formats.Online, null);
        return session;
    }

    private static string Code(Action action) => Should.Throw<AppException>(action).Code;

    [Fact]
    public void Times_must_be_in_the_future_and_last_from_15_minutes_to_8_hours()
    {
        Code(() => GroupRules.EnsureTimes(Now, Now.AddHours(1), Now)).ShouldBe("validation");
        Code(() => GroupRules.EnsureTimes(Now.AddHours(1), Now.AddHours(1).AddMinutes(14), Now)).ShouldBe("validation");
        Code(() => GroupRules.EnsureTimes(Now.AddHours(1), Now.AddHours(9).AddMinutes(1), Now)).ShouldBe("validation");
        GroupRules.EnsureTimes(Now.AddHours(1), Now.AddHours(1).AddMinutes(15), Now);
        GroupRules.EnsureTimes(Now.AddHours(1), Now.AddHours(9), Now);
    }

    [Fact]
    public void Capacity_is_1_to_200_and_a_published_session_cannot_drop_below_taken_seats()
    {
        Code(() => GroupRules.EnsureCapacity(0, GroupSessionStatuses.Draft, 0)).ShouldBe("validation");
        Code(() => GroupRules.EnsureCapacity(GroupRules.MaxCapacity + 1, GroupSessionStatuses.Draft, 0)).ShouldBe("validation");
        GroupRules.EnsureCapacity(GroupRules.MaxCapacity, GroupSessionStatuses.Draft, 0);
        var conflict = Should.Throw<AppException>(() => GroupRules.EnsureCapacity(3, GroupSessionStatuses.Published, 4));
        conflict.Code.ShouldBe("capacity_below_taken");
        conflict.Status.ShouldBe(409);
        GroupRules.EnsureCapacity(4, GroupSessionStatuses.Published, 4);
        // Межа «не нижче зайнятих» — лише для опублікованого заняття (TDD «Правила»): чернетку психолог може свідомо переповнити.
        GroupRules.EnsureCapacity(1, GroupSessionStatuses.Draft, 4);
    }

    [Fact]
    public void An_in_person_session_needs_a_location_and_phone_is_not_a_group_format()
    {
        Code(() => GroupRules.EnsureFormat(Formats.InPerson, " ")).ShouldBe("location_required");
        Code(() => GroupRules.EnsureFormat(Formats.Phone, null)).ShouldBe("validation");
        GroupRules.EnsureFormat(Formats.InPerson, "Вінниця, каб. 12");
        GroupRules.EnsureFormat(Formats.Online, null);
    }

    [Fact]
    public void Bst_has_a_default_title_no_feedback_by_default_and_capacity_one_is_an_individual_session()
    {
        GroupRules.DefaultTitle(GroupKinds.Bst).ShouldBe("Сеанс БСТ");
        GroupRules.DefaultTitle(GroupKinds.Training).ShouldBeNull();
        new GroupSession(GroupKinds.Bst, Guid.NewGuid(), 1).FeedbackEnabled.ShouldBeFalse();
        new GroupSession(GroupKinds.Lecture, Guid.NewGuid(), 1).FeedbackEnabled.ShouldBeTrue();
        GroupRules.Mode(1).ShouldBe("individual");
        GroupRules.Mode(2).ShouldBe("group");
    }

    [Fact]
    public void Kind_is_locked_after_publication_and_only_a_draft_is_published_or_deleted()
    {
        var session = Session();
        session.SetKind(GroupKinds.Webinar);
        session.Kind.ShouldBe(GroupKinds.Webinar);
        session.Publish(Now);
        session.Status.ShouldBe(GroupSessionStatuses.Published);
        session.PublishedAt.ShouldBe(Now);
        Code(() => session.SetKind(GroupKinds.Bst)).ShouldBe("kind_locked");
        session.SetKind(GroupKinds.Webinar);
        Code(() => session.Publish(Now)).ShouldBe("session_not_draft");
        Code(session.EnsureDeletable).ShouldBe("session_not_draft");
    }

    [Fact]
    public void Cancelled_sessions_are_not_editable_and_a_session_is_cancelled_only_before_its_end()
    {
        var session = Session();
        Code(() => session.Cancel(session.EndsAt)).ShouldBe("too_late_to_change");
        session.Cancel(Now);
        session.Status.ShouldBe(GroupSessionStatuses.Cancelled);
        session.IntegrationEvents.OfType<GroupSessionCancelled>().Single().SessionId.ShouldBe(session.Id);
        Code(session.EnsureEditable).ShouldBe("session_cancelled");
        Code(() => session.Cancel(Now)).ShouldBe("session_cancelled");
        Code(() => GroupSession.EnsureEditable(GroupSessionStatuses.Held)).ShouldBe("session_held");
    }

    [Fact]
    public void Edit_rights_belong_to_the_responsible_the_staff_host_and_the_lead()
    {
        var responsible = new Staff(Guid.NewGuid(), StaffKinds.Psychologist, "Відповідальний", null);
        var host = new Staff(Guid.NewGuid(), StaffKinds.Psychologist, "Ведучий", null);
        var other = new Staff(Guid.NewGuid(), StaffKinds.Psychologist, "Колега", null);
        var lead = new Staff(Guid.NewGuid(), StaffKinds.Lead, "Головний", null);
        var session = new GroupSession(GroupKinds.Training, responsible.Id, 8);
        session.SetHost(host.Id, null);
        session.CanEdit(responsible).ShouldBeTrue();
        session.CanEdit(host).ShouldBeTrue();
        session.CanEdit(lead).ShouldBeTrue();
        session.CanEdit(other).ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => session.SetHost(host.Id, "Зовнішній Ведучий"));
    }

    [Fact]
    public void A_staff_registration_raises_registered_and_its_cancellation_reports_the_previous_status()
    {
        var registration = GroupRegistration.ByStaff(Guid.NewGuid(), Guid.NewGuid());
        registration.Source.ShouldBe(GroupRegistrationSources.Staff);
        registration.IntegrationEvents.OfType<GroupRegistered>().Single().RegistrationId.ShouldBe(registration.Id);
        registration.CancelByStaff(Now).ShouldBe(GroupRegistrationStatuses.Registered);
        registration.Status.ShouldBe(GroupRegistrationStatuses.CancelledByStaff);
        registration.IntegrationEvents.OfType<GroupRegistrationCancelled>().Single().By.ShouldBe("staff");
        Code(() => registration.CancelByStaff(Now)).ShouldBe("registration_not_active");
        registration.SessionCancelled(Now);
        registration.Status.ShouldBe(GroupRegistrationStatuses.CancelledByStaff);
    }

    [Fact]
    public void Reschedule_is_a_change_of_time_format_or_place()
    {
        var a = Now.AddDays(1);
        GroupRules.IsReschedule(a, a.AddHours(1), Formats.Online, null, a, a.AddHours(1), Formats.Online, null).ShouldBeFalse();
        GroupRules.IsReschedule(a, a.AddHours(1), Formats.Online, null, a.AddMinutes(30), a.AddHours(1), Formats.Online, null).ShouldBeTrue();
        GroupRules.IsReschedule(a, a.AddHours(1), Formats.InPerson, "каб. 1", a, a.AddHours(1), Formats.InPerson, "каб. 2").ShouldBeTrue();
        GroupRules.IsReschedule(a, a.AddHours(1), Formats.InPerson, "каб. 1", a, a.AddHours(1), Formats.Online, null).ShouldBeTrue();
    }
}
