using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.AiTasks.Application;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Files.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace Hrm.IntegrationTests;

/// <summary>Зріз 3 після рев'ю: межі витягу тексту, ліміти й журнал відмов агента, строгий розбір, замок, псевдоніми, вебхук.</summary>
public partial class AiTests
{
    private async Task<Guid> StartApplicationQuestions(Slice1Scenario s, Guid vacancyId, Guid applicationId)
    {
        var response = await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancyId}/ai/interview-questions", new { applicationId });
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await s.RecruiterEast.Read<JsonNode>(response))["taskId"]!.GetValue<Guid>();
    }

    private async Task<Guid> StartResume(Slice1Scenario s, Guid candidate, Guid fileId)
    {
        var start = await s.RecruiterEast.Post($"/api/v1/recruiting/candidates/{candidate}/ai/resume-parse", new { fileId });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        return (await s.RecruiterEast.Read<JsonNode>(start))["taskId"]!.GetValue<Guid>();
    }

    /// <summary>JSON без \uXXXX-екранування: інакше перевірки «не містить кирилиці» нічого не перевіряють.</summary>
    private static string Plain(string json) =>
        JsonNode.Parse(json)!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static string Base64Text(string resourceJson) =>
        Encoding.ASCII.GetString(Convert.FromBase64String(JsonNode.Parse(resourceJson)!["base64"]!.GetValue<string>()));

    // ---- #1 Витяг тексту ----

    private static byte[] Docx(Action<ZipArchive> fill)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Put(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(text);
            }
            Put("[Content_Types].xml", """<?xml version="1.0"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>""");
            fill(zip);
        }
        return buffer.ToArray();
    }

    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    [Fact]
    public async Task Docx_text_is_extracted_by_paragraphs()
    {
        var docx = Docx(zip =>
        {
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            w.Write($"""<?xml version="1.0"?><w:document xmlns:w="{WordNs}"><w:body><w:p><w:r><w:t>Ivan Test</w:t></w:r></w:p><w:p><w:r><w:t>Accountant</w:t></w:r></w:p></w:body></w:document>""");
        });
        await using var scope = fx.Factory.Services.CreateAsyncScope();

        var text = await scope.ServiceProvider.GetRequiredService<IFileTextExtractor>().Extract(new MemoryStream(docx), "cv.docx", "application/octet-stream");

        text.ShouldNotBeNull();
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ShouldBe(["Ivan Test", "Accountant"]);
    }

    [Fact]
    public async Task Docx_zip_bomb_yields_no_text_without_inflating_it()
    {
        // 60 МБ однакових символів стискаються в десятки КБ: межа розпакованого розміру й коефіцієнта стиснення.
        var bomb = Docx(zip =>
        {
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml", CompressionLevel.SmallestSize).Open());
            w.Write($"""<?xml version="1.0"?><w:document xmlns:w="{WordNs}"><w:body><w:p><w:r><w:t>""");
            var chunk = new string('a', 1024 * 1024);
            for (var i = 0; i < 60; i++) w.Write(chunk);
            w.Write("</w:t></w:r></w:p></w:body></w:document>");
        });
        bomb.Length.ShouldBeLessThan(1024 * 1024);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var before = GC.GetTotalAllocatedBytes();

        var text = await scope.ServiceProvider.GetRequiredService<IFileTextExtractor>().Extract(new MemoryStream(bomb), "cv.docx", "application/octet-stream");

        text.ShouldBeNull();
        (GC.GetTotalAllocatedBytes() - before).ShouldBeLessThan(40L * 1024 * 1024);
    }

    [Fact]
    public async Task Pdf_extraction_gives_up_after_the_timeout()
    {
        using var slow = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Files:TextExtraction:TimeoutMs", "0"));
        await using var scope = slow.Services.CreateAsyncScope();

        var text = await scope.ServiceProvider.GetRequiredService<IFileTextExtractor>().Extract(new MemoryStream(TwoLinePdf()), "cv.pdf", "application/pdf");

        text.ShouldBeNull();
    }

    [Fact]
    public async Task Resource_is_cached_per_attempt_and_task_tokens_read_only_their_own_resume()
    {
        var s = await Slice1Scenario.Create(fx);
        var ca = await s.NewCandidate(s.RecruiterEast, "Кеш Перший");
        var cb = await s.NewCandidate(s.RecruiterEast, "Кеш Другий");
        var fa = await s.UploadResume(s.RecruiterEast, ca, "MARKER-A-RESUME");
        var fb = await s.UploadResume(s.RecruiterEast, cb, "MARKER-B-RESUME");
        var ta = await StartResume(s, ca, fa);
        var tb = await StartResume(s, cb, fb);
        var agent = Bearer(await CreateAgent(s.Hr, Resume));
        var (tokenA, _) = await Claim(agent, ta);
        await Claim(agent, tb);
        var args = new Dictionary<string, object?> { ["reference"] = "resume" };

        await using var mcp = await Mcp(tokenA);
        var first = Base64Text(Ok(await mcp.CallToolAsync("get_resource", args)));
        first.ShouldContain("MARKER-A-RESUME");
        first.ShouldNotContain("MARKER-B-RESUME");
        // REST-обгортка з токеном A теж віддає лише резюме A.
        var rest = await Bearer(tokenA).GetAsync("/agent/v1/task/resources/resume");
        Encoding.ASCII.GetString(await rest.Content.ReadAsByteArrayAsync()).ShouldContain("MARKER-A-RESUME");

        // Повторне читання в межах спроби — з кешу: файл (вигадано) став недоступним, а ресурс усе одно віддається.
        await fx.Exec($"update files.file set scan_status = 'infected' where id = '{fa}'");
        Base64Text(Ok(await mcp.CallToolAsync("get_resource", args))).ShouldContain("MARKER-A-RESUME");
        (await TaskStatus(ta)).ShouldBe("claimed");
    }

    // ---- #2 Ліміти, тіло запиту, журнал відмов ----

    [Fact]
    public async Task Unknown_tokens_are_limited_by_ip_and_not_written_to_the_call_log()
    {
        using var limited = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:RateLimit:IpPerMinute", "5"));
        var before = await fx.Sql<int>("select count(*)::int as \"Value\" from ai.tool_call_log where outcome = 'denied' and token_id is null and client_id is null");
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 8; i++)
        {
            var http = limited.CreateClient();
            // Кожен запит — новий вигаданий токен: ліміт на токен це не стримало б.
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "hrmak_" + Guid.NewGuid().ToString("N") + "xxxxxxxxxx");
            statuses.Add((await http.GetAsync("/agent/v1/tasks")).StatusCode);
        }

        statuses.Take(5).ShouldAllBe(x => x == HttpStatusCode.Unauthorized);
        statuses.Skip(5).ShouldAllBe(x => x == HttpStatusCode.TooManyRequests);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from ai.tool_call_log where outcome = 'denied' and token_id is null and client_id is null"))
            .ShouldBe(before);
    }

    [Fact]
    public async Task Known_but_revoked_tokens_are_still_logged_as_denied()
    {
        var s = await Slice1Scenario.Create(fx);
        var created = await s.Hr.Read<JsonNode>(await s.Hr.Post("/api/v1/ai/agent-clients", new { name = "denied-log", allowedTypes = new[] { Questions }, expiresInDays = 7 }));
        var clientId = created["client"]!["id"]!.GetValue<Guid>();
        (await s.Hr.Post($"/api/v1/ai/agent-clients/{clientId}/revoke")).EnsureSuccessStatusCode();

        (await Bearer(created["token"]!.GetValue<string>()).GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.tool_call_log where client_id = '{clientId}' and outcome = 'denied'")).ShouldBe(1);
    }

    [Fact]
    public async Task Agent_request_body_is_capped_at_one_megabyte()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        var big = new StringContent("{\"code\":\"" + new string('x', 1_100_000) + "\",\"retryable\":true}", Encoding.UTF8, "application/json");

        (await Bearer(taskToken).PostAsync("/agent/v1/task/failure", big)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        var mcp = new StringContent(new string(' ', 1_100_000), Encoding.UTF8, "application/json");
        (await Bearer(taskToken).PostAsync("/mcp", mcp)).StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        (await TaskStatus(taskId)).ShouldBe("claimed");
    }

    // ---- #3 Строгий розбір ----

    [Fact]
    public async Task Null_in_result_is_an_invalid_submission_not_a_server_error()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        await using var mcp = await Mcp(taskToken);

        foreach (var result in new[]
                 {
                     """{"questions":null,"criteria":[]}""",
                     """{"questions":[null,null,null,null,null],"criteria":[]}""",
                     """{"questions":[{"competency":"a","question":null,"type":"technical","listenFor":"x"}],"criteria":null}"""
                 })
            (await Fails(mcp, "submit_result", new Dictionary<string, object?>
            {
                ["result"] = JsonDocument.Parse(result).RootElement, ["model"] = "m", ["agentRunId"] = null
            })).ShouldContain("перевірк");

        (await TaskStatus(taskId)).ShouldBe("failed");
        (await fx.Sql<string>($"select error_code as \"Value\" from ai.task where id = '{taskId}'")).ShouldBe("invalid_result");
    }

    // ---- #4 Вільний текст агента ----

    [Fact]
    public async Task Agent_free_text_is_whitelisted_and_the_message_is_erased_by_retention()
    {
        var s = await Slice1Scenario.Create(fx);
        var failing = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (failToken, _) = await Claim(agent, failing);
        (await Bearer(failToken).PostAsJsonAsync("/agent/v1/task/failure",
            new { code = "Іван Петренко 0501234567", message = "Текст резюме: Іван Петренко", retryable = false }, Json)).EnsureSuccessStatusCode();

        (await fx.Sql<string>($"select error_code as \"Value\" from ai.task where id = '{failing}'")).ShouldBe("agent_failure");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where changes::text like '%Петренко%'")).ShouldBe(0);

        var ok = await StartQuestions(s, await s.OpenVacancy());
        var (okToken, _) = await Claim(agent, ok);
        await using (var mcp = await Mcp(okToken))
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?>
            {
                ["result"] = Questions5(), ["model"] = "<img src=x onerror=alert(1)>", ["agentRunId"] = "запуск Іван"
            }));
        (await fx.Sql<string>($"select model as \"Value\" from ai.task where id = '{ok}'")).ShouldBe("unknown");
        (await fx.Sql<bool>($"select (agent_run_id is null) as \"Value\" from ai.task where id = '{ok}'")).ShouldBeTrue();

        await fx.Exec($"update ai.task set finished_at = now() - interval '400 days' where id = '{failing}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IAiTaskJobs>().Retention();
        (await fx.Sql<bool>($"select (error_message is null) as \"Value\" from ai.task where id = '{failing}'")).ShouldBeTrue();
    }

    // ---- #5 Замок для питань за заявкою ----

    [Fact]
    public async Task Application_level_questions_are_not_claimed_while_the_gate_is_closed()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Замок Заявки");
        await GiveProfile(s.RecruiterEast, candidate);
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate);
        var appTask = await StartApplicationQuestions(s, vacancy, application);
        var vacancyTask = await StartQuestions(s, vacancy);
        var agentToken = await CreateAgent(s.Hr, Questions);

        using var locked = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:CandidatePersonalData:Enforce", "true"));
        var agent = locked.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);

        // Конкретна задача за заявкою — 409 ai_pd_not_approved.
        var direct = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId = appTask }, Json);
        direct.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await direct.Code()).ShouldBe("ai_pd_not_approved");
        // Список черги її не показує.
        var queued = (await ReadJson(await agent.GetAsync($"/agent/v1/tasks?types={Questions}")))!.AsArray();
        queued.Select(t => t!["taskId"]!.GetValue<Guid>()).ShouldNotContain(appTask);

        // Захоплення без taskId забирає все доступне, але не задачу за заявкою; питання за вакансією — так.
        var claimed = new List<Guid>();
        for (var i = 0; i < 200; i++)
        {
            var response = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { types = new[] { Questions } }, Json);
            if (response.StatusCode == HttpStatusCode.NoContent) break;
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            claimed.Add((await ReadJson(response))!["taskId"]!.GetValue<Guid>());
        }
        claimed.ShouldContain(vacancyTask);
        claimed.ShouldNotContain(appTask);
        (await TaskStatus(appTask)).ShouldBe("queued");

        // Замок відкритий (Testing) — задача за заявкою захоплюється.
        await Claim(Bearer(agentToken), appTask);
    }

    // ---- #6 Псевдонімізація профілю ----

    [Fact]
    public async Task Profile_text_sent_to_the_agent_has_no_name_contacts_or_city()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var email = Slice1Scenario.UniqueEmail("pseudo");
        var candidate = await s.NewCandidate(s.RecruiterEast, "Остапчук Мирослава Тарасівна", email, ["0671234567"]);
        (await s.RecruiterEast.Put($"/api/v1/recruiting/candidates/{candidate}/profile", new
        {
            summary = $"Мирослава Остапчук, Київ. Пишіть {email} або +38 (067) 123-45-67, чи на myroslava.o@gmail.com, тел. 093 765 43 21. Працювала у 2015-2020.",
            totalExperienceYears = 5, skills = new[] { "Excel", "Остапчук" },
            languages = Array.Empty<object>(),
            experience = new[] { new { position = "Бухгалтер", company = "ТОВ Ромашка", years = "2015-2020", description = "Звіти для Мирославою підписані" } },
            education = Array.Empty<object>()
        })).EnsureSuccessStatusCode();
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        var start = await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist");
        var taskId = (await s.RecruiterEast.Read<JsonNode>(start))["taskId"]!.GetValue<Guid>();
        var (token, _) = await Claim(Bearer(await CreateAgent(s.Hr, Shortlist)), taskId);

        await using var mcp = await Mcp(token);
        var input = Plain(Ok(await mcp.CallToolAsync("get_task_input")));

        foreach (var leaked in new[] { "Остапчук", "Мирослав", "Тарасівна", "Київ", email, "gmail", "123-45-67", "1234567", "765 43 21" })
            input.ShouldNotContain(leaked, Case.Insensitive);
        input.ShouldContain("Excel");
        input.ShouldContain("2015-2020");
        input.ShouldContain("Бухгалтер");
    }

    // ---- #9 Контракт агента ----

    [Fact]
    public async Task Completed_token_reads_task_state_for_a_short_grace_window()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var (taskToken, _) = await Claim(Bearer(await CreateAgent(s.Hr, Questions)), taskId);
        await using (var mcp = await Mcp(taskToken))
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = Questions5(), ["model"] = "m", ["agentRunId"] = null }));

        var state = await Bearer(taskToken).GetAsync("/agent/v1/task");
        state.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadJson(state))!["status"]!.GetValue<string>().ShouldBe("completed");
        (await Bearer(taskToken).PostAsync("/agent/v1/task/lease", null)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        await fx.Exec($"update ai.task_token set revoked_at = now() - interval '20 minutes' where task_id = '{taskId}'");
        (await Bearer(taskToken).GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- #10 Паралельне захоплення ----

    [Fact]
    public async Task Parallel_claims_get_distinct_tasks()
    {
        var s = await Slice1Scenario.Create(fx);
        for (var i = 0; i < 6; i++) await StartQuestions(s, await s.OpenVacancy());
        var token = await CreateAgent(s.Hr, Questions);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            Bearer(token).PostAsJsonAsync("/agent/v1/tasks/claim", new { types = new[] { Questions } }, Json)));

        var ids = new List<Guid>();
        foreach (var r in responses)
        {
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            ids.Add((await ReadJson(r))!["taskId"]!.GetValue<Guid>());
        }
        ids.Distinct().Count().ShouldBe(6);
        foreach (var id in ids)
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.task_token where task_id = '{id}'")).ShouldBe(1);
    }

    // ---- #8 Замок і ознаки продакшну ----

    [Fact]
    public void Testing_host_with_production_markers_refuses_to_start()
    {
        using var prodLike = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Portal:PublicBaseUrl", "https://portal.example.com"));

        Should.Throw<Exception>(() => _ = prodLike.Server).ToString().ShouldContain("схожа на продакшн");
    }

    // ---- #11 Вебхук ----

    private sealed class CaptureHandler(List<(HttpRequestMessage Request, string Body)> sink, HttpStatusCode status) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (sink) sink.Add((request, body));
            return new HttpResponseMessage(request.RequestUri!.Host.StartsWith("down", StringComparison.Ordinal) ? HttpStatusCode.BadGateway : status);
        }
    }

    [Fact]
    public async Task Webhook_is_signed_has_no_personal_data_and_is_delivered_per_agent()
    {
        var s = await Slice1Scenario.Create(fx);
        var sink = new List<(HttpRequestMessage Request, string Body)>();
        using var hooked = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddHttpClient("ai-webhook").AddHttpMessageHandler(() => new CaptureHandler(sink, HttpStatusCode.OK))));

        var good = await s.Hr.Read<JsonNode>(await s.Hr.Post("/api/v1/ai/agent-clients", new
        {
            name = "hook-good", allowedTypes = new[] { Questions }, expiresInDays = 7, webhookUrl = "https://agent.example.test/hook", webhookSecret = "test-secret-1234567890"
        }));
        good["webhookSecret"].ShouldBeNull();
        // Секрет із самих пробілів — як не переданий: згенерований секрет показується один раз.
        var down = await s.Hr.Read<JsonNode>(await s.Hr.Post("/api/v1/ai/agent-clients", new
        {
            name = "hook-down", allowedTypes = new[] { Questions }, expiresInDays = 7, webhookUrl = "https://down.example.test/hook", webhookSecret = "   "
        }));
        down["webhookSecret"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        var goodId = good["client"]!["id"]!.GetValue<Guid>();
        var downId = down["client"]!["id"]!.GetValue<Guid>();
        try
        {
            var vacancy = await s.OpenVacancy();
            var taskId = await StartQuestions(s, vacancy);

            // Подія «задачу створено» → окреме повідомлення outbox на кожного агента з вебхуком.
            await using (var scope = hooked.Services.CreateAsyncScope())
                foreach (var handler in scope.ServiceProvider.GetServices<IIntegrationEventHandler<AiTaskCreated>>())
                    await handler.Handle(new AiTaskCreated(taskId, Questions), CancellationToken.None);
            var perAgent = await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where type = 'ai.agent-webhook-due' and payload->>'TaskId' = '{taskId}' and payload->>'ClientId' in ('{goodId}', '{downId}')");
            perAgent.ShouldBe(2);

            // Доставка одному агенту: тіло без ПД і токена, підпис HMAC перевіряється секретом агента.
            await using (var scope = hooked.Services.CreateAsyncScope())
            {
                var hook = scope.ServiceProvider.GetRequiredService<IAgentHook>();
                await hook.Notify(new AgentHookMessage(Questions, taskId, DateTimeOffset.UtcNow, goodId));
                // Збій іншого агента — виняток лише його доставки (outbox повторить лише її).
                await Should.ThrowAsync<HttpRequestException>(() => hook.Notify(new AgentHookMessage(Questions, taskId, DateTimeOffset.UtcNow, downId)));
            }
            var (request, body) = sink.Single(x => x.Request.RequestUri!.Host == "agent.example.test");
            var json = JsonNode.Parse(body)!.AsObject();
            json.Select(p => p.Key).Order().ShouldBe(["at", "event", "taskId", "type"]);
            json["taskId"]!.GetValue<Guid>().ShouldBe(taskId);
            body.ShouldNotContain("hrmtt_");
            var signature = request.Headers.GetValues(WebhookSignature.Header).Single();
            WebhookSignature.Verify("test-secret-1234567890", signature, body, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5)).ShouldBeTrue();
            WebhookSignature.Verify("wrong-secret", signature, body, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5)).ShouldBeFalse();
        }
        finally
        {
            (await s.Hr.Post($"/api/v1/ai/agent-clients/{goodId}/revoke")).EnsureSuccessStatusCode();
            (await s.Hr.Post($"/api/v1/ai/agent-clients/{downId}/revoke")).EnsureSuccessStatusCode();
        }
    }

    // ---- #12 Реальний час ----

    [Theory]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"inboxChanged","args":{}}""", true)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"aiTaskUpdated","args":{"taskId":"0196f000-0000-7000-8000-000000000002","type":"recruiting.shortlist","status":"completed","subjectType":"vacancy","subjectId":"0196f000-0000-7000-8000-000000000003"}}""", true)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"forceLogout","args":{}}""", false)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"inboxChanged","args":{"html":"<b>x</b>"}}""", false)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"aiTaskUpdated","args":{"taskId":"x","type":"t","status":"s","subjectType":"v","subjectId":"y"}}""", false)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"aiTaskUpdated","args":{"taskId":"0196f000-0000-7000-8000-000000000002","type":"<script>","status":"completed","subjectType":"vacancy","subjectId":"0196f000-0000-7000-8000-000000000003"}}""", false)]
    [InlineData("""{"user":"0196f000-0000-7000-8000-000000000001","method":"aiTaskUpdated","args":{"taskId":"0196f000-0000-7000-8000-000000000002","type":"recruiting.shortlist","status":"completed","subjectType":"vacancy","subjectId":"0196f000-0000-7000-8000-000000000003","name":"Іван"}}""", false)]
    [InlineData("""not json""", false)]
    public void Realtime_dispatch_forwards_only_known_methods_and_shapes(string payload, bool forwarded) =>
        (RealtimeEnvelope.Parse(payload) is not null).ShouldBe(forwarded);

    [Fact]
    public async Task Hub_origin_is_checked_against_the_configured_origins()
    {
        var foreign = new HttpRequestMessage(HttpMethod.Post, "/hubs/app/negotiate?negotiateVersion=1");
        foreign.Headers.Add("Origin", "https://evil.example.com");
        (await fx.Factory.CreateClient().SendAsync(foreign)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var configured = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Realtime:AllowedOrigins:0", "https://hrm.example.com"));
        var sameHost = new HttpRequestMessage(HttpMethod.Post, "/hubs/app/negotiate?negotiateVersion=1");
        sameHost.Headers.Add("Origin", "http://localhost");
        // З налаштованим списком Host запиту вже не довіряється.
        (await configured.CreateClient().SendAsync(sameHost)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var allowed = new HttpRequestMessage(HttpMethod.Post, "/hubs/app/negotiate?negotiateVersion=1");
        allowed.Headers.Add("Origin", "https://hrm.example.com");
        (await configured.CreateClient().SendAsync(allowed)).StatusCode.ShouldNotBe(HttpStatusCode.Forbidden);
    }

    // ---- #13 Помилки прийняття — 4xx, а не 500 ----

    [Fact]
    public async Task Bad_decisions_answer_400_and_double_apply_409()
    {
        var s = await Slice1Scenario.Create(fx);
        var candidate = await s.NewCandidate(s.RecruiterEast, "Рішення Кандидат");
        var fileId = await s.UploadResume(s.RecruiterEast, candidate, "decisions");
        var taskId = await StartResume(s, candidate, fileId);
        var (token, _) = await Claim(Bearer(await CreateAgent(s.Hr, Resume)), taskId);
        await using (var mcp = await Mcp(token))
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?>
            {
                ["result"] = JsonSerializer.SerializeToElement(new { skills = new[] { "C#" }, city = "Львів" }, Json), ["model"] = "m", ["agentRunId"] = null
            }));
        var url = $"/api/v1/recruiting/candidates/{candidate}/ai/resume-parse/{taskId}/apply";

        var wrongType = await s.RecruiterEast.Post(url, new { fields = Array.Empty<object>(), profile = new[] { new { key = "skills", decision = "edited", value = (object)"не список" } } });
        wrongType.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await wrongType.Content.ReadAsStringAsync());
        var nullItem = await s.RecruiterEast.Post(url, new { fields = Array.Empty<object>(), profile = new[] { new { key = "skills", decision = "edited", value = (object)new string?[] { "SQL", null } } } });
        nullItem.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await nullItem.Content.ReadAsStringAsync());

        var body = new { fields = new[] { new { key = "city", decision = "accepted" } }, profile = Array.Empty<object>() };
        var results = await Task.WhenAll(s.RecruiterEast.Post(url, body), s.RecruiterEast.Post(url, body));
        results.Count(r => r.IsSuccessStatusCode).ShouldBe(1);
        var loser = results.Single(r => !r.IsSuccessStatusCode);
        loser.StatusCode.ShouldBe(HttpStatusCode.Conflict, await loser.Content.ReadAsStringAsync());
        (await loser.Code()).ShouldBeOneOf("ai_suggestion_already_applied", "concurrency");
    }

    [Fact]
    public async Task Duplicate_question_decisions_answer_400()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var taskId = await StartQuestions(s, vacancy);
        var (token, _) = await Claim(Bearer(await CreateAgent(s.Hr, Questions)), taskId);
        await using (var mcp = await Mcp(token))
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = Questions5(), ["model"] = "m", ["agentRunId"] = null }));

        var put = await s.RecruiterEast.Put($"/api/v1/recruiting/vacancies/{vacancy}/interview-questions", new
        {
            questions = Array.Empty<object>(), criteria = Array.Empty<object>(), aiTaskId = taskId,
            decisions = new[] { new { kind = "question", key = "q1", decision = "accepted" }, new { kind = "question", key = "q1", decision = "rejected" } }
        });

        put.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await put.Content.ReadAsStringAsync());
    }

    // ---- #16 Погодження заявки без тіла ----

    [Fact]
    public async Task Approve_without_body_or_content_type_works()
    {
        var s = await Slice1Scenario.Create(fx);
        async Task<Guid> Submitted()
        {
            var created = await s.Manager.Read<JsonNode>(await s.Manager.Post("/api/v1/recruiting/requisitions",
                new { staffingUnitId = s.Org.EastUnit, headcount = 1, fields = new { reason = "Розширення команди" } }));
            var id = created["id"]!.GetValue<Guid>();
            (await s.Manager.Post($"/api/v1/recruiting/requisitions/{id}/submit")).EnsureSuccessStatusCode();
            return id;
        }
        await s.Hr.EnsureAntiforgery();

        var bare = await s.Hr.Http.PostAsync($"/api/v1/recruiting/requisitions/{await Submitted()}/approve", null);
        bare.IsSuccessStatusCode.ShouldBeTrue($"{(int)bare.StatusCode} {await bare.Content.ReadAsStringAsync()}");

        var emptyJson = await s.Hr.Http.PostAsync($"/api/v1/recruiting/requisitions/{await Submitted()}/approve",
            new StringContent("", Encoding.UTF8, "application/json"));
        emptyJson.IsSuccessStatusCode.ShouldBeTrue($"{(int)emptyJson.StatusCode} {await emptyJson.Content.ReadAsStringAsync()}");
    }
}
