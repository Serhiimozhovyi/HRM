using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class SlaCalculatorTests
{
    private static readonly DateTimeOffset Entered = new(2026, 12, 9, 10, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(2, 11)]
    [InlineData(3, 12)]
    [InlineData(5, 14)]
    public void Due_date_is_entry_plus_sla_days(int days, int expectedDay) =>
        SlaCalculator.DueAt(Entered, days).ShouldBe(new DateTimeOffset(2026, 12, expectedDay, 10, 30, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void No_sla_means_no_due_date(int? days) => SlaCalculator.DueAt(Entered, days).ShouldBeNull();

    [Fact]
    public void Overdue_only_after_the_due_moment()
    {
        var due = Entered.AddDays(2);

        SlaCalculator.IsOverdue(due, due).ShouldBeFalse();
        SlaCalculator.IsOverdue(due, due.AddSeconds(1)).ShouldBeTrue();
        SlaCalculator.IsOverdue(due, Entered).ShouldBeFalse();
        SlaCalculator.IsOverdue(null, Entered.AddYears(1)).ShouldBeFalse();
    }
}

public class JobApplicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly StaffingUnitInfo Unit =
        new(Guid.NewGuid(), Guid.NewGuid(), "Відділ продажів", "Менеджер з продажу", 30000m, 1m, null, null);

    private static readonly PipelineStage Received = new("received", "Резюме отримано", 10, 2, false, "candidate.received", false);
    private static readonly PipelineStage Interview = new("manager_interview", "Співбесіда з керівником", 40, 5, false, "candidate.handed-to-manager", true);
    private static readonly PipelineStage Screening = new("screening", "Скринінг", 20, 3, false, null, false);
    private static readonly PipelineStage Hired = new("hired", "Найм", 80, null, true, null, false);
    private static readonly PipelineStage Rejected = new("rejected", "Відмова", 90, null, true, "candidate.rejected", false);

    private static readonly StageChangeContext Context = new("Менеджер з продажу", "Відділ продажів", Guid.NewGuid(), true);

    private static (JobApplication Application, Vacancy Vacancy) Started()
    {
        var requisition = Requisition.Create(Unit, 2, "{}");
        requisition.Submit(null, Now);
        var vacancy = requisition.Approve(Guid.NewGuid(), Now, null);
        var application = JobApplication.Start(Guid.NewGuid(), vacancy, Guid.NewGuid());
        application.MoveTo(Received, null, Now, null, null, true, null, Context);
        return (application, vacancy);
    }

    [Fact]
    public void Start_places_the_application_on_the_first_stage_with_sla_and_an_event()
    {
        var (application, vacancy) = Started();

        application.StageCode.ShouldBe("received");
        application.Status.ShouldBe(ApplicationStatus.Active);
        application.DepartmentId.ShouldBe(vacancy.DepartmentId);
        application.SlaDueAt.ShouldBe(Now.AddDays(2));
        var evt = application.IntegrationEvents.OfType<ApplicationStageChanged>().Single();
        evt.FromStage.ShouldBeNull();
        evt.ToStage.ShouldBe("received");
        evt.SendLetter.ShouldBeTrue();
        evt.CandidateTemplate.ShouldBe("candidate.received");
    }

    [Fact]
    public void Move_records_history_resets_sla_and_raises_one_event_with_the_manager_flag()
    {
        var (application, _) = Started();
        application.ClearEvents();

        var transition = application.MoveTo(Interview, "received", Now.AddDays(1), Guid.NewGuid(), " Передаємо ", true, null, Context);

        application.StageCode.ShouldBe("manager_interview");
        application.StageEnteredAt.ShouldBe(Now.AddDays(1));
        application.SlaDueAt.ShouldBe(Now.AddDays(6));
        transition.FromStage.ShouldBe("received");
        transition.ToStage.ShouldBe("manager_interview");
        transition.Comment.ShouldBe("Передаємо");
        transition.LetterSent.ShouldBeTrue();
        var evt = application.IntegrationEvents.OfType<ApplicationStageChanged>().Single();
        evt.NotifyManager.ShouldBeTrue();
        evt.ManagerUserId.ShouldBe(Context.ManagerUserId);
        evt.TransitionId.ShouldBe(transition.Id);
    }

    [Fact]
    public void Letter_is_not_marked_sent_when_switched_off_without_template_or_without_email()
    {
        var (application, _) = Started();

        application.MoveTo(Interview, "received", Now, null, null, false, null, Context).LetterSent.ShouldBeFalse();
        application.MoveTo(Screening, "manager_interview", Now, null, null, true, null, Context).LetterSent.ShouldBeFalse();
        application.MoveTo(Interview, "screening", Now, null, null, true, null, Context with { CandidateHasEmail = false }).LetterSent.ShouldBeFalse();
        application.IntegrationEvents.OfType<ApplicationStageChanged>().Last().SendLetter.ShouldBeFalse();
    }

    [Fact]
    public void Terminal_stage_closes_the_application_and_clears_sla()
    {
        var (application, _) = Started();

        application.MoveTo(Hired, "received", Now, null, null, true, null, Context);

        application.Status.ShouldBe(ApplicationStatus.Hired);
        application.SlaDueAt.ShouldBeNull();
        Should.Throw<AppException>(() => application.MoveTo(Screening, "hired", Now, null, null, true, null, Context))
            .Code.ShouldBe("application_not_active");
    }

    [Fact]
    public void Rejection_needs_a_reason_and_stores_it()
    {
        var (application, _) = Started();

        Should.Throw<AppException>(() => application.MoveTo(Rejected, "received", Now, null, null, true, "  ", Context))
            .Code.ShouldBe("reject_reason_required");
        application.MoveTo(Rejected, "received", Now, null, null, true, " Не підходить за досвідом ", Context);

        application.Status.ShouldBe(ApplicationStatus.Rejected);
        application.RejectReason.ShouldBe("Не підходить за досвідом");
    }

    [Fact]
    public void Moving_to_the_same_stage_is_a_conflict()
    {
        var (application, _) = Started();

        var ex = Should.Throw<AppException>(() => application.MoveTo(Received, "received", Now, null, null, true, null, Context));

        ex.Code.ShouldBe("application_same_stage");
        ex.Status.ShouldBe(409);
    }

    [Fact]
    public void Sla_overdue_is_flagged_once_per_stage_and_reset_by_a_move()
    {
        var (application, _) = Started();
        application.ClearEvents();

        application.MarkSlaOverdueNotified(Now.AddDays(3), "Менеджер", "Резюме отримано");
        application.MarkSlaOverdueNotified(Now.AddDays(4), "Менеджер", "Резюме отримано");

        application.IntegrationEvents.OfType<ApplicationSlaOverdue>().Count().ShouldBe(1);
        application.MoveTo(Screening, "received", Now.AddDays(4), null, null, false, null, Context);
        application.SlaNotifiedAt.ShouldBeNull();
        application.MarkSlaOverdueNotified(Now.AddDays(8), "Менеджер", "Скринінг");
        application.IntegrationEvents.OfType<ApplicationSlaOverdue>().Count().ShouldBe(2);
    }

    [Fact]
    public void Vacancy_age_threshold_is_raised_once_per_threshold()
    {
        var (_, vacancy) = Started();

        vacancy.MarkAgeNotified(60);
        vacancy.MarkAgeNotified(60);
        vacancy.MarkAgeNotified(90);

        vacancy.IntegrationEvents.OfType<VacancyAgeThresholdReached>().Select(e => e.Days).ShouldBe([60, 90]);
    }

    [Fact]
    public void Event_names_are_stable()
    {
        Hrm.Platform.Messaging.IntegrationEventRegistry.Register(typeof(ApplicationStageChanged).Assembly);

        Hrm.Platform.Messaging.IntegrationEventRegistry.NameOf(typeof(ApplicationStageChanged)).ShouldBe("recruiting.application-stage-changed");
        Hrm.Platform.Messaging.IntegrationEventRegistry.NameOf(typeof(ApplicationSlaOverdue)).ShouldBe("recruiting.application-sla-overdue");
        Hrm.Platform.Messaging.IntegrationEventRegistry.NameOf(typeof(VacancyAgeThresholdReached)).ShouldBe("recruiting.vacancy-age-threshold");
    }
}

public class StageRulesTests
{
    [Theory]
    [InlineData("received,screening,hr_interview,manager_interview,security_check,psych_check,offer", true)]
    [InlineData("received,custom_a,screening,hr_interview,manager_interview,psych_check,custom_b,security_check,offer", true)]
    [InlineData("screening,received,hr_interview,manager_interview,security_check,psych_check,offer", false)]
    [InlineData("received,hr_interview,screening,manager_interview,security_check,psych_check,offer", false)]
    [InlineData("received,screening,security_check,hr_interview,manager_interview,psych_check,offer", false)]
    [InlineData("received,screening,hr_interview,manager_interview,security_check,psych_check,offer,custom_a", false)]
    public void Order_keeps_the_stages_the_logic_reads(string codes, bool valid) =>
        (StageRules.OrderError(codes.Split(',')) is null).ShouldBe(valid);

    [Fact]
    public void Switched_off_stage_counts_as_the_previous_active_one()
    {
        var off = new PipelineStage("custom_a", "Тест", 20, null, false, null, false);
        off.SwitchOff(0);
        var index = StageRules.FunnelIndex([new("received", "А", 10, null, false, null, false), off, new("offer", "Б", 30, null, false, null, false)]);
        (index["received"], index["custom_a"], index["offer"]).ShouldBe((0, 0, 1));
    }
}
