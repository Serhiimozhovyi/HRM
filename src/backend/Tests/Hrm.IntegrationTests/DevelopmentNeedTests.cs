using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 3 (ТЗ 8), PR 2: річна потреба — розрахунок (періодичність, без факту, строк минув, одна особа один раз), поіменна розгортка,
/// дозволи й області, журнал доступу, тогл. Дані вигадані; розрахунок обмежений видом тесту, а підприємство — власне для тесту.
/// </summary>
[Collection("hrm")]
public class DevelopmentNeedTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Needs = Api + "/needs";

    private static int Year => Today().Year;

    private async Task<Guid> MandatoryCourse(World w, int? periodicity, bool coverEnterprise = true)
    {
        var course = await NewCourse(w.Admin, "Вигадана потреба " + Guid.NewGuid().ToString("N")[..6]);
        var put = await w.Admin.Put($"{Api}/courses/{course}/mandatory", new
        {
            isMandatory = true, periodicityMonths = periodicity, enterpriseIds = coverEnterprise ? new[] { w.Org.EnterpriseId } : Array.Empty<Guid>()
        });
        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        return course;
    }

    private static async Task Completed(ApiClient admin, Guid course, Employee e, DateOnly on)
    {
        var r = await admin.Post($"{Api}/completions", new { courseId = course, personId = e.Person.Id, completedOn = on });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    }

    private async Task<int> RunNeed()
    {
        var jobs = Jobs(fx.Factory, out var scope);
        await using var _ = scope;
        return await jobs.RunNeed();
    }

    private async Task<JsonNode> Calculate(ApiClient admin, int year, Guid course)
    {
        var accepted = await admin.Post(Needs, new { year, courseId = course });
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        var calc = await admin.Read<JsonNode>(accepted);
        calc["status"]!.GetValue<string>().ShouldBe("running");
        (await RunNeed()).ShouldBeGreaterThanOrEqualTo(1);
        return await admin.GetJson($"{Needs}/{calc["id"]!.GetValue<Guid>()}");
    }

    private static JsonNode RowOf(JsonNode need, Guid course, Guid enterprise) =>
        need["rows"]!.AsArray().Single(r => r!["courseId"]!.GetValue<Guid>() == course && r["enterpriseId"]!.GetValue<Guid>() == enterprise)!;

    [Fact]
    public async Task Calculation_counts_never_trained_expired_and_expiring_people_once_each()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            var never = await NewEmployee(w);
            var expired = await NewEmployee(w);
            var expiring = await NewEmployee(w);
            var valid = await NewEmployee(w);
            var twoPlaces = await NewEmployee(w);
            var gone = await NewEmployee(w);
            // Друге активне місце того самого підприємства: особа в потребі — один раз.
            await w.Org.Employ(twoPlaces.Person, await w.Org.Unit(w.Other, w.Pos, 0.5m), Today().AddDays(-100));
            // Звільнений до дати розрахунку не рахується.
            await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-5):yyyy-MM-dd}' where id = '{gone.Employment.Id}'");

            await Completed(w.Admin, course, expired, Today().AddDays(-400));
            await Completed(w.Admin, course, expiring, new DateOnly(Year, 12, 31).AddMonths(-12));
            await Completed(w.Admin, course, valid, Today().AddDays(-30));
            // Новіший факт перекриває старий: рахується останній.
            await Completed(w.Admin, course, valid, Today().AddDays(-500));

            var need = await Calculate(w.Admin, Year, course);
            need["calc"]!["status"]!.GetValue<string>().ShouldBe("done");
            need["partial"]!.GetValue<bool>().ShouldBeFalse();
            var row = RowOf(need, course, w.Org.EnterpriseId);
            row["coveredCount"]!.GetValue<int>().ShouldBe(5);
            row["peopleCount"]!.GetValue<int>().ShouldBe(4);
            row["validCount"]!.GetValue<int>().ShouldBe(1);
            row["cluster"].ShouldBeNull();

            var people = await w.Admin.GetJson($"{Needs}/{need["calc"]!["id"]!.GetValue<Guid>()}/people?courseId={course}");
            var byPerson = people["items"]!.AsArray().ToDictionary(i => i!["personId"]!.GetValue<Guid>(), i => i!["reason"]!.GetValue<string>());
            byPerson.Count.ShouldBe(4);
            byPerson[never.Person.Id].ShouldBe("never");
            byPerson[twoPlaces.Person.Id].ShouldBe("never");
            byPerson[expired.Person.Id].ShouldBe("expired");
            byPerson[expiring.Person.Id].ShouldBe("expiring");
            byPerson.ContainsKey(valid.Person.Id).ShouldBeFalse();
            byPerson.ContainsKey(gone.Person.Id).ShouldBeFalse();
            people["items"]!.AsArray().Single(i => i!["personId"]!.GetValue<Guid>() == expiring.Person.Id)!["validUntil"]!.GetValue<string>().ShouldBe($"{Year}-12-31");
        });
    }

    [Fact]
    public async Task One_time_type_needs_only_people_without_any_fact_and_coverage_filters_by_position()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, null, coverEnterprise: false);
            // Охоплення посадою: інша посада не рахується.
            var otherPosition = await w.Org.Position("Інша посада Потреба");
            await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, positionIds = new[] { w.Pos.Id } });
            var untrained = await NewEmployee(w);
            var trainedLongAgo = await NewEmployee(w);
            var person = await w.Org.Person($"Інший{Guid.NewGuid():N}"[..12], "Тест");
            await w.Org.Employ(person, await w.Org.Unit(w.Dept, otherPosition, 1m), Today().AddDays(-300));
            await Completed(w.Admin, course, trainedLongAgo, Today().AddDays(-3000));

            var need = await Calculate(w.Admin, Year + 3, course);
            var row = RowOf(need, course, w.Org.EnterpriseId);
            row["coveredCount"]!.GetValue<int>().ShouldBe(2);
            row["peopleCount"]!.GetValue<int>().ShouldBe(1);
            row["validCount"]!.GetValue<int>().ShouldBe(1);
            var people = await w.Admin.GetJson($"{Needs}/{need["calc"]!["id"]!.GetValue<Guid>()}/people?courseId={course}&enterpriseId={w.Org.EnterpriseId}");
            people["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ShouldBe([untrained.Person.Id]);
        });
    }

    [Fact]
    public async Task A_pending_request_is_not_duplicated_and_only_three_calculations_per_year_are_kept()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            await NewEmployee(w);
            var first = await w.Admin.Read<JsonNode>(await w.Admin.Post(Needs, new { year = Year, courseId = course }));
            var again = await w.Admin.Read<JsonNode>(await w.Admin.Post(Needs, new { year = Year, courseId = course }));
            again["id"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());
            await RunNeed();

            for (var i = 0; i < 4; i++) await Calculate(w.Admin, Year, course);
            var list = await w.Admin.GetJson($"{Needs}?year={Year}");
            list["items"]!.AsArray().Count(c => c!["courseId"]?.GetValue<Guid>() == course).ShouldBe(3);
            (await w.Admin.Get($"{Needs}/{first["id"]!.GetValue<Guid>()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    [Fact]
    public async Task Parallel_requests_for_the_same_year_and_type_share_one_running_calculation()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => w.Admin.Post(Needs, new { year = Year, courseId = course })));
            responses.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Accepted);
            var ids = (await Task.WhenAll(responses.Select(r => w.Admin.Read<JsonNode>(r)))).Select(n => n["id"]!.GetValue<Guid>()).Distinct().ToList();
            ids.Count.ShouldBe(1);
            (await Count($"develop.need_calc where course_id = '{course}' and status = 'running'")).ShouldBe(1);
            await RunNeed();
        });
    }

    [Theory]
    [InlineData("attempts = 3", "attempts_exceeded")]
    [InlineData("attempts = 1, started_at = now() - interval '3 hours'", "timeout")]
    public async Task A_calculation_that_ran_out_of_attempts_or_time_is_failed_with_a_reason(string set, string reason)
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            var calc = (await w.Admin.Read<JsonNode>(await w.Admin.Post(Needs, new { year = Year, courseId = course })))["id"]!.GetValue<Guid>();
            await fx.Exec($"update develop.need_calc set {set} where id = '{calc}'");
            await RunNeed();
            var got = await w.Admin.GetJson($"{Needs}?year={Year}");
            var item = got["items"]!.AsArray().Single(c => c!["id"]!.GetValue<Guid>() == calc)!;
            item["status"]!.GetValue<string>().ShouldBe("failed");
            item["failReason"]!.GetValue<string>().ShouldBe(reason);
            // Закритий розрахунок звільняє місце: новий запит створює новий.
            var again = await w.Admin.Read<JsonNode>(await w.Admin.Post(Needs, new { year = Year, courseId = course }));
            again["id"]!.GetValue<Guid>().ShouldNotBe(calc);
            await RunNeed();
        });
    }

    [Fact]
    public async Task Request_validates_year_and_course()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var optional = await NewCourse(w.Admin);
            var bad = await w.Admin.Post(Needs, new { year = Year + 9 });
            bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await bad.Content.ReadAsStringAsync()).ShouldContain("year_invalid");
            var notMandatory = await w.Admin.Post(Needs, new { year = Year, courseId = optional });
            notMandatory.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await notMandatory.Content.ReadAsStringAsync()).ShouldContain("course_not_mandatory");
            (await w.Admin.Post(Needs, new { year = Year, courseId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Get($"{Needs}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    [Fact]
    public async Task Report_roles_see_counts_without_names_and_cannot_calculate_or_expand()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            var person = await NewEmployee(w);
            var foreign = await NewEmployee(w, w.Other);
            var need = await Calculate(w.Admin, Year, course);
            var calc = need["calc"]!["id"]!.GetValue<Guid>();

            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
            var counts = await hrbp.Get($"{Needs}/{calc}");
            counts.StatusCode.ShouldBe(HttpStatusCode.OK);
            var text = await counts.Content.ReadAsStringAsync();
            text.ShouldNotContain(person.Person.LastName);
            RowOf(JsonNode.Parse(text)!, course, w.Org.EnterpriseId)["peopleCount"]!.GetValue<int>().ShouldBe(2);
            (await hrbp.Get($"{Needs}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await hrbp.Post(Needs, new { year = Year, courseId = course })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrbp.Get($"{Needs}/{calc}/people?courseId={course}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Область вужча за «все»: лише підрозділи області, без охоплених і чинних.
            var scoped = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
            var partial = await scoped.GetJson($"{Needs}/{calc}");
            partial["partial"]!.GetValue<bool>().ShouldBeTrue();
            var scopedRow = RowOf(partial, course, w.Org.EnterpriseId);
            scopedRow["peopleCount"]!.GetValue<int>().ShouldBe(1);
            scopedRow["coveredCount"].ShouldBeNull();
            scopedRow["validCount"].ShouldBeNull();

            // Адміністратор з областю підрозділу бачить поіменно лише його; перегляд іде в журнал доступу.
            var narrow = await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Dept.Id);
            var people = await fx.ClientFor(narrow).GetJson($"{Needs}/{calc}/people?courseId={course}");
            people["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ShouldBe([person.Person.Id]);
            people["items"]!.AsArray().Select(i => i!["personId"]!.GetValue<Guid>()).ShouldNotContain(foreign.Person.Id);
            (await Count($"audit.access_log where entity_type = 'need_person' and entity_id = '{person.Person.Id}' and user_id = '{narrow.Id}'")).ShouldBe(1);
        });
    }

    [Theory]
    [InlineData("hiring_manager")]
    [InlineData("employee")]
    public async Task Roles_without_report_or_manage_get_403(string role)
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var client = fx.ClientFor(await fx.CreateUser(role, ScopeKind.All, null));
            (await client.Get($"{Needs}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Needs}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Post(Needs, new { year = Year })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Needs}/{Guid.NewGuid()}/people?courseId={Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
    }

    [Fact]
    public async Task Needs_answer_404_and_the_job_does_nothing_while_the_toggle_is_off()
    {
        await using var w = await NewWorld();
        Guid calc = default;
        await WithEvents(true, async () =>
        {
            var course = await MandatoryCourse(w, 12);
            calc = (await w.Admin.Read<JsonNode>(await w.Admin.Post(Needs, new { year = Year, courseId = course })))["id"]!.GetValue<Guid>();
        });
        await WithEvents(false, async () =>
        {
            (await w.Admin.Get($"{Needs}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Post(Needs, new { year = Year })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await RunNeed()).ShouldBe(0);
            (await fx.Sql<string>($"select status from develop.need_calc where id = '{calc}'")).ShouldBe("running");
        });
        await fx.Exec($"delete from develop.need_calc where id = '{calc}'");
    }
}
