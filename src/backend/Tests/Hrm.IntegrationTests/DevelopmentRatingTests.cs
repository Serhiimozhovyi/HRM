using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Оцінка навчання (БВ-3): хто може оцінити, поріг показу, жодних авторів, шифрування коментаря, одне нагадування, тогл. Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentRatingTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Secret = "Вигаданий коментар про практику";

    private sealed record Setup(Guid Course, Guid Event, Employee Trainer, ApiClient TrainerClient, List<(Employee E, TestUser User, ApiClient Client)> People, Employee Absent, ApiClient AbsentClient);

    /// <summary>Проведений учора захід: <paramref name="count"/> присутніх з обліковими записами й один відсутній.</summary>
    private async Task<Setup> Held(World w, int count)
    {
        var course = await NewCourse(w.Admin, "Вигадана оцінка " + Guid.NewGuid().ToString("N")[..6]);
        var trainer = await NewEmployee(w);
        var (_, trainerClient) = await Account(trainer);
        var people = new List<(Employee, TestUser, ApiClient)>();
        for (var i = 0; i < count; i++)
        {
            var e = await NewEmployee(w);
            var (user, client) = await Account(e);
            people.Add((e, user, client));
        }
        var absent = await NewEmployee(w);
        var (_, absentClient) = await Account(absent);
        var day = Today().AddDays(-1);
        var r = await w.Admin.Post($"{Api}/events", new
        {
            courseId = course, title = (string?)null, startsAt = KyivAt(day, 9, 0), endsAt = KyivAt(day, 13, 0), location = "Клас", onlineLinkText = (string?)null,
            responsiblePersonId = trainer.Person.Id, capacity = 20, enterpriseId = w.Org.EnterpriseId
        });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var ev = (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Api}/events/{ev}/participants", new { personIds = people.Select(p => p.Item1.Person.Id).Append(absent.Person.Id).Append(trainer.Person.Id) })).EnsureSuccessStatusCode();
        (await Rate(people[0].Item3, ev, 5)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "ще не проведено");
        var version = (await trainerClient.GetJson($"{Api}/events/{ev}/fact"))["event"]!["version"]!.GetValue<uint>();
        var fact = await trainerClient.Put($"{Api}/events/{ev}/fact", new { actualDate = day, actualDurationHours = 4m, attended = people.Select(p => p.Item1.Person.Id).Append(trainer.Person.Id), version });
        fact.StatusCode.ShouldBe(HttpStatusCode.OK, await fact.Content.ReadAsStringAsync());
        return new Setup(course, ev, trainer, trainerClient, people, absent, absentClient);
    }

    private static Task<HttpResponseMessage> Rate(ApiClient c, Guid ev, int stars, string? comment = null) => c.Put($"{Api}/me/ratings/{ev}", new { stars, comment });

    private static JsonNode Type(JsonNode r, Guid course) => r["types"]!.AsArray().Single(t => t!["courseId"]!.GetValue<Guid>() == course)!;

    [Fact]
    public async Task Participants_rate_and_the_coordinator_sees_numbers_without_authors()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Held(w, 3);
            var mine = (await s.People[0].Client.GetJson($"{Api}/me/ratings")).AsArray().Single(x => x!["eventId"]!.GetValue<Guid>() == s.Event)!;
            mine["stars"].ShouldBeNull();

            (await Rate(s.People[0].Client, s.Event, 5, Secret)).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Rate(s.People[1].Client, s.Event, 2)).StatusCode.ShouldBe(HttpStatusCode.OK);
            var few = await w.Admin.GetJson($"{Api}/events/{s.Event}/rating");
            few["count"]!.GetValue<int>().ShouldBe(2);
            few["average"].ShouldBeNull();
            few["comments"]!.AsArray().ShouldBeEmpty();
            Type(await w.Admin.GetJson($"{Api}/ratings?year={Today().AddDays(-1).Year}"), s.Course)["average"].ShouldBeNull();

            (await Rate(s.People[2].Client, s.Event, 4)).StatusCode.ShouldBe(HttpStatusCode.OK);
            // Зміна власної оцінки не додає нової.
            (await Rate(s.People[1].Client, s.Event, 3)).StatusCode.ShouldBe(HttpStatusCode.OK);
            var raw = await (await w.Admin.Get($"{Api}/events/{s.Event}/rating")).Content.ReadAsStringAsync();
            var full = JsonNode.Parse(raw)!;
            full["count"]!.GetValue<int>().ShouldBe(3);
            full["attended"]!.GetValue<int>().ShouldBe(4);
            full["average"]!.GetValue<decimal>().ShouldBe(4m);
            full["comments"]!.AsArray().Select(c => c!.GetValue<string>()).ShouldBe([Secret]);
            foreach (var p in s.People) { raw.ShouldNotContain(p.E.Person.Id.ToString()); raw.ShouldNotContain(p.User.Id.ToString()); }
            var type = Type(await w.Admin.GetJson($"{Api}/ratings?year={Today().AddDays(-1).Year}"), s.Course);
            type["average"]!.GetValue<decimal>().ShouldBe(4m);
            type["events"]!.AsArray().Count.ShouldBe(1);

            (await Count($"develop.event_rating where event_id = '{s.Event}' and comment like '%практику%'")).ShouldBe(0, "коментар зашифровано");
            (await Count($"audit.change_log c where c::text like '%event_rating%' or c::text like '%EventRating%'")).ShouldBe(0, "журнал змін не називає автора");
        });
    }

    [Fact]
    public async Task Only_attendees_rate_and_only_the_coordinator_reads()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Held(w, 1);
            (await Rate(s.AbsentClient, s.Event, 5)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Rate(s.TrainerClient, s.Event, 5)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "власний захід відповідальний не оцінює");
            (await Rate(s.People[0].Client, s.Event, 6)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await Rate(s.People[0].Client, s.Event, 5, new string('а', 1001))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Manager.Get($"{Api}/events/{s.Event}/rating")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Get($"{Api}/ratings")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await s.TrainerClient.Get($"{Api}/events/{s.Event}/rating")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            await using var foreign = await OrgData.Create(fx);
            var stranger = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, (await foreign.Dept("Інше підприємство Оцінка")).Id));
            (await stranger.Get($"{Api}/events/{s.Event}/rating")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            await fx.Exec($"update develop.training_event set fact_at = now() - interval '31 days' where id = '{s.Event}'");
            (await Rate(s.People[0].Client, s.Event, 5)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            await WithToggleOff("development.rating", async () => (await s.People[0].Client.Get($"{Api}/me/ratings")).StatusCode.ShouldBe(HttpStatusCode.NotFound));
        });
    }

    [Fact]
    public async Task Reminder_is_sent_once_and_only_to_those_who_have_not_rated()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Held(w, 2);
            (await Rate(s.People[0].Client, s.Event, 5)).EnsureSuccessStatusCode();
            await fx.Exec($"update develop.training_event set fact_at = now() - interval '2 days' where id = '{s.Event}'");
            for (var i = 0; i < 2; i++)
            {
                var jobs = Jobs(fx.Factory, out var scope);
                await using (scope) await jobs.RunEvents();
            }
            (await Count($"develop.event_reminder where event_id = '{s.Event}' and step = 'rate'")).ShouldBe(1);
            (await Count($"develop.event_reminder where event_id = '{s.Event}' and step = 'rate' and person_id = '{s.People[1].E.Person.Id}' and status = 'sent'")).ShouldBe(1);
            await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
            await fx.Drain();
            (await Inbox(s, 1)).ShouldBe(1);
            (await Inbox(s, 0)).ShouldBe(0);
        });
    }

    private Task<int> Inbox(Setup s, int i) => Count($"notify.inbox_item where user_id = '{s.People[i].User.Id}' and dedupe_key like 'development:event:{s.Event}:rate%'");
}
