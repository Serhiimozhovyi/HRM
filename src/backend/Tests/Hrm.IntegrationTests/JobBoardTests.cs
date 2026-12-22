using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Автопублікація вакансій (БВ-6, ADR-0038) на заглушках сайтів: назовні нічого не йде.</summary>
[Collection("hrm")]
public class JobBoardTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private WebApplicationFactory<Program> WithBoards() => fx.Factory.WithWebHostBuilder(b => b
        .UseSetting("Recruiting:JobBoards:AllowStub", "true").UseSetting("Recruiting:JobBoards:Sites:work-ua", "stub").UseSetting("Recruiting:JobBoards:Sites:linkedin", "stub"));

    private static async Task Drain(WebApplicationFactory<Program> app)
    {
        for (var i = 0; i < 50; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None) == 0) return;
        }
    }

    private static async Task Sync(WebApplicationFactory<Program> app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IJobBoardJobs>().Sync();
    }

    private static async Task<List<JsonNode>> Rows(ApiClient client, Guid vacancy) =>
        [.. (await client.GetJson($"{Api}/vacancies/{vacancy}"))["publications"]!.AsArray().Select(p => p!)];

    private static string Status(JsonNode row) => row["status"]!.GetValue<string>();

    [Fact]
    public async Task Recruiter_publishes_and_the_advert_is_taken_down_with_the_vacancy()
    {
        await using var app = WithBoards();
        var s = await Slice1Scenario.Create(fx);
        var recruiter = HrmFixture.ClientOn(app, s.RecruiterEastUser);
        var vacancy = await s.OpenVacancy();
        (await recruiter.GetJson($"{Api}/job-boards")).AsArray().Where(b => b!["connected"]!.GetValue<bool>()).Select(b => b!["code"]!.GetValue<string>())
            .ShouldBe(["work-ua", "linkedin"]);

        var url = $"{Api}/vacancies/{vacancy}/publications/publish";
        (await recruiter.Post(url, new { sites = new[] { "facebook" }, text = "Текст" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await HrmFixture.ClientOn(app, s.ManagerUser).Post(url, new { sites = new[] { "work-ua" }, text = "Текст" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var accepted = await recruiter.Post(url, new { sites = new[] { "work-ua", "linkedin" }, text = "Текст оголошення" });
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted, await accepted.Content.ReadAsStringAsync());
        (await Rows(recruiter, vacancy)).ShouldAllBe(r => Status(r) == "queued" && r["url"] == null);
        (await recruiter.Post(url, new { sites = new[] { "work-ua" }, text = "Ще раз" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await Drain(app);
        var rows = await Rows(recruiter, vacancy);
        rows.ShouldAllBe(r => Status(r) == "published" && r["url"]!.GetValue<string>().StartsWith("https://"));

        // Одне рекрутер знімає сам, друге знімається разом із вакансією.
        (await recruiter.Post($"{Api}/vacancies/{vacancy}/publications/{rows[0]["id"]}/close")).EnsureSuccessStatusCode();
        await Drain(app);
        (await Rows(recruiter, vacancy)).Select(Status).Order().ShouldBe(["closed", "published"]);
        await fx.Exec($"update recruit.vacancy set status = 'closed', closed_at = now() where id = '{vacancy}'");
        await Sync(app);
        (await Rows(recruiter, vacancy)).ShouldAllBe(r => Status(r) == "closed" && r["error"] == null);
        (await recruiter.Post(url, new { sites = new[] { "work-ua" }, text = "Пізно" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Failures_are_retried_then_reported_and_a_removed_advert_is_noticed()
    {
        await using var app = WithBoards();
        var s = await Slice1Scenario.Create(fx);
        var recruiter = HrmFixture.ClientOn(app, s.RecruiterEastUser);
        var vacancy = await s.OpenVacancy();
        var url = $"{Api}/vacancies/{vacancy}/publications";
        (await recruiter.Post($"{url}/publish", new { sites = new[] { "work-ua" }, text = "[stub-fail]" })).EnsureSuccessStatusCode();
        await Drain(app);
        var row = (await Rows(recruiter, vacancy)).Single();
        Status(row).ShouldBe("queued");
        row["error"].ShouldNotBeNull();
        await Sync(app);
        (await fx.Sql<int>($"select attempts from recruit.vacancy_publication where vacancy_id = '{vacancy}'")).ShouldBe(1);
        for (var i = 0; i < 4; i++)
        {
            await fx.Exec($"update recruit.vacancy_publication set next_attempt_at = now() - interval '1 minute' where vacancy_id = '{vacancy}'");
            await Sync(app);
        }
        Status((await Rows(recruiter, vacancy)).Single()).ShouldBe("failed");
        await Drain(app);
        (await Notices(s.RecruiterEastUser.Id, vacancy)).ShouldBe(1);
        // Повтор знову невдалий, але це новий випадок; оголошення, що не дійшло до сайту, знімається без звернення до нього.
        (await recruiter.Post($"{url}/{row["id"]}/retry")).EnsureSuccessStatusCode();
        (await recruiter.Post($"{url}/{row["id"]}/close")).EnsureSuccessStatusCode();
        await Drain(app);
        Status((await Rows(recruiter, vacancy)).Single()).ShouldBe("closed");

        (await recruiter.Post($"{url}/publish", new { sites = new[] { "work-ua", "linkedin" }, text = "[stub-reject]" })).EnsureSuccessStatusCode();
        await Drain(app);
        (await Rows(recruiter, vacancy)).Count(r => Status(r) == "failed").ShouldBe(2);
        (await Notices(s.RecruiterEastUser.Id, vacancy)).ShouldBe(3);

        var second = await s.OpenVacancy();
        (await recruiter.Post($"{Api}/vacancies/{second}/publications/publish", new { sites = new[] { "work-ua" }, text = "[stub-removed]" })).EnsureSuccessStatusCode();
        await Drain(app);
        await fx.Exec($"update recruit.vacancy_publication set synced_at = now() - interval '2 days' where vacancy_id = '{second}'");
        await Sync(app);
        await Drain(app);
        var removed = (await Rows(recruiter, second)).Single();
        Status(removed).ShouldBe("closed");
        removed["error"]!.GetValue<string>().ShouldContain("зняв");
        (await Notices(s.RecruiterEastUser.Id, second)).ShouldBe(1);
    }

    [Fact]
    public async Task New_vacancy_goes_to_the_sites_from_the_setting()
    {
        await using var app = WithBoards();
        await fx.Exec("update settings.setting set value = 'work-ua, facebook, unknown' where key = 'recruiting.job-boards.auto-sites'");
        try
        {
            var s = await Slice1Scenario.Create(fx);
            var vacancy = await s.OpenVacancy();
            await Drain(app);
            var row = (await Rows(s.RecruiterEast, vacancy)).Single();
            row["siteCode"]!.GetValue<string>().ShouldBe("work-ua");
            Status(row).ShouldBe("published");
        }
        finally { await fx.Exec("update settings.setting set value = '' where key = 'recruiting.job-boards.auto-sites'"); }
    }

    [Fact]
    public async Task Without_connected_sites_the_toggle_cannot_be_enabled()
    {
        async Task<string?> Refusal(WebApplicationFactory<Program> app)
        {
            await using var scope = app.Services.CreateAsyncScope();
            try { foreach (var g in scope.ServiceProvider.GetServices<IFeatureGuard>()) await g.EnsureCanEnable(RecruitingFeatureKeys.JobBoards); }
            catch (Hrm.Platform.Domain.AppException e) { return e.Code; }
            return null;
        }
        (await Refusal(fx.Factory)).ShouldBe("job_boards_not_connected");
        await using var app = WithBoards();
        (await Refusal(app)).ShouldBeNull();
    }

    private Task<long> Notices(Guid user, Guid vacancy) =>
        fx.Sql<long>($"select count(*) from notify.inbox_item where user_id = '{user}' and link = '/recruiting/vacancies/{vacancy}' and dedupe_key like 'vacancy.publication-failed:%'");
}
