using Hrm.Modules.Development.Domain;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Розвиток персоналу, зріз 2: звірка знімка місця роботи (ADR-0023), основне місце, запобіжник проходу, життєвий цикл правила. Дані вигадані.</summary>
public class DevelopmentTriggerTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);
    private static readonly Guid Person = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Emp = Guid.Parse("00000000-0000-0000-0000-0000000000e1");
    private static readonly Guid Emp2 = Guid.Parse("00000000-0000-0000-0000-0000000000e2");
    private static readonly Guid DeptA = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    private static readonly Guid DeptB = Guid.Parse("00000000-0000-0000-0000-0000000000d2");
    private static readonly Guid Assistant = Guid.Parse("00000000-0000-0000-0000-0000000000f1");
    private static readonly Guid Agronomist = Guid.Parse("00000000-0000-0000-0000-0000000000f2");

    private static ObservedPlacement Now(Guid? employment = null, Guid? dept = null, Guid? position = null, bool manager = false) =>
        new(Person, employment ?? Emp, dept ?? DeptA, position ?? Agronomist, manager);

    private static SeenPlacement Seen(Guid? employment = null, Guid? dept = null, Guid? position = null, bool manager = false) =>
        new(employment ?? Emp, dept ?? DeptA, position ?? Assistant, manager);

    [Fact]
    public void First_run_only_fills_the_snapshot_without_transfer_or_manager_but_keeps_hires()
    {
        var r = TriggerDiff.Detect(Now(manager: true), null, null, firstRun: true, Today);
        r.Events.ShouldBeEmpty();
        r.SnapshotChanged.ShouldBeTrue();
        r.Snapshot.ShouldBe(new SeenPlacement(Emp, DeptA, Agronomist, true));

        var hired = TriggerDiff.Detect(Now(manager: true), null, new HireInfo(Emp, Today.AddDays(-3)), firstRun: true, Today);
        hired.Events.Select(e => e.Trigger).ShouldBe([LearningTriggers.Hire]);
    }

    [Fact]
    public void Position_change_gives_a_transfer_with_the_previous_position_dated_today()
    {
        var r = TriggerDiff.Detect(Now(position: Agronomist), Seen(position: Assistant), null, false, Today);
        var e = r.Events.ShouldHaveSingleItem();
        e.Trigger.ShouldBe(LearningTriggers.Transfer);
        e.SourceRef.ShouldBe($"transfer:{Emp}:{Agronomist}:2026-12-15", "дата виявлення в ключі: повтор A→B→A→B — нова подія, у межах доби — одна");
        e.PrevPositionId.ShouldBe(Assistant);
        e.PositionId.ShouldBe(Agronomist);
        e.OccurredOn.ShouldBe(Today, "дата переведення — день виявлення");
    }

    [Fact]
    public void Only_a_department_or_employment_change_updates_the_snapshot_without_an_event()
    {
        var dept = TriggerDiff.Detect(Now(dept: DeptB, position: Assistant), Seen(position: Assistant), null, false, Today);
        dept.Events.ShouldBeEmpty();
        dept.SnapshotChanged.ShouldBeTrue();
        var employment = TriggerDiff.Detect(Now(employment: Emp2, position: Assistant), Seen(position: Assistant), null, false, Today);
        employment.Events.ShouldBeEmpty();
        employment.SnapshotChanged.ShouldBeTrue();
        var same = TriggerDiff.Detect(Now(position: Assistant), Seen(position: Assistant), null, false, Today);
        same.Events.ShouldBeEmpty();
        same.SnapshotChanged.ShouldBeFalse();
    }

    [Fact]
    public void Becoming_a_department_head_gives_a_manager_event_and_losing_it_only_updates_the_snapshot()
    {
        var became = TriggerDiff.Detect(Now(position: Assistant, manager: true), Seen(position: Assistant), null, false, Today);
        became.Events.ShouldHaveSingleItem().SourceRef.ShouldBe($"manager:{Emp}:2026-12-15");
        var lost = TriggerDiff.Detect(Now(position: Assistant, manager: false), Seen(position: Assistant, manager: true), null, false, Today);
        lost.Events.ShouldBeEmpty();
        lost.Snapshot.IsManager.ShouldBeFalse();
        var both = TriggerDiff.Detect(Now(position: Agronomist, manager: true), Seen(position: Assistant), null, false, Today);
        both.Events.Select(e => e.Trigger).Order().ShouldBe([LearningTriggers.Manager, LearningTriggers.Transfer]);
    }

    [Fact]
    public void Manager_is_the_department_head_or_a_category_from_the_setting_ignoring_case()
    {
        var none = TriggerDiff.ParseCategories("");
        TriggerDiff.IsManager(true, null, none).ShouldBeTrue();
        TriggerDiff.IsManager(false, "Керівники", none).ShouldBeFalse("у v1 налаштування порожнє: керівник — лише керівник підрозділу");
        var set = TriggerDiff.ParseCategories(" Керівники , ТОП ");
        TriggerDiff.IsManager(false, "керівники", set).ShouldBeTrue();
        TriggerDiff.IsManager(false, "топ", set).ShouldBeTrue();
        TriggerDiff.IsManager(false, "Спеціалісти", set).ShouldBeFalse();
    }

    [Fact]
    public void A_hire_takes_department_and_position_from_the_main_placement_and_a_new_manager_hire_also_gives_manager()
    {
        var r = TriggerDiff.Detect(Now(dept: DeptB, position: Agronomist, manager: true), null, new HireInfo(Emp2, Today.AddDays(-1)), false, Today);
        var hire = r.Events.Single(e => e.Trigger == LearningTriggers.Hire);
        hire.SourceRef.ShouldBe($"hire:{Emp2}");
        hire.DepartmentId.ShouldBe(DeptB);
        hire.PositionId.ShouldBe(Agronomist);
        hire.OccurredOn.ShouldBe(Today.AddDays(-1));
        r.Events.Count(e => e.Trigger == LearningTriggers.Manager).ShouldBe(1);
        TriggerDiff.Detect(Now(manager: true), null, null, false, Today).Events.ShouldBeEmpty("новий рядок без прийому — без події");
    }

    [Fact]
    public void Main_placement_prefers_the_main_type_then_the_latest_start_then_the_smaller_id()
    {
        var main = new PlacementCandidate(Emp2, "main", new DateOnly(2020, 1, 1));
        var partTime = new PlacementCandidate(Emp, "internal_part_time", new DateOnly(2026, 1, 1));
        MainPlacementRules.Pick([partTime, main])!.EmploymentId.ShouldBe(Emp2, "main перемагає пізніший початок");
        var older = new PlacementCandidate(Emp, null, new DateOnly(2020, 1, 1));
        var newer = new PlacementCandidate(Emp2, null, new DateOnly(2024, 1, 1));
        MainPlacementRules.Pick([older, newer])!.EmploymentId.ShouldBe(Emp2, "без типу — найпізніший початок");
        MainPlacementRules.Pick([new PlacementCandidate(Emp2, null, Today), new PlacementCandidate(Emp, null, Today)])!.EmploymentId.ShouldBe(Emp, "далі менший id");
        MainPlacementRules.Pick([]).ShouldBeNull();
    }

    [Theory]
    [InlineData(50, 0, true, false)]
    [InlineData(40, 11, true, true)]
    [InlineData(51, 0, false, false)]
    public void The_guard_holds_a_run_above_the_threshold_only_with_active_transfer_or_manager_rules(int transfers, int managers, bool rules, bool held) =>
        TriggerGuard.Holds(transfers, managers, 50, rules).ShouldBe(held);

    [Fact]
    public void Hires_of_a_held_run_apply_while_transfers_wait_for_the_decision()
    {
        var finished = DateTimeOffset.UtcNow;
        TriggerGuard.Applicable(LearningTriggers.Hire, TriggerRunStatuses.Held, finished).ShouldBeTrue();
        TriggerGuard.Applicable(LearningTriggers.Transfer, TriggerRunStatuses.Held, finished).ShouldBeFalse();
        TriggerGuard.Applicable(LearningTriggers.Manager, TriggerRunStatuses.Confirmed, finished).ShouldBeTrue();
        TriggerGuard.Applicable(LearningTriggers.Transfer, TriggerRunStatuses.Discarded, finished).ShouldBeFalse();
        TriggerGuard.Applicable(LearningTriggers.Hire, TriggerRunStatuses.Running, null).ShouldBeFalse("лише події завершених проходів");
    }

    [Fact]
    public void A_rule_applies_only_to_events_detected_after_its_latest_activation_and_pause_loses_events()
    {
        var detected = new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero); // 07:00 за Києвом
        var rule = new AssignmentRule("Вигадане правило", LearningTriggers.Hire, RuleTargets.Course, Guid.NewGuid(), null, Guid.NewGuid());
        rule.Move(RuleStatuses.Active, detected.AddHours(1)); // 08:00
        RuleLifecycle.AppliesTo(rule.Status, rule.ActivatedAt, detected).ShouldBeFalse("активоване о 08:00 не бере подію 07:00");
        RuleLifecycle.AppliesTo(rule.Status, rule.ActivatedAt, detected.AddHours(2)).ShouldBeTrue();

        var first = rule.FirstActivatedAt;
        rule.Move(RuleStatuses.Paused, detected.AddDays(1));
        RuleLifecycle.AppliesTo(rule.Status, rule.ActivatedAt, detected.AddDays(2)).ShouldBeFalse("на паузі");
        rule.Move(RuleStatuses.Active, detected.AddDays(3));
        RuleLifecycle.AppliesTo(rule.Status, rule.ActivatedAt, detected.AddDays(2)).ShouldBeFalse("подія часу паузи після відновлення не застосовується");
        rule.FirstActivatedAt.ShouldBe(first);
        rule.ActivatedAt.ShouldBe(detected.AddDays(3));
    }

    [Fact]
    public void Rule_transitions_and_lock_after_first_activation()
    {
        RuleLifecycle.CanMove(RuleStatuses.Draft, RuleStatuses.Paused).ShouldBeFalse();
        RuleLifecycle.CanMove(RuleStatuses.Archived, RuleStatuses.Active).ShouldBeFalse();
        var course = Guid.NewGuid();
        var rule = new AssignmentRule("Вигадане правило", LearningTriggers.Transfer, RuleTargets.Course, course, null, Guid.NewGuid());
        rule.Retarget(LearningTriggers.Hire, RuleTargets.Course, course, null);
        rule.Move(RuleStatuses.Active, DateTimeOffset.UtcNow);
        Should.Throw<AppException>(() => rule.Retarget(LearningTriggers.Transfer, RuleTargets.Course, course, null)).Code.ShouldBe("rule_locked");
        Should.Throw<AppException>(() => rule.Move(RuleStatuses.Active, DateTimeOffset.UtcNow)).Code.ShouldBe("rule_status_invalid");
    }

    [Fact]
    public void Stale_events_are_detected_against_the_current_snapshot()
    {
        RuleRecheck.IsStale(LearningTriggers.Transfer, Agronomist, Seen(position: Agronomist)).ShouldBeFalse();
        RuleRecheck.IsStale(LearningTriggers.Transfer, Agronomist, Seen(position: Assistant)).ShouldBeTrue("працівника знову переведено");
        RuleRecheck.IsStale(LearningTriggers.Manager, Agronomist, Seen(manager: false)).ShouldBeTrue();
        RuleRecheck.IsStale(LearningTriggers.Manager, Agronomist, null).ShouldBeTrue();
        RuleRecheck.IsStale(LearningTriggers.Hire, Agronomist, null).ShouldBeFalse();
    }

    [Fact]
    public void A_run_is_decided_once()
    {
        var run = new TriggerRun(TriggerRunReasons.Schedule, DateTimeOffset.UtcNow);
        run.Finish(hold: true, DateTimeOffset.UtcNow);
        run.Decide(confirm: false, Guid.NewGuid(), DateTimeOffset.UtcNow);
        run.Status.ShouldBe(TriggerRunStatuses.Discarded);
        Should.Throw<AppException>(() => run.Decide(true, Guid.NewGuid(), DateTimeOffset.UtcNow)).Code.ShouldBe("trigger_run_decided");
    }

    [Fact]
    public void A_failed_run_with_pending_transfers_or_managers_waits_for_a_decision_like_a_held_one()
    {
        TriggerGuard.AwaitsDecision(TriggerRunStatuses.Held, false).ShouldBeTrue();
        TriggerGuard.AwaitsDecision(TriggerRunStatuses.Failed, true).ShouldBeTrue();
        TriggerGuard.AwaitsDecision(TriggerRunStatuses.Failed, false).ShouldBeFalse("невдалий прохід без переведень і керівників рішення не потребує");
        TriggerGuard.AwaitsDecision(TriggerRunStatuses.Finished, true).ShouldBeFalse();
        TriggerGuard.Applicable(LearningTriggers.Hire, TriggerRunStatuses.Failed, DateTimeOffset.UtcNow).ShouldBeTrue("прийоми невдалого проходу застосовуються");
        TriggerGuard.Applicable(LearningTriggers.Transfer, TriggerRunStatuses.Failed, DateTimeOffset.UtcNow).ShouldBeFalse("переведення чекають рішення");

        var nothing = new TriggerRun(TriggerRunReasons.Schedule, DateTimeOffset.UtcNow);
        nothing.Fail(DateTimeOffset.UtcNow);
        Should.Throw<AppException>(() => nothing.Decide(true, Guid.NewGuid(), DateTimeOffset.UtcNow, pendingGuarded: false)).Code.ShouldBe("trigger_run_decided");
        var pending = new TriggerRun(TriggerRunReasons.Schedule, DateTimeOffset.UtcNow);
        pending.Fail(DateTimeOffset.UtcNow);
        pending.Decide(confirm: true, Guid.NewGuid(), DateTimeOffset.UtcNow, pendingGuarded: true);
        pending.Status.ShouldBe(TriggerRunStatuses.Confirmed);
        TriggerGuard.Applicable(LearningTriggers.Transfer, pending.Status, pending.FinishedAt).ShouldBeTrue();
    }

    [Fact]
    public void Repeated_transfers_and_manager_toggles_on_different_days_have_different_source_refs()
    {
        var day1 = TriggerDiff.Detect(Now(position: Agronomist), Seen(position: Assistant), null, false, Today).Events.Single().SourceRef;
        var day3 = TriggerDiff.Detect(Now(position: Agronomist), Seen(position: Assistant), null, false, Today.AddDays(2)).Events.Single().SourceRef;
        day3.ShouldNotBe(day1, "A→B, B→A, знову A→B — нова подія");
        TriggerDiff.Detect(Now(position: Agronomist), Seen(position: Assistant), null, false, Today).Events.Single().SourceRef.ShouldBe(day1, "у межах доби — той самий ключ");
        var m1 = TriggerDiff.Detect(Now(position: Assistant, manager: true), Seen(position: Assistant), null, false, Today).Events.Single().SourceRef;
        var m2 = TriggerDiff.Detect(Now(position: Assistant, manager: true), Seen(position: Assistant), null, false, Today.AddDays(30)).Events.Single().SourceRef;
        m2.ShouldNotBe(m1);
    }

    [Fact]
    public void An_enrolment_is_done_when_all_mandatory_courses_are_done()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        var e = new ProgramEnrolment(Guid.NewGuid(), Person, DeptA, EnrolmentSources.Manual, null, Today, null, [a, b, c], [a, b]);
        e.AllDone(new HashSet<Guid> { a }).ShouldBeFalse();
        e.AllDone(new HashSet<Guid> { a, b }).ShouldBeTrue("рекомендований не потрібен");
        var noMandatory = new ProgramEnrolment(Guid.NewGuid(), Person, DeptA, EnrolmentSources.Manual, null, Today, null, [c], []);
        noMandatory.AllDone(new HashSet<Guid>()).ShouldBeFalse();
        noMandatory.AllDone(new HashSet<Guid> { c }).ShouldBeTrue();
    }
}
