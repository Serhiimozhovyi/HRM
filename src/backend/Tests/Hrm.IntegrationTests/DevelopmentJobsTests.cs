using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        (await Count(Steps("overdue"))).ShouldBe(1, "о 00:01 за Києвом настав наступний день після дедлайну");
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
    public async Task Mark_done_by_export_touches_only_the_rows_of_that_file_and_the_manual_adapter_never_pushes()
    {
        await using var w = await NewWorld();
        var first = await NewEmployee(w);
        var second = await NewEmployee(w);
        var late = await NewEmployee(w);
        var source = $"it{Guid.NewGuid():N}"[..10];
        await using var factory = WithLms(w, source, adapter: "manual");
        var admin = ClientOn(factory, w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..8];
        await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build([new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс вивантаження")], null), "c.xlsx"));
        var courseId = await fx.Sql<Guid>($"select id from develop.course where source = 'lms:{source}'");
        var a1 = (await Assign(admin, courseId, first.Person.Id))["id"]!.GetValue<Guid>();
        var a2 = (await Assign(admin, courseId, second.Person.Id))["id"]!.GetValue<Guid>();

        // Список для вибору рядків: id, курс, особа; без ключа учня; перегляд — у журналі доступу.
        var pending = await admin.GetJson($"{Api}/lms/pending-enrolments?limit=200");
        var listed = pending["items"]!.AsArray().Select(i => i!["assignmentId"]!.GetValue<Guid>()).ToList();
        listed.ShouldContain(a1);
        listed.ShouldContain(a2);
        pending.ToJsonString().ShouldNotContain(first.Person.ExtRef);
        (await Count("audit.access_log where entity_type = 'learning_pending_view' and action = 'view'")).ShouldBeGreaterThanOrEqualTo(1);

        var exported = await admin.Get($"{Api}/lms/pending-enrolments.xlsx");
        exported.StatusCode.ShouldBe(HttpStatusCode.OK);
        var exchangeId = Guid.Parse(exported.Headers.GetValues("X-Lms-Exchange-Id").Single());
        (await Count($"develop.lms_exchange where id = '{exchangeId}' and kind = 'export_pending' and '{a1}' = any(assignment_ids)")).ShouldBe(1);

        // Новий запис після вивантаження в «Внесено в LMS» за цим файлом не потрапляє.
        var a3 = (await Assign(admin, courseId, late.Person.Id))["id"]!.GetValue<Guid>();
        (await admin.Post($"{Api}/lms/enrolments/mark-done", new { })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var marked = await admin.Read<JsonNode>(await admin.Post($"{Api}/lms/enrolments/mark-done", new { exchangeId }));
        marked["marked"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{a1}'")).ShouldBe(EnrolStatuses.Enrolled);
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{a2}'")).ShouldBe(EnrolStatuses.Enrolled);
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{a3}'")).ShouldBe(EnrolStatuses.Pending);

        // Ручний адаптер записувати не вміє: development-sync стан не чіпає (навіть з увімкненим тоглом синхронізації).
        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
        (await fx.Sql<string>($"select lms_enrol_status from develop.assignment where id = '{a3}'")).ShouldBe(EnrolStatuses.Pending);
        (await fx.Sql<int>($"select lms_attempts from develop.assignment where id = '{a3}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_reminder_for_an_assignment_cancelled_before_delivery_is_not_sent()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        await Account(e);
        var course = await NewCourse(w.Admin);
        var id = (await Assign(w.Admin, course, e.Person.Id))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Api}/assignments/{id}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);

        await Deliver();
        (await Count($"notify.email_outbox where dedupe_key = 'development:{id}:assigned'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key = 'development:{id}:assigned'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_unique_conflict_in_the_middle_of_a_bulk_assignment_is_retried_and_the_batch_counts_are_kept()
    {
        await using var w = await NewWorld();
        var dept = await w.Org.Dept("Підрозділ Конфлікт");
        var people = new List<Employee>();
        for (var i = 0; i < 3; i++) people.Add(await NewEmployee(w, dept));
        var course = await NewCourse(w.Admin);
        var other = await NewCourse(w.Admin);
        var seed = (await Assign(w.Admin, other, people[0].Person.Id))["id"]!.GetValue<Guid>();

        // Між читанням наявних і записом сторінки хтось призначає той самий курс першій особі (копія рядка seed з іншим курсом).
        var fired = 0;
        await using var racing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            Decorate<Hrm.Modules.Access.Contracts.IAccessDirectory>(services, inner => new RacingDirectory(inner, async () =>
            {
                if (Interlocked.Exchange(ref fired, 1) == 1) return;
                await fx.Exec($$"""
                    do $$ declare cols text; sel text; begin
                      select string_agg(quote_ident(column_name), ',' order by ordinal_position),
                             string_agg(case column_name when 'id' then 'gen_random_uuid()' when 'course_id' then quote_literal('{{course}}') || '::uuid' else quote_ident(column_name) end, ',' order by ordinal_position)
                        into cols, sel from information_schema.columns where table_schema = 'develop' and table_name = 'assignment';
                      execute format('insert into develop.assignment (%s) select %s from develop.assignment where id = %L', cols, sel, '{{seed}}');
                    end $$;
                    """);
            }))));
        var admin = ClientOn(racing, w.AdminUser);
        var response = await admin.Post($"{Api}/assignments/bulk", new { courseId = course, departmentIds = new[] { dept.Id }, kind = "mandatory", dueDays = 10 });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await admin.Read<JsonNode>(response);
        fired.ShouldBe(1);
        result["created"]!.GetValue<int>().ShouldBe(2);
        result["skippedExisting"]!.GetValue<int>().ShouldBe(1);
        var batch = result["batchId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select created from develop.assignment_batch where id = '{batch}'")).ShouldBe(2);
        (await fx.Sql<int>($"select skipped_existing from develop.assignment_batch where id = '{batch}'")).ShouldBe(1);
        (await Count($"develop.assignment where course_id = '{course}' and status = 'assigned'")).ShouldBe(3);
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, T> wrap) where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.RemoveAll<T>();
        services.Add(new ServiceDescriptor(typeof(T), sp => wrap((T)(original.ImplementationFactory?.Invoke(sp)
            ?? original.ImplementationInstance ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))), original.Lifetime));
    }

    /// <summary>Каталог користувачів, що перед пакетним пошуком облікових записів виконує «гонку» (тест конфлікту масового призначення).</summary>
    private sealed class RacingDirectory(Hrm.Modules.Access.Contracts.IAccessDirectory inner, Func<Task> race) : Hrm.Modules.Access.Contracts.IAccessDirectory
    {
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default) => inner.FindUsersByRole(roleCode, departmentId, ct);
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> FindUsersByPermission(string permission, Guid departmentId, CancellationToken ct = default) => inner.FindUsersByPermission(permission, departmentId, ct);
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> FindUsersByPermissionInAllScope(string permission, CancellationToken ct = default) => inner.FindUsersByPermissionInAllScope(permission, ct);
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) => inner.GetUsers(userIds, ct);
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> GetActiveUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) => inner.GetActiveUsers(userIds, ct);
        public Task<IReadOnlyList<Hrm.Modules.Access.Contracts.UserRef>> SearchUsers(string query, int take, CancellationToken ct = default) => inner.SearchUsers(query, take, ct);
        public Task<DateTimeOffset?> GetCreatedAt(Guid userId, CancellationToken ct = default) => inner.GetCreatedAt(userId, ct);
        public Task<Guid?> FindUserByEmployee(Guid employeeId, CancellationToken ct = default) => inner.FindUserByEmployee(employeeId, ct);

        public async Task<IReadOnlyDictionary<Guid, Guid>> FindUsersByEmployees(IReadOnlyCollection<Guid> employeeIds, CancellationToken ct = default)
        {
            await race();
            return await inner.FindUsersByEmployees(employeeIds, ct);
        }
    }

    [Fact]
    public async Task The_lms_pull_runs_in_a_host_without_the_web_stack_like_the_migrator_seed()
    {
        await using var w = await NewWorld();
        var source = $"it{Guid.NewGuid():N}"[..10];
        var sp = fx.BuildMigrator(new Dictionary<string, string?>
        {
            ["Development:Lms:Adapter"] = "stub", ["Development:Lms:AllowStub"] = "true", ["Development:Lms:Source"] = source, ["Development:Lms:PersonSource"] = w.Org.Source
        });
        await using (var scope = sp.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunLmsPull()).ShouldBeGreaterThanOrEqualTo(12);
        (await Count($"develop.course where source = 'lms:{source}'")).ShouldBe(12);
        fx.Log.Text().ShouldNotContain("Знімок LMS не отримано");
        if (sp is IAsyncDisposable d) await d.DisposeAsync();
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
        // Лист «призначено» доставляється, поки призначення активне (для пройденого чи скасованого нагадування не надсилаються).
        await Deliver();
        (await Count($"notify.inbox_item where dedupe_key like 'development:{id}:%'")).ShouldBeGreaterThan(0);
        await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today(), score = 90m, note = "Вигадана примітка" });
        await fx.Exec($"update org.employment set end_date = '{Today().AddYears(-5):yyyy-MM-dd}' where id = '{e.Employment.Id}'");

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
