using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Security;
using Microsoft.Extensions.Configuration;

namespace Hrm.IntegrationTests;

/// <summary>Розвиток персоналу: щоденні кроки нагадувань за Києвом, звірка з Org, запис у LMS (заглушка), листи без ПІБ, ретенція, замок адаптера. Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentJobsTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
    }

    private async Task<int> Daily(DateTimeOffset at)
    {
        await using var factory = AtTime(at);
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunDaily();
    }

    [Fact]
    public async Task Daily_job_sends_each_reminder_step_once_and_the_day_changes_at_kyiv_midnight()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (user, _) = await Account(e);
        var course = await NewCourse(w.Admin, "Вигаданий курс для нагадувань");
        var created = await Assign(w.Admin, course, e.Person.Id, dueDays: 2);
        var id = created["id"]!.GetValue<Guid>();
        var due = Today().AddDays(2);
        string Steps(string step) => $"develop.reminder_step where assignment_id = '{id}' and step = '{step}'";

        (await Count(Steps("assigned"))).ShouldBe(1);
        await Daily(KyivAt(Today(), 9, 0));
        await Daily(KyivAt(Today(), 18, 0));
        (await Count(Steps("due_soon"))).ShouldBe(1);
        (await Count(Steps("overdue"))).ShouldBe(0);

        await Daily(KyivAt(due, 23, 59));
        (await Count(Steps("overdue"))).ShouldBe(0);
        await Daily(KyivAt(due.AddDays(1), 0, 1));
        await Daily(KyivAt(due.AddDays(2), 9, 0));
        (await Count(Steps("overdue"))).ShouldBe(1);

        await Deliver();
        foreach (var step in new[] { "assigned", "due-soon", "overdue" })
            (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key = 'development:{id}:{step}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key like 'development:{id}:%'")).ShouldBe(3);
    }

    [Fact]
    public async Task Missed_due_soon_is_not_sent_late_and_a_recommended_course_gets_no_reminders()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        await Account(e);
        var course = await NewCourse(w.Admin);
        var rec = await NewCourse(w.Admin);
        var mandatory = (await Assign(w.Admin, course, e.Person.Id, dueDays: 1))["id"]!.GetValue<Guid>();
        var recommended = (await Assign(w.Admin, rec, e.Person.Id, "recommended", null))["id"]!.GetValue<Guid>();

        await Daily(KyivAt(Today().AddDays(5), 9, 0));
        (await fx.Sql<string>($"select status from develop.reminder_step where assignment_id = '{mandatory}' and step = 'due_soon'")).ShouldBe(ReminderStatuses.SkippedLate);
        (await Count($"develop.reminder_step where assignment_id = '{mandatory}' and step = 'overdue'")).ShouldBe(1);
        (await Count($"develop.reminder_step where assignment_id = '{recommended}' and step <> 'assigned'")).ShouldBe(0);
    }

    [Fact]
    public async Task Employment_end_cancels_and_a_transfer_moves_the_assignment_to_the_new_scope()
    {
        await using var w = await NewWorld();
        var leaving = await NewEmployee(w);
        var moving = await NewEmployee(w);
        var course = await NewCourse(w.Admin);
        var a1 = (await Assign(w.Admin, course, leaving.Person.Id))["id"]!.GetValue<Guid>();
        var a2 = (await Assign(w.Admin, course, moving.Person.Id))["id"]!.GetValue<Guid>();

        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{leaving.Employment.Id}'");
        var newUnit = await w.Org.Unit(w.Other, w.Pos, 1m);
        await fx.Exec($"update org.employment set staffing_unit_id = '{newUnit.Id}' where id = '{moving.Employment.Id}'");
        await Daily(KyivAt(Today(), 9, 0));

        (await fx.Sql<string>($"select status from develop.assignment where id = '{a1}'")).ShouldBe("cancelled");
        (await fx.Sql<string>($"select cancel_reason from develop.assignment where id = '{a1}'")).ShouldBe(CancelReasons.EmploymentEnded);
        (await fx.Sql<Guid>($"select department_id from develop.assignment where id = '{a2}'")).ShouldBe(w.Other.Id);
        (await w.Manager.Get($"{Api}/people/{moving.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.ForeignManager.Get($"{Api}/people/{moving.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Stub_adapter_enrols_pending_assignments_and_failures_raise_an_inbox_item_for_the_administrator()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var source = $"it{Guid.NewGuid():N}"[..10];
        await using var factory = WithLms(w, source);
        var admin = ClientOn(factory, w.AdminUser);

        var report = await admin.Read<JsonNode>(await admin.Post($"{Api}/lms/pull"));
        report["created"]!.GetValue<int>().ShouldBe(12);
        var courseId = await fx.Sql<Guid>($"select id from develop.course where source = 'lms:{source}' and ext_ref = 'LMS-001'");
        var id = (await Assign(admin, courseId, e.Person.Id))["id"]!.GetValue<Guid>();
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{id}'")).ShouldBe(EnrolStatuses.Pending);

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{id}'")).ShouldBe(EnrolStatuses.Enrolled);

        // Збій заглушки: після першої невдалої спроби (поріг 1) запис «failed» і вхідна дія адміністратору навчання.
        await using var failing = WithLms(w, source, failures: "always");
        var other = await NewEmployee(w);
        var failedId = (await Assign(ClientOn(failing, w.AdminUser), courseId, other.Person.Id))["id"]!.GetValue<Guid>();
        await WithSetting("development.lms.push-alert-after", "1", async () =>
        {
            using var scope = failing.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
        });
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{failedId}'")).ShouldBe(EnrolStatuses.Failed);
        (await InboxKeys(w.Admin)).ShouldContain("development.lms-attention:enrol");
    }

    [Fact]
    public async Task Without_a_learner_key_the_record_is_flagged_and_the_manual_export_marks_done_with_an_access_log_entry()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var source = $"it{Guid.NewGuid():N}"[..10];
        await using var factory = WithLms(w, source, adapter: "manual");
        var admin = ClientOn(factory, w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..8];
        await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build([new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс ручний")], null), "c.xlsx"));
        var courseId = await fx.Sql<Guid>($"select id from develop.course where source = 'lms:{source}'");
        var id = (await Assign(admin, courseId, e.Person.Id))["id"]!.GetValue<Guid>();

        var exported = await admin.Get($"{Api}/lms/pending-enrolments.xlsx");
        exported.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await exported.Content.ReadAsByteArrayAsync()).Length.ShouldBeGreaterThan(100);
        (await Count("audit.access_log where entity_type = 'learning_pending_export' and action = 'export'")).ShouldBeGreaterThanOrEqualTo(1);

        var marked = await admin.Read<JsonNode>(await admin.Post($"{Api}/lms/enrolments/mark-done", new { ids = new[] { id } }));
        marked["marked"]!.GetValue<int>().ShouldBe(1);
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{id}'")).ShouldBe(EnrolStatuses.Enrolled);
        (await w.Manager.Get($"{Api}/lms/pending-enrolments.xlsx")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Weekly_digest_email_carries_counts_and_never_names_or_course_titles()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var course = await NewCourse(w.Admin, "Секретна назва курсу для листа");
        var made = (await Assign(w.Admin, course, e.Person.Id, dueDays: 3))["id"]!.GetValue<Guid>();
        await fx.Exec($"update develop.assignment set due_on = '{Today().AddDays(-2):yyyy-MM-dd}' where id = '{made}'");

        using (var scope = fx.Factory.Services.CreateScope())
            (await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunWeekly()).ShouldBeGreaterThanOrEqualTo(1);
        await Deliver();

        var key = $"development:digest:{w.ManagerUser.Id}:%";
        (await Count($"notify.email_outbox where dedupe_key like '{key}'")).ShouldBe(1);
        var mail = await fx.Sql<string>($"select coalesce(subject,'') || ' ' || coalesce(body,'') as \"Value\" from notify.email_outbox where dedupe_key like '{key}'");
        mail.ShouldNotContain("Навчальний");
        mail.ShouldNotContain("Секретна");
        mail.ShouldContain("Цей лист сформовано автоматично.");

        // Події не несуть назв курсів, оцінок і імен.
        (await Count("platform.outbox_message where type like 'development.%' and (payload::text like '%Секретна%' or payload::text like '%Навчальний%')")).ShouldBe(0);
    }

    [Fact]
    public async Task Retention_erases_personal_learning_data_after_the_exit_period_and_purged_cleans_notifications()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        await Account(e);
        var course = await NewCourse(w.Admin);
        var id = (await Assign(w.Admin, course, e.Person.Id))["id"]!.GetValue<Guid>();
        await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today(), score = 90m, note = "Вигадана примітка" });
        await fx.Exec($"update org.employment set end_date = '{Today().AddYears(-5):yyyy-MM-dd}' where id = '{e.Employment.Id}'");
        await Deliver();
        (await Count($"notify.inbox_item where dedupe_key like 'development:{id}:%'")).ShouldBeGreaterThan(0);

        using (var scope = fx.Factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunRetention();
        await Deliver();

        (await Count($"develop.assignment where person_id = '{e.Person.Id}'")).ShouldBe(0);
        (await Count($"develop.completion where person_id = '{e.Person.Id}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'development:{id}:%'")).ShouldBe(0);
        (await Count($"develop.course where id = '{course}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Sync_toggle_is_locked_for_manual_and_the_host_refuses_a_stub_without_the_flag()
    {
        await using var w = await NewWorld();
        var guardType = fx.Factory.Services.GetServices<Hrm.Platform.Features.IFeatureGuard>().Single(g => g.GetType().Name == "LmsFeatureGuard").GetType();
        var empty = new ConfigurationBuilder().Build();
        var manual = (Hrm.Platform.Features.IFeatureGuard)Activator.CreateInstance(guardType, empty, new FakeEnvironment("Production"))!;
        (await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => manual.EnsureCanEnable(DevelopmentFeatureKeys.LmsSync))).Code.ShouldBe("lms_sync_manual");
        await manual.EnsureCanEnable(DevelopmentFeatureKeys.Reminders);
        var production = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Development:Lms:Adapter"] = "stub", ["Development:Lms:AllowStub"] = "true" }).Build();
        var stub = (Hrm.Platform.Features.IFeatureGuard)Activator.CreateInstance(guardType, production, new FakeEnvironment("Production"))!;
        (await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => stub.EnsureCanEnable(DevelopmentFeatureKeys.LmsSync))).Code.ShouldBe("lms_sync_stub_forbidden");
        var moodle = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Development:Lms:Adapter"] = "moodle" }).Build();
        var m = (Hrm.Platform.Features.IFeatureGuard)Activator.CreateInstance(guardType, moodle, new FakeEnvironment("Local"))!;
        (await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => m.EnsureCanEnable(DevelopmentFeatureKeys.LmsSync))).Code.ShouldBe("lms_sync_not_implemented");

        await using var noFlag = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Development:Lms:Adapter", "stub").UseSetting("Development:Lms:AllowStub", "false"));
        var failure = Should.Throw<Exception>(() => _ = noFlag.Server);
        Flatten(failure).Any(x => x.Message.Contains("AllowStub")).ShouldBeTrue();
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException) yield return e;
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Hrm.Tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
