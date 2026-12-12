using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Кадрові події (TDD hr-events-orders, PR 1): каталог кроків, переходи, терміни, перевірки, валідатор номера. Вигадані дані.</summary>
public class HrEventTests
{
    // 2027-03-01 — понеділок.
    private static readonly DateOnly Monday = new(2027, 3, 1);
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.CreateVersion7();

    private static HrEvent Open(string kind, DateOnly effective, IReadOnlyList<string>? steps = null) =>
        HrEvent.Open(kind, HrEventOrigins.Manual, null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, null, effective, null,
            steps ?? HrEventConfig.Default.StepsFor(kind), [], false, User, Now, Monday, HrEventTerms.Default);

    [Fact]
    public void Catalog_gives_steps_by_kind_and_settings()
    {
        HrEventConfig.Default.StepsFor(HrEventKinds.Hire).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC, HrEventSteps.DocNet, HrEventSteps.Confirm]);
        HrEventConfig.Default.StepsFor(HrEventKinds.Transfer).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC, HrEventSteps.DocNet, HrEventSteps.Confirm]);
        HrEventConfig.Default.StepsFor(HrEventKinds.Dismissal).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC, HrEventSteps.DocNet, HrEventSteps.Confirm]);
        HrEventConfig.Default.StepsFor(HrEventKinds.SalaryChange).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC, HrEventSteps.DocNet]);
        HrEventCatalog.StepsFor(HrEventKinds.Dismissal, [HrEventKinds.Hire], [HrEventKinds.SalaryChange]).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC]);
        HrEventCatalog.StepsFor(HrEventKinds.SalaryChange, [], [HrEventKinds.SalaryChange]).ShouldBe([HrEventSteps.Prepare, HrEventSteps.OneC, HrEventSteps.Confirm]);
    }

    [Fact]
    public void Settings_fall_back_to_code_values_when_missing_or_broken()
    {
        HrEventSettings.ParseDays("{oops", HrEventTerms.DefaultSla).ShouldBe(HrEventTerms.DefaultSla);
        HrEventSettings.ParseDays(null, HrEventTerms.DefaultSla).ShouldBe(HrEventTerms.DefaultSla);
        var partial = HrEventSettings.ParseDays("""{"onec":7,"docnet":-1,"unknown":3,"prepare":"x"}""", HrEventTerms.DefaultSla);
        partial[HrEventSteps.OneC].ShouldBe(7);
        partial[HrEventSteps.DocNet].ShouldBe(3);
        partial[HrEventSteps.Prepare].ShouldBe(2);
        partial.ContainsKey("unknown").ShouldBeFalse();
        HrEventSettings.ParseKinds("""["hire","nonsense"]""", HrEventCatalog.DefaultConfirmKinds).ShouldBe([HrEventKinds.Hire]);
        HrEventSettings.ParseKinds("not json", HrEventCatalog.DefaultConfirmKinds).ShouldBe(HrEventCatalog.DefaultConfirmKinds);
        HrEventSettings.Defaults()[HrEventSettings.SlaDays].ShouldBe(HrEventSettings.DefaultSlaDays);
    }

    [Fact]
    public void Working_days_skip_weekends()
    {
        WorkingDays.Add(Monday, 4).ShouldBe(new DateOnly(2027, 3, 5));
        WorkingDays.Add(Monday, 5).ShouldBe(new DateOnly(2027, 3, 8));
        WorkingDays.Add(Monday, -1).ShouldBe(new DateOnly(2027, 2, 26));
        WorkingDays.Add(new DateOnly(2027, 3, 6), 1).ShouldBe(new DateOnly(2027, 3, 8));
        WorkingDays.Add(Monday, 0).ShouldBe(Monday);
    }

    [Fact]
    public void Due_date_is_min_of_sla_and_lead_with_activation_as_floor()
    {
        var t = HrEventTerms.Default;
        // Дата далеко: A + N (prepare: 2 робочі дні).
        t.DueOn(HrEventSteps.Prepare, Monday, Monday.AddDays(60)).ShouldBe(new DateOnly(2027, 3, 3));
        // Дата близько: дата − M (onec: 3 робочі дні до п'ятниці 2027-03-05 = 2027-03-02) раніше за A + N (2027-03-04) — береться менше.
        t.DueOn(HrEventSteps.OneC, Monday, new DateOnly(2027, 3, 5)).ShouldBe(new DateOnly(2027, 3, 2));
        // Дата в минулому: нижня межа — день активації.
        t.DueOn(HrEventSteps.Prepare, Monday, Monday.AddDays(-30)).ShouldBe(Monday);
        // confirm: без M, відлік від дати події, якщо вона пізніша за активацію.
        t.DueOn(HrEventSteps.Confirm, Monday, new DateOnly(2027, 3, 8)).ShouldBe(WorkingDays.Add(new DateOnly(2027, 3, 8), 14));
        t.DueOn(HrEventSteps.Confirm, Monday, Monday.AddDays(-10)).ShouldBe(WorkingDays.Add(Monday, 14));
        // Власні значення Settings.
        new HrEventTerms(new Dictionary<string, int> { [HrEventSteps.Prepare] = 1 }, new Dictionary<string, int>())
            .DueOn(HrEventSteps.Prepare, Monday, Monday.AddDays(60)).ShouldBe(Monday.AddDays(1));
    }

    [Fact]
    public void Steps_run_in_order_and_status_follows_onec_and_confirm()
    {
        var e = Open(HrEventKinds.Transfer, Monday.AddDays(30));
        e.Status.ShouldBe(HrEventStatuses.Open);
        e.CurrentStep.ShouldBe(HrEventSteps.Prepare);
        e.Steps.Count(s => s.Status == HrEventStepStatuses.Active).ShouldBe(1);
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "1-к", Monday, ""))
            .Code.ShouldBe("invalid_step");

        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.Status.ShouldBe(HrEventStatuses.Open);
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, ""))
            .Code.ShouldBe("reference_required");
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", null, ""))
            .Code.ShouldBe("reference_required");
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "Іваненко Петро", Monday, ""))
            .Code.ShouldBe("validation");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        e.Status.ShouldBe(HrEventStatuses.InProgress);

        Should.Throw<AppException>(() => e.SkipStep(HrEventSteps.DocNet, User, Now, Monday, HrEventTerms.Default, "")).Code.ShouldBe("reason_required");
        e.SkipStep(HrEventSteps.DocNet, User, Now, Monday, HrEventTerms.Default, "v1:cipher");
        e.Status.ShouldBe(HrEventStatuses.AwaitingConfirmation);
        e.CurrentStep.ShouldBe(HrEventSteps.Confirm);

        e.ReopenStep(HrEventSteps.DocNet, User, Now, Monday, HrEventTerms.Default);
        e.CurrentStep.ShouldBe(HrEventSteps.DocNet);
        e.Steps.Single(s => s.Code == HrEventSteps.Confirm).Status.ShouldBe(HrEventStepStatuses.Pending);
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.Prepare, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("invalid_step");

        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "№ 12/в", null, "");
        e.CompleteStep(HrEventSteps.Confirm, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.Status.ShouldBe(HrEventStatuses.Done);
        e.DoneAt.ShouldBe(Now);
        e.CurrentStep.ShouldBeNull();
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.Confirm, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("hr_event_closed");
        e.Steps.Where(s => s.Status == HrEventStepStatuses.Done).ShouldAllBe(s => s.DoneOrigin != null && s.DoneAt != null);
    }

    [Fact]
    public void Only_docnet_can_be_skipped_and_salary_change_is_done_after_docnet()
    {
        var e = Open(HrEventKinds.SalaryChange, Monday.AddDays(10));
        Should.Throw<AppException>(() => e.SkipStep(HrEventSteps.Prepare, User, Now, Monday, HrEventTerms.Default, "x")).Code.ShouldBe("invalid_step");
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "К-0042.1", Monday, "");
        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "DN-7", null, "");
        e.Status.ShouldBe(HrEventStatuses.Done);
        e.Steps.Any(s => s.Code == HrEventSteps.Confirm).ShouldBeFalse();
    }

    [Fact]
    public void Onec_closed_by_source_may_have_no_reference_and_cannot_be_reopened()
    {
        var e = Open(HrEventKinds.Dismissal, Monday.AddDays(10));
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Source, null, Now, Monday, HrEventTerms.Default, null, Monday, "");
        var onec = e.Steps.Single(s => s.Code == HrEventSteps.OneC);
        onec.Reference.ShouldBeNull();
        onec.DoneOrigin.ShouldBe(HrEventDoneOrigins.Source);
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("step_closed_by_source");
    }

    [Fact]
    public void Cancel_needs_manual_origin_and_reason_and_closes_the_event()
    {
        var e = Open(HrEventKinds.Hire, Monday.AddDays(10));
        Should.Throw<AppException>(() => e.Cancel(User, Now, "")).Code.ShouldBe("reason_required");
        e.Cancel(User, Now, "v1:cipher");
        e.Status.ShouldBe(HrEventStatuses.Cancelled);
        // Поточний крок більше не виконується: ні активного кроку, ні терміну, ні прострочення.
        e.CurrentStep.ShouldBeNull();
        e.Active.ShouldBeNull();
        e.Steps.ShouldAllBe(x => !x.IsCurrent && x.DueOn == null);
        e.Steps.Single(x => x.Code == HrEventSteps.Prepare).IsOverdue(Monday.AddDays(365)).ShouldBeFalse();
        Should.Throw<AppException>(() => e.Claim(User, Now)).Code.ShouldBe("hr_event_closed");
        var fromRequest = HrEvent.Open(HrEventKinds.Transfer, HrEventOrigins.Request, "hradmin.hr_request:1", Guid.CreateVersion7(), Guid.CreateVersion7(), null,
            Guid.CreateVersion7(), null, null, null, Monday, null, HrEventConfig.Default.StepsFor(HrEventKinds.Transfer), [], false, null, Now, Monday, HrEventTerms.Default);
        Should.Throw<AppException>(() => fromRequest.Cancel(User, Now, "v1:x")).Code.ShouldBe("not_manual_origin");
    }

    [Fact]
    public void Reopen_clears_reference_date_and_note_and_complete_replaces_note()
    {
        var e = Open(HrEventKinds.Transfer, Monday.AddDays(30));
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "v1:note-1");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "v1:note-2");
        var onec = e.Steps.Single(s => s.Code == HrEventSteps.OneC);
        e.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default);
        onec.Reference.ShouldBeNull();
        onec.ReferenceDate.ShouldBeNull();
        onec.Note.ShouldBe("");
        onec.DoneOrigin.ShouldBeNull();
        // Повторне закриття без примітки не лишає старої.
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "16-ос", Monday, "");
        onec.Note.ShouldBe("");
        onec.Reference.ShouldBe("16-ос");
    }

    [Fact]
    public void Reopening_the_step_before_confirm_clears_mismatch()
    {
        var e = Open(HrEventKinds.Dismissal, Monday.AddDays(10));
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "DN-1", null, "");
        e.CurrentStep.ShouldBe(HrEventSteps.Confirm);
        e.FlagMismatch(HrEventMismatchCodes.NotFoundAfterDays, Now).ShouldBeTrue();
        e.ReopenStep(HrEventSteps.DocNet, User, Now, Monday, HrEventTerms.Default);
        e.MismatchCode.ShouldBeNull();
        e.Steps.Single(s => s.Code == HrEventSteps.Confirm).Status.ShouldBe(HrEventStepStatuses.Pending);
    }

    [Fact]
    public void Claim_by_current_handler_changes_nothing()
    {
        var e = Open(HrEventKinds.Dismissal, Monday.AddDays(10));
        e.Claim(User, Now).ShouldBeTrue();
        var log = e.Log.Count;
        e.Claim(User, Now).ShouldBeFalse();
        e.Log.Count.ShouldBe(log);
        e.Claim(Guid.CreateVersion7(), Now).ShouldBeTrue();
        e.Log.Count.ShouldBe(log + 1);
    }

    [Fact]
    public void Order_date_must_be_within_a_year_of_event_and_today()
    {
        var effective = Monday.AddDays(10);
        var e = Open(HrEventKinds.SalaryChange, effective);
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос",
            Monday.AddYears(1).AddDays(1), "")).Code.ShouldBe("validation");
        Should.Throw<AppException>(() => e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос",
            effective.AddYears(-1).AddDays(-1), "")).Code.ShouldBe("validation");
        HrEventReference.DateIsPlausible(effective.AddYears(-1), effective, Monday).ShouldBeTrue();
        HrEventReference.DateIsPlausible(Monday.AddYears(1), effective, Monday).ShouldBeTrue();
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday.AddDays(-20), "");
        e.CurrentStep.ShouldBe(HrEventSteps.DocNet);
    }

    [Fact]
    public void Overdue_confirm_flags_mismatch_once_and_raises_events_without_names()
    {
        var e = Open(HrEventKinds.Hire, Monday);
        e.IntegrationEvents.OfType<HrEventOpened>().Single().Kind.ShouldBe(HrEventKinds.Hire);
        e.FlagMismatch(HrEventMismatchCodes.NotFoundAfterDays, Now).ShouldBeTrue();
        e.FlagMismatch(HrEventMismatchCodes.NotFoundAfterDays, Now).ShouldBeFalse();
        var step = e.Active!;
        step.IsOverdue(Monday.AddDays(30)).ShouldBeTrue();
        step.IsOverdue(Monday).ShouldBeFalse();
        e.RaiseOverdue(step);
        var overdue = e.IntegrationEvents.OfType<HrEventStepOverdue>().Single();
        overdue.Step.ShouldBe(HrEventSteps.Prepare);
        overdue.ActivatedAt.ShouldBe(step.ActivatedAt);
    }

    [Fact]
    public void Checks_flag_staffing_person_employment_and_backdating()
    {
        HrEventCheckFacts F(string kind, bool person = true, Guid? unit = null, bool occupied = false, Guid? position = null, bool inDept = true, DateOnly? end = null,
            DateOnly? effective = null) => new(kind, person, unit, occupied, position, inDept, end, effective ?? Monday, Monday, 30);

        HrEventChecks.Evaluate(F(HrEventKinds.Transfer)).ShouldBe([HrEventCheckCodes.StaffingUnitMissing]);
        HrEventChecks.Evaluate(F(HrEventKinds.Hire, person: false, unit: Guid.NewGuid(), occupied: true))
            .ShouldBe([HrEventCheckCodes.StaffingUnitOccupied, HrEventCheckCodes.PersonNotRegistered]);
        HrEventChecks.Evaluate(F(HrEventKinds.Transfer, unit: Guid.NewGuid(), position: Guid.NewGuid(), inDept: false)).ShouldBe([HrEventCheckCodes.PositionNotInDepartment]);
        HrEventChecks.Evaluate(F(HrEventKinds.SalaryChange, end: Monday.AddDays(-5), effective: Monday)).ShouldBe([HrEventCheckCodes.EmploymentEnded]);
        HrEventChecks.Evaluate(F(HrEventKinds.Dismissal, end: Monday.AddDays(-5), effective: Monday.AddDays(-5))).ShouldBeEmpty();
        HrEventChecks.Evaluate(F(HrEventKinds.Dismissal, effective: Monday.AddDays(-31))).ShouldBe([HrEventCheckCodes.EffectiveDatePast]);
        HrEventChecks.Evaluate(F(HrEventKinds.Dismissal, effective: Monday.AddDays(-30))).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("15-ос", true)]
    [InlineData("№ 12/в", true)]
    [InlineData("К-0042.1", true)]
    [InlineData("Ґ-1 Її Єє", true)]
    [InlineData("Іваненко Петро", false)]
    [InlineData("12<script>", false)]
    [InlineData("", false)]
    [InlineData("12;drop", false)]
    public void Reference_validator_accepts_real_numbers_and_rejects_names_and_markup(string value, bool valid) =>
        HrEventReference.IsValid(value).ShouldBe(valid);

    [Fact]
    public void Reference_validator_limits_length_to_64()
    {
        HrEventReference.IsValid("1" + new string('а', 63)).ShouldBeTrue();
        HrEventReference.IsValid("1" + new string('а', 64)).ShouldBeFalse();
    }

    [Fact]
    public void Request_cancellation_cancels_the_event_before_onec_and_is_refused_after()
    {
        var e = Open(HrEventKinds.Transfer, Monday.AddDays(30));
        e.CancelByRequest(User, Now).ShouldBeTrue();
        e.Status.ShouldBe(HrEventStatuses.Cancelled);
        e.CurrentStep.ShouldBeNull();
        e.Steps.ShouldAllBe(x => x.Status == HrEventStepStatuses.Pending && x.DueOn == null);
        e.CancelByRequest(User, Now).ShouldBeFalse();

        var registered = Open(HrEventKinds.SalaryChange, Monday.AddDays(30));
        registered.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        registered.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        registered.OrderRegistered.ShouldBeTrue();
        Should.Throw<AppException>(() => registered.CancelByRequest(User, Now)).Code.ShouldBe("hr_event_registered");
        registered.Status.ShouldBe(HrEventStatuses.InProgress);
    }

    [Fact]
    public void Request_source_ref_is_stable()
    {
        var id = Guid.CreateVersion7();
        HrEvent.RequestSourceRef(id).ShouldBe($"hradmin.hr_request:{id}");
    }
}
