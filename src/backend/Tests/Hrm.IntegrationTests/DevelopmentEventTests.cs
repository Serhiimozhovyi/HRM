using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 3 (ТЗ 8), PR 3: заходи й учасники — створення й зміна, масовий запис з піддерева й з потреби, місткість, повторний учасник,
/// керівник у межах свого піддерева (Q-293), наповнення за підрозділами, права ролей і журнал доступу. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentEventTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Events = Api + "/events";

    private static object Body(Guid course, Guid responsible, int capacity = 5, Guid? enterprise = null, DateOnly? day = null, uint? version = null)
    {
        var d = day ?? Today().AddDays(10);
        return new
        {
            courseId = course, title = "Вигадана група", startsAt = KyivAt(d, 9, 0), endsAt = KyivAt(d, 13, 0), location = "Навчальний клас", onlineLinkText = "Посилання надішле тренер",
            responsiblePersonId = responsible, capacity, enterpriseId = enterprise, version
        };
    }

    private async Task<(Guid Course, Guid Event, Employee Trainer)> NewEvent(World w, int capacity = 5)
    {
        var course = await NewCourse(w.Admin, "Вигаданий захід " + Guid.NewGuid().ToString("N")[..6]);
        var trainer = await NewEmployee(w);
        var r = await w.Admin.Post(Events, Body(course, trainer.Person.Id, capacity, w.Org.EnterpriseId));
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return (course, (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>(), trainer);
    }

    private static async Task<List<Guid>> ParticipantIds(ApiClient client, Guid ev) =>
        (await client.GetJson($"{Events}/{ev}/participants"))["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ToList();

    [Fact]
    public async Task Admin_creates_and_updates_an_event_with_validation_and_concurrency()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (course, ev, trainer) = await NewEvent(w);
            var dto = await w.Admin.GetJson($"{Events}/{ev}");
            dto["status"]!.GetValue<string>().ShouldBe("planned");
            dto["durationHours"]!.GetValue<decimal>().ShouldBe(4m);
            dto["freeSeats"]!.GetValue<int>().ShouldBe(5);
            dto["responsibleName"]!.GetValue<string>().ShouldContain(trainer.Person.LastName);
            var version = dto["version"]!.GetValue<uint>();

            var ok = await w.Admin.Put($"{Events}/{ev}", Body(course, trainer.Person.Id, 8, w.Org.EnterpriseId, version: version));
            ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
            (await w.Admin.Put($"{Events}/{ev}", Body(course, trainer.Person.Id, 8, w.Org.EnterpriseId, version: version))).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var d = Today().AddDays(5);
            (await w.Admin.Post(Events, new { courseId = course, startsAt = KyivAt(d, 10, 0), endsAt = KyivAt(d, 9, 0), responsiblePersonId = trainer.Person.Id, capacity = 3 }))
                .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Admin.Post(Events, Body(course, trainer.Person.Id, 0))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Admin.Post(Events, Body(Guid.NewGuid(), trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            var calendar = await w.Admin.GetJson($"{Api}/calendar?from={d.AddDays(-10):yyyy-MM-dd}&to={d.AddDays(30):yyyy-MM-dd}");
            calendar["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(ev);
        });
    }

    [Fact]
    public async Task Bulk_add_takes_the_subtree_once_per_person_skips_duplicates_and_respects_capacity()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (_, ev, _) = await NewEvent(w, capacity: 3);
            var child = await w.Org.Dept("Дочірній Навчання", w.Dept);
            var a = await NewEmployee(w);
            var b = await NewEmployee(w, child);
            var foreign = await NewEmployee(w, w.Other);

            var r = await w.Admin.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { child.Id } });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await w.Admin.Read<JsonNode>(r))["added"]!.GetValue<int>().ShouldBe(1, await r.Content.ReadAsStringAsync());

            // Друге (тепер основне) місце тієї самої особи в Dept: при записі за Dept вона вже учасник — один раз.
            await w.Org.Employ(b.Person, await w.Org.Unit(w.Dept, w.Pos, 0.5m), Today().AddDays(-50));

            // Повторний запис тієї самої людини — пропуск, не дубль.
            var again = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { b.Person.Id, a.Person.Id } }));
            again["added"]!.GetValue<int>().ShouldBe(1);
            again["skippedExisting"]!.GetValue<int>().ShouldBe(1);
            (await Count($"develop.training_participant where event_id = '{ev}' and person_id = '{b.Person.Id}'")).ShouldBe(1);

            // Місць 3, зайнято 2; Dept і Other дають ще 2 нових (тренер і чужий) — понад вільне місце: нічого не записано.
            var over = await w.Admin.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { w.Dept.Id, w.Other.Id } });
            over.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await over.Content.ReadAsStringAsync()).ShouldContain("capacity_exceeded");
            (await Count($"develop.training_participant where event_id = '{ev}'")).ShouldBe(2);

            (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { foreign.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var fill = await w.Admin.GetJson($"{Events}/{ev}/fill");
            fill["participantsCount"]!.GetValue<int>().ShouldBe(3);
            fill["freeSeats"]!.GetValue<int>().ShouldBe(0);
            fill["rows"]!.AsArray().Sum(x => x!["count"]!.GetValue<int>()).ShouldBe(3);
            fill["rows"]!.AsArray().Select(x => x!["departmentId"]!.GetValue<Guid>()).ShouldContain(w.Other.Id);

            // Адміністратор навчання може записати понад місця, якщо підтвердив (БВ-11: попередження, а не заборона).
            var extra = await NewEmployee(w);
            (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { extra.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var forced = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { extra.Person.Id }, allowOver = true }));
            (forced["added"]!.GetValue<int>(), forced["freeSeats"]!.GetValue<int>()).ShouldBe((1, 0));
            (await w.Admin.GetJson($"{Events}/{ev}/fill"))["freeSeats"]!.GetValue<int>().ShouldBe(0);

            // У журналі змін — лише id, без ПІБ.
            (await Count($"audit.change_log where changes::text like '%{a.Person.LastName}%'")).ShouldBe(0);
        });
    }

    [Fact]
    public async Task Manager_adds_only_own_subtree_people_within_free_seats()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (course, ev, trainer) = await NewEvent(w, capacity: 2);
            var mine = await NewEmployee(w);
            var foreign = await NewEmployee(w, w.Other);

            (await w.Manager.Post(Events, Body(course, trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Put($"{Events}/{ev}", Body(course, trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Post($"{Events}/{ev}/participants", new { personIds = new[] { foreign.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { w.Other.Id } })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Post($"{Events}/{ev}/participants", new { fromNeed = new { calcId = Guid.NewGuid() } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            var r = await w.Manager.Post($"{Events}/{ev}/participants", new { personIds = new[] { mine.Person.Id } });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await w.Manager.Read<JsonNode>(r))["freeSeats"]!.GetValue<int>().ShouldBe(1);
            // Решта піддерева (тренер і ще одна людина) — понад вільне місце.
            await NewEmployee(w);
            (await w.Manager.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { w.Dept.Id } })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            // Підтвердження «понад місця» керівнику не допомагає (Q-293).
            (await w.Manager.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { w.Dept.Id }, allowOver = true })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            // Чужий керівник бачить захід, але не імена людей іншого піддерева; наповнення — «інші» числом.
            (await ParticipantIds(w.ForeignManager, ev)).ShouldBeEmpty();
            var fill = await w.ForeignManager.GetJson($"{Events}/{ev}/fill");
            fill["rows"]!.AsArray().ShouldBeEmpty();
            fill["otherCount"]!.GetValue<int>().ShouldBe(1);
            (await w.ForeignManager.Delete($"{Events}/{ev}/participants/{mine.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            var hits = (await w.Manager.GetJson($"{Events}/people?q={foreign.Person.LastName}")).AsArray();
            hits.ShouldBeEmpty();
            (await w.Manager.GetJson($"{Events}/people?q={mine.Person.LastName}")).AsArray().Select(h => h!["personId"]!.GetValue<Guid>()).ShouldBe([mine.Person.Id]);
            (await w.ForeignManager.GetJson($"{Events}/departments")).AsArray().Select(d => d!["id"]!.GetValue<Guid>()).ShouldBe([w.Other.Id]);

            (await ParticipantIds(w.Manager, ev)).ShouldBe([mine.Person.Id]);
            (await w.Manager.Delete($"{Events}/{ev}/participants/{mine.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await w.Manager.GetJson($"{Events}/{ev}"))["freeSeats"]!.GetValue<int>().ShouldBe(2);
        });
    }

    [Fact]
    public async Task Admin_adds_people_from_the_annual_need_of_the_event_course()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (course, ev, _) = await NewEvent(w, capacity: 50);
            await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, periodicityMonths = 12, enterpriseIds = new[] { w.Org.EnterpriseId } });
            var a = await NewEmployee(w);
            var b = await NewEmployee(w, w.Other);
            var calc = (await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/needs", new { year = Today().Year, courseId = course })))["id"]!.GetValue<Guid>();
            var jobs = Jobs(fx.Factory, out var scope);
            await using (scope) await jobs.RunNeed();

            var r = await w.Admin.Post($"{Events}/{ev}/participants", new { fromNeed = new { calcId = calc, enterpriseId = w.Org.EnterpriseId } });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var ids = await ParticipantIds(w.Admin, ev);
            ids.ShouldContain(a.Person.Id);
            ids.ShouldContain(b.Person.Id);

            // У потребі видно, скільки людей уже в групах: решта ще без групи.
            var late = await NewEmployee(w);
            await fx.Exec($"insert into develop.need_person (id, created_at, calc_id, course_id, person_id, enterprise_id, department_id) values (gen_random_uuid(), now(), '{calc}', '{course}', '{late.Person.Id}', '{w.Org.EnterpriseId}', '{w.Dept.Id}')");
            var need = (await w.Admin.GetJson($"{Api}/needs/{calc}"))["rows"]!.AsArray().Single(x => x!["enterpriseId"]!.GetValue<Guid>() == w.Org.EnterpriseId)!;
            need["enrolledCount"]!.GetValue<int>().ShouldBe(ids.Count(i => i != late.Person.Id));
        });
    }

    [Fact]
    public async Task Hrbp_reads_with_access_log_and_cannot_write_employee_gets_403()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (course, ev, trainer) = await NewEvent(w);
            var p = await NewEmployee(w);
            (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { p.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);

            var hrbpUser = await fx.CreateUser("hrbp", ScopeKind.All, null);
            var hrbp = fx.ClientFor(hrbpUser);
            (await hrbp.Get($"{Events}/{ev}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await hrbp.Get($"{Events}/{ev}/fill")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await ParticipantIds(hrbp, ev)).ShouldBe([p.Person.Id]);
            (await Count($"audit.access_log where entity_type = 'training_participant' and entity_id = '{p.Person.Id}' and user_id = '{hrbpUser.Id}'")).ShouldBe(1);
            (await hrbp.Post(Events, Body(course, trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrbp.Post($"{Events}/{ev}/participants", new { personIds = new[] { p.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrbp.Delete($"{Events}/{ev}/participants/{p.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
            (await employee.Get(Events)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await employee.Get($"{Events}/{ev}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await employee.Get($"{Events}/{ev}/participants")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await employee.Post($"{Events}/{ev}/participants", new { personIds = new[] { p.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await employee.Get($"{Api}/calendar")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
    }

    [Theory]
    [InlineData("hr_admin", true, false)]
    [InlineData("hrbp", true, false)]
    [InlineData("hiring_manager", false, true)]
    public async Task Readers_see_events_and_needs_by_role_but_cannot_write(string role, bool readsNeeds, bool enrolls)
    {
        // Рішення 2026-12-14 (Q-318): «Заходи» — hr_admin, hrbp, hiring_manager; «Потреба» — hr_admin, hrbp; лише наявні дозволи.
        // hiring_manager має development.events.fact — запис людей свого піддерева (Q-293) йому лишається, тут не перевіряється.
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var (course, ev, trainer) = await NewEvent(w);
            var p = await NewEmployee(w);
            var reader = fx.ClientFor(await fx.CreateUser(role, ScopeKind.All, null));
            (await reader.Get(Events)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await reader.Get($"{Events}/{ev}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await reader.Get($"{Api}/needs")).StatusCode.ShouldBe(readsNeeds ? HttpStatusCode.OK : HttpStatusCode.Forbidden);

            (await reader.Post(Events, Body(course, trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await reader.Put($"{Events}/{ev}", Body(course, trainer.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await reader.Post($"{Api}/needs", new { year = Today().Year, courseId = course })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            if (!enrolls)
            {
                (await reader.Post($"{Events}/{ev}/participants", new { personIds = new[] { p.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                (await reader.Delete($"{Events}/{ev}/participants/{p.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }
        });
    }

    [Fact]
    public async Task Foreign_enterprise_manager_gets_404_and_scoped_readers_see_only_their_people()
    {
        await using var w = await NewWorld();
        await using var foreignOrg = await OrgData.Create(fx);
        var foreignDept = await foreignOrg.Dept("Інше підприємство Навчання");
        await WithEvents(true, async () =>
        {
            var (_, ev, _) = await NewEvent(w, capacity: 10);
            var mine = await NewEmployee(w);
            var other = await NewEmployee(w, w.Other);
            var otherTwo = await NewEmployee(w, w.Other);
            (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { mine.Person.Id, other.Person.Id, otherTwo.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Керівник іншого підприємства: захід підприємства світу — 404 скрізь.
            var stranger = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, foreignDept.Id));
            (await stranger.Get($"{Events}/{ev}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.Get($"{Events}/{ev}/participants")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.Get($"{Events}/{ev}/fill")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.Post($"{Events}/{ev}/participants", new { departmentIds = new[] { foreignDept.Id } })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.GetJson($"{Events}?from={Today():yyyy-MM-dd}&to={Today().AddDays(30):yyyy-MM-dd}"))["items"]!.AsArray()
                .Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(ev);

            // Керівник Dept: поіменно — лише свої; наповнення — 2 «інших» без назв.
            var names = await (await w.Manager.Get($"{Events}/{ev}/participants")).Content.ReadAsStringAsync();
            names.ShouldContain(mine.Person.LastName);
            names.ShouldNotContain(other.Person.LastName);
            names.ShouldNotContain(otherTwo.Person.LastName);
            var fill = await w.Manager.GetJson($"{Events}/{ev}/fill");
            fill["rows"]!.AsArray().Select(r => r!["departmentId"]!.GetValue<Guid>()).ShouldBe([w.Dept.Id]);
            fill["rows"]!.AsArray()[0]!["count"]!.GetValue<int>().ShouldBe(1);
            fill["otherCount"]!.GetValue<int>().ShouldBe(2);
            fill["participantsCount"]!.GetValue<int>().ShouldBe(3);
            (await w.ForeignManager.GetJson($"{Events}/{ev}/fill"))["otherCount"]!.GetValue<int>().ShouldBe(1);

            // Пошук і підрозділи — лише область запису.
            (await w.Manager.GetJson($"{Events}/people?q={other.Person.LastName}")).AsArray().ShouldBeEmpty();
            (await w.ForeignManager.GetJson($"{Events}/people?q={other.Person.LastName}")).AsArray().Select(h => h!["personId"]!.GetValue<Guid>()).ShouldBe([other.Person.Id]);
            var deps = (await w.Manager.GetJson($"{Events}/departments")).AsArray().Select(d => d!["id"]!.GetValue<Guid>()).ToList();
            deps.ShouldContain(w.Dept.Id);
            deps.ShouldNotContain(w.Other.Id);
            deps.ShouldNotContain(foreignDept.Id);
            (await stranger.GetJson($"{Events}/departments")).AsArray().Select(d => d!["id"]!.GetValue<Guid>()).ShouldBe([foreignDept.Id]);
        });
    }

    [Fact]
    public async Task Events_answer_404_while_the_toggle_is_off()
    {
        await using var w = await NewWorld();
        await WithEvents(false, async () =>
        {
            (await w.Admin.Get(Events)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Get($"{Api}/calendar")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }
}
