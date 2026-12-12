using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Кадрові події, PR 4 (TDD hr-events-orders): статуси справ Onboarding як стан джерела, закриття <c>onec</c> з джерела без петлі, оновлення й скасування з
/// джерела, події для Onboarding, ретенція, «наказ оформлено» з події в справі звільнення. Вигадані дані.
/// </summary>
public class HrEventFeedTests
{
    // 2027-03-01 — понеділок.
    private static readonly DateOnly Monday = new(2027, 3, 1);
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid User = Guid.CreateVersion7();

    private static HrEventSourceState State(string kind, string status = HrEventSourceStatuses.Active, DateOnly? date = null, Guid? person = null, Guid? department = null) =>
        new(kind == HrEventKinds.Hire ? HrEventSourceRefs.OnboardingCase(Guid.CreateVersion7()) : HrEventSourceRefs.ExitCase(Guid.CreateVersion7()), kind, status,
            person ?? Guid.CreateVersion7(), kind == HrEventKinds.Hire ? null : Guid.CreateVersion7(), department ?? Guid.CreateVersion7(), null, Guid.CreateVersion7(),
            date ?? Monday.AddDays(30), null, Now.AddDays(-1), null, null);

    private static HrEvent FromSource(HrEventSourceState s) =>
        HrEvent.OpenFromSource(s, HrEventConfig.Default.StepsFor(s.Kind), [], false, Now, Monday, HrEventTerms.Default);

