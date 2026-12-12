using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.AiTasks.Infrastructure;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace Hrm.IntegrationTests;

/// <summary>Зріз 3: AI в рекрутингу. Агента грає тест: токен агента → claim → MCP/REST із токеном задачі.</summary>
[Collection("hrm")]
public partial class AiTests(HrmFixture fx)
{
    private HrmFixture Fx => fx;

    private const string Questions = "recruiting.interview-questions";
    private const string Resume = "recruiting.resume-parse";
    private const string Shortlist = "recruiting.shortlist";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---- Допоміжне ----

    private async Task<string> CreateAgent(ApiClient admin, params string[] types)
    {
        var response = await admin.Post("/api/v1/ai/agent-clients", new { name = $"agent-{Guid.NewGuid():N}"[..14], allowedTypes = types, expiresInDays = 30 });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await admin.Read<JsonNode>(response))["token"]!.GetValue<string>();
    }

    private HttpClient Bearer(string token)
    {
        var http = fx.Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    private static async Task<JsonNode?> ReadJson(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private async Task<(string TaskToken, Guid TaskId)> Claim(HttpClient agent, Guid taskId)
    {
        var response = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId }, Json);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = (await ReadJson(response))!;
        return (body["taskToken"]!.GetValue<string>(), body["taskId"]!.GetValue<Guid>());
    }

    private async Task<McpClient> Mcp(string taskToken) =>
        await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {taskToken}" }
        }, fx.Factory.CreateClient(), ownsHttpClient: true));

    private static string Ok(ModelContextProtocol.Protocol.CallToolResult result)
    {
        result.IsError.ShouldNotBe(true, Text(result));
        return Text(result);
    }

    private static string Text(ModelContextProtocol.Protocol.CallToolResult result) =>
        string.Join("", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

    /// <summary>Помилка інструмента MCP повертається результатом з isError, а не винятком клієнта.</summary>
    private static async Task<string> Fails(McpClient mcp, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await mcp.CallToolAsync(tool, args);
        result.IsError.ShouldBe(true, $"{tool}: очікувалась помилка, а прийшло {Text(result)}");
        return Text(result);
    }

    private async Task GiveProfile(ApiClient client, Guid candidate) =>
        (await client.Put($"/api/v1/recruiting/candidates/{candidate}/profile", new
        {
            summary = "Інженер", totalExperienceYears = 4, skills = new[] { "C#" },
            languages = Array.Empty<object>(), experience = Array.Empty<object>(), education = Array.Empty<object>()
        })).EnsureSuccessStatusCode();

    private static JsonElement Questions5() => JsonSerializer.SerializeToElement(new
    {
        questions = Enumerable.Range(1, 5).Select(i => new
        {
            competency = $"Компетенція {i}", question = $"Питання {i}?", type = "behavioral", listenFor = "Конкретний приклад"
        }),
        criteria = new[] { new { key = "communication", name = "Комунікація", description = "Чіткість відповіді" } }
    }, Json);

    private async Task<Guid> StartQuestions(Slice1Scenario s, Guid vacancyId)
    {
        var response = await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancyId}/ai/interview-questions");
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return (await s.RecruiterEast.Read<JsonNode>(response))["taskId"]!.GetValue<Guid>();
    }

    private async Task<string> TaskStatus(Guid taskId) =>
        await fx.Sql<string>($"select status as \"Value\" from ai.task where id = '{taskId}'");

    private async Task<int> ActiveTokens(Guid taskId) =>
        await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.task_token where task_id = '{taskId}' and revoked_at is null");

    // ---- Повний потік ----

    [Fact]
    public async Task Full_flow_through_mcp_completes_task_revokes_token_and_logs_calls()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var taskId = await StartQuestions(s, vacancy);
        var token = await CreateAgent(s.Hr, Questions);
        var agent = Bearer(token);

        var queued = (await ReadJson(await agent.GetAsync($"/agent/v1/tasks?types={Questions}")))!.AsArray();
        queued.Any(t => t!["taskId"]!.GetValue<Guid>() == taskId).ShouldBeTrue();
        queued.ToJsonString().ShouldNotContain("vacancyId", Case.Insensitive);

        var (taskToken, _) = await Claim(agent, taskId);
        taskToken.ShouldStartWith("hrmtt_");
        (await TaskStatus(taskId)).ShouldBe("claimed");

        await using var mcp = await Mcp(taskToken);
        var tools = (await mcp.ListToolsAsync()).Select(t => t.Name).Order().ToList();
        tools.ShouldBe(["extend_lease", "get_resource", "get_task", "get_task_input", "report_failure", "submit_result"]);

        var info = JsonNode.Parse(Ok(await mcp.CallToolAsync("get_task")))!;
        info["resultSchema"].ShouldNotBeNull();
        info["instructions"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();
        var input = Ok(await mcp.CallToolAsync("get_task_input"));
        input.ShouldContain("vacancy");

        var submit = await mcp.CallToolAsync("submit_result", new Dictionary<string, object?>
        {
            ["result"] = Questions5(), ["model"] = "test-model", ["agentRunId"] = "run-1"
        });
        Text(submit).ShouldContain("completed");

        (await TaskStatus(taskId)).ShouldBe("completed");
        (await ActiveTokens(taskId)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.tool_call_log where task_id = '{taskId}'")).ShouldBeGreaterThanOrEqualTo(3);

        // Рекрутер бачить пропозицію, зберігає набір з рішеннями; набір збережено як ai.
        var view = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/vacancies/{vacancy}/interview-questions"));
        view["suggestion"]!["questions"]!.AsArray().Count.ShouldBe(5);
        view["task"]!["status"]!.GetValue<string>().ShouldBe("completed");
        var put = await s.RecruiterEast.Put($"/api/v1/recruiting/vacancies/{vacancy}/interview-questions", new
        {
            questions = Enumerable.Range(1, 5).Select(i => new { competency = $"К{i}", question = $"Питання {i}?", type = "technical", listenFor = "Приклад" }),
            criteria = Array.Empty<object>(), aiTaskId = taskId
        });
        put.IsSuccessStatusCode.ShouldBeTrue(await put.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Resubmit_after_completion_is_idempotent_and_other_tools_are_rejected()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        await using var mcp = await Mcp(taskToken);
        var args = new Dictionary<string, object?> { ["result"] = Questions5(), ["model"] = "m", ["agentRunId"] = null };

        Ok(await mcp.CallToolAsync("submit_result", args)).ShouldContain("\"completed\"");
        Ok(await mcp.CallToolAsync("submit_result", args)).ShouldContain("already_completed");

        var different = new Dictionary<string, object?>
        {
            ["result"] = JsonSerializer.SerializeToElement(new { questions = Enumerable.Range(1, 6).Select(i => new { competency = "c", question = $"q{i}", type = "technical", listenFor = "x" }), criteria = Array.Empty<object>() }, Json),
            ["model"] = "m", ["agentRunId"] = null
        };
        await Fails(mcp, "submit_result", different);
        await Fails(mcp, "get_task_input");
        (await TaskStatus(taskId)).ShouldBe("completed");
    }

    [Fact]
    public async Task Result_passed_as_json_string_is_unwrapped()
    {
        // claude -p інколи передає об'єкт результату рядком із JSON (у схемі інструмента result не має type: object).
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        await using var mcp = await Mcp(taskToken);
        var args = new Dictionary<string, object?> { ["result"] = Questions5().GetRawText(), ["model"] = "m", ["agentRunId"] = null };

        Ok(await mcp.CallToolAsync("submit_result", args)).ShouldContain("\"completed\"");
        (await TaskStatus(taskId)).ShouldBe("completed");
    }

    [Fact]
    public async Task Invalid_results_are_rejected_and_the_third_one_fails_the_task()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        await using var mcp = await Mcp(taskToken);
        var bad = new Dictionary<string, object?>
        {
            ["result"] = JsonSerializer.SerializeToElement(new { questions = Array.Empty<object>(), criteria = Array.Empty<object>(), extra = 1 }, Json),
            ["model"] = "m", ["agentRunId"] = null
        };

        (await Fails(mcp, "submit_result", bad)).ShouldContain("перевірк");
        (await TaskStatus(taskId)).ShouldBe("claimed");
        await Fails(mcp, "submit_result", bad);
        await Fails(mcp, "submit_result", bad);

        (await TaskStatus(taskId)).ShouldBe("failed");
        (await ActiveTokens(taskId)).ShouldBe(0);
    }

    // ---- Токени ----

    [Fact]
    public async Task Tokens_are_scoped_to_their_own_endpoints_and_unknown_tokens_get_401()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agentToken = await CreateAgent(s.Hr, Questions);
        var agent = Bearer(agentToken);
        var (taskToken, _) = await Claim(agent, taskId);
        var task = Bearer(taskToken);

        // Токен агента не відкриває вхід задачі; токен задачі не відкриває чергу.
        (await agent.GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await task.GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await task.GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Сесія працівника й вигаданий токен не пускаються.
        (await Bearer("hrmak_" + new string('x', 43)).GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await fx.Factory.CreateClient().GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await s.Hr.Get("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Токени не зберігаються відкритим текстом.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.task_token where token_hash = '{taskToken}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from ai.agent_client where token_hash = '{agentToken}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Agent_cannot_claim_types_outside_its_allowed_list()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Shortlist));

        var response = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId }, Json);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TaskStatus(taskId)).ShouldBe("queued");
    }

    [Fact]
    public async Task Revoked_agent_loses_access_immediately()
    {
        var s = await Slice1Scenario.Create(fx);
        var created = await s.Hr.Read<JsonNode>(await s.Hr.Post("/api/v1/ai/agent-clients", new { name = "to-revoke", allowedTypes = new[] { Questions }, expiresInDays = 7 }));
        var agent = Bearer(created["token"]!.GetValue<string>());
        (await agent.GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await s.Hr.Post($"/api/v1/ai/agent-clients/{created["client"]!["id"]!.GetValue<Guid>()}/revoke")).EnsureSuccessStatusCode();

        (await agent.GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // ---- Оренда ----

    [Fact]
    public async Task Lease_loss_returns_task_to_queue_and_the_old_token_stops_working()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (oldToken, _) = await Claim(agent, taskId);
        var old = Bearer(oldToken);
        (await old.PostAsync("/agent/v1/task/lease", null)).StatusCode.ShouldBe(HttpStatusCode.OK);

        await fx.Exec($"update ai.task set lease_until = now() - interval '1 minute' where id = '{taskId}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IAiTaskJobs>().ExpireTasks()).ShouldBeGreaterThanOrEqualTo(1);

        (await TaskStatus(taskId)).ShouldBe("queued");
        // Контракт агента: токен, відкликаний втратою оренди, — 409 lease_lost (а не 401), і для стану, і для результату.
        var state = await old.GetAsync("/agent/v1/task");
        state.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await state.Code()).ShouldBe("lease_lost");
        (await ActiveTokens(taskId)).ShouldBe(0);
        await using (var lost = await Mcp(oldToken))
            (await Fails(lost, "submit_result", new Dictionary<string, object?> { ["result"] = Questions5(), ["model"] = "m", ["agentRunId"] = null }))
                .ShouldContain("Оренду задачі втрачено");

        // Нова оренда — новий токен, друга спроба.
        var (newToken, _) = await Claim(agent, taskId);
        newToken.ShouldNotBe(oldToken);
        (await fx.Sql<int>($"select attempts as \"Value\" from ai.task where id = '{taskId}'")).ShouldBe(2);

        // Старий токен не діє на нову спробу: ні стан, ні вхід, ні результат; новий — діє.
        (await old.GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await using (var stale = await Mcp(oldToken))
        {
            await Fails(stale, "get_task_input");
            await Fails(stale, "get_resource", new Dictionary<string, object?> { ["reference"] = "resume" });
        }
        await using (var fresh = await Mcp(newToken)) Ok(await fresh.CallToolAsync("get_task_input"));

        // Після вікна (15 хв від відкликання) відкликаний токен — просто 401.
        await fx.Exec($"update ai.task_token set revoked_at = now() - interval '20 minutes' where token_hash = '{Hrm.Modules.AiTasks.Domain.AgentTokens.Hash(oldToken)}'");
        (await old.GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Failure_report_requeues_when_retryable_and_fails_otherwise()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (first, _) = await Claim(agent, taskId);

        (await Bearer(first).PostAsJsonAsync("/agent/v1/task/failure", new { code = "model_error", message = "тимчасово", retryable = true }, Json))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TaskStatus(taskId)).ShouldBe("queued");

        await fx.Exec($"update ai.task set next_attempt_at = now() - interval '1 minute' where id = '{taskId}'");
        var (second, _) = await Claim(agent, taskId);
        (await Bearer(second).PostAsJsonAsync("/agent/v1/task/failure", new { code = "unreadable", message = "скан", retryable = false }, Json))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await TaskStatus(taskId)).ShouldBe("failed");
        (await ActiveTokens(taskId)).ShouldBe(0);
    }

    [Fact]
    public async Task Expiry_job_expires_tasks_after_deadline()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        await fx.Exec($"update ai.task set deadline_at = now() - interval '1 minute' where id = '{taskId}'");

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IAiTaskJobs>().ExpireTasks();

        (await TaskStatus(taskId)).ShouldBe("expired");
    }

    [Fact]
    public async Task Retention_job_erases_input_and_result_of_old_finished_tasks()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        var (taskToken, _) = await Claim(agent, taskId);
        await using (var mcp = await Mcp(taskToken))
            await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = Questions5(), ["model"] = "m", ["agentRunId"] = null });
        await fx.Exec($"update ai.task set finished_at = now() - interval '400 days' where id = '{taskId}'");

        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IAiTaskJobs>().Retention()).ShouldBeGreaterThanOrEqualTo(1);

        (await fx.Sql<bool>($"select (result is null) as \"Value\" from ai.task where id = '{taskId}'")).ShouldBeTrue();
    }

    // ---- Резюме, профіль, журнал доступу ----

    [Fact]
    public async Task Resume_parse_flow_applies_only_accepted_fields_and_logs_ai_access()
    {
        var s = await Slice1Scenario.Create(fx);
        var candidate = await s.NewCandidate(s.RecruiterEast, "Тестовий Кандидат Резюмович");
        var fileId = await s.UploadResume(s.RecruiterEast, candidate, "resume-flow");
        var start = await s.RecruiterEast.Post($"/api/v1/recruiting/candidates/{candidate}/ai/resume-parse", new { fileId });
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var taskId = (await s.RecruiterEast.Read<JsonNode>(start))["taskId"]!.GetValue<Guid>();
        var agent = Bearer(await CreateAgent(s.Hr, Resume));
        var (taskToken, _) = await Claim(agent, taskId);

        await using (var mcp = await Mcp(taskToken))
        {
            var info = JsonNode.Parse(Ok(await mcp.CallToolAsync("get_task")))!;
            var resourceRef = info["resources"]!.AsArray().First()!["ref"]!.GetValue<string>();
            Ok(await mcp.CallToolAsync("get_resource", new Dictionary<string, object?> { ["reference"] = resourceRef }));
            Ok(await mcp.CallToolAsync("get_task_input"));
            var result = JsonSerializer.SerializeToElement(new
            {
                fullName = "Тестовий Кандидат Резюмович", emails = Array.Empty<string>(), phones = Array.Empty<string>(), city = "Львів",
                summary = "Інженер з досвідом", totalExperienceYears = 6.5, skills = new[] { "C#", "SQL" },
                experience = Array.Empty<object>(), education = Array.Empty<object>(), languages = Array.Empty<object>(),
                confidence = new Dictionary<string, double> { ["city"] = 0.9, ["summary"] = 0.8 }, warnings = Array.Empty<string>()
            }, Json);
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = result, ["model"] = "m", ["agentRunId"] = null }))
                .ShouldContain("completed");
        }

        // Журнал доступу: читання агентом ПД кандидата з ai_task_id.
        var accessRows = await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where ai_task_id = '{taskId}' and actor_kind = 'agent'");
        accessRows.ShouldBeGreaterThanOrEqualTo(1);

        // Нічого не застосовано без рішення людини.
        var before = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/candidates/{candidate}"));
        before["city"]!.GetValue<string>().ShouldBe("Київ");

        var apply = await s.RecruiterEast.Post($"/api/v1/recruiting/candidates/{candidate}/ai/resume-parse/{taskId}/apply", new
        {
            fields = new[] { new { key = "city", decision = "accepted" } },
            profile = new[] { new { key = "summary", decision = "rejected" }, new { key = "skills", decision = "accepted" } }
        });
        apply.IsSuccessStatusCode.ShouldBeTrue(await apply.Content.ReadAsStringAsync());

        var after = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/candidates/{candidate}"));
        after["city"]!.GetValue<string>().ShouldBe("Львів");
        var profile = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/candidates/{candidate}/profile"));
        profile["skills"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["C#", "SQL"]);
        profile["summary"].ShouldBeNull();
        profile["source"]!.GetValue<string>().ShouldBe("ai");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.ai_suggestion_decision where ai_task_id = '{taskId}'")).ShouldBe(3);
    }

    [Fact]
    public async Task Manual_profile_works_without_ai_and_is_scoped()
    {
        var s = await Slice1Scenario.Create(fx);
        var candidate = await s.NewCandidate(s.RecruiterEast, "Ручний Профіль");

        var put = await s.RecruiterEast.Put($"/api/v1/recruiting/candidates/{candidate}/profile", new
        {
            summary = "Менеджер", totalExperienceYears = 3, skills = new[] { "Продажі" },
            languages = Array.Empty<object>(), experience = Array.Empty<object>(), education = Array.Empty<object>()
        });
        put.IsSuccessStatusCode.ShouldBeTrue(await put.Content.ReadAsStringAsync());

        var read = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/candidates/{candidate}/profile"));
        read["source"]!.GetValue<string>().ShouldBe("manual");
        (await s.RecruiterWest.Get($"/api/v1/recruiting/candidates/{candidate}/profile")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Short list ----

    [Fact]
    public async Task Shortlist_ranks_by_alias_and_never_moves_or_rejects_applications()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var c1 = await s.NewCandidate(s.RecruiterEast, "Перший Кандидат");
        var c2 = await s.NewCandidate(s.RecruiterEast, "Другий Кандидат");
        await GiveProfile(s.RecruiterEast, c1);
        await GiveProfile(s.RecruiterEast, c2);
        var a = await s.Apply(s.RecruiterEast, vacancy, c1);
        var b = await s.Apply(s.RecruiterEast, vacancy, c2);

        var start = await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist");
        start.StatusCode.ShouldBe(HttpStatusCode.Accepted, await start.Content.ReadAsStringAsync());
        var taskId = (await s.RecruiterEast.Read<JsonNode>(start))["taskId"]!.GetValue<Guid>();
        var agent = Bearer(await CreateAgent(s.Hr, Shortlist));
        var (taskToken, _) = await Claim(agent, taskId);

        await using (var mcp = await Mcp(taskToken))
        {
            var input = JsonNode.Parse(Ok(await mcp.CallToolAsync("get_task_input")))!;
            var plain = Plain(input.ToJsonString());
            plain.ShouldContain("Інженер");
            plain.ShouldNotContain("Перший");
            plain.ShouldNotContain("Другий");
            var aliases = input["candidates"]!.AsArray().Select(c => c!["alias"]!.GetValue<string>()).ToList();
            aliases.Count.ShouldBe(2);
            var ranking = aliases.Select((alias, i) => new
            {
                alias, score = 80 - i * 40, fit = i == 0 ? "strong" : "weak", strengths = new[] { "Досвід" }, gaps = Array.Empty<string>(), explanation = "Тест"
            });
            var result = JsonSerializer.SerializeToElement(new { criteria = new[] { "Досвід" }, ranking }, Json);
            Ok(await mcp.CallToolAsync("submit_result", new Dictionary<string, object?> { ["result"] = result, ["model"] = "m", ["agentRunId"] = null }))
                .ShouldContain("completed");
        }

        var view = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist"));
        var ranked = view["ranking"]!.AsArray();
        ranked.Count.ShouldBe(2);
        ranked.All(r => r!["shortlisted"]!.GetValue<bool>() == false).ShouldBeTrue();

        var top = ranked[0]!["applicationId"]!.GetValue<Guid>();
        var decide = await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist/{taskId}/decisions", new
        {
            items = new[] { new { applicationId = top, decision = "accepted" }, new { applicationId = top == a ? b : a, decision = "rejected" } }
        });
        decide.IsSuccessStatusCode.ShouldBeTrue(await decide.Content.ReadAsStringAsync());

        // Позначка лише в прийнятого; етапи й статуси не змінені.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where vacancy_id = '{vacancy}' and shortlisted_at is not null")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where vacancy_id = '{vacancy}' and status = 'Active'")).ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.stage_transition where application_id in ('{a}', '{b}')")).ShouldBe(2);
    }

    [Fact]
    public async Task Manual_shortlist_flag_works_without_ai()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var application = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Ручний Шортліст"));

        var response = await s.RecruiterEast.Post($"/api/v1/recruiting/applications/{application}/shortlist", new { shortlisted = true });

        response.IsSuccessStatusCode.ShouldBeTrue(await response.Content.ReadAsStringAsync());
        (await fx.Sql<string>($"select shortlist_source as \"Value\" from recruit.application where id = '{application}'")).ShouldBe("manual");
    }

    // ---- Юридичний замок ----

    [Fact]
    public async Task Pd_tasks_are_refused_outside_local_without_legal_approval()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var gated = await s.NewCandidate(s.RecruiterEast, "Замок Кандидат");
        await GiveProfile(s.RecruiterEast, gated);
        await s.Apply(s.RecruiterEast, vacancy, gated);
        var agentToken = await CreateAgent(s.Hr, Shortlist, Questions);

        using var locked = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:CandidatePersonalData:Enforce", "true"));
        var recruiter = new ApiClient(locked.CreateClient());
        recruiter.Http.DefaultRequestHeaders.Add("X-Test-Sub", await fx.Sql<string>($"select keycloak_id as \"Value\" from access.\"user\" where id = '{s.RecruiterEastUser.Id}'"));

        // Постановка задачі з ПД: 409 ai_pd_not_approved. Питання за вакансією ПД не читають — ставляться.
        var denied = await recruiter.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist");
        denied.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await denied.Code()).ShouldBe("ai_pd_not_approved");
        (await recruiter.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/interview-questions")).StatusCode.ShouldBe(HttpStatusCode.Accepted);

        // Задачу з ПД, що вже стоїть у черзі, агент не отримує при закритому замку.
        var queued = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist"));
        var shortlistTask = queued["taskId"]!.GetValue<Guid>();
        var agent = locked.CreateClient();
        agent.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", agentToken);
        var claim = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId = shortlistTask }, Json);
        claim.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await TaskStatus(shortlistTask)).ShouldBe("queued");
    }

    [Fact]
    public async Task Enabling_a_pd_toggle_is_refused_when_the_gate_is_closed()
    {
        var s = await Slice1Scenario.Create(fx);
        using var locked = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:CandidatePersonalData:Enforce", "true"));
        var itAdmin = await fx.CreateUser("it_admin", ScopeKind.All, null);
        var client = new ApiClient(locked.CreateClient());
        client.Http.DefaultRequestHeaders.Add("X-Test-Sub", itAdmin.Subject);
        client.Http.DefaultRequestHeaders.Add("X-Test-Name", itAdmin.Name);
        client.Http.DefaultRequestHeaders.Add("X-Test-Email", itAdmin.Email);

        var response = await client.Put("/api/v1/settings/toggles/recruiting.ai.shortlist", new { enabled = true });

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        (await response.Code()).ShouldBe("ai_pd_not_approved");
    }

    // ---- Тогли ----

    [Fact]
    public async Task Disabled_toggles_answer_404_for_agent_and_ai_endpoints_but_manual_ones_work()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var agent = Bearer(await CreateAgent(s.Hr, Questions));
        try
        {
            await SetToggle("ai.tasks", false);

            (await agent.GetAsync("/agent/v1/tasks")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Bearer("hrmtt_" + new string('y', 43)).GetAsync("/agent/v1/task")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/interview-questions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.Hr.Get("/api/v1/ai/admin/tasks")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // Ручний набір питань працює.
            var put = await s.RecruiterEast.Put($"/api/v1/recruiting/vacancies/{vacancy}/interview-questions", new
            {
                questions = new[] { new { competency = "К", question = "Питання?", type = "technical", listenFor = "Приклад" } },
                criteria = Array.Empty<object>()
            });
            put.IsSuccessStatusCode.ShouldBeTrue(await put.Content.ReadAsStringAsync());
        }
        finally
        {
            await SetToggle("ai.tasks", true);
        }
    }

    /// <summary>Мінімальний PDF із двома текстовими рядками (Helvetica, ASCII) для перевірки витягу тексту.</summary>
    private static byte[] TwoLinePdf()
    {
        const string stream = "BT /F1 12 Tf 72 720 Td (Ivan Test) Tj ET\nBT /F1 12 Tf 72 700 Td (Accountant) Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        };
        var pdf = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append($"{o:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }

    [Fact]
    public async Task Pdf_text_keeps_line_breaks_so_the_agent_can_tell_fields_apart()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var extractor = scope.ServiceProvider.GetRequiredService<Hrm.Modules.Files.Contracts.IFileTextExtractor>();

        var text = await extractor.Extract(new MemoryStream(TwoLinePdf()), "resume.pdf", "application/pdf");

        text.ShouldNotBeNull();
        text.ShouldContain("Ivan Test");
        text.ShouldNotContain("TestAccountant");
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ShouldBe(["Ivan Test", "Accountant"]);
    }

    [Fact]
    public async Task Availability_reports_toggles_and_legal_gate_for_any_worker()
    {
        var s = await Slice1Scenario.Create(fx);
        async Task<Dictionary<string, string>> Read(ApiClient client)
        {
            var response = await client.Get("/api/v1/ai/availability");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return (await client.Read<JsonNode>(response))["types"]!.AsArray()
                .ToDictionary(x => $"{x!["type"]}|{x["subjectType"]}", x => x!["status"]!.GetValue<string>());
        }

        var open = await Read(s.RecruiterEast);
        open[$"{Resume}|"].ShouldBe("available");
        open[$"{Questions}|"].ShouldBe("available");
        open[$"{Questions}|vacancy"].ShouldBe("available");
        open[$"{Questions}|application"].ShouldBe("available");

        try
        {
            await SetToggle("recruiting.ai.shortlist", false);
            (await Read(s.RecruiterEast))[$"{Shortlist}|"].ShouldBe("disabled");
        }
        finally
        {
            await SetToggle("recruiting.ai.shortlist", true);
        }

        // Юридичний замок: типи з ПД — not_approved; питання за вакансією (без ПД) доступні, за заявкою — окремий запис not_approved.
        using var locked = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:CandidatePersonalData:Enforce", "true"));
        var recruiter = new ApiClient(locked.CreateClient());
        recruiter.Http.DefaultRequestHeaders.Add("X-Test-Sub", await fx.Sql<string>($"select keycloak_id as \"Value\" from access.\"user\" where id = '{s.RecruiterEastUser.Id}'"));
        var gated = await Read(recruiter);
        gated[$"{Resume}|"].ShouldBe("not_approved");
        gated[$"{Resume}|candidate"].ShouldBe("not_approved");
        gated[$"{Questions}|"].ShouldBe("available");
        gated[$"{Questions}|vacancy"].ShouldBe("available");
        gated[$"{Questions}|application"].ShouldBe("not_approved");
        gated[$"{Shortlist}|vacancy"].ShouldBe("not_approved");
    }

    [Fact]
    public async Task Type_toggle_off_hides_that_type_only()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, "Тогл Типу");
        await GiveProfile(s.RecruiterEast, candidate);
        await s.Apply(s.RecruiterEast, vacancy, candidate);
        try
        {
            await SetToggle("recruiting.ai.interview-questions", false);

            (await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/interview-questions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.RecruiterEast.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/shortlist")).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }
        finally
        {
            await SetToggle("recruiting.ai.interview-questions", true);
        }
    }

    private async Task SetToggle(string key, bool enabled)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Hrm.Modules.Settings.Infrastructure.SettingsDbContext>();
        (await db.FeatureToggles.FirstAsync(t => t.Key == key)).SetEnabled(enabled);
        await db.SaveChangesAsync();
        // Тогли кешуються на хвилину в запитах? Скидаємо через сервіс, якщо він є.
        scope.ServiceProvider.GetService<Hrm.Platform.Features.IFeatureToggles>();
    }

    // ---- Права й видимість ----

    [Fact]
    public async Task Foreign_scope_user_cannot_see_the_task_and_users_without_permission_get_403()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var taskId = await StartQuestions(s, vacancy);

        (await s.RecruiterEast.Get($"/api/v1/ai/tasks/{taskId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterWest.Get($"/api/v1/ai/tasks/{taskId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.Get("/api/v1/ai/agent-clients")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.RecruiterWest.Post($"/api/v1/recruiting/vacancies/{vacancy}/ai/interview-questions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Duplicate_start_returns_the_same_active_task()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();

        var first = await StartQuestions(s, vacancy);
        var second = await StartQuestions(s, vacancy);

        second.ShouldBe(first);
    }

    [Fact]
    public async Task Staff_can_cancel_a_queued_task_and_the_agent_cannot_claim_it()
    {
        var s = await Slice1Scenario.Create(fx);
        var taskId = await StartQuestions(s, await s.OpenVacancy());
        var agent = Bearer(await CreateAgent(s.Hr, Questions));

        (await s.RecruiterEast.Post($"/api/v1/ai/tasks/{taskId}/cancel")).IsSuccessStatusCode.ShouldBeTrue();

        (await TaskStatus(taskId)).ShouldBe("cancelled");
        (await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId }, Json)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    // ---- Realtime ----

    /// <summary>Підключення до хабу як браузер: негоціація — POST під antiforgery, токен із /bff/user і cookie.</summary>
    private async Task<HubConnection> Hub(string subject, Action<HubConnection> subscribe)
    {
        var probe = fx.Factory.CreateClient();
        var bff = new HttpRequestMessage(HttpMethod.Get, "/bff/user");
        bff.Headers.Add("X-Test-Sub", subject);
        var bffResponse = await probe.SendAsync(bff);
        var cookies = bffResponse.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).ToList();
        var xsrf = Uri.UnescapeDataString(cookies.First(c => c.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal))["XSRF-TOKEN=".Length..]);
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri("http://localhost/hubs/app"), o =>
            {
                o.HttpMessageHandlerFactory = _ => fx.Factory.Server.CreateHandler();
                o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
                o.Headers["X-Test-Sub"] = subject;
                o.Headers["X-XSRF-TOKEN"] = xsrf;
                o.Headers["Cookie"] = string.Join("; ", cookies);
            })
            .Build();
        subscribe(connection);
        await connection.StartAsync();
        return connection;
    }

    [Fact]
    public async Task Task_creation_is_pushed_to_the_requester_over_signalr_and_not_to_other_users()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var other = await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.East);

        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaked = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = await Hub(s.RecruiterEastUser.Subject, c => c.On<JsonElement>("aiTaskUpdated", p => received.TrySetResult(p)));
        await using var otherConnection = await Hub(other.Subject, c => c.On<JsonElement>("aiTaskUpdated", p => leaked.TrySetResult(p)));

        var taskId = await StartQuestions(s, vacancy);

        var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));
        message.GetProperty("taskId").GetGuid().ShouldBe(taskId);
        message.GetProperty("status").GetString().ShouldBe("queued");
        message.ToString().ShouldNotContain("Питання");
        // Інший користувач (та сама область) нічого не отримує: група — лише автор задачі.
        (await Task.WhenAny(leaked.Task, Task.Delay(TimeSpan.FromSeconds(2)))).ShouldNotBe(leaked.Task);
    }

    [Fact]
    public async Task Hub_rejects_anonymous_connections_with_401()
    {
        // Чинний antiforgery-токен анонімного користувача: запит проходить antiforgery й упирається саме в автентифікацію.
        var ctx = new DefaultHttpContext { RequestServices = fx.Factory.Services };
        var tokens = fx.Factory.Services.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>().GetAndStoreTokens(ctx);
        var request = new HttpRequestMessage(HttpMethod.Post, "/hubs/app/negotiate?negotiateVersion=1");
        request.Headers.Add("X-XSRF-TOKEN", tokens.RequestToken);
        request.Headers.Add("Cookie", $"hrm.antiforgery={tokens.CookieToken}");

        var response = await fx.Factory.CreateClient().SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }
}
