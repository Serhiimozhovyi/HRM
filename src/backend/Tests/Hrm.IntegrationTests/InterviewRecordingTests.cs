using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Запис співбесіди (БВ-12, ADR-0037): згода, доступ, стирання, строк, запис із зустрічі. Усі дані вигадані.</summary>
[Collection("hrm")]
public class InterviewRecordingTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";
    private static readonly byte[] Mp3 = [.. "ID3"u8, .. new byte[64]];
    private static readonly object Yes = new { consent = "given", on = "2026-12-01", method = "email" };

    /// <summary>Співбесіда, що вже почалася: планувати в минуле API не дає, тож час зсуває тест.</summary>
    internal static async Task<Guid> HeldInterview(HrmFixture fx, Slice1Scenario s, ApiClient recruiter, string name, string? place = "https://meet.example.test/x")
    {
        var candidate = await s.NewCandidate(s.RecruiterEast, name, Slice1Scenario.UniqueEmail());
        var application = await s.Apply(s.RecruiterEast, await s.OpenVacancy(), candidate, sendLetter: false);
        var slot = (await recruiter.GetJson($"{Api}/applications/{application}/interview-options?days=14&participantIds={s.ManagerUser.Id}"))["slots"]![0]!;
        var response = await recruiter.Post($"{Api}/applications/{application}/interviews", new
        {
            kind = "manager", format = "online", place, startsAt = slot["startsAt"]!.GetValue<DateTimeOffset>(), endsAt = slot["endsAt"]!.GetValue<DateTimeOffset>(),
            participantIds = new[] { s.ManagerUser.Id }, notifyCandidate = false, ignoreConflicts = true
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await recruiter.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    internal static Task Start(HrmFixture fx, Guid id) =>
        fx.Exec($"update recruit.interview set starts_at = now() - interval '2 hours', ends_at = now() - interval '1 hour' where id = '{id}'");

    private static async Task<string> Code(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        return JsonNode.Parse(body)!["code"]?.GetValue<string>() ?? "";
    }

    [Fact]
    public async Task Recording_needs_consent_and_withdrawal_closes_and_erases_it()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = await HeldInterview(fx, s, s.RecruiterEast, $"Записаний {s.Tag}");
        var url = $"{Api}/interviews/{id}/recording";

        (await Code(await s.RecruiterEast.PostFile(url, Mp3, "a.mp3"), HttpStatusCode.Conflict)).ShouldBe("interview_not_held");
        await Start(fx, id);
        (await Code(await s.RecruiterEast.PostFile(url, Mp3, "a.mp3"), HttpStatusCode.Conflict)).ShouldBe("recording_consent_required");
        (await s.RecruiterEast.Put($"{url}/consent", new { consent = "given", on = "2026-12-01" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Put($"{url}/consent", new { consent = "refused", on = "2026-12-01" })).EnsureSuccessStatusCode();
        (await Code(await s.RecruiterEast.Put($"{url}/transcript", new { text = "Без згоди" }), HttpStatusCode.Conflict)).ShouldBe("recording_consent_required");

        (await s.RecruiterEast.Put($"{url}/consent", Yes)).EnsureSuccessStatusCode();
        (await s.RecruiterEast.PostFile(url, Encoding.ASCII.GetBytes("%PDF-1.7"), "a.pdf")).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await s.RecruiterEast.PostFile(url, Encoding.ASCII.GetBytes("не аудіо"), "a.mp3")).StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        var uploaded = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.PostFile(url, Mp3, "розмова.mp3"));
        var file = uploaded["fileId"]!.GetValue<Guid>();
        uploaded["deleteOn"].ShouldNotBeNull();
        (await Code(await s.RecruiterEast.PostFile(url, Mp3, "b.mp3"), HttpStatusCode.Conflict)).ShouldBe("recording_exists");
        (await s.RecruiterEast.Put($"{url}/transcript", new { text = "Вигадана розшифровка" })).EnsureSuccessStatusCode();

        // Учасник слухає й читає, але не змінює; хто лише бачить кандидата чи чужий рекрутер — 404.
        var manager = await s.Manager.GetJson(url);
        manager["canManage"]!.GetValue<bool>().ShouldBeFalse();
        (await s.Manager.GetJson($"{url}/content"))["transcript"]!.GetValue<string>().ShouldBe("Вигадана розшифровка");
        (await (await s.Manager.Get($"/api/v1/files/{file}")).Content.ReadAsByteArrayAsync()).ShouldBe(Mp3);
        (await s.Manager.Delete(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", Hrm.Platform.Security.ScopeKind.Subtree, s.Org.Sales));
        foreach (var stranger in new[] { other, s.RecruiterWest })
        {
            (await stranger.Get(url)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.Get($"{url}/content")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await stranger.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        (await RowState(s.Manager, id)).ShouldBe("ready");
        (await RowState(other, id)).ShouldBeNull();
        (await fx.Sql<long>($"select count(*) from audit.access_log where entity_type = 'InterviewRecording' and entity_id = '{id}' and action = 'view'")).ShouldBe(1);
        (await fx.Sql<long>($"select count(*) from audit.access_log where entity_type = 'File' and entity_id = '{file}' and action = 'download'")).ShouldBe(1);
        (await fx.Sql<long>("select count(*) from audit.change_log where changes::text like '%Вигадана розшифровка%'")).ShouldBe(0);

        // Відкликання: доступу немає одразу, вміст зникає з бази й сховища після обробки події.
        var withdrawn = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Put($"{url}/consent", new { consent = "withdrawn", on = "2026-12-02", method = "verbal" }));
        withdrawn["erasePending"]!.GetValue<bool>().ShouldBeTrue();
        withdrawn["fileId"].ShouldBeNull();
        (await s.RecruiterEast.Get($"/api/v1/files/{file}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.GetJson($"{url}/content"))["transcript"].ShouldBeNull();
        await fx.Drain();
        (await fx.Sql<long>($"select count(*) from recruit.interview_recording where interview_id = '{id}' and file_id is null and transcript is null and erased_at is not null")).ShouldBe(1);
        (await fx.Sql<long>($"select count(*) from files.file where id = '{file}'")).ShouldBe(0);
        (await s.RecruiterEast.Put($"{url}/consent", Yes)).EnsureSuccessStatusCode();
        (await s.RecruiterEast.PostFile(url, Mp3, "нова.mp3")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Recording_is_erased_after_the_retention_term_even_with_the_toggle_off()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = await HeldInterview(fx, s, s.RecruiterEast, $"Давній {s.Tag}");
        await Start(fx, id);
        var url = $"{Api}/interviews/{id}/recording";
        (await s.RecruiterEast.Put($"{url}/consent", Yes)).EnsureSuccessStatusCode();
        (await s.RecruiterEast.PostFile(url, Mp3, "a.mp3")).EnsureSuccessStatusCode();

        await Jobs(fx.Factory, j => j.EraseExpired());
        (await s.RecruiterEast.GetJson(url))["fileId"].ShouldNotBeNull();
        await fx.Exec($"update recruit.interview_recording set content_since = now() - interval '91 days' where interview_id = '{id}'");
        await Jobs(fx.Factory, j => j.EraseExpired());
        var state = await s.RecruiterEast.GetJson(url);
        state["fileId"].ShouldBeNull();
        state["eraseReason"]!.GetValue<string>().ShouldBe("retention");
    }

    [Fact]
    public async Task Meeting_recording_is_fetched_only_with_consent()
    {
        await using var app = fx.Factory.WithWebHostBuilder(b => b
            .UseSetting("Recruiting:Calendar:Adapter", "stub").UseSetting("Recruiting:Calendar:AllowStub", "true")
            .UseSetting("Recruiting:Recordings:Adapter", "stub").UseSetting("Recruiting:Recordings:AllowStub", "true"));
        var s = await Slice1Scenario.Create(fx);
        var recruiter = HrmFixture.ClientOn(app, s.RecruiterEastUser);
        var id = await HeldInterview(fx, s, recruiter, $"Онлайновий {s.Tag}", place: null);
        for (var i = 0; i < 50; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None) == 0) break;
        }
        await Start(fx, id);
        var url = $"{Api}/interviews/{id}/recording";
        await Jobs(app, j => j.FetchFromMeetings());
        (await recruiter.GetJson(url))["consent"].ShouldBeNull();

        var ready = await recruiter.Read<JsonNode>(await recruiter.Put($"{url}/consent", Yes));
        ready["canFetch"]!.GetValue<bool>().ShouldBeTrue();
        await Jobs(app, j => j.FetchFromMeetings());
        var fetched = await recruiter.GetJson(url);
        fetched["fileSource"]!.GetValue<string>().ShouldBe("meeting");
        fetched["hasTranscript"]!.GetValue<bool>().ShouldBeTrue();
        fetched["canFetch"]!.GetValue<bool>().ShouldBeFalse();

        // Видалений рекрутером запис джоба не повертає.
        (await recruiter.Delete(url)).EnsureSuccessStatusCode();
        await fx.Drain();
        await Jobs(app, j => j.FetchFromMeetings());
        (await recruiter.GetJson(url))["fileId"].ShouldBeNull();
    }

    private static async Task<string?> RowState(ApiClient client, Guid id) =>
        (await client.GetJson($"{Api}/interviews")).AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!["recording"]?.GetValue<string>();

    private static async Task Jobs(WebApplicationFactory<Program> app, Func<IRecordingJobs, Task> run)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await run(scope.ServiceProvider.GetRequiredService<IRecordingJobs>());
    }
}

public partial class AiTests
{
    [Fact]
    public async Task Interview_review_reads_a_masked_transcript_and_disappears_with_the_consent()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = await InterviewRecordingTests.HeldInterview(fx, s, s.RecruiterEast, $"Мирослава Оглядова{s.Tag}");
        await InterviewRecordingTests.Start(fx, id);
        var url = $"/api/v1/recruiting/interviews/{id}/recording";
        (await s.RecruiterEast.Put($"{url}/consent", new { consent = "given", on = "2026-12-01", method = "written" })).EnsureSuccessStatusCode();
        (await s.RecruiterEast.Post($"{url}/ai/review")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await s.RecruiterEast.Put($"{url}/transcript", new { text = $"Розмовляли з Мирославою Оглядова{s.Tag}, пошта vygadana@example.test. Досвід п'ять років." })).EnsureSuccessStatusCode();

        var started = await s.RecruiterEast.Post($"{url}/ai/review");
        started.StatusCode.ShouldBe(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync());
        var taskId = (await s.RecruiterEast.Read<JsonNode>(started))["taskId"]!.GetValue<Guid>();
        var agent = Bearer(await CreateAgent(s.Hr, "recruiting.interview-review"));
        var (taskToken, _) = await Claim(agent, taskId);
        await using (var mcp = await Mcp(taskToken))
        {
            var input = JsonNode.Parse(Ok(await mcp.CallToolAsync("get_task_input")))!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            input.ShouldContain("Досвід п");
            input.ShouldNotContain("Мирослав");
            input.ShouldNotContain("vygadana@example.test");
            var result = JsonSerializer.SerializeToElement(new
            {
                summary = "Кандидат розповів про досвід.", points = new[] { new { requirement = "Досвід", match = "confirmed", evidence = "П'ять років" } },
                strengths = new[] { "Досвід" }, concerns = Array.Empty<string>(), followUpQuestions = new[] { "Чому шукає роботу?" }
            }, Json);
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = result, ["model"] = "m", ["agentRunId"] = null }));
        }
        (await s.Manager.GetJson($"{url}/content"))["review"]!["points"]!.AsArray().Count.ShouldBe(1);
        await fx.Drain();
        (await fx.Sql<string>($"select link from notify.inbox_item where dedupe_key = 'ai.task-finished:{taskId}'")).ShouldStartWith("/recruiting/applications/");

        (await s.RecruiterEast.Put($"{url}/consent", new { consent = "withdrawn", on = "2026-12-02", method = "email" })).EnsureSuccessStatusCode();
        await fx.Drain();
        (await fx.Sql<long>($"select count(*) from ai.task where id = '{taskId}' and result is null")).ShouldBe(1);
        (await s.RecruiterEast.Post($"{url}/ai/review")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }
}