    private static HrEvent Manual(string kind, DateOnly date) =>
        HrEvent.Open(kind, HrEventOrigins.Manual, null, null, Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), null, null, null, date, null,
            HrEventConfig.Default.StepsFor(kind), [], false, User, Now, Monday, HrEventTerms.Default);

    private static HrEventStep Step(HrEvent e, string code) => e.Steps.Single(s => s.Code == code);

    [Fact]
    public void Case_statuses_map_to_source_status()
    {
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Preboarding).ShouldBe(HrEventSourceStatuses.Active);
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Probation).ShouldBe(HrEventSourceStatuses.Active);
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Extended).ShouldBe(HrEventSourceStatuses.Active);
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Completed).ShouldBe(HrEventSourceStatuses.Finished);
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Terminated).ShouldBe(HrEventSourceStatuses.Finished);
        HrEventSourceStatusMap.OfOnboarding(CaseStatuses.Cancelled).ShouldBe(HrEventSourceStatuses.Cancelled);
        HrEventSourceStatusMap.OfExit(ExitStatuses.InProgress).ShouldBe(HrEventSourceStatuses.Active);
        HrEventSourceStatusMap.OfExit(ExitStatuses.Separated).ShouldBe(HrEventSourceStatuses.Active);
        HrEventSourceStatusMap.OfExit(ExitStatuses.Closed).ShouldBe(HrEventSourceStatuses.Finished);
        HrEventSourceStatusMap.OfExit(ExitStatuses.Cancelled).ShouldBe(HrEventSourceStatuses.Cancelled);
    }

    [Fact]
    public void Source_refs_round_trip()
    {
        var id = Guid.CreateVersion7();
        HrEventSourceRefs.OnboardingCaseId(HrEventSourceRefs.OnboardingCase(id)).ShouldBe(id);
        HrEventSourceRefs.ExitCaseId(HrEventSourceRefs.ExitCase(id)).ShouldBe(id);
        HrEventSourceRefs.ExitCaseId(HrEventSourceRefs.OnboardingCase(id)).ShouldBeNull();
        HrEventSourceRefs.IsOnboarding(HrEvent.RequestSourceRef(id)).ShouldBeFalse();
        HrEventSourceRefs.IsOnboarding(null).ShouldBeFalse();
    }

    [Fact]
    public void Hire_from_source_takes_department_and_place_from_case()
    {
        var s = State(HrEventKinds.Hire);
        var e = FromSource(s);
        e.Origin.ShouldBe(HrEventOrigins.Onboarding);
        e.DepartmentId.ShouldBe(s.DepartmentId);
        e.TargetDepartmentId.ShouldBe(s.DepartmentId);
        e.TargetPositionId.ShouldBe(s.PositionId);
        e.EmploymentId.ShouldBeNull();
        e.SourceStatus.ShouldBe(HrEventSourceStatuses.Active);
        e.IntegrationEvents.OfType<HrEventOpened>().Single().SourceRef.ShouldBe(s.SourceRef);
        FromSource(State(HrEventKinds.Dismissal)).Origin.ShouldBe(HrEventOrigins.Offboarding);
    }

    [Fact]
    public void Source_order_ack_skips_prepare_closes_onec_once_without_order_registered_and_cannot_be_reopened()
    {
        var e = FromSource(State(HrEventKinds.Dismissal));
        e.ClearEvents();
        var ack = new DateTimeOffset(2027, 2, 28, 22, 30, 0, TimeSpan.Zero); // 2027-03-01 00:30 за Києвом
        e.ApplySourceOrderAck(ack, new DateOnly(2027, 3, 1), Now, Monday, HrEventTerms.Default).ShouldBeTrue();
        Step(e, HrEventSteps.Prepare).Status.ShouldBe(HrEventStepStatuses.Skipped);
        Step(e, HrEventSteps.Prepare).DoneOrigin.ShouldBe(HrEventDoneOrigins.Source);
        var onec = Step(e, HrEventSteps.OneC);
        onec.Status.ShouldBe(HrEventStepStatuses.Done);
        onec.DoneOrigin.ShouldBe(HrEventDoneOrigins.Source);
        onec.Reference.ShouldBeNull();
        onec.ReferenceDate.ShouldBe(new DateOnly(2027, 3, 1));
        e.CurrentStep.ShouldBe(HrEventSteps.DocNet);
        e.Status.ShouldBe(HrEventStatuses.InProgress);
        e.IntegrationEvents.OfType<HrEventOrderRegistered>().ShouldBeEmpty();
        // Той самий OrderAckAt удруге — нічого.
        e.ApplySourceOrderAck(ack, new DateOnly(2027, 3, 1), Now, Monday, HrEventTerms.Default).ShouldBeFalse();
    }

    [Fact]
    public void Source_closed_onec_reopen_is_refused()
    {
        var e = FromSource(State(HrEventKinds.Hire));
        e.ApplySourceOrderAck(Now, Monday, Now, Monday, HrEventTerms.Default);
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("step_closed_by_source");
    }

    [Fact]
    public void Manual_onec_raises_order_registered_and_after_source_saw_the_ack_reopen_is_refused()
    {
        var e = FromSource(State(HrEventKinds.Hire));
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        var registered = e.IntegrationEvents.OfType<HrEventOrderRegistered>().Single();
        registered.Kind.ShouldBe(HrEventKinds.Hire);
        registered.SourceRef.ShouldBe(e.SourceRef);
        registered.ReferenceDate.ShouldBe(Monday);
        // Джерело повернуло «наказ оформлено» — лише позначка, onec не змінюється.
        e.ApplySourceOrderAck(Now.AddMinutes(5), Monday, Now, Monday, HrEventTerms.Default).ShouldBeTrue();
        Step(e, HrEventSteps.OneC).DoneOrigin.ShouldBe(HrEventDoneOrigins.Manual);
        e.SourceOrderAckSeenAt.ShouldBe(Now.AddMinutes(5));
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("order_already_propagated");
        // DocNet: підписання й пропуск — hr-events.order-signed.
        e.SkipStep(HrEventSteps.DocNet, User, Now, Monday, HrEventTerms.Default, "cipher");
        e.IntegrationEvents.OfType<HrEventOrderSigned>().Single().Skipped.ShouldBeTrue();
    }

    [Fact]
    public void Done_and_cancel_raise_closed()
    {
        var e = Manual(HrEventKinds.SalaryChange, Monday.AddDays(10));
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "DN-1", null, "");
        e.Status.ShouldBe(HrEventStatuses.Done);
        e.IntegrationEvents.OfType<HrEventClosed>().Single().Status.ShouldBe(HrEventStatuses.Done);
        e.IntegrationEvents.OfType<HrEventOrderSigned>().Single().Skipped.ShouldBeFalse();

        var c = Manual(HrEventKinds.Dismissal, Monday.AddDays(10));
        c.Cancel(User, Now, "cipher");
        c.IntegrationEvents.OfType<HrEventClosed>().Single().Status.ShouldBe(HrEventStatuses.Cancelled);
    }

    [Fact]
    public void Cancelled_source_cancels_before_onec_and_keeps_event_after()
    {
        var s = State(HrEventKinds.Dismissal);
        var before = FromSource(s);
        before.SyncFromSource(s with { Status = HrEventSourceStatuses.Cancelled }, Now).ShouldBeTrue();
        before.CancelBySource(Now).ShouldBeTrue();
        before.Status.ShouldBe(HrEventStatuses.Cancelled);
        before.Active.ShouldBeNull();

        var after = FromSource(s);
        after.ApplySourceOrderAck(Now, Monday, Now, Monday, HrEventTerms.Default);
        after.SyncFromSource(s with { Status = HrEventSourceStatuses.Cancelled }, Now);
        after.CancelBySource(Now).ShouldBeFalse();
        after.IsLive.ShouldBeTrue();
        after.SourceStatus.ShouldBe(HrEventSourceStatuses.Cancelled);
        // Кадровик може скасувати подію сам, щойно скасує наказ у 1С.
        after.CanCancelManually.ShouldBeTrue();
        FromSource(s).CanCancelManually.ShouldBeFalse();
    }

    [Fact]
    public void Finished_source_changes_nothing_and_missing_only_flags()
    {
        var s = State(HrEventKinds.Hire);
        var e = FromSource(s);
        e.SyncFromSource(s with { Status = HrEventSourceStatuses.Finished }, Now).ShouldBeTrue();
        e.IsLive.ShouldBeTrue();
        e.SourceStatus.ShouldBe(HrEventSourceStatuses.Finished);
        var m = FromSource(s);
        var missing = new HrEventSourceState(s.SourceRef, s.Kind, HrEventSourceStatuses.Missing, null, null, Guid.Empty, null, null, null, null, DateTimeOffset.MinValue, null, null);
        m.SyncFromSource(missing, Now).ShouldBeTrue();
        m.SyncFromSource(missing, Now).ShouldBeFalse();
        m.IsLive.ShouldBeTrue();
        m.DepartmentId.ShouldBe(s.DepartmentId);
        m.EffectiveDate.ShouldBe(s.EffectiveDate!.Value);
    }

    [Fact]
    public void Date_change_after_onec_flags_date_differs()
    {
        var s = State(HrEventKinds.Dismissal);
        var early = FromSource(s);
        early.SyncFromSource(s with { EffectiveDate = s.EffectiveDate!.Value.AddDays(3) }, Now).ShouldBeTrue();
        early.MismatchCode.ShouldBeNull();
        early.EffectiveDate.ShouldBe(s.EffectiveDate!.Value.AddDays(3));

        var late = FromSource(s);
        late.ApplySourceOrderAck(Now, Monday, Now, Monday, HrEventTerms.Default);
        late.SyncFromSource(s with { EffectiveDate = s.EffectiveDate!.Value.AddDays(3) }, Now).ShouldBeTrue();
        late.MismatchCode.ShouldBe(HrEventMismatchCodes.DateDiffers);
    }

    [Fact]
    public void Attach_source_keeps_manual_origin_and_steps_and_raises_opened_with_ref()
    {
        var e = Manual(HrEventKinds.Dismissal, Monday.AddDays(20));
        e.ClearEvents();
        var sourceRef = HrEventSourceRefs.ExitCase(Guid.CreateVersion7());
        e.AttachSource(sourceRef, null, Now).ShouldBeTrue();
        e.AttachSource(sourceRef, null, Now).ShouldBeFalse();
        e.Origin.ShouldBe(HrEventOrigins.Manual);
        e.SourceRef.ShouldBe(sourceRef);
        e.CurrentStep.ShouldBe(HrEventSteps.Prepare);
        e.IntegrationEvents.OfType<HrEventOpened>().Single().SourceRef.ShouldBe(sourceRef);
        e.CanCancelManually.ShouldBeFalse();
    }

    [Fact]
    public void Purge_wipes_notes_of_closed_event_once()
    {
        var e = Manual(HrEventKinds.Dismissal, Monday.AddDays(20));
        e.Purge(Now).ShouldBeFalse();
        e.Cancel(User, Now, "cipher");
        e.Purge(Now).ShouldBeTrue();
        e.CancelReason.ShouldBe("");
        e.PurgedAt.ShouldBe(Now);
        e.IntegrationEvents.OfType<HrEventPurged>().Single().EventId.ShouldBe(e.Id);
        e.Purge(Now).ShouldBeFalse();
    }

    [Fact]
    public void Exit_case_order_ack_from_hr_event_is_idempotent_waits_for_category_and_ignores_closed_case()
    {
        static ExitCase Case(string? category) => ExitCase.Create(ExitSources.Manual, null, Guid.CreateVersion7(), Guid.CreateVersion7(), "Вигаданий Працівник", null,
            Guid.CreateVersion7(), "Підрозділ", null, "Посада", null, Guid.CreateVersion7(), Monday.AddDays(10), null, category);

        var eventId = Guid.CreateVersion7();
        var c = Case(ExitReasonCategories.Voluntary);
        c.AckOrderFromHrEvent(eventId, Now).ShouldBe(HrEventAckResult.Acked);
        c.OrderAckAt.ShouldBe(Now);
        c.OrderAckBy.ShouldBeNull();
        c.OrderAckedByHrEvent.ShouldBeTrue();
        c.AckOrderFromHrEvent(eventId, Now.AddHours(1)).ShouldBe(HrEventAckResult.AlreadyAcked);
        c.OrderAckAt.ShouldBe(Now);

        var noCategory = Case(null);
        noCategory.AckOrderFromHrEvent(eventId, Now).ShouldBe(HrEventAckResult.CategoryMissing);
        noCategory.OrderAckAt.ShouldBeNull();
        noCategory.ApplyPendingHrEventAck(Now).ShouldBeFalse();
        noCategory.SetReason(ExitReasonCategories.Voluntary, null, null, null);
        noCategory.ApplyPendingHrEventAck(Now.AddHours(2)).ShouldBeTrue();
        noCategory.OrderAckAt.ShouldBe(Now.AddHours(2));

        var cancelled = Case(ExitReasonCategories.Voluntary);
        cancelled.Cancel("Вигадана причина", Now);
        cancelled.AckOrderFromHrEvent(eventId, Now).ShouldBe(HrEventAckResult.CaseClosed);
        cancelled.OrderAckAt.ShouldBeNull();
    }

    // ---- Зміни після ревʼю PR 4 ----

    private static void RegisterManually(HrEvent e)
    {
        e.CompleteStep(HrEventSteps.Prepare, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.CompleteStep(HrEventSteps.OneC, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "15-ос", Monday, "");
    }

    [Fact]
    public void Lost_order_registered_is_propagated_once_after_attach_to_manual_onec()
    {
        var e = Manual(HrEventKinds.Dismissal, Monday.AddDays(20));
        RegisterManually(e);
        e.ClearEvents();
        var s = State(HrEventKinds.Dismissal) with { SourceRef = HrEventSourceRefs.ExitCase(Guid.CreateVersion7()) };
        e.AttachSource(s.SourceRef, null, Now).ShouldBeTrue();

        e.PropagateToSource(s, Now).ShouldBeTrue();
        var registered = e.IntegrationEvents.OfType<HrEventOrderRegistered>().Single();
        registered.SourceRef.ShouldBe(s.SourceRef);
        registered.ReferenceDate.ShouldBe(Monday);
        e.OrderPropagatedAt.ShouldBe(Now);
        // Раз на подію: справа досі без позначки (напр., немає категорії) — другого сигналу немає.
        e.PropagateToSource(s, Now.AddMinutes(15)).ShouldBeFalse();
        e.IntegrationEvents.OfType<HrEventOrderRegistered>().Count().ShouldBe(1);
    }

    [Fact]
    public void Propagation_is_skipped_when_source_already_acked_closed_by_source_or_case_not_active()
    {
        var s = State(HrEventKinds.Dismissal);
        var acked = FromSource(s);
        RegisterManually(acked);
        acked.ClearEvents();
        acked.PropagateToSource(s with { OrderAckAt = Now }, Now).ShouldBeFalse();
        acked.PropagateToSource(s with { Status = HrEventSourceStatuses.Finished }, Now).ShouldBeFalse();
        acked.OrderPropagatedAt.ShouldBeNull();

        var fromSource = FromSource(s);
        fromSource.ApplySourceOrderAck(Now, Monday, Now, Monday, HrEventTerms.Default);
        fromSource.ClearEvents();
        fromSource.PropagateToSource(s, Now).ShouldBeFalse();
        fromSource.IntegrationEvents.OfType<HrEventOrderRegistered>().ShouldBeEmpty();

        // Ручна подія без джерела — нікуди передавати.
        var manual = Manual(HrEventKinds.Dismissal, Monday.AddDays(20));
        RegisterManually(manual);
        manual.PropagateToSource(s, Now).ShouldBeFalse();
    }

    [Fact]
    public void Done_event_propagates_order_and_signature_to_hire_case_once()
    {
        // Тогл hr-events.onboarding був вимкнений, поки подію вели: справа не отримала ні «наказ внесено», ні «підписано».
        var s = State(HrEventKinds.Hire) with { SignPending = true };
        var e = FromSource(s);
        RegisterManually(e);
        e.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "DN-1", null, "");
        e.CompleteStep(HrEventSteps.Confirm, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, null, null, "");
        e.Status.ShouldBe(HrEventStatuses.Done);
        e.ClearEvents();

        e.PropagateToSource(s, Now).ShouldBeTrue();
        e.IntegrationEvents.OfType<HrEventOrderRegistered>().Single().EventId.ShouldBe(e.Id);
        e.IntegrationEvents.OfType<HrEventOrderSigned>().Single().Skipped.ShouldBeFalse();
        e.SignedPropagatedAt.ShouldBe(Now);
        e.PropagateToSource(s, Now).ShouldBeFalse();

        // Пункти кроку 5 уже закриті — «підписано» не повторюється.
        var closed = FromSource(s);
        RegisterManually(closed);
        closed.CompleteStep(HrEventSteps.DocNet, HrEventDoneOrigins.Manual, User, Now, Monday, HrEventTerms.Default, "DN-1", null, "");
        closed.ClearEvents();
        closed.PropagateToSource(s with { SignPending = false, OrderAckAt = Now }, Now).ShouldBeFalse();
        closed.SignedPropagatedAt.ShouldBeNull();
    }

    [Fact]
    public void Manual_onec_of_onboarding_event_cannot_be_reopened_before_source_acks()
    {
        // Гонка: наказ пішов у справу, стрічка ще не бачила позначки — повернення onec однаково 409.
        var e = FromSource(State(HrEventKinds.Dismissal));
        RegisterManually(e);
        e.SourceOrderAckSeenAt.ShouldBeNull();
        Should.Throw<AppException>(() => e.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default)).Code.ShouldBe("order_already_propagated");

        // Ручна подія без джерела — повернути можна.
        var manual = Manual(HrEventKinds.Dismissal, Monday.AddDays(20));
        RegisterManually(manual);
        manual.ReopenStep(HrEventSteps.OneC, User, Now, Monday, HrEventTerms.Default);
        manual.CurrentStep.ShouldBe(HrEventSteps.OneC);
    }

    [Fact]
    public void Sync_from_source_ignores_null_position_and_staffing_unit()
    {
        var unit = Guid.CreateVersion7();
        var s = State(HrEventKinds.Hire) with { StaffingUnitId = unit };
        var e = FromSource(s);
        e.SyncFromSource(s with { PositionId = null, StaffingUnitId = null }, Now).ShouldBeFalse();
        e.TargetPositionId.ShouldBe(s.PositionId);
        e.StaffingUnitId.ShouldBe(unit);
        var position = Guid.CreateVersion7();
        e.SyncFromSource(s with { PositionId = position }, Now).ShouldBeTrue();
        e.TargetPositionId.ShouldBe(position);
    }

    [Fact]
    public void Exit_case_hr_event_stops_suppressing_once_done_and_relinks_live()
    {
        var c = ExitCase.Create(ExitSources.Manual, null, Guid.CreateVersion7(), Guid.CreateVersion7(), "Вигаданий Працівник", null,
            Guid.CreateVersion7(), "Підрозділ", null, "Посада", null, Guid.CreateVersion7(), Monday.AddDays(10), null, ExitReasonCategories.Voluntary);
        var eventId = Guid.CreateVersion7();
        c.LinkHrEvent(eventId).ShouldBeTrue();
        c.HrEventLive.ShouldBeTrue();
        c.MarkHrEventDone(Guid.CreateVersion7(), Now).ShouldBeFalse();
        c.MarkHrEventDone(eventId, Now).ShouldBeTrue();
        c.MarkHrEventDone(eventId, Now).ShouldBeFalse();
        c.HrEventLive.ShouldBeFalse();
        c.HrEventId.ShouldBe(eventId);
        var next = Guid.CreateVersion7();
        c.LinkHrEvent(next).ShouldBeTrue();
        c.HrEventLive.ShouldBeTrue();
    }
}
