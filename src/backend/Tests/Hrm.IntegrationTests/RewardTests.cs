using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>«Ваша загальна винагорода» (БВ-10, ADR-0034): перегляд і надсилання C&amp;B, власна сторінка працівника, область і тогл. Дані вигадані.</summary>
[Collection("hrm")]
public class RewardTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private const string Rewards = "/api/v1/compensation/rewards";
    private const string Mine = "/api/v1/compensation/me/rewards";
    private const int Year = 2025;
    private static readonly string[] Toggles = ["comp", "comp.salary", "comp.rewards", "development"];

    private Task Toggle(string key, bool on) => fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'");

    private async Task WithRewards(World w, Func<Task> body)
    {
        var was = new Dictionary<string, bool>();
        foreach (var key in Toggles) was[key] = await fx.Sql<bool>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
        try
        {
            foreach (var key in Toggles) await Toggle(key, true);
            await body();
        }
        finally
        {
            foreach (var (key, on) in was) await Toggle(key, on);
            await fx.Exec($"delete from comp.reward_statement where person_id in (select person_id from comp.salary_month where enterprise_id = '{w.Org.EnterpriseId}'); " +
                          $"delete from comp.salary_month where enterprise_id = '{w.Org.EnterpriseId}'");
        }
    }

    private Task Month(World w, Employee e, int month, decimal? salary, decimal fte = 1m, bool absent = false, Guid? department = null) =>
        fx.Exec("insert into comp.salary_month (month, employment_id, person_id, department_id, enterprise_id, position_id, fte, salary_full_rate, below_range, long_absent, closed, built_at) " +
                $"values ('{Year}-{month:00}-01', '{e.Employment.Id}', '{e.Person.Id}', '{department ?? w.Dept.Id}', '{w.Org.EnterpriseId}', '{w.Pos.Id}', " +
                $"{fte.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {salary?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null"}, false, {(absent ? "true" : "false")}, true, now())");

    private async Task<(TestUser User, ApiClient Client)> Account(Employee e)
    {
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    private static Task<HttpResponseMessage> Send(ApiClient client, params Guid[] ids) => client.Post($"{Rewards}/send", new { year = Year, employmentIds = ids });

    [Fact]
    public async Task Cnb_previews_and_sends_and_only_the_employee_opens_it()
    {
        await using var w = await NewWorld();
        await WithRewards(w, async () =>
        {
            var e = await NewEmployee(w);
            var other = await NewEmployee(w);
            await Month(w, e, 1, 20_000m, 0.5m);
            await Month(w, e, 2, 30_000m);
            await Month(w, e, 3, 30_000m, absent: true);
            await Month(w, e, 4, null);
            await Month(w, other, 4, null);
            await Learn(e);

            var list = await w.Cnb.GetJson($"{Rewards}?year={Year}");
            list["items"]!.AsArray().Select(i => i!["employmentId"]!.GetValue<Guid>()).Order().ShouldBe(new[] { e.Employment.Id, other.Employment.Id }.Order());
            list.ToJsonString().ShouldNotContain("30000");

            var preview = await w.Cnb.GetJson($"{Rewards}/{e.Employment.Id}?year={Year}");
            var current = preview["current"]!;
            current["monthlySalary"]!.GetValue<decimal>().ShouldBe(30_000m);
            current["salaryTotal"]!.GetValue<decimal>().ShouldBe(40_000m, "пів ставки, без довгої відсутності й без місяця без окладу");
            current["months"]!.GetValue<int>().ShouldBe(2);
            current["courses"]!.GetValue<int>().ShouldBe(1);
            current["learningMinutes"]!.GetValue<int>().ShouldBe(150);
            current["missing"]!.AsArray().Select(m => m!.GetValue<string>()).ShouldBe(["bonus", "insurance", "benefits"]);
            preview["sent"].ShouldBeNull();

            var (user, me) = await Account(e);
            (await me.GetJson(Mine)).AsArray().Count.ShouldBe(0, "ще не надіслано");
            var result = await Send(w.Cnb, e.Employment.Id, other.Employment.Id);
            result.StatusCode.ShouldBe(HttpStatusCode.OK, await result.Content.ReadAsStringAsync());
            var counts = await w.Cnb.Read<JsonNode>(result);
            (counts["sent"]!.GetValue<int>(), counts["skipped"]!.GetValue<int>()).ShouldBe((1, 1));
            await fx.Drain();
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'compensation.reward:%'")).ShouldBe(1);
            var notice = await fx.Sql<string>($"select title || ' ' || body as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'compensation.reward:%'");
            notice.ShouldContain($"{Year}");
            notice.ShouldNotContain("30");

            var mine = (await me.GetJson(Mine)).AsArray();
            mine.Count.ShouldBe(1);
            var id = mine[0]!["id"]!.GetValue<Guid>();
            var (_, stranger) = await Account(other);
            (await stranger.Post($"{Mine}/{id}/open")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Cnb.Post($"{Mine}/{id}/open")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var opened = await me.Post($"{Mine}/{id}/open");
            opened.StatusCode.ShouldBe(HttpStatusCode.OK, await opened.Content.ReadAsStringAsync());
            (await me.Read<JsonNode>(opened))["figures"]!["salaryTotal"]!.GetValue<decimal>().ShouldBe(40_000m);

            // Дані змінилися: працівник бачить надіслане, поки C&B не надішле ще раз.
            await Month(w, e, 5, 31_000m);
            (await me.Read<JsonNode>(await me.Post($"{Mine}/{id}/open")))["figures"]!["salaryTotal"]!.GetValue<decimal>().ShouldBe(40_000m);
            (await w.Cnb.GetJson($"{Rewards}?year={Year}&state=sent"))["items"]!.AsArray().Single()!["openedAt"].ShouldNotBeNull();
            (await Send(w.Cnb, e.Employment.Id)).EnsureSuccessStatusCode();
            var again = (await me.GetJson(Mine)).AsArray().Single()!;
            again["openedAt"].ShouldBeNull();
            (await me.Read<JsonNode>(await me.Post($"{Mine}/{id}/open")))["figures"]!["salaryTotal"]!.GetValue<decimal>().ShouldBe(71_000m);

            (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_type = 'comp_reward' and entity_id = '{e.Employment.Id}'")).ShouldBeGreaterThanOrEqualTo(4);
        });
    }

    [Fact]
    public async Task Scope_rights_and_toggle_are_respected()
    {
        await using var w = await NewWorld();
        await WithRewards(w, async () =>
        {
            var e = await NewEmployee(w);
            var foreign = await NewEmployee(w, w.Other);
            await Month(w, e, 1, 20_000m);
            await Month(w, foreign, 1, 20_000m, department: w.Other.Id);

            // Пошук за ПІБ — лише в області.
            async Task<List<Guid>> Find(string text)
            {
                var found = await w.Cnb.Post($"{Rewards}/search", new { year = Year, query = text });
                found.StatusCode.ShouldBe(HttpStatusCode.OK, await found.Content.ReadAsStringAsync());
                return (await w.Cnb.Read<JsonNode>(found))["items"]!.AsArray().Select(i => i!["employmentId"]!.GetValue<Guid>()).ToList();
            }
            (await Find(e.Person.LastName)).ShouldBe([e.Employment.Id]);
            (await Find(foreign.Person.LastName)).ShouldBeEmpty();

            // Чужий підрозділ: у списку немає, перегляд і надсилання — 404, і нікому нічого не надіслано.
            (await w.Cnb.GetJson($"{Rewards}?year={Year}"))["items"]!.AsArray().Single()!["employmentId"]!.GetValue<Guid>().ShouldBe(e.Employment.Id);
            (await w.Cnb.Get($"{Rewards}/{foreign.Employment.Id}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Send(w.Cnb, e.Employment.Id, foreign.Employment.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from comp.reward_statement where employment_id = '{e.Employment.Id}'")).ShouldBe(0);

            foreach (var client in new[] { w.Hr, w.Manager, w.Hrbp })
                (await client.Get($"{Rewards}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await Send(w.Cnb)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await w.Cnb.Get($"{Rewards}?year=2999")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            // Ретенція: рік, що вийшов за строк, прибирається.
            (await Send(w.Cnb, e.Employment.Id)).EnsureSuccessStatusCode();
            await fx.Exec($"update comp.reward_statement set year = 1990 where employment_id = '{e.Employment.Id}'");
            await using (var scope = fx.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<ICompensationJobs>().RunRetention();
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from comp.reward_statement where employment_id = '{e.Employment.Id}'")).ShouldBe(0);

            await Toggle("comp.rewards", false);
            (await w.Cnb.Get($"{Rewards}?year={Year}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Get(Mine)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }

    /// <summary>Одне проходження на 2,5 години.</summary>
    private async Task Learn(Employee e)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DevelopmentDbContext>();
        var course = Course.NewHrm($"Вигаданий курс {Guid.NewGuid():N}", null, CourseDirections.Other, CourseFormats.Online, null, null, null, null);
        db.Courses.Add(course);
        await db.SaveChangesAsync();
        db.Completions.Add(new Completion(Guid.CreateVersion7(), course.Id, e.Person.Id, new DateOnly(Year, 5, 5), null, 2.5m, CompletionSources.Manual, null, null, ""));
        await db.SaveChangesAsync();
    }
}
