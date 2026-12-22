using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 3 (ТЗ 8), PR 5: факт заходу (відповідальний, керівник, адміністратор), проходження без дублів, виправлення й закритий місяць;
/// місцеві інструктажі — поіменно в області й кількістю поза системою. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentEventFactTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Events = Api + "/events";
    private const string Briefings = Api + "/briefings";

    private sealed record Setup(Guid Course, Guid Event, ApiClient Trainer, Employee A, Employee B);

    /// <summary>Захід сьогодні (час уже минув або ще ні — факт дозволено за датою) з двома учасниками.</summary>
    private Task<Setup> Prepare(World w, params Employee[] participants) => Prepare(w, null, -1, participants);

    private async Task<Setup> Prepare(World w, Guid? known, int inDays, params Employee[] participants)
    {
        var course = known ?? await NewCourse(w.Admin, "Вигаданий факт " + Guid.NewGuid().ToString("N")[..6]);
        var trainer = await NewEmployee(w);
        var (_, client) = await Account(trainer);
        var people = participants.Length > 0 ? participants : [await NewEmployee(w), await NewEmployee(w)];
        var day = Today().AddDays(inDays);
        var r = await w.Admin.Post(Events, new
        {
            courseId = course, title = (string?)null, startsAt = KyivAt(day, 9, 0), endsAt = KyivAt(day, 13, 0), location = "Клас", onlineLinkText = (string?)null,
            responsiblePersonId = trainer.Person.Id, capacity = 5, enterpriseId = w.Org.EnterpriseId
        });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var ev = (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = people.Select(p => p.Person.Id) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return new Setup(course, ev, client, people[0], people[^1]);
    }

    private static async Task<JsonNode> Form(ApiClient c, Guid ev) => await c.GetJson($"{Events}/{ev}/fact");

    private static async Task<HttpResponseMessage> Send(ApiClient c, Guid ev, DateOnly on, Guid[] attended, Guid[]? extra = null, decimal hours = 4m, uint? version = null) =>
        await c.Put($"{Events}/{ev}/fact", new { actualDate = on, actualDurationHours = hours, attended, extra, version = version ?? (await Form(c, ev))["event"]!["version"]!.GetValue<uint>() });

    private Task<int> Completions(Setup s, Employee e, string and = "true") =>
        Count($"develop.completion where course_id = '{s.Course}' and person_id = '{e.Person.Id}' and {and}");

    private Task<string> Assignment(Setup s, Employee e) =>
        fx.Sql<string>($"select status from develop.assignment where course_id = '{s.Course}' and person_id = '{e.Person.Id}' order by assigned_at desc limit 1");

    [Fact]
    public async Task Responsible_records_the_fact_and_a_correction_takes_back_what_was_wrong()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            foreach (var e in new[] { s.A, s.B })
            {
                (await w.Admin.Post($"{Api}/assignments", new { courseId = s.Course, personId = e.Person.Id, kind = "mandatory" })).EnsureSuccessStatusCode();
                await fx.Exec($"update develop.assignment set assigned_at = now() - interval '20 days' where course_id = '{s.Course}' and person_id = '{e.Person.Id}'");
            }
            var walkIn = await NewEmployee(w);
            var day = Today().AddDays(-1);

            var first = await Send(s.Trainer, s.Event, day, [s.A.Person.Id], [walkIn.Person.Id]);
            first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
            var dto = await s.Trainer.Read<JsonNode>(first);
            dto["event"]!["status"]!.GetValue<string>().ShouldBe("done");
            dto["event"]!["participantsCount"]!.GetValue<int>().ShouldBe(2, "незапланований не займає місця серед запланованих");
            dto["event"]!["attendedCount"]!.GetValue<int>().ShouldBe(2);
            (await Completions(s, s.A, $"source = 'event' and ext_ref = '{s.Event}' and hours = 4")).ShouldBe(1);
            (await Completions(s, walkIn)).ShouldBe(1);
            (await Completions(s, s.B)).ShouldBe(0);
            (await Assignment(s, s.A)).ShouldBe("completed");
            (await Assignment(s, s.B)).ShouldBe("assigned");

            // Повтор того самого не дублює.
            (await Send(s.Trainer, s.Event, day, [s.A.Person.Id, walkIn.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(s, s.A)).ShouldBe(1);

            // Виправлення: був B, а не A; незапланованого не було; інша дата й тривалість.
            (await Send(s.Trainer, s.Event, day.AddDays(-1), [s.B.Person.Id], hours: 3m)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(s, s.A)).ShouldBe(0);
            (await Completions(s, walkIn)).ShouldBe(0);
            (await Completions(s, s.B, $"completed_on = '{day.AddDays(-1):yyyy-MM-dd}' and hours = 3")).ShouldBe(1);
            (await Assignment(s, s.A)).ShouldBe("assigned");
            (await Assignment(s, s.B)).ShouldBe("completed");
            (await Form(s.Trainer, s.Event))["participants"]!.AsArray().Count.ShouldBe(2, "незапланований вилучений");

            // Наступний захід на ту саму дату не змінити «чужою» версією.
            (await Send(s.Trainer, s.Event, day, [s.A.Person.Id], version: 1)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        });
    }

    [Fact]
    public async Task Existing_completion_of_the_same_day_is_not_duplicated_and_survives_a_correction()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            var day = Today().AddDays(-1);
            (await w.Admin.Post($"{Api}/completions", new { courseId = s.Course, personId = s.A.Person.Id, completedOn = day })).EnsureSuccessStatusCode();
            (await Send(s.Trainer, s.Event, day, [s.A.Person.Id, s.B.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(s, s.A)).ShouldBe(1);
            (await Send(s.Trainer, s.Event, day, [s.B.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(s, s.A, "source = 'manual'")).ShouldBe(1, "ручне проходження — не з цього заходу");
        });
    }

    private async Task Assign(Setup s, World w, Employee e)
    {
        (await w.Admin.Post($"{Api}/assignments", new { courseId = s.Course, personId = e.Person.Id, kind = "mandatory" })).EnsureSuccessStatusCode();
        await fx.Exec($"update develop.assignment set assigned_at = now() - interval '20 days' where course_id = '{s.Course}' and person_id = '{e.Person.Id}'");
    }

    [Fact]
    public async Task Completion_proved_by_another_event_or_taken_by_a_manual_closure_survives_a_correction()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var day = Today().AddDays(-1);
            var a = await NewEmployee(w);
            var b = await NewEmployee(w);
            var first = await Prepare(w, a, b);
            var second = await Prepare(w, first.Course, -1, a, b);
            await Assign(first, w, a);
            foreach (var s in new[] { first, second }) (await Send(s.Trainer, s.Event, day, [a.Person.Id, b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Send(first.Trainer, first.Event, day, [b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(first, a, $"ext_ref = '{second.Event}'")).ShouldBe(1, "людина була на другому заході того самого дня");
            (await Assignment(first, a)).ShouldBe("completed");
            (await Send(second.Trainer, second.Event, day, [b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(first, a)).ShouldBe(0);
            (await Assignment(first, a)).ShouldBe("assigned");

            // Адміністратор закрив призначення вручну тією ж датою: далі це ручне проходження.
            (await Send(first.Trainer, first.Event, day, [a.Person.Id, b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            await fx.Exec($"update develop.assignment set status = 'assigned', completed_on = null, completion_id = null, completion_source = null where course_id = '{first.Course}' and person_id = '{a.Person.Id}'");
            var id = await fx.Sql<Guid>($"select id from develop.assignment where course_id = '{first.Course}' and person_id = '{a.Person.Id}'");
            (await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = day })).EnsureSuccessStatusCode();
            (await Send(first.Trainer, first.Event, day, [b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(first, a, "source = 'manual'")).ShouldBe(1);
            (await Assignment(first, a)).ShouldBe("completed");
        });
    }

    [Fact]
    public async Task Repeated_assignment_replaces_the_one_reopened_by_a_correction()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            var day = Today().AddDays(-1);
            await Assign(s, w, s.A);
            (await Send(s.Trainer, s.Event, day, [s.A.Person.Id, s.B.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await w.Admin.Post($"{Api}/assignments", new { courseId = s.Course, personId = s.A.Person.Id, kind = "mandatory" })).EnsureSuccessStatusCode();
            var r = await Send(s.Trainer, s.Event, day, [s.B.Person.Id]);
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await Assignment(s, s.A)).ShouldBe("assigned");
            (await Count($"develop.assignment where course_id = '{s.Course}' and person_id = '{s.A.Person.Id}' and status = 'cancelled' and cancel_reason = 'replaced'")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Lms_confirmation_outlives_the_fact()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var source = $"it{Guid.NewGuid():N}"[..10];
            var lms = ClientOn(WithLms(w, source, adapter: "manual"), w.AdminUser);
            var ext = $"X{Guid.NewGuid():N}"[..8];
            var rows = new[] { new LmsWorkbook.CourseRow(ext, "Вигаданий курс LMS") };
            (await lms.PostFile($"{Api}/lms/import", LmsWorkbook.Build(rows, null), "c.xlsx")).EnsureSuccessStatusCode();
            var course = await fx.Sql<Guid>($"select id from develop.course where source = 'lms:{source}' and ext_ref = '{ext}'");
            var a = await NewEmployee(w);
            var b = await NewEmployee(w);
            var s = await Prepare(w, course, -1, a, b);
            var day = Today().AddDays(-1);
            (await Send(s.Trainer, s.Event, day, [a.Person.Id, b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await lms.PostFile($"{Api}/lms/import", LmsWorkbook.Build(rows, [new LmsWorkbook.CompletionRow(ext, a.Person.ExtRef, day.ToString("yyyy-MM-dd"), "90")]), "d.xlsx")).EnsureSuccessStatusCode();
            (await Send(s.Trainer, s.Event, day, [b.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Completions(s, a, "lms_confirmed_at is not null and score = 90")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Wrong_fact_can_be_withdrawn_and_a_manager_cannot_close_a_future_event()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, null, 20);
            await Assign(s, w, s.A);
            (await w.Manager.Get($"{Events}/{s.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, "захід ще не почався");
            (await w.Manager.GetJson($"{Events}/{s.Event}"))["canRecordFact"]!.GetValue<bool>().ShouldBeFalse();
            var walkIn = await NewEmployee(w);
            (await Send(s.Trainer, s.Event, Today(), [s.A.Person.Id], [walkIn.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK, "відповідальний провів раніше");
            (await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var version = (await Form(s.Trainer, s.Event))["event"]!["version"]!.GetValue<uint>();
            (await w.Manager.Delete($"{Events}/{s.Event}/fact?version={version}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await s.Trainer.Delete($"{Events}/{s.Event}/fact?version=1")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var r = await s.Trainer.Delete($"{Events}/{s.Event}/fact?version={version}");
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var dto = await s.Trainer.Read<JsonNode>(r);
            dto["event"]!["status"]!.GetValue<string>().ShouldBe("planned");
            dto["participants"]!.AsArray().Select(p => p!["attended"]).ShouldAllBe(x => x == null);
            dto["participants"]!.AsArray().Count.ShouldBe(2);
            (await Count($"develop.completion where course_id = '{s.Course}'")).ShouldBe(0);
            (await Assignment(s, s.A)).ShouldBe("assigned");
            (await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        });
    }

    [Fact]
    public async Task Parallel_facts_leave_one_completion_per_person()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            await s.Trainer.EnsureAntiforgery();
            var version = (await Form(s.Trainer, s.Event))["event"]!["version"]!.GetValue<uint>();
            var all = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send(s.Trainer, s.Event, Today().AddDays(-1), [s.A.Person.Id, s.B.Person.Id], version: version)));
            all.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
            all.Count(r => r.StatusCode == HttpStatusCode.Conflict).ShouldBe(3);
            (await Count($"develop.completion where course_id = '{s.Course}'")).ShouldBe(2);
        });
    }

    [Fact]
    public async Task Wrong_facts_are_refused()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            var stranger = await NewEmployee(w);
            var day = Today().AddDays(-1);
            async Task Refused(Task<HttpResponseMessage> call, HttpStatusCode code, string error)
            {
                var r = await call;
                r.StatusCode.ShouldBe(code);
                (await r.Content.ReadAsStringAsync()).ShouldContain(error);
            }
            await Refused(Send(s.Trainer, s.Event, Today().AddDays(1), [s.A.Person.Id]), HttpStatusCode.UnprocessableEntity, "date_in_future");
            await Refused(Send(s.Trainer, s.Event, day.AddDays(-40), [s.A.Person.Id]), HttpStatusCode.UnprocessableEntity, "date_too_early");
            await Refused(Send(s.Trainer, s.Event, day, []), HttpStatusCode.UnprocessableEntity, "attended_required");
            await Refused(Send(s.Trainer, s.Event, day, [stranger.Person.Id]), HttpStatusCode.UnprocessableEntity, "not_participant");
            await Refused(Send(s.Trainer, s.Event, day, [s.A.Person.Id], hours: 0m), HttpStatusCode.UnprocessableEntity, "duration_invalid");
            await using var other = await OrgData.Create(fx);
            var dept = await other.Dept("Чуже підприємство");
            var unit = await other.Unit(dept, await other.Position("Чужа посада"), 1m);
            var foreigner = await other.Person("Чужинець", "Тест", null);
            await other.Employ(foreigner, unit, Today().AddDays(-100));
            await Refused(Send(s.Trainer, s.Event, day, [s.A.Person.Id], [foreigner.Id]), HttpStatusCode.NotFound, "person_not_found");
            (await s.Trainer.GetJson($"{Events}/{s.Event}/fact/people?q=Чужинець")).AsArray().ShouldBeEmpty();

            // Закритий місяць: виправити вже не можна (крім дня, коли факт збережено).
            (await Send(s.Trainer, s.Event, day, [s.A.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            await fx.Exec($"update develop.training_event set actual_date = '{Today().AddMonths(-3):yyyy-MM-dd}' where id = '{s.Event}'");
            (await Form(s.Trainer, s.Event))["editable"]!.GetValue<bool>().ShouldBeTrue();
            await fx.Exec($"update develop.training_event set fact_at = now() - interval '2 days' where id = '{s.Event}'");
            (await Form(s.Trainer, s.Event))["editable"]!.GetValue<bool>().ShouldBeFalse();
            await Refused(Send(s.Trainer, s.Event, day, [s.B.Person.Id]), HttpStatusCode.Conflict, "fact_locked");
        });
    }

    [Fact]
    public async Task Fact_belongs_to_the_responsible_or_to_whoever_has_all_participants_in_scope()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var inside = await NewEmployee(w);
            var outside = await NewEmployee(w, w.Other);
            var mixed = await Prepare(w, inside, outside);
            var own = await Prepare(w, inside, await NewEmployee(w));
            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
            var (_, plain) = await Account(outside);

            (await w.Manager.Get($"{Events}/{mixed.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, "у заході є люди чужого підрозділу");
            (await w.Manager.Get($"{Events}/{mixed.Event}/fact/people?q=Навч")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrbp.Get($"{Events}/{own.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await plain.Get($"{Events}/{own.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await own.Trainer.Get($"{Events}/{mixed.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.NotFound, "чужий відповідальний");
            (await plain.Put($"{Events}/{own.Event}/fact", new { actualDate = Today(), actualDurationHours = 1, attended = Array.Empty<Guid>(), version = 1 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            (await Send(w.Manager, own.Event, Today().AddDays(-1), [inside.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Send(w.Admin, mixed.Event, Today().AddDays(-1), [outside.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            var narrow = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Dept.Id));
            (await narrow.Get($"{Events}/{mixed.Event}/fact")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
    }

    [Fact]
    public async Task Overdue_fact_reminds_the_responsible_or_the_admin_when_nobody_else_can_be_reached()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w);
            var key = $"development.event-fact:{s.Event}";
            await fx.Exec($"update develop.training_event set starts_at = now() - interval '30 hours', ends_at = now() - interval '23 hours' where id = '{s.Event}'");
            (await InboxKeys(s.Trainer)).ShouldNotContain(key);
            await fx.Exec($"update develop.training_event set ends_at = now() - interval '25 hours' where id = '{s.Event}'");
            (await InboxKeys(s.Trainer)).ShouldContain(key);
            (await InboxKeys(w.Admin)).ShouldNotContain(key);
            await fx.Exec($"update access.\"user\" set is_active = false where employee_id = (select responsible_person_id from develop.training_event where id = '{s.Event}')");
            (await InboxKeys(w.Admin)).ShouldContain(key);
            (await Send(w.Admin, s.Event, Today().AddDays(-1), [s.A.Person.Id])).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await InboxKeys(w.Admin)).ShouldNotContain(key);
        });
    }

    [Fact]
    public async Task Briefing_is_recorded_once_by_name_and_by_number_within_the_scope()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var a = await NewEmployee(w);
            var foreign = await NewEmployee(w, w.Other);
            object Body(Guid dept, Guid[] persons, int outside, DateOnly? on = null, string? topic = "Вигаданий інструктаж") =>
                new { departmentId = dept, courseId = (Guid?)null, topic, heldOn = on ?? Today(), durationHours = 0.5m, personIds = persons, outsideCount = outside };

            var r = await w.Manager.Post(Briefings, Body(w.Dept.Id, [a.Person.Id], 2));
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var b = await w.Manager.Read<JsonNode>(r);
            (b["participantsCount"]!.GetValue<int>(), b["namedCount"]!.GetValue<int>(), b["outsideCount"]!.GetValue<int>()).ShouldBe((3, 1, 2));
            var id = b["id"]!.GetValue<Guid>();
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [a.Person.Id], 2))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await Count($"develop.completion where person_id = '{a.Person.Id}'")).ShouldBe(0, "інструктаж не створює проходження");

            (await w.Manager.Post(Briefings, Body(w.Other.Id, [], 1))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [foreign.Person.Id], 0))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [], 0))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [], 1, Today().AddDays(1)))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [], 1, Today().AddMonths(-3)))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Manager.Post(Briefings, Body(w.Dept.Id, [], 1, topic: " "))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            (await w.Manager.GetJson(Briefings))["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldContain(id);
            (await w.ForeignManager.GetJson(Briefings))["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
            (await w.Manager.GetJson($"{Briefings}/{id}/people"))["items"]!.AsArray().Single()!["personId"]!.GetValue<Guid>().ShouldBe(a.Person.Id);
            (await Count($"audit.access_log where entity_type = 'training_participant' and entity_id = '{a.Person.Id}' and user_id = '{w.ManagerUser.Id}'")).ShouldBe(1);
            (await w.ForeignManager.Get($"{Briefings}/{id}/people")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.ForeignManager.Delete($"{Briefings}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Get(Briefings)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, "право — у ролі керівника (Q-292)");
            (await w.Manager.GetJson($"{Briefings}/people?departmentId={w.Dept.Id}")).AsArray().Select(x => x!["personId"]!.GetValue<Guid>()).ShouldContain(a.Person.Id);
            (await w.Manager.Get($"{Briefings}/people?departmentId={w.Other.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            (await w.Manager.Delete($"{Briefings}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
            (await Count($"develop.briefing_participant where briefing_id = '{id}'")).ShouldBe(0);
            (await Count("audit.change_log where changes::text like '%Вигаданий інструктаж%'")).ShouldBe(0, "тема — вільний текст");
            (await w.Manager.Post(Briefings, new { departmentId = w.Dept.Id, topic = "Т", heldOn = Today(), durationHours = 0.001m, outsideCount = 1 })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        });
    }
}
