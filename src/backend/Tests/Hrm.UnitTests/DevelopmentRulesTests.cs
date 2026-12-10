using System.Text;
using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Notifications.Contracts;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Чисті правила розвитку персоналу без БД: дедлайни за Києвом, кроки нагадувань, переходи, файли й адаптери LMS (вигадані дані).</summary>
public class DevelopmentRulesTests
{
    private static readonly DateOnly Due = new(2026, 12, 10);
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private sealed class ClockAt(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Theory]
    [InlineData("2026-12-10T21:59:00Z", "2026-12-10")] // 23:59 за Києвом (зима, +2)
    [InlineData("2026-12-10T22:01:00Z", "2026-12-11")] // 00:01 наступної доби
    [InlineData("2026-07-10T20:59:00Z", "2026-07-10")] // літо, +3
    [InlineData("2026-07-10T21:01:00Z", "2026-07-11")]
    public void Kyiv_day_changes_at_local_midnight(string utc, string expected) =>
        Kyiv.Today(new ClockAt(DateTimeOffset.Parse(utc))).ShouldBe(DateOnly.Parse(expected));

    [Fact]
    public void Overdue_starts_the_day_after_the_deadline_by_kyiv()
    {
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due).ShouldBeFalse("у день дедлайну ще не прострочено");
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(1)).ShouldBeTrue();
        AssignmentDeadlines.Display(AssignmentKinds.Mandatory, AssignmentStatuses.InProgress, Due, Due.AddDays(1)).ShouldBe("overdue");
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Recommended, AssignmentStatuses.Assigned, Due, Due.AddDays(5)).ShouldBeFalse("рекомендоване не прострочується");
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Mandatory, AssignmentStatuses.Completed, Due, Due.AddDays(5)).ShouldBeFalse();
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Mandatory, AssignmentStatuses.Cancelled, Due, Due.AddDays(5)).ShouldBeFalse();
        AssignmentDeadlines.IsOverdue(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, null, Due).ShouldBeFalse();
    }

    [Fact]
    public void Due_date_resolution_prefers_explicit_then_days_then_course_then_setting()
    {
        var today = new DateOnly(2026, 12, 10);
        AssignmentDeadlines.ResolveDue(AssignmentKinds.Mandatory, new DateOnly(2027, 1, 5), 3, 7, 30, today).ShouldBe(new DateOnly(2027, 1, 5));
        AssignmentDeadlines.ResolveDue(AssignmentKinds.Mandatory, null, 3, 7, 30, today).ShouldBe(today.AddDays(3));
        AssignmentDeadlines.ResolveDue(AssignmentKinds.Mandatory, null, null, 7, 30, today).ShouldBe(today.AddDays(7));
        AssignmentDeadlines.ResolveDue(AssignmentKinds.Mandatory, null, null, null, 30, today).ShouldBe(today.AddDays(30));
        AssignmentDeadlines.ResolveDue(AssignmentKinds.Recommended, null, null, 7, 30, today).ShouldBeNull();
    }

    [Fact]
    public void Reminder_steps_follow_thresholds_and_catch_up_without_repeats()
    {
        const string soon = ReminderSteps.DueSoon;
        const string over = ReminderSteps.Overdue;
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(-4), 3, None).ShouldBeEmpty();
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(-3), 3, None).ShouldBe([soon]);
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due, 3, None).ShouldBe([soon]);
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(1), 3, None).ShouldBe([over]);
        // catch-up: пропущений due_soon не надсилається запізно, лише прострочення
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(9), 3, new HashSet<string>()).ShouldBe([over]);
        // повторів немає
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(9), 3, new HashSet<string> { over }).ShouldBeEmpty();
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, Due, Due.AddDays(-1), 3, new HashSet<string> { soon }).ShouldBeEmpty();
        // без кроків: рекомендоване, без дедлайну, закрите
        ReminderRules.Due(AssignmentKinds.Recommended, AssignmentStatuses.Assigned, Due, Due, 3, None).ShouldBeEmpty();
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Assigned, null, Due, 3, None).ShouldBeEmpty();
        ReminderRules.Due(AssignmentKinds.Mandatory, AssignmentStatuses.Completed, Due, Due.AddDays(2), 3, None).ShouldBeEmpty();
    }

    [Fact]
    public void Assignment_transitions_are_exactly_the_allowed_ones()
    {
        var all = AssignmentRules.All;
        all.Count.ShouldBe(4);
        var allowed = new HashSet<(string, string)>
        {
            (AssignmentStatuses.Assigned, AssignmentStatuses.InProgress), (AssignmentStatuses.Assigned, AssignmentStatuses.Completed), (AssignmentStatuses.Assigned, AssignmentStatuses.Cancelled),
            (AssignmentStatuses.InProgress, AssignmentStatuses.Completed), (AssignmentStatuses.InProgress, AssignmentStatuses.Cancelled)
        };
        foreach (var from in all)
            foreach (var to in all)
                AssignmentRules.CanMove(from, to).ShouldBe(allowed.Contains((from, to)), $"{from} -> {to}");
        AssignmentRules.CanMove("unknown", AssignmentStatuses.Completed).ShouldBeFalse();
    }

    [Fact]
    public void Completion_closes_only_assignments_made_not_later_than_the_completion_day()
    {
        AssignmentRules.CompletionCloses(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1)).ShouldBeTrue();
        AssignmentRules.CompletionCloses(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5)).ShouldBeTrue();
        AssignmentRules.CompletionCloses(new DateOnly(2026, 12, 1), new DateOnly(2025, 12, 5)).ShouldBeFalse("торічне проходження не закриває нове щорічне призначення");
    }

    [Theory]
    [InlineData(101, 500, 100, 50, true)]   // понад ліміт рядків
    [InlineData(5, 500, 100, 50, false)]
    [InlineData(6, 10, 100, 50, true)]      // понад відсоток живої бази
    [InlineData(5, 10, 100, 50, false)]
    [InlineData(3, 4, 100, 50, false)]      // база менша за MinBase: відсоток не діє
    public void Archive_threshold_uses_rows_or_percent_of_the_live_base(int toArchive, int live, int maxRows, int maxPercent, bool expected) =>
        ArchiveThreshold.NeedsConfirmation(toArchive, live, maxRows, maxPercent).ShouldBe(expected);

    [Fact]
    public void Enrol_backoff_grows_and_caps_at_an_hour()
    {
        Assignment.EnrolBackoff(1).ShouldBe(TimeSpan.FromMinutes(5));
        Assignment.EnrolBackoff(2).ShouldBe(TimeSpan.FromMinutes(15));
        Assignment.EnrolBackoff(3).ShouldBe(TimeSpan.FromMinutes(30));
        Assignment.EnrolBackoff(4).ShouldBe(TimeSpan.FromMinutes(60));
        Assignment.EnrolBackoff(40).ShouldBe(TimeSpan.FromMinutes(60));
    }

    [Fact]
    public void Course_sources_and_formats_map_stably()
    {
        CourseSources.IsLms(CourseSources.Lms("openlms")).ShouldBeTrue();
        CourseSources.IsLms("hrm").ShouldBeFalse();
        CourseFormats.FromRequest("unknown-format").ShouldNotBeNullOrEmpty();
        CourseFormats.All.ShouldContain(CourseFormats.FromRequest("unknown-format"));
    }

    [Fact]
    public void Row_validator_returns_codes_without_echoing_values()
    {
        var today = new DateOnly(2026, 12, 10);
        LmsRowValidator.ParseCourse(2, "", "Назва", "", "", "", "", "").Error.ShouldBe(LmsErrorCodes.MissingExtRef);
        LmsRowValidator.ParseCourse(2, "C1", "", "", "", "", "", "").Error.ShouldBe(LmsErrorCodes.MissingTitle);
        LmsRowValidator.ParseCourse(2, "C1", "T", "nope", "", "", "", "").Error.ShouldBe(LmsErrorCodes.BadDirection);
        LmsRowValidator.ParseCourse(2, "C1", "T", "", "nope", "", "", "").Error.ShouldBe(LmsErrorCodes.BadFormat);
        LmsRowValidator.ParseCourse(2, "C1", "T", "", "", "-1", "", "").Error.ShouldBe(LmsErrorCodes.BadHours);
        LmsRowValidator.ParseCourse(2, "C1", "T", "", "", "", "http://x", "").Error.ShouldBe(LmsErrorCodes.BadUrl);
        LmsRowValidator.ParseCourse(2, "C1", "T", "", "", "", "", "maybe").Error.ShouldBe(LmsErrorCodes.BadActive);
        var ok = LmsRowValidator.ParseCourse(2, " C1 ", "Тема", "SAFETY", "", "1,5", "https://example.test/c", "ні");
        ok.Error.ShouldBeNull();
        ok.Row!.ExtRef.ShouldBe("C1");
        ok.Row.Direction.ShouldBe(CourseDirections.Safety);
        ok.Row.Format.ShouldBe(CourseFormats.Online);
        ok.Row.Hours.ShouldBe(1.5m);
        ok.Row.Active.ShouldBeFalse();

        LmsRowValidator.ParseCompletion(3, "C1", "", "2026-01-01", "", "", today).Error.ShouldBe(LmsErrorCodes.MissingLearner);
        LmsRowValidator.ParseCompletion(3, "C1", "E-1", "2026-12-11", "", "", today).Error.ShouldBe(LmsErrorCodes.BadDate);
        LmsRowValidator.ParseCompletion(3, "C1", "E-1", "завтра", "", "", today).Error.ShouldBe(LmsErrorCodes.BadDate);
        LmsRowValidator.ParseCompletion(3, "C1", "E-1", "2026-01-01", "101", "", today).Error.ShouldBe(LmsErrorCodes.BadScore);
        var done = LmsRowValidator.ParseCompletion(3, "C1", "E-1", "05.03.2026", "88,5", "2", today);
        done.Row!.CompletedOn.ShouldBe(new DateOnly(2026, 3, 5));
        done.Row.Score.ShouldBe(88.5m);
        new LmsRowError("courses", 2, LmsErrorCodes.BadDate).ToString().ShouldNotContain("2026");
    }

    [Fact]
    public void Csv_and_xlsx_style_rows_parse_the_same_batch()
    {
        const string courses = "ext_ref;title;direction;format;hours;url;active\nC1;\"Курс; з крапкою\";safety;online;2;;так\nC2;Інший;soft;webinar;1,5;;\n";
        var batch = LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes(courses)), "courses", new DateOnly(2026, 12, 10));
        batch.Errors.ShouldBeEmpty();
        batch.Courses!.Count.ShouldBe(2);
        batch.Courses[0].Title.ShouldBe("Курс; з крапкою");
        batch.Courses[1].Hours.ShouldBe(1.5m);

        const string completions = "course_ext_ref,learner,completed_on,score,hours\nC1,E-001,2026-02-01,90,2\nC1,E-001,2026-02-01,90,2\nC1,E-002,bad,,\n";
        var done = LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes(completions)), "completions", new DateOnly(2026, 12, 10));
        done.Completions!.Count.ShouldBe(1);
        done.Errors.Select(e => (e.Row, e.Code)).ShouldBe([(3, LmsErrorCodes.Duplicate), (4, LmsErrorCodes.BadDate)]);
    }

    [Fact]
    public void Rejected_course_rows_keep_their_codes_and_a_sheet_without_valid_rows_is_refused()
    {
        const string courses = "ext_ref,title,format\nC1,Курс,online\nC2,Курс,telepathy\n,Без коду,online\n";
        var batch = LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes(courses)), "courses", new DateOnly(2026, 12, 10));
        batch.Courses!.Select(c => c.ExtRef).ShouldBe(["C1"]);
        batch.RejectedCourseRefs!.ShouldBe(["C2"], ignoreOrder: true);
        batch.Errors.Select(e => e.Code).ShouldBe([LmsErrorCodes.BadFormat, LmsErrorCodes.MissingExtRef]);

        var none = Should.Throw<Hrm.Platform.Domain.AppException>(() =>
            LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes("ext_ref,title,format\nC1,Курс,telepathy\n")), "courses", new DateOnly(2026, 12, 10)));
        none.Code.ShouldBe("lms_import_no_valid_courses");
    }

    [Fact]
    public void Csv_without_required_columns_or_records_is_rejected()
    {
        Should.Throw<Exception>(() => LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes("a,b\n1,2\n")), "courses", new DateOnly(2026, 12, 10)));
        Should.Throw<Exception>(() => LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes("ext_ref,title\n")), "courses", new DateOnly(2026, 12, 10)));
        Should.Throw<Exception>(() => LmsFiles.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes("ext_ref,title\nA,B\n")), "other", new DateOnly(2026, 12, 10)));
    }

    [Fact]
    public void Stub_data_is_deterministic_and_bounded_by_today()
    {
        StubLmsData.Courses.Count.ShouldBe(12);
        StubLmsData.Courses.Select(c => c.ExtRef).Distinct().Count().ShouldBe(12);
        var today = new DateOnly(2026, 12, 10);
        StubLmsData.CompletionsOf("E-001", today).ShouldBe(StubLmsData.CompletionsOf("E-001", today));
        StubLmsData.CompletionsOf("E-001", new DateOnly(2026, 1, 2)).Count.ShouldBeLessThanOrEqualTo(StubLmsData.CompletionsOf("E-001", today).Count);
        foreach (var key in new[] { "E-001", "E-002", "E-003", "E-004", "E-005" })
            StubLmsData.CompletionsOf(key, today).ShouldAllBe(c => c.CompletedOn <= today && c.Score >= 60 && c.Score <= 100);
        Enumerable.Range(1, 30).Sum(i => StubLmsData.CompletionsOf($"E-{i:000}", today).Count).ShouldBeGreaterThan(0);
    }

    [Fact]
    public void Adapter_configuration_is_validated_per_environment()
    {
        Should.NotThrow(() => LmsAdapters.Validate(null, "Production", false));
        Should.NotThrow(() => LmsAdapters.Validate("manual", "Production", false));
        Should.NotThrow(() => LmsAdapters.Validate("moodle", "Production", false));
        Should.NotThrow(() => LmsAdapters.Validate("stub", "Local", true));
        Should.NotThrow(() => LmsAdapters.Validate("stub", "Testing", true));
        Should.Throw<InvalidOperationException>(() => LmsAdapters.Validate("stub", "Production", true));
        Should.Throw<InvalidOperationException>(() => LmsAdapters.Validate("stub", "Local", false));
        Should.Throw<InvalidOperationException>(() => LmsAdapters.Validate("bogus", "Local", true));
    }

    [Fact]
    public void Sync_is_blocked_for_manual_moodle_and_stub_outside_local()
    {
        LmsAdapters.SyncBlockedReason(LmsAdapters.Manual, "Local", true).ShouldBe("lms_sync_manual");
        LmsAdapters.SyncBlockedReason(LmsAdapters.Moodle, "Local", true).ShouldBe("lms_sync_not_implemented");
        LmsAdapters.SyncBlockedReason(LmsAdapters.Stub, "Production", true).ShouldBe("lms_sync_stub_forbidden");
        LmsAdapters.SyncBlockedReason(LmsAdapters.Stub, "CI", true).ShouldBe("lms_sync_stub_forbidden");
        LmsAdapters.SyncBlockedReason(LmsAdapters.Stub, "Local", false).ShouldBe("lms_sync_stub_forbidden");
        LmsAdapters.SyncBlockedReason(LmsAdapters.Stub, "Testing", true).ShouldBeNull();
    }

    [Fact]
    public void Template_model_whitelist_rejects_personal_keys()
    {
        Should.NotThrow(() => DevelopmentTemplateCodes.EnsureModel(DevelopmentTemplateCodes.Assigned, ["course", "date", "link"]));
        Should.Throw<ArgumentException>(() => DevelopmentTemplateCodes.EnsureModel(DevelopmentTemplateCodes.Assigned, ["course", "employee_name"]));
        Should.Throw<ArgumentException>(() => DevelopmentTemplateCodes.EnsureModel(DevelopmentTemplateCodes.TeamDigest, ["score"]));
        Should.NotThrow(() => DevelopmentTemplateCodes.EnsureModel("other.code", ["anything"]));
    }

    [Fact]
    public void Iso_week_key_is_stable_across_year_boundary()
    {
        Kyiv.Week(new DateOnly(2026, 12, 10)).ShouldBe("2026-50");
        Kyiv.Week(new DateOnly(2027, 1, 1)).ShouldBe("2026-53");
    }
}
