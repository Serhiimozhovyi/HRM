using System.Net;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Розвиток персоналу, зріз 3 (ТЗ 8), PR 6: місячний звіт (джоба, виправлена версія, права, без ПІБ) і дашборд. Дані вигадані.</summary>
[Collection("hrm")]
public class DevelopmentReportTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Events = Api + "/events";
    private const string Reports = Api + "/reports/monthly";

    private async Task<Guid> Held(World w, Guid course, Employee trainer, ApiClient client, DateOnly day, Employee[] people, Employee[] attended)
    {
        var r = await w.Admin.Post(Events, new
        {
            courseId = course, startsAt = KyivAt(day, 9, 0), endsAt = KyivAt(day, 13, 0), responsiblePersonId = trainer.Person.Id, capacity = 5, enterpriseId = w.Org.EnterpriseId
        });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var ev = (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = people.Select(p => p.Person.Id) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Fact(client, ev, day, attended);
        return ev;
    }

    private static async Task Fact(ApiClient c, Guid ev, DateOnly day, params Employee[] attended)
    {
        var version = (await c.GetJson($"{Events}/{ev}/fact"))["event"]!["version"]!.GetValue<uint>();
        var r = await c.Put($"{Events}/{ev}/fact", new { actualDate = day, actualDurationHours = 4m, attended = attended.Select(a => a.Person.Id), version });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    }

    private async Task Tick(DateOnly day, int hour)
    {
        await using var factory = AtTime(KyivAt(day, hour, 0));
        var jobs = Jobs(factory, out var scope);
        await using (scope) await jobs.RunMonthlyReport();
    }

    private Task<int> Versions(string month, string and = "true") => Count($"develop.monthly_report where month = '{month}' and {and}");

    [Fact]
    public async Task Job_makes_the_report_once_and_a_corrected_version_after_a_late_change()
    {
        await using var w = await NewWorld();
        // Звіти інших запусків на спільній базі: місяць починаємо з чистого аркуша.
        await fx.Exec("delete from develop.monthly_report; delete from develop.monthly_report_change");
        await WithEvents(true, async () =>
        {
            var first = new DateOnly(Today().Year, Today().Month, 1);
            var held = first.AddDays(-1);
            var month = held.ToString("yyyy-MM");
            var title = "Вигаданий звіт " + Guid.NewGuid().ToString("N")[..6];
            var course = await NewCourse(w.Admin, title);
            var trainer = await NewEmployee(w);
            var (_, client) = await Account(trainer);
            var a = await NewEmployee(w);
            var b = await NewEmployee(w);
            var ev = await Held(w, course, trainer, client, held, [a, b], [a]);

            await Tick(first, 7);
            (await Versions(month)).ShouldBe(0, "до 08:00 звіту немає");
            await Tick(first, 8);
            await Tick(first, 9);
            (await Versions(month)).ShouldBe(1);
            (await Count($"develop.monthly_report_change where month = '{month}'")).ShouldBe(0, "зміни до звіту вже в ньому");

            var list = await w.Admin.GetJson(Reports);
            (list["canDownload"]!.GetValue<bool>(), list["canGenerate"]!.GetValue<bool>()).ShouldBe((true, true));
            var item = list["items"]!.AsArray().Single(x => x!["month"]!.GetValue<string>() == month)!;
            item["corrected"]!.GetValue<bool>().ShouldBeFalse();
            item["totals"]!["done"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);

            var file = await w.Admin.Get($"{Reports}/{month}/1/file");
            file.StatusCode.ShouldBe(HttpStatusCode.OK);
            using (var wb = new XLWorkbook(await file.Content.ReadAsStreamAsync()))
            {
                wb.Worksheets.Select(s => s.Name).ShouldBe(["Підсумки", "За статусами", "Заходи", "Учасники", "Інструктажі"]);
                var row = wb.Worksheet("Заходи").RowsUsed().Single(r => r.Cell(2).GetString() == title);
                (row.Cell(3).GetString(), row.Cell(7).GetValue<int>(), row.Cell(8).GetValue<int>(), row.Cell(10).GetValue<decimal>()).ShouldBe(("Проведено", 2, 1, 4m));
                var text = string.Join("\n", wb.Worksheets.SelectMany(s => s.CellsUsed().Select(c => c.GetFormattedString())));
                foreach (var person in new[] { a, b, trainer }) text.ShouldNotContain(person.Person.LastName);
            }
            (await Count($"audit.access_log where entity_type = 'training_report' and user_id = '{w.AdminUser.Id}'")).ShouldBe(1);

            // Виправлення факту: того самого дня звіту нова версія не формується, наступного — одна, виправлена.
            await Fact(client, ev, held, a, b);
            await Tick(first, 10);
            (await Versions(month)).ShouldBe(1);
            await Tick(first.AddDays(1), 8);
            await Tick(first.AddDays(2), 8);
            (await Versions(month)).ShouldBe(2);
            (await Versions(month, "version = 2 and corrected and by_job")).ShouldBe(1);

            await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
            await fx.Drain();
            (await Count($"notify.inbox_item where user_id = '{w.AdminUser.Id}' and dedupe_key like 'development:monthly-report:{month}:%'")).ShouldBe(2);
            (await Count($"notify.inbox_item where user_id = '{w.ManagerUser.Id}' and dedupe_key like 'development:monthly-report:%'")).ShouldBe(0);

            // Уручну — нова версія без листів і без позначки «виправлено».
            (await w.Admin.Post($"{Reports}/{month}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Versions(month, "version = 3 and not corrected and not by_job")).ShouldBe(1);
            (await w.Admin.Post($"{Reports}/{first:yyyy-MM}")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Admin.Post($"{Reports}/2026-13")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Admin.Get($"{Reports}/{month}/99/file")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // Область вужча за «все»: перелік без підсумків, файлу й формування немає; без права звіту — нічого.
            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
            var narrow = await hrbp.GetJson(Reports);
            narrow["canDownload"]!.GetValue<bool>().ShouldBeFalse();
            narrow["items"]!.AsArray().ShouldAllBe(x => x!["totals"] == null);
            (await hrbp.Get($"{Reports}/{month}/1/file")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await hrbp.Post($"{Reports}/{month}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Get(Reports)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
        await fx.Exec("delete from develop.monthly_report; delete from develop.monthly_report_change");
    }

    [Fact]
    public async Task Manual_report_does_not_replace_the_scheduled_one()
    {
        await using var w = await NewWorld();
        await fx.Exec("delete from develop.monthly_report; delete from develop.monthly_report_change");
        await WithEvents(true, async () =>
        {
            var first = new DateOnly(Today().Year, Today().Month, 1);
            var month = first.AddDays(-1).ToString("yyyy-MM");
            (await w.Admin.Post($"{Reports}/{month}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await Tick(first, 8);
            await Tick(first, 9);
            (await Versions(month)).ShouldBe(2);
            (await Versions(month, "version = 2 and by_job")).ShouldBe(1);
        });
        await fx.Exec("delete from develop.monthly_report; delete from develop.monthly_report_change");
    }

    [Fact]
    public async Task Dashboard_counts_people_and_participations_within_the_scope()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var course = await NewCourse(w.Admin, "Вигаданий дашборд " + Guid.NewGuid().ToString("N")[..6]);
            (await w.Admin.Put($"{Api}/courses/{course}/mandatory", new { isMandatory = true, periodicityMonths = 12, enterpriseIds = new[] { w.Org.EnterpriseId } })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var trainer = await NewEmployee(w);
            var (_, client) = await Account(trainer);
            var a = await NewEmployee(w);
            var foreign = await NewEmployee(w, w.Other);
            (await w.Admin.Post($"{Api}/needs", new { year = Today().Year, courseId = course })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var jobs = Jobs(fx.Factory, out var scope);
            await using (scope) await jobs.RunNeed();

            var day = Today();
            await Held(w, course, trainer, client, day, [a, foreign], [a, foreign]);
            await Held(w, course, trainer, client, day, [a], [a]);
            (await w.Manager.Post($"{Api}/briefings", new { departmentId = w.Dept.Id, courseId = course, heldOn = day, durationHours = 0.5m, personIds = new[] { a.Person.Id }, outsideCount = 3 }))
                .StatusCode.ShouldBe(HttpStatusCode.OK);

            var url = $"{Api}/dashboard?year={day.Year}&month={day.Month}&courseId={course}";
            var all = await w.Admin.GetJson(url);
            Stat(all["total"]!).ShouldBe((2, 3, 2, 3, 12m, 1, 1, 3));
            all["events"]!["done"]!.GetValue<int>().ShouldBe(2);
            all["events"]!["briefings"]!.GetValue<int>().ShouldBe(1);
            all["partial"]!.GetValue<bool>().ShouldBeFalse();
            // Відповідальний, A і чужий потребували навчання; двоє пройшли.
            (all["need"]!["need"]!.GetValue<int>(), all["need"]!["done"]!.GetValue<int>(), all["need"]!["percent"]!.GetValue<int>()).ShouldBe((3, 2, 66));
            all["byCourse"]!.AsArray().Single()!["need"]!.GetValue<int>().ShouldBe(3);
            all["byCluster"]!.AsArray().Single()!["name"].ShouldBeNull();

            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
            var mine = await hrbp.GetJson(url);
            Stat(mine["total"]!).ShouldBe((1, 2, 1, 2, 8m, 1, 1, 3));
            mine["need"]!["need"]!.GetValue<int>().ShouldBe(2);
            mine["partial"]!.GetValue<bool>().ShouldBeTrue();
            mine["options"]!["enterprises"]!.AsArray().Count.ShouldBe(1);

            // Повторний розрахунок серед року не викидає тих, хто вже пройшов: відсоток той самий.
            (await w.Admin.Post($"{Api}/needs", new { year = Today().Year, courseId = course })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
            var again = Jobs(fx.Factory, out var againScope);
            await using (againScope) await again.RunNeed();
            var recalculated = await w.Admin.GetJson(url);
            (recalculated["need"]!["need"]!.GetValue<int>(), recalculated["need"]!["done"]!.GetValue<int>(), recalculated["need"]!["percent"]!.GetValue<int>()).ShouldBe((3, 2, 66));
            (await hrbp.GetJson(url))["need"]!["need"]!.GetValue<int>().ShouldBe(2, "чужий підрозділ у вужчій області не рахується");

            var none = await w.Admin.GetJson(url + "&function=no-such-function");
            Stat(none["total"]!).ShouldBe((0, 0, 0, 0, 0m, 0, 0, 0));
            none["events"]!["done"]!.GetValue<int>().ShouldBe(0);
            (await w.Admin.Get(url + "&quarter=1")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Manager.Get(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        });
        await WithEvents(false, async () => (await w.Admin.Get($"{Api}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.NotFound));
    }

    private static (int, int, int, int, decimal, int, int, int) Stat(JsonNode s) =>
        (s["plannedPeople"]!.GetValue<int>(), s["plannedParticipations"]!.GetValue<int>(), s["attendedPeople"]!.GetValue<int>(), s["attendedParticipations"]!.GetValue<int>(), s["hours"]!.GetValue<decimal>(),
            s["briefedPeople"]!.GetValue<int>(), s["briefedParticipations"]!.GetValue<int>(), s["outsideCount"]!.GetValue<int>());

    [Fact]
    public async Task Completion_report_and_team_effectiveness_count_only_the_scope()
    {
        await using var w = await NewWorld();
        var title = "Вигадана безпека " + Guid.NewGuid().ToString("N")[..6];
        var course = await NewCourse(w.Admin, title);
        var (mine, foreign) = (await NewEmployee(w), await NewEmployee(w, w.Other));
        await Completed(w.Admin, course, mine, Today().AddDays(-3));
        await Completed(w.Admin, course, foreign, Today().AddDays(-2));
        await Completed(w.Admin, course, mine, Today().AddDays(-400));

        var url = $"{Api}/completions/report?from={Today().AddDays(-30):yyyy-MM-dd}&to={Today():yyyy-MM-dd}&departmentId={w.Dept.Id}";
        var report = await w.Admin.GetJson(url);
        (report["people"]!.GetValue<int>(), report["completions"]!.GetValue<int>(), report["hours"]!.GetValue<decimal>()).ShouldBe((1, 1, 2m));
        report["rows"]![0]!["direction"]!.GetValue<string>().ShouldBe("safety");
        report.ToJsonString().ShouldNotContain(mine.Person.LastName);
        (await w.Manager.Get(url)).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
        (await w.Admin.Get($"{Api}/completions/report?from=2020-01-01&to=2026-01-01")).StatusCode.ShouldBe(System.Net.HttpStatusCode.UnprocessableEntity);

        var file = await w.Admin.Get(url.Replace("report?", "export.xlsx?"));
        file.EnsureSuccessStatusCode();
        using var book = new ClosedXML.Excel.XLWorkbook(new MemoryStream(await file.Content.ReadAsByteArrayAsync()));
        var row = book.Worksheet(1).Row(2);
        (row.Cell(4).GetString(), row.Cell(5).GetString(), row.Cell(7).GetDouble()).ShouldBe((title, "Охорона праці й безпека", 2d));
        row.Cell(1).GetString().ShouldContain(mine.Person.LastName);
        book.Worksheet(1).LastRowUsed()!.RowNumber().ShouldBe(2);

        // Керівник бачить лише свою команду; оцінок немає — середнього немає.
        var team = await w.Manager.GetJson($"{Api}/team/effectiveness?departmentId={w.Dept.Id}");
        team["hours"]!.GetValue<decimal>().ShouldBe(2m);
        team["averageRating"].ShouldBeNull();
        team["topCourses"]!.AsArray().Select(c => c!["courseTitle"]!.GetValue<string>()).ShouldBe([title]);
        (await w.Manager.Get($"{Api}/team/effectiveness?departmentId={w.Other.Id}")).StatusCode.ShouldBe(System.Net.HttpStatusCode.NotFound);
    }
}
