using System.Text.Json;
using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Правила запитів керівника до HR без БД: статуси, форми, строки за Києвом, ідемпотентність результату.</summary>
public class HrRequestRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly FormContext Ctx = new(Today, 30);
    private static readonly Guid Dept = Guid.NewGuid();

    [Fact]
    public void Status_machine_allows_only_the_recorded_transitions()
    {
        var allowed = new HashSet<(string, string)>
        {
            ("draft", "submitted"), ("submitted", "in_approval"), ("submitted", "approved"), ("submitted", "rejected"), ("submitted", "cancelled"),
            ("in_approval", "approved"), ("in_approval", "rejected"), ("in_approval", "cancelled"), ("approved", "done"), ("approved", "cancelled")
        };
        foreach (var from in RequestStatusRules.All)
            foreach (var to in RequestStatusRules.All)
                RequestStatusRules.CanMove(from, to).ShouldBe(allowed.Contains((from, to)), $"{from} -> {to}");
    }

    [Fact]
    public void Closed_statuses_are_terminal()
    {
        foreach (var closed in HrRequestStatuses.Closed)
            RequestStatusRules.All.ShouldAllBe(to => !RequestStatusRules.CanMove(closed, to));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(10_000_001, false)]
    [InlineData(10_000_000, true)]
    [InlineData(25000.5, true)]
    [InlineData(25000.555, false)]
    public void Money_must_be_positive_capped_and_have_two_decimals(double amount, bool valid)
    {
        var issues = new List<FormIssue>();
        RequestForms.Money(issues, "amount", (decimal)amount);
        issues.Count.ShouldBe(valid ? 0 : 1);
    }

    [Fact]
    public void Salary_change_requires_amount_and_date_in_the_backdate_window()
    {
        RequestForms.Validate(new SalaryChangeForm(30000m, Today, "Обґрунтування"), Ctx).ShouldBeEmpty();
        RequestForms.Validate(new SalaryChangeForm(null, Today, "x"), Ctx).Select(i => i.Field).ShouldContain("newSalary");
        RequestForms.Validate(new SalaryChangeForm(30000m, Today.AddDays(-31), "x"), Ctx).Select(i => i.Field).ShouldContain("effectiveDate");
        RequestForms.Validate(new SalaryChangeForm(30000m, Today.AddDays(-30), "x"), Ctx).ShouldBeEmpty();
        RequestForms.Validate(new SalaryChangeForm(30000m, Today, " "), Ctx).Select(i => i.Field).ShouldContain("justification");
    }

    [Fact]
    public void Allowance_needs_exactly_one_of_amount_or_percent_and_percent_in_range()
    {
        AllowanceForm Form(decimal? amount, decimal? percent) => new("combination", amount, percent, Today, Today.AddDays(30), "Обґрунтування");
        RequestForms.Validate(Form(1000m, null), Ctx).ShouldBeEmpty();
        RequestForms.Validate(Form(null, 15m), Ctx).ShouldBeEmpty();
        RequestForms.Validate(Form(null, null), Ctx).ShouldNotBeEmpty();
        RequestForms.Validate(Form(1000m, 15m), Ctx).ShouldNotBeEmpty();
        RequestForms.Validate(Form(null, 0m), Ctx).Select(i => i.Field).ShouldContain("percent");
        RequestForms.Validate(Form(null, 100.01m), Ctx).Select(i => i.Field).ShouldContain("percent");
        RequestForms.Validate(Form(null, 100m), Ctx).ShouldBeEmpty();
    }

    [Fact]
    public void Period_end_before_start_is_rejected()
    {
        RequestForms.Validate(new AllowanceForm("acting", 500m, null, Today, Today.AddDays(-1), "x"), Ctx).Select(i => i.Field).ShouldContain("periodTo");
        RequestForms.Validate(new MentorForm(Guid.NewGuid(), Today, Today.AddDays(-1), "x"), Ctx).Select(i => i.Field).ShouldContain("periodTo");
        RequestForms.Validate(new TrainingForm("Курс", null, "online", Today, Today.AddDays(-1), null, "x"), Ctx).Select(i => i.Field).ShouldContain("dateTo");
    }

    [Fact]
    public void Dismissal_last_day_cannot_be_in_the_past_and_initiative_is_required()
    {
        RequestForms.Validate(new DismissalForm(Today, "employee", null), Ctx).ShouldBeEmpty();
        RequestForms.Validate(new DismissalForm(Today.AddDays(-1), "employee", null), Ctx).Select(i => i.Field).ShouldContain("lastDay");
        RequestForms.Validate(new DismissalForm(Today, "unknown", null), Ctx).Select(i => i.Field).ShouldContain("initiative");
    }

    [Fact]
    public void Hr_question_requires_topic_and_text()
    {
        RequestForms.Validate(new HrQuestionForm("documents", "Питання"), Ctx).ShouldBeEmpty();
        RequestForms.Validate(new HrQuestionForm("psychology", "Питання"), Ctx).Select(i => i.Field).ShouldContain("topic");
        RequestForms.Validate(new HrQuestionForm("other", null), Ctx).Select(i => i.Field).ShouldContain("text");
    }

    [Fact]
    public void Transfer_needs_target_department_and_position_and_temporary_end_after_start()
    {
        var ok = new TransferForm(Dept, Guid.NewGuid(), null, Today, 40000m, Today.AddDays(60), "x");
        RequestForms.Validate(ok, Ctx).ShouldBeEmpty();
        RequestForms.Validate(ok with { TargetDepartmentId = null }, Ctx).Select(i => i.Field).ShouldContain("targetDepartmentId");
        RequestForms.Validate(ok with { TargetPositionId = null }, Ctx).Select(i => i.Field).ShouldContain("targetPositionText");
        RequestForms.Validate(ok with { TemporaryUntil = Today.AddDays(-1) }, Ctx).Select(i => i.Field).ShouldContain("temporaryUntil");
    }

    [Fact]
    public void Form_round_trips_through_canonical_json_and_drops_unknown_fields()
    {
        var form = new SalaryChangeForm(30000m, Today, "Обґрунтування");
        var parsed = RequestForms.Parse(HrRequestTypes.SalaryChange, RequestForms.Canonical(form));
        parsed.ShouldBe(form);
        using var doc = JsonDocument.Parse("""{"newSalary": 100, "effectiveDate": "2026-12-10", "justification": "x", "injected": "y"}""");
        var cleaned = (SalaryChangeForm)RequestForms.Parse(HrRequestTypes.SalaryChange, doc.RootElement)!;
        RequestForms.Canonical(cleaned).ShouldNotContain("injected");
        RequestForms.Parse(HrRequestTypes.SalaryChange, JsonDocument.Parse("[1]").RootElement).ShouldBeNull();
    }

    [Fact]
    public void Effective_date_column_comes_from_the_form()
    {
        RequestForms.EffectiveDate(new DismissalForm(Today, "employee", null)).ShouldBe(Today);
        RequestForms.EffectiveDate(new AllowanceForm("acting", 1m, null, Today.AddDays(3), null, "x")).ShouldBe(Today.AddDays(3));
        RequestForms.EffectiveDate(new HrQuestionForm("other", "x")).ShouldBeNull();
    }

    [Fact]
    public void Due_date_is_counted_in_kyiv_calendar_days_across_midnight()
    {
        // 23:30 UTC 10 грудня = 01:30 11 грудня за Києвом (UTC+2 взимку).
        var submitted = new DateTimeOffset(2026, 12, 10, 23, 30, 0, TimeSpan.Zero);
        Kyiv.DateOf(submitted).ShouldBe(new DateOnly(2026, 12, 11));
        Kyiv.DueOn(submitted, 5).ShouldBe(new DateOnly(2026, 12, 16));
        Kyiv.StartOf(new DateOnly(2026, 12, 11)).ShouldBe(new DateTimeOffset(2026, 12, 10, 22, 0, 0, TimeSpan.Zero));
        // Літній час: UTC+3.
        Kyiv.StartOf(new DateOnly(2026, 7, 1)).ShouldBe(new DateTimeOffset(2026, 6, 30, 21, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Request_number_is_formatted_with_six_digits()
    {
        HrRequestNumber.Format(123).ShouldBe("HR-000123");
        HrRequestNumber.Format(1234567).ShouldBe("HR-1234567");
    }

    private static HrRequest Submitted(string typeCode = HrRequestTypes.SalaryChange)
    {
        var type = typeof(RequestType);
        var t = (RequestType)Activator.CreateInstance(type, nonPublic: true)!;
        type.GetProperty(nameof(RequestType.Code))!.SetValue(t, typeCode);
        var r = HrRequest.NewDraft(t, Guid.NewGuid(), Dept, "Відділ");
        r.Submit(DateTimeOffset.UtcNow, Today.AddDays(5), null);
        return r;
    }

    [Fact]
    public void Outcome_is_applied_once_and_a_late_duplicate_changes_nothing()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        r.Status.ShouldBe(HrRequestStatuses.InApproval);
        var now = DateTimeOffset.UtcNow;
        r.ApplyOutcome(HrRequestOutcomes.Approved, Guid.NewGuid(), now, "", false, "", null).ShouldBeTrue();
        r.Status.ShouldBe(HrRequestStatuses.Approved);
        r.ApplyOutcome(HrRequestOutcomes.Rejected, Guid.NewGuid(), now, "", false, "", null).ShouldBeFalse();
        r.Status.ShouldBe(HrRequestStatuses.Approved);
        r.Outcome.ShouldBe(HrRequestOutcomes.Approved);
    }

    [Fact]
    public void Approved_request_handed_to_hr_event_is_completed_only_by_the_event_once()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        var now = DateTimeOffset.UtcNow;
        r.ApplyOutcome(HrRequestOutcomes.Approved, Guid.NewGuid(), now, "", false, "", null, toHrEvent: true).ShouldBeTrue();
        r.Status.ShouldBe(HrRequestStatuses.Approved);
        r.Handover.ShouldBe(RequestHandovers.HrEvent);
        // Передача в розвиток і повернення кадровику подію не стосуються.
        r.CompleteByDevelopment(now, Guid.NewGuid()).ShouldBeFalse();
        r.ReturnHandover().ShouldBeFalse();
        r.HandOverToHrEvent(now).ShouldBeFalse();

        r.CompleteByHrEvent(now).ShouldBeTrue();
        r.Status.ShouldBe(HrRequestStatuses.Done);
        r.DoneBy.ShouldBeNull();
        r.DoneNote.ShouldBe("");
        r.CompleteByHrEvent(now).ShouldBeFalse();
        r.IntegrationEvents.OfType<HrRequestDone>().Count().ShouldBe(1);
    }

    [Fact]
    public void Complete_by_hr_event_is_noop_for_a_request_without_handover_or_cancelled()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        r.ApplyOutcome(HrRequestOutcomes.Approved, Guid.NewGuid(), DateTimeOffset.UtcNow, "", false, "", null).ShouldBeTrue();
        r.CompleteByHrEvent(DateTimeOffset.UtcNow).ShouldBeFalse();
        r.HandOverToHrEvent(DateTimeOffset.UtcNow).ShouldBeTrue();
        r.Cancel(Guid.NewGuid(), DateTimeOffset.UtcNow, false, "");
        r.CompleteByHrEvent(DateTimeOffset.UtcNow).ShouldBeFalse();
        r.Status.ShouldBe(HrRequestStatuses.Cancelled);
    }

    [Fact]
    public void Approved_dismissal_is_handed_over_and_done_at_once()
    {
        var r = Submitted(HrRequestTypes.Dismissal);
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.Dismissal, HrAdminPermissionCodes.RequestDecide);
        r.ApplyOutcome(HrRequestOutcomes.Approved, Guid.NewGuid(), DateTimeOffset.UtcNow, "", true, "", null).ShouldBeTrue();
        r.Status.ShouldBe(HrRequestStatuses.Done);
        r.DoneAt.ShouldNotBeNull();
    }

    [Fact]
    public void Cancelled_request_ignores_a_late_outcome()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        r.Cancel(r.InitiatorUserId, DateTimeOffset.UtcNow, true, "");
        r.ApplyOutcome(HrRequestOutcomes.Approved, Guid.NewGuid(), DateTimeOffset.UtcNow, "", false, "", null).ShouldBeFalse();
        r.Status.ShouldBe(HrRequestStatuses.Cancelled);
    }

    [Fact]
    public void Question_and_answer_flip_who_is_awaited_and_closed_request_rejects_comments()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        r.Commented(CommentKinds.Question);
        r.Awaiting.ShouldBe(RequestAwaiting.Initiator);
        r.Commented(CommentKinds.Answer);
        r.Awaiting.ShouldBe(RequestAwaiting.Handler);
        r.Commented(CommentKinds.Note);
        r.Awaiting.ShouldBe(RequestAwaiting.Handler);
        r.Cancel(r.InitiatorUserId, DateTimeOffset.UtcNow, true, "");
        Should.Throw<AppException>(() => r.Commented(CommentKinds.Question)).Code.ShouldBe("invalid_status");
    }

    [Fact]
    public void Purge_clears_content_once_and_keeps_type_and_dates()
    {
        var r = Submitted();
        r.ProcessStarted(Guid.NewGuid(), "manual", HrRequestTypes.SalaryChange, HrAdminPermissionCodes.RequestDecidePay);
        r.Cancel(r.InitiatorUserId, DateTimeOffset.UtcNow, true, "v1:secret");
        r.Purge(DateTimeOffset.UtcNow);
        r.CancelReason.ShouldBe("");
        r.Payload.ShouldBe("");
        r.PurgedAt.ShouldNotBeNull();
        r.TypeCode.ShouldBe(HrRequestTypes.SalaryChange);
        r.SubmittedAt.ShouldNotBeNull();
    }
}
