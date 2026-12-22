using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Розвиток персоналу, зріз 3 (ТЗ 8), PR 7: «Моє навчання» (строк дії, наступний захід) і аналітика керівника. Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentMyMandatoryTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    [Fact]
    public async Task Employee_sees_validity_and_next_event_and_manager_sees_counts_of_the_subtree()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var today = Today();
            var tag = Guid.NewGuid().ToString("N")[..6];
            var expired = await Mandatory(w, "Прострочений " + tag, 12);
            var never = await Mandatory(w, "Без проходження " + tag, 12);
            var once = await Mandatory(w, "Одноразовий " + tag, null);
            var trainer = await NewEmployee(w, w.Other);
            var a = await NewEmployee(w);
            var (_, mine) = await Account(a);
            await Completed(w.Admin, expired, a, today.AddMonths(-13));
            await Completed(w.Admin, once, a, today.AddYears(-5));

            var before = await mine.GetJson(Api + "/me");
            before["nextEvent"].ShouldBeNull();
            Types(before, expired, never, once).ShouldBe(["expired", "missing", "valid"]);
            var row = before["mandatoryTypes"]!.AsArray().Single(x => x!["courseId"]!.GetValue<Guid>() == expired)!;
            row["validUntil"]!.GetValue<string>().ShouldBe(today.AddMonths(-13).AddMonths(12).ToString("yyyy-MM-dd"));

            var day = today.AddDays(5);
            var r = await w.Admin.Post(Api + "/events", new
            {
                courseId = never, startsAt = KyivAt(day, 9, 0), endsAt = KyivAt(day, 13, 0), location = "Вигаданий клас", responsiblePersonId = trainer.Person.Id, capacity = 5, enterpriseId = w.Org.EnterpriseId
            });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var ev = (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
            (await w.Admin.Post($"{Api}/events/{ev}/participants", new { personIds = new[] { a.Person.Id, trainer.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);

            var after = await mine.GetJson(Api + "/me");
            after["nextEvent"]!["id"]!.GetValue<Guid>().ShouldBe(ev);
            after["nextEvent"]!["location"]!.GetValue<string>().ShouldBe("Вигаданий клас");
            after["nextEvent"]!["responsibleName"]!.GetValue<string>().ShouldContain(trainer.Person.LastName);
            after["mandatoryTypes"]!.AsArray().Single(x => x!["courseId"]!.GetValue<Guid>() == never)!["nextEventAt"].ShouldNotBeNull();

            // Керівник: без розрахунку потреби — чесний порожній стан; далі кількості лише його підрозділу.
            await fx.Exec($"delete from develop.need_calc where year = {today.Year}");
            var url = Api + "/team/mandatory";
            (await w.Manager.GetJson(url))["calculatedAt"].ShouldBeNull();
            (await w.Admin.Post($"{Api}/needs", new { year = today.Year })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var jobs = Jobs(fx.Factory, out var scope);
            await using (scope) await jobs.RunNeed();

            var team = await w.Manager.GetJson(url);
            Row(team, expired).ShouldBe((1, 0, 0, 1, 0));
            Row(team, never).ShouldBe((1, 0, 1, 0, 1));
            team["rows"]!.AsArray().ShouldNotContain(x => x!["courseId"]!.GetValue<Guid>() == once);
            var upcoming = team["events"]!.AsArray().Single()!;
            (upcoming["id"]!.GetValue<Guid>(), upcoming["participants"]!.GetValue<int>()).ShouldBe((ev, 1));
            team.ToJsonString().ShouldNotContain(a.Person.LastName);

            // Чужий керівник бачить лише своє; чужий підрозділ — 404; працівник без права команди — 403.
            Row(await w.ForeignManager.GetJson(url), never).ShouldBe((1, 0, 1, 0, 1));
            Row(await w.ForeignManager.GetJson(url), expired).ShouldBe((1, 0, 0, 0, 1));
            (await w.Manager.Get($"{url}?departmentId={w.Other.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await mine.Get(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Пройшов — пара виконана, записаним і простроченим більше не рахується.
            await Completed(w.Admin, expired, a, today);
            Row(await w.Manager.GetJson(url), expired).ShouldBe((1, 1, 0, 0, 0));

            // Захід скінчився, а факту ще немає: найближчим він уже не є й записаним не рахується.
            await fx.Exec($"update develop.training_event set starts_at = now() - interval '2 days', ends_at = now() - interval '1 day', status = 'in_progress' where id = '{ev}'");
            (await mine.GetJson(Api + "/me"))["nextEvent"].ShouldBeNull();
            team = await w.Manager.GetJson(url);
            team["events"]!.AsArray().ShouldBeEmpty();
            Row(team, never).ShouldBe((1, 0, 0, 0, 1));

            // Короткий строк, пройдений цього року, теж може спливти: виконано, але прострочено.
            if (today.DayOfYear > 40)
            {
                (await w.Admin.Put($"{Api}/courses/{never}/mandatory", new { isMandatory = true, periodicityMonths = 1, enterpriseIds = new[] { w.Org.EnterpriseId } })).StatusCode.ShouldBe(HttpStatusCode.OK);
                await Completed(w.Admin, never, a, today.AddDays(-35));
                Row(await w.Manager.GetJson(url), never).ShouldBe((1, 1, 0, 1, 0));
            }
            await fx.Exec($"delete from develop.need_calc where year = {today.Year}");
        });
        await WithEvents(false, async () => (await w.Manager.Get(Api + "/team/mandatory")).StatusCode.ShouldBe(HttpStatusCode.NotFound));
    }

    private async Task<Guid> Mandatory(World w, string title, int? months)
    {
        var course = await NewCourse(w.Admin, title);
        var r = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, periodicityMonths = months, enterpriseIds = new[] { w.Org.EnterpriseId } });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        return course;
    }

    private static string[] Types(JsonNode me, params Guid[] courses) =>
        courses.Select(c => me["mandatoryTypes"]!.AsArray().Single(x => x!["courseId"]!.GetValue<Guid>() == c)!["state"]!.GetValue<string>()).ToArray();

    private static (int Need, int Done, int Enrolled, int Expired, int Never) Row(JsonNode team, Guid course)
    {
        var r = team["rows"]!.AsArray().Single(x => x!["courseId"]!.GetValue<Guid>() == course)!;
        return (r["need"]!.GetValue<int>(), r["done"]!.GetValue<int>(), r["enrolled"]!.GetValue<int>(), r["expired"]!.GetValue<int>(), r["never"]!.GetValue<int>());
    }
}
