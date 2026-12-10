using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 1 (TDD learning-assignments): каталог, призначення, масові, рекомендації керівника, «Моє навчання», командні екрани,
/// імпорт LMS (xlsx і csv), області й дозволи. Дані вигадані; кожен тест створює власні підрозділи, користувачів і курси.
/// </summary>
[Collection("hrm")]
public class DevelopmentTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    [Fact]
    public async Task Admin_creates_a_course_assigns_it_and_the_second_assignment_is_a_conflict()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var course = await NewCourse(w.Admin, defaultDueDays: 14);

        var created = await Assign(w.Admin, course, e.Person.Id, dueDays: 5);
        created["status"]!.GetValue<string>().ShouldBe("assigned");
        created["kind"]!.GetValue<string>().ShouldBe("mandatory");
        created["dueOn"]!.GetValue<string>().ShouldBe(Today().AddDays(5).ToString("yyyy-MM-dd"));

        var again = await w.Admin.Post($"{Api}/assignments", new { courseId = course, personId = e.Person.Id, kind = "mandatory", dueDays = 5 });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("already_assigned");

        (await w.Manager.Post($"{Api}/assignments", new { courseId = course, personId = e.Person.Id, kind = "mandatory", dueDays = 5 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Manager.Post($"{Api}/courses", new { title = "Керівник не створює курси", direction = "soft", format = "online" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await w.Admin.Post($"{Api}/courses/{course}/archive")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var other = await NewEmployee(w);
        var archived = await w.Admin.Post($"{Api}/assignments", new { courseId = course, personId = other.Person.Id, kind = "mandatory", dueDays = 5 });
        archived.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await archived.Code()).ShouldBe("course_archived");
    }

    [Fact]
    public async Task Manager_recommends_only_in_scope_never_mandatory_and_a_foreign_person_is_not_found_for_the_whole_request()
    {
        await using var w = await NewWorld();
        var own = await NewEmployee(w);
        var foreignPerson = await w.Org.Person("Чужий", "Працівник");
        await w.Org.Employ(foreignPerson, await w.Org.Unit(w.Other, w.Pos, 1m), Today().AddDays(-100));
        var course = await NewCourse(w.Admin);

        // Спроба передати kind=mandatory ігнорується: у тілі керівника такого поля немає.
        var ok = await w.Manager.Read<JsonNode>(await w.Manager.Post($"{Api}/team/recommendations", new { courseId = course, personIds = new[] { own.Person.Id }, kind = "mandatory" }));
        ok["created"]!.GetValue<int>().ShouldBe(1);
        var card = await w.Manager.GetJson($"{Api}/people/{own.Person.Id}");
        card["assignments"]!.AsArray().Single()!["kind"]!.GetValue<string>().ShouldBe("recommended");

        var other = await NewEmployee(w);
        var mixed = await w.Manager.Post($"{Api}/team/recommendations", new { courseId = course, personIds = new[] { other.Person.Id, foreignPerson.Id } });
        mixed.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"develop.assignment where person_id = '{other.Person.Id}'")).ShouldBe(0);

        (await w.ForeignManager.Get($"{Api}/people/{own.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager.Get($"{Api}/people/{foreignPerson.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var id = card["assignments"]!.AsArray().Single()!["id"]!.GetValue<Guid>();
        (await w.ForeignManager.Delete($"{Api}/team/recommendations/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager.Delete($"{Api}/team/recommendations/{id}")).IsSuccessStatusCode.ShouldBeTrue();
    }

    [Fact]
    public async Task Bulk_assignment_previews_creates_once_and_skips_existing_on_repeat()
    {
        await using var w = await NewWorld();
        var people = new List<Employee> { await NewEmployee(w), await NewEmployee(w), await NewEmployee(w) };
        var course = await NewCourse(w.Admin);
        await Assign(w.Admin, course, people[0].Person.Id);

        var body = new { courseId = course, departmentIds = new[] { w.Dept.Id }, kind = "mandatory", dueDays = 10 };
        var preview = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/assignments/bulk/preview", body));
        preview["willReceive"]!.GetValue<int>().ShouldBe(2);
        preview["alreadyHave"]!.GetValue<int>().ShouldBe(1);

        var result = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/assignments/bulk", body));
        result["created"]!.GetValue<int>().ShouldBe(2);
        result["skippedExisting"]!.GetValue<int>().ShouldBe(1);
        (await Count($"develop.assignment where course_id = '{course}'")).ShouldBe(3);

        var repeat = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/assignments/bulk", body));
        repeat["created"]!.GetValue<int>().ShouldBe(0);
        repeat["skippedExisting"]!.GetValue<int>().ShouldBe(3);
        (await Count($"develop.assignment where course_id = '{course}'")).ShouldBe(3);

        (await w.Manager.Post($"{Api}/assignments/bulk", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Bulk_over_the_limit_is_rejected_with_a_code()
    {
        await using var w = await NewWorld();
        await NewEmployee(w);
        await NewEmployee(w);
        await NewEmployee(w);
        var course = await NewCourse(w.Admin);
        await WithSetting("development.bulk-max", "2", async () =>
        {
            var response = await w.Admin.Post($"{Api}/assignments/bulk", new { courseId = course, departmentIds = new[] { w.Dept.Id }, kind = "mandatory", dueDays = 10 });
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await response.Code()).ShouldBe("bulk_too_large");
        });
        (await Count($"develop.assignment where course_id = '{course}'")).ShouldBe(0);
    }

    [Fact]
    public async Task My_learning_is_isolated_start_works_only_for_own_recommendations_and_an_unlinked_user_sees_nothing()
    {
        await using var w = await NewWorld();
        var mine = await NewEmployee(w);
        var colleague = await NewEmployee(w);
        var (_, me) = await Account(mine);
        var (_, other) = await Account(colleague);
        var course = await NewCourse(w.Admin);
        var recommended = await NewCourse(w.Admin);
        await Assign(w.Admin, course, mine.Person.Id);
        var rec = await Assign(w.Admin, recommended, mine.Person.Id, "recommended", null);
        var foreign = await Assign(w.Admin, course, colleague.Person.Id);

        var view = await me.GetJson($"{Api}/me");
        view["linked"]!.GetValue<bool>().ShouldBeTrue();
        view["mandatory"]!.AsArray().Count.ShouldBe(1);
        view["recommended"]!.AsArray().Count.ShouldBe(1);
        view["mandatory"]!.AsArray().Single()!["id"]!.GetValue<Guid>().ShouldNotBe(foreign["id"]!.GetValue<Guid>());

        (await me.Post($"{Api}/me/assignments/{foreign["id"]!.GetValue<Guid>()}/start")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await me.Post($"{Api}/me/assignments/{rec["id"]!.GetValue<Guid>()}/start")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await me.GetJson($"{Api}/me"))["recommended"]!.AsArray().Single()!["status"]!.GetValue<string>().ShouldBe("in_progress");
        (await other.Post($"{Api}/me/assignments/{rec["id"]!.GetValue<Guid>()}/start")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var unlinked = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        var empty = await unlinked.GetJson($"{Api}/me");
        empty["linked"]!.GetValue<bool>().ShouldBeFalse();
        empty["mandatory"]!.AsArray().ShouldBeEmpty();
        empty["completed"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Manual_completion_closes_the_assignment_and_the_note_is_stored_encrypted()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var course = await NewCourse(w.Admin);
        var a = await Assign(w.Admin, course, e.Person.Id);
        var id = a["id"]!.GetValue<Guid>();

        var done = await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today(), hours = 2m, score = 91m, note = "Вигадана примітка про проходження" });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        (await done.Content.ReadAsStringAsync()).ShouldContain("completed");
        (await fx.Sql<string>($"select status from develop.assignment where id = '{id}'")).ShouldBe("completed");
        (await fx.Sql<string>($"select note from develop.completion where course_id = '{course}' and person_id = '{e.Person.Id}'")).ShouldStartWith("v1:");

        (await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today().AddDays(3) })).IsSuccessStatusCode.ShouldBeFalse();

        (await Count("audit.change_log where changes::text like '%Вигадана примітка про проходження%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Team_screens_are_scoped_and_reading_a_person_leaves_an_access_log_entry()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var course = await NewCourse(w.Admin);
        var made = await Assign(w.Admin, course, e.Person.Id, dueDays: 3);
        var madeId = made["id"]!.GetValue<Guid>();
        await fx.Exec($"update develop.assignment set due_on = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{madeId}'");

        var team = await w.Manager.GetJson($"{Api}/team");
        team["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ShouldContain(e.Person.Id);
        var summary = await w.Manager.GetJson($"{Api}/team/summary");
        summary["overdue"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        (await w.ForeignManager.GetJson($"{Api}/team"))["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ShouldNotContain(e.Person.Id);

        var before = await Count($"audit.access_log where entity_type = 'learning_person' and entity_id = '{e.Person.Id}' and action = 'view'");
        (await w.Manager.Get($"{Api}/people/{e.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"audit.access_log where entity_type = 'learning_person' and entity_id = '{e.Person.Id}' and action = 'view'")).ShouldBe(before + 1);

        var list = await w.Admin.GetJson($"{Api}/assignments?courseId={course}&overdue=true");
        list["items"]!.AsArray().Count.ShouldBe(1);
        (await w.Manager.Get($"{Api}/assignments")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Import_xlsx_and_csv_give_the_same_result_dry_run_changes_nothing_and_repeat_is_idempotent()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var source = $"it{Guid.NewGuid():N}"[..10];
        var lms = WithLms(w, source, adapter: "manual");
        var admin = ClientOn(lms, w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..8];
        var courses = new[] { new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс один"), new LmsWorkbook.CourseRow($"{ext}-2", "Вигаданий курс два", "soft", "webinar", "1,5") };
        var done = new[] { new LmsWorkbook.CompletionRow($"{ext}-1", e.Person.ExtRef, Today().ToString("yyyy-MM-dd"), "88", "2") };
        var file = LmsWorkbook.Build(courses, done);

        var dry = await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import?dryRun=true", file, "lms.xlsx"));
        dry["dryRun"]!.GetValue<bool>().ShouldBeTrue();
        dry["created"]!.GetValue<int>().ShouldBe(3, "2 курси й 1 проходження");
        (await Count($"develop.course where source = 'lms:{source}'")).ShouldBe(0);
        // Пробний запуск лишає запис у журналі обмінів (поза відкоченою транзакцією).
        (await Count($"develop.lms_exchange where id = '{dry["exchangeId"]!.GetValue<Guid>()}' and status = 'dry_run' and dry_run")).ShouldBe(1);

        var first = await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", file, "lms.xlsx"));
        first["created"]!.GetValue<int>().ShouldBe(3);
        first["errors"]!.AsArray().ShouldBeEmpty();
        (await Count($"develop.course where source = 'lms:{source}'")).ShouldBe(2);
        (await Count($"develop.completion where person_id = '{e.Person.Id}'")).ShouldBe(1);

        var repeat = await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", file, "lms.xlsx"));
        repeat["created"]!.GetValue<int>().ShouldBe(0);
        repeat["unchanged"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
        (await Count($"develop.completion where person_id = '{e.Person.Id}'")).ShouldBe(1);

        // CSV того самого змісту: той самий звіт (курси без змін, проходження без дублів).
        var csv = await admin.PostUpload($"{Api}/lms/import?dataset=courses", Encoding.UTF8.GetBytes(LmsWorkbook.Csv(courses)), "courses.csv", "text/csv");
        var csvReport = await admin.Read<JsonNode>(csv);
        csvReport["created"]!.GetValue<int>().ShouldBe(0);
        csvReport["updated"]!.GetValue<int>().ShouldBe(0);
        var csv2 = await admin.PostUpload($"{Api}/lms/import?dataset=completions", Encoding.UTF8.GetBytes(LmsWorkbook.Csv(done)), "completions.csv", "text/csv");
        (await admin.Read<JsonNode>(csv2))["errors"]!.AsArray().ShouldBeEmpty();
        (await Count($"develop.completion where person_id = '{e.Person.Id}'")).ShouldBe(1);

        (await w.Manager.PostFile($"{Api}/lms/import", file, "lms.xlsx")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Import_reports_row_codes_without_values_and_a_completion_closes_the_matching_assignment()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var source = $"it{Guid.NewGuid():N}"[..10];
        var admin = ClientOn(WithLms(w, source, adapter: "manual"), w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..8];
        var file = LmsWorkbook.Build([new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс")], [
            new LmsWorkbook.CompletionRow($"{ext}-1", e.Person.ExtRef, Today().ToString("yyyy-MM-dd"), "77"),
            new LmsWorkbook.CompletionRow($"{ext}-1", "NO-SUCH-LEARNER", Today().ToString("yyyy-MM-dd")),
            new LmsWorkbook.CompletionRow($"{ext}-1", e.Person.ExtRef, "не дата")]);

        // Курс спершу з'являється імпортом курсів, потім призначаємо й імпортуємо проходження.
        await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build([new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс")], null), "c.xlsx"));
        var courseId = (await fx.Sql<Guid>($"select id from develop.course where source = 'lms:{source}' and ext_ref = '{ext}-1'"));
        var a = await Assign(w.Admin, courseId, e.Person.Id);

        var response = await admin.PostFile($"{Api}/lms/import", file, "lms.xlsx");
        var report = await admin.Read<JsonNode>(response);
        var codes = report["errors"]!.AsArray().Select(x => x!["code"]!.GetValue<string>()).Order().ToList();
        codes.ShouldBe(["bad_date", "learner_not_matched"]);
        var text = report.ToJsonString();
        text.ShouldNotContain("NO-SUCH-LEARNER");
        text.ShouldNotContain("не дата");
        (await fx.Sql<string>($"select status from develop.assignment where id = '{a["id"]!.GetValue<Guid>()}'")).ShouldBe("completed");
    }

    [Fact]
    public async Task Mass_archiving_by_a_snapshot_needs_confirmation()
    {
        await using var w = await NewWorld();
        var source = $"it{Guid.NewGuid():N}"[..10];
        var admin = ClientOn(WithLms(w, source, adapter: "manual"), w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..6];
        var many = Enumerable.Range(1, 30).Select(i => new LmsWorkbook.CourseRow($"{ext}-{i}", $"Вигаданий курс {i}")).ToList();
        (await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build(many, null), "all.xlsx")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var small = LmsWorkbook.Build(many.Take(2), null);
        var blocked = await admin.PostFile($"{Api}/lms/import", small, "small.xlsx");
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Count($"develop.course where source = 'lms:{source}' and status = 'archived'")).ShouldBe(0);
        var refused = JsonNode.Parse(await blocked.Content.ReadAsStringAsync())!["exchangeId"]!.GetValue<Guid>();
        (await Count($"develop.lms_exchange where id = '{refused}' and status = 'refused' and archived = 28")).ShouldBe(1);
        (await admin.GetJson($"{Api}/lms/exchanges"))["items"]!.AsArray().Single(x => x!["id"]!.GetValue<Guid>() == refused)!["status"]!.GetValue<string>().ShouldBe("refused");

        var confirmed = await admin.PostFile($"{Api}/lms/import?confirmArchive=true", small, "small.xlsx");
        (await admin.Read<JsonNode>(confirmed))["archived"]!.GetValue<int>().ShouldBe(28);
    }

    [Fact]
    public async Task A_course_row_with_an_error_is_not_archived_and_a_sheet_without_valid_rows_is_refused()
    {
        await using var w = await NewWorld();
        var source = $"it{Guid.NewGuid():N}"[..10];
        var admin = ClientOn(WithLms(w, source, adapter: "manual"), w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..6];
        var all = Enumerable.Range(1, 3).Select(i => new LmsWorkbook.CourseRow($"{ext}-{i}", $"Вигаданий курс {i}")).ToList();
        (await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build(all, null), "all.xlsx")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Рядок курсу 2 з помилкою формату: курс у знімку є — не архівується й не змінюється.
        var broken = new[] { all[0], all[1] with { Title = "Нова назва з помилкою", Format = "telepathy" }, all[2] };
        var report = await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", LmsWorkbook.Build(broken, null), "broken.xlsx"));
        report["archived"]!.GetValue<int>().ShouldBe(0);
        report["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).ShouldBe(["bad_format"]);
        (await fx.Sql<string>($"select status from develop.course where source = 'lms:{source}' and ext_ref = '{ext}-2'")).ShouldBe("active");
        (await fx.Sql<string>($"select title from develop.course where source = 'lms:{source}' and ext_ref = '{ext}-2'")).ShouldBe("Вигаданий курс 2");

        // Аркуш без жодного правильного рядка — 400 до змін БД (інакше повний знімок заархівував би каталог).
        var invalid = all.Select(c => c with { Format = "telepathy" }).ToList();
        var refused = await admin.PostFile($"{Api}/lms/import?confirmArchive=true", LmsWorkbook.Build(invalid, null), "invalid.xlsx");
        refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).ShouldContain("lms_import_no_valid_courses");
        (await Count($"develop.course where source = 'lms:{source}' and status = 'archived'")).ShouldBe(0);
    }

    [Fact]
    public async Task An_email_shared_by_two_people_matches_only_the_one_with_an_active_employment_otherwise_it_is_ambiguous()
    {
        await using var w = await NewWorld();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var shared = $"shared.{tag}@example.invalid";
        var active = await NewEmployee(w, email: shared);
        var former = await NewEmployee(w, email: shared.ToUpperInvariant());
        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-30):yyyy-MM-dd}' where id = '{former.Employment.Id}'");
        var twin = $"twin.{tag}@example.invalid";
        var t1 = await NewEmployee(w, email: twin);
        var t2 = await NewEmployee(w, email: twin);

        var source = $"it{Guid.NewGuid():N}"[..10];
        await using var lms = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Development:Lms:Source", source);
            b.UseSetting("Development:Lms:UserMatch", "email");
        });
        var admin = ClientOn(lms, w.AdminUser);
        var ext = $"X{Guid.NewGuid():N}"[..8];
        var day = Today().ToString("yyyy-MM-dd");
        var file = LmsWorkbook.Build([new LmsWorkbook.CourseRow($"{ext}-1", "Вигаданий курс email")],
            [new LmsWorkbook.CompletionRow($"{ext}-1", shared, day), new LmsWorkbook.CompletionRow($"{ext}-1", twin, day)]);
        var report = await admin.Read<JsonNode>(await admin.PostFile($"{Api}/lms/import", file, "lms.xlsx"));

        report["errors"]!.AsArray().Select(e => (e!["row"]!.GetValue<int>(), e["code"]!.GetValue<string>())).ShouldBe([(3, "learner_ambiguous")]);
        report.ToJsonString().ShouldNotContain(twin);
        (await Count($"develop.completion where person_id = '{active.Person.Id}'")).ShouldBe(1);
        (await Count($"develop.completion where person_id = '{former.Person.Id}'")).ShouldBe(0);
        (await Count($"develop.completion where person_id in ('{t1.Person.Id}', '{t2.Person.Id}')")).ShouldBe(0);
    }

    [Fact]
    public async Task A_person_card_shows_only_assignments_of_departments_in_the_viewer_scope_and_the_employee_sees_all()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (_, self) = await Account(e);
        var oldCourse = await NewCourse(w.Admin);
        var newCourse = await NewCourse(w.Admin);
        var before = (await Assign(w.Admin, oldCourse, e.Person.Id))["id"]!.GetValue<Guid>();

        // Переведення в чужий підрозділ: старе призначення лишається за старим підрозділом (до щоденної звірки), нове — вже за новим.
        var unit = await w.Org.Unit(w.Other, w.Pos, 1m);
        await fx.Exec($"update org.employment set staffing_unit_id = '{unit.Id}' where id = '{e.Employment.Id}'");
        var after = (await Assign(w.Admin, newCourse, e.Person.Id))["id"]!.GetValue<Guid>();

        static List<Guid> Ids(JsonNode card) => card["assignments"]!.AsArray().Select(a => a!["id"]!.GetValue<Guid>()).ToList();
        Ids(await w.ForeignManager.GetJson($"{Api}/people/{e.Person.Id}")).ShouldBe([after]);
        Ids(await w.Admin.GetJson($"{Api}/people/{e.Person.Id}")).Order().ShouldBe(new[] { before, after }.Order());
        Ids(await self.GetJson($"{Api}/people/{e.Person.Id}")).Order().ShouldBe(new[] { before, after }.Order());
    }

    [Fact]
    public async Task Positions_of_the_scope_are_listed_for_bulk_assignment_without_org_permissions()
    {
        await using var w = await NewWorld();
        await NewEmployee(w);
        var positions = (await w.Admin.GetJson($"{Api}/positions?departmentId={w.Dept.Id}")).AsArray();
        var pos = positions.Single(p => p!["id"]!.GetValue<Guid>() == w.Pos.Id)!;
        pos["name"]!.GetValue<string>().ShouldBe(w.Pos.Name);
        pos["people"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        (await w.Admin.Get($"{Api}/positions")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Manager.Get($"{Api}/positions?departmentId={w.Dept.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Admin.Get("/api/v1/org/staffing-units")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Everything_is_hidden_when_the_module_toggle_is_off()
    {
        await using var w = await NewWorld();
        await WithToggleOff(DevelopmentFeatureKeys.Module, async () =>
        {
            (await w.Admin.Get($"{Api}/courses")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Get($"{Api}/team")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var tile = await w.Manager.GetJson("/api/v1/manager/summary");
            tile["learning"].ShouldBeNull();
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var jobs = scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>();
            (await jobs.RunDaily()).ShouldBe(0);
            (await jobs.RunSync()).ShouldBe(0);
            (await jobs.RunWeekly()).ShouldBe(0);
        });
    }

    [Fact]
    public async Task Sample_file_from_deploy_imports_without_errors_and_matches_the_org_sample()
    {
        var path = SampleFile.Path("lms-import.xlsx");
        if (Environment.GetEnvironmentVariable("GENERATE_SAMPLES") == "1") await File.WriteAllBytesAsync(path, LmsWorkbook.Sample());
        File.Exists(path).ShouldBeTrue($"Немає {path}. Згенеруйте: GENERATE_SAMPLES=1 dotnet test");

        var tag = Guid.NewGuid().ToString("N")[..6];
        var orgSource = $"file:lmssample-{tag}";
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        (await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source={orgSource}", OrgWorkbook.Sample(forDeploy: true), "org.xlsx")))["sheets"].ShouldNotBeNull();

        await using var lms = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Development:Lms:Source", $"it{tag}");
            b.UseSetting("Development:Lms:PersonSource", orgSource);
        });
        var user = await fx.CreateUser("learning_admin", ScopeKind.All, null);
        var client = ClientOn(lms, user);
        var report = await client.Read<JsonNode>(await client.PostFile($"{Api}/lms/import?dryRun=true", await File.ReadAllBytesAsync(path), "lms-import.xlsx"));
        report["errors"]!.AsArray().ShouldBeEmpty();
        report["created"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(12);
    }
}
