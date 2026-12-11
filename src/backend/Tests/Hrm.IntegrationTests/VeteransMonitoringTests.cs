using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;

namespace Hrm.IntegrationTests;

/// <summary>
/// Ветеранський напрям, PR 3 (TDD veterans-support «AI-моніторинг», «Дописи, погодження й публікація», перевірки 12–18): задача <c>veterans.monitoring</c> через
/// AI Tasks і MCP (агента грає тест) без ПД у вході, лише домени джерел, смислова перевірка й дедуплікація; погодження людиною, ручний Telegram і заглушка бота;
/// розсилка через Notifications лише підписаним активним карткам аудиторії, без дублів; джоба за розкладом раз на день без автора. Усі дані вигадані; тест
/// прибирає створене за id, повертає тогли й налаштування.
/// </summary>
[Collection("hrm")]
public class VeteransMonitoringTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/veterans";
    private const string TaskType = "veterans.monitoring";
    private static readonly string[] Toggles = ["veterans.monitoring", "veterans.distribution", "veterans.telegram-bot", "ai.tasks"];
    private static readonly string[] Settings = ["veterans.monitoring-time", "veterans.rejected-post-retention-days"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private DateTimeOffset _started;
    private string _togglesBefore = "";
    private string _settingsBefore = "";
    private string _runsBefore = "";
    private string _sourcesBefore = "";
    private string _postsBefore = "";
    private string _tasksBefore = "";

    private static string List(string table, string where = "true") =>
        $"select coalesce(string_agg(id::text, ','), '') as \"Value\" from {table} where {where}";

    private static string NotIn(string ids) => $"not (id::text = any(string_to_array('{ids}', ',')))";

    public async ValueTask InitializeAsync()
    {
        _started = DateTimeOffset.UtcNow;
        _togglesBefore = await fx.Sql<string>(
            $"select coalesce(string_agg(key || '=' || enabled::text, ','), '') as \"Value\" from settings.feature_toggle where key in ({string.Join(", ", Toggles.Select(t => $"'{t}'"))})");
        _settingsBefore = await fx.Sql<string>(
            $"select coalesce(string_agg(key || '=' || value, ';'), '') as \"Value\" from settings.setting where key in ({string.Join(", ", Settings.Select(t => $"'{t}'"))})");
        _runsBefore = await fx.Sql<string>(List("veterans.monitoring_run"));
        _sourcesBefore = await fx.Sql<string>(List("veterans.source"));
        _postsBefore = await fx.Sql<string>(List("veterans.post"));
        _tasksBefore = await fx.Sql<string>(List("ai.task", $"type = '{TaskType}'"));
        foreach (var key in Toggles) await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{key}'");
        await SetSetting("veterans.monitoring-time", "07:00");
        // Інші активні джерела (з інших тестів чи середовища) не впливають на вхід: на час тесту — лише створені тут; у Dispose вмикаються знову.
        _activeBefore = await fx.Sql<string>(List("veterans.source", "active"));
        await fx.Exec("update veterans.source set active = false where active");
    }

    public async ValueTask DisposeAsync()
    {
        // Активні задачі цього типу, створені тестом, скасовуються прямо в БД (не через подію): інакше ключ дедуплікації заблокував би наступні запуски.
        await fx.Exec($"update ai.task set status = 'cancelled' where type = '{TaskType}' and status in ('queued', 'claimed') and {NotIn(_tasksBefore)}");
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        var posts = $"select id from veterans.post where {NotIn(_postsBefore)}";
        await fx.Exec($"delete from veterans.post_event where post_id in ({posts})");
        await fx.Exec($"delete from veterans.publication where post_id in ({posts})");
        await fx.Exec($"delete from veterans.post where {NotIn(_postsBefore)}");
        await fx.Exec($"delete from veterans.found_item where source_id in (select id from veterans.source where {NotIn(_sourcesBefore)})");
        await fx.Exec($"delete from veterans.monitoring_run where {NotIn(_runsBefore)}");
        await fx.Exec($"delete from veterans.source where {NotIn(_sourcesBefore)}");
        await fx.Exec($"update veterans.source set active = true where id::text = any(string_to_array('{_activeBefore}', ','))");
        foreach (var pair in _togglesBefore.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, enabled) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
            await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = '{key}'");
        }
        foreach (var key in Settings) await fx.Exec($"delete from settings.setting where key = '{key}'");
        foreach (var pair in _settingsBefore.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, value) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
            await SetSetting(key, value);
        }
        await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'veterans.post:%' or dedupe_key like 'veterans:%' or (status = 'pending' and created_at >= '{_started:O}'::timestamptz)");
        await fx.Exec("delete from notify.inbox_item where dedupe_key like 'veterans.post:%' or dedupe_key like 'veterans.run:%'");
    }

    private string _activeBefore = "";

    private async Task SetSetting(string key, string value)
    {
        await fx.Exec($"delete from settings.setting where key = '{key}'");
        await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now())");
    }

    private static DateTimeOffset KyivAt(DateOnly day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b =>
        {
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTime(now));
            });
        });

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int as \"Value\" from {sql}");

    private sealed class World : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required StaffingUnit Unit { get; init; }
        public required TestUser LeadUser { get; init; }
        public required ApiClient Lead { get; init; }
        public required TestUser CoordinatorUser { get; init; }
        public required ApiClient Coordinator { get; init; }
        public required ApiClient HrAdmin { get; init; }
        public required string Tag { get; init; }
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<World> NewWorld()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var org = await OrgData.Create(fx);
        var dept = await org.Dept($"Підрозділ Дописів {tag}");
        var pos = await org.Position($"Оператор Дописів {tag}");
        var unit = await org.Unit(dept, pos, 10m);
        var lead = await fx.CreateUser("veteran_lead", ScopeKind.All, null);
        var coordinator = await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, dept.Id);
        return new World
        {
            Org = org, Dept = dept, Unit = unit, LeadUser = lead, Lead = fx.ClientFor(lead), CoordinatorUser = coordinator, Coordinator = fx.ClientFor(coordinator),
            HrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null)), Tag = tag
        };
    }

    private async Task<(Person Person, Guid CaseId)> NewCase(World w, string category, bool subscribe, string? email, string last = "Дописовий")
    {
        var person = await w.Org.Person($"{last}{Guid.NewGuid():N}"[..18], "Тест");
        await w.Org.Employ(person, w.Unit, Today().AddDays(-400));
        var response = await w.Coordinator.Post($"{Api}/cases", new
        {
            personId = person.Id, consentGivenOn = Today().AddDays(-3), category, stage = "active", preferredContact = "email", deliveryEmail = email, subscribePosts = subscribe
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (person, (await w.Coordinator.Read<JsonNode>(response))["id"]!.GetValue<Guid>());
    }

    private async Task<(Guid Id, string Url, string Domain)> NewSource(World w)
    {
        var domain = $"mon{w.Tag}.example.org";
        var response = await w.Lead.Post($"{Api}/sources", new { name = $"Вигадане міністерство {w.Tag}", url = $"https://www.{domain}/news/", kind = "site", domains = new[] { domain } });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await w.Lead.Read<JsonNode>(response);
        return (body["id"]!.GetValue<Guid>(), body["url"]!.GetValue<string>(), domain);
    }

    // ---- Агент (його грає тест) ----

    private async Task<HttpClient> Agent(ApiClient admin)
    {
        var response = await admin.Post("/api/v1/ai/agent-clients", new { name = $"vet-{Guid.NewGuid():N}"[..14], allowedTypes = new[] { TaskType }, expiresInDays = 30 });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var http = fx.Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await admin.Read<JsonNode>(response))["token"]!.GetValue<string>());
        return http;
    }

    private async Task<McpClient> Claim(HttpClient agent, Guid taskId)
    {
        var response = await agent.PostAsJsonAsync("/agent/v1/tasks/claim", new { taskId }, Json);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var token = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["taskToken"]!.GetValue<string>();
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" }
        }, fx.Factory.CreateClient(), ownsHttpClient: true));
    }

    private static string Text(ModelContextProtocol.Protocol.CallToolResult result) =>
        string.Join("", result.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

    private static async Task<string> Call(McpClient mcp, string tool, Dictionary<string, object?>? args = null, bool fails = false)
    {
        var result = await mcp.CallToolAsync(tool, args);
        (result.IsError == true).ShouldBe(fails, Text(result));
        return Text(result);
    }

    private static Dictionary<string, object?> Submit(object result) =>
        new() { ["result"] = JsonSerializer.SerializeToElement(result, Json), ["model"] = "test-model", ["agentRunId"] = null };

    private static object Item(string sourceRef, string url, string value = "high", string audience = "veterans") => new
    {
        sourceRef, url, title = "Вигадана програма реабілітації", publishedOn = (string?)null, audience, category = "rehabilitation", value,
        post = new
        {
            title = "Вигадана програма реабілітації", whatHappened = "Вигадане відомство оголосило безоплатну програму реабілітації.",
            forWhom = "Ветерани й демобілізовані", whatYouGet = "Курс реабілітації", whatToDo = "Звернутися до сімейного лікаря", deadlines = (string?)null
        },
        channels = new[] { "telegram", "email" }
    };

    private static object Result(string sourceRef, params object[] items) =>
        new { sources = new[] { new { @ref = sourceRef, status = "ok", reviewed = 7, note = (string?)null } }, items, skipped = 3 };

    private async Task<JsonNode> StartRun(ApiClient client)
    {
        var response = await client.Post($"{Api}/monitoring/runs");
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    // ---- Моніторинг через агента (перевірки 12–14, критерії 12–13) ----

    [Fact]
    public async Task Manual_run_goes_through_the_agent_without_personal_data_only_source_domains_and_dedupes()
    {
        await using var w = await NewWorld();
        // Учасник реєстру з ПІБ і email: нічого з цього не має потрапити у вхід задачі.
        var (person, caseId) = await NewCase(w, "veteran", true, $"vet-{w.Tag}@example.test", "Секретний");
        var (sourceId, sourceUrl, domain) = await NewSource(w);

        // Без дозволу monitoring.manage координатор не запускає й не змінює джерела; HR — нічого.
        (await w.Coordinator.Post($"{Api}/monitoring/runs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Coordinator.Post($"{Api}/sources", new { name = "x", url = "https://x.example.org" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Coordinator.Get($"{Api}/sources")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.HrAdmin.Get($"{Api}/posts")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var badUrl = await w.Lead.Post($"{Api}/sources", new { name = "Небезпечне", url = "http://plain.example.org" });
        badUrl.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await badUrl.Code()).ShouldBe("veteran_source_url_invalid");

        var run = await StartRun(w.Lead);
        var runId = run["id"]!.GetValue<Guid>();
        var taskId = run["aiTaskId"]!.GetValue<Guid>();
        run["status"]!.GetValue<string>().ShouldBe("queued");
        var busy = await w.Lead.Post($"{Api}/monitoring/runs");
        busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await busy.Code()).ShouldBe("veteran_monitoring_in_progress");
        (await fx.Sql<Guid>($"select requested_by as \"Value\" from ai.task where id = '{taskId}'")).ShouldBe(w.LeadUser.Id);

        var agent = await Agent(w.HrAdmin);
        string sourceRef;
        await using (var mcp = await Claim(agent, taskId))
        {
            var info = JsonNode.Parse(await Call(mcp, "get_task"))!;
            info["webDomains"]!.AsArray().Select(d => d!.GetValue<string>()).ShouldBe([domain]);
            var raw = await Call(mcp, "get_task_input");
            // Сирий вхід: лише джерела й відомі адреси — без ПІБ, email, id особи й картки.
            raw.ShouldNotContain(person.LastName);
            raw.ShouldNotContain($"vet-{w.Tag}@example.test");
            raw.ShouldNotContain(person.Id.ToString());
            raw.ShouldNotContain(caseId.ToString());
            raw.ShouldNotContain("personId", Case.Insensitive);
            var input = JsonNode.Parse(raw)!;
            var data = input["data"] ?? input;
            sourceRef = data["sources"]!.AsArray().Single(s => s!["url"]!.GetValue<string>() == sourceUrl)!["ref"]!.GetValue<string>();
            (await w.Lead.GetJson($"{Api}/monitoring/runs"))["items"]!.AsArray().First(r => r!["id"]!.GetValue<Guid>() == runId)!["status"]!.GetValue<string>().ShouldBe("running");

            // Чужий домен, http і HTML — смислова перевірка відхиляє, задача лишається в агента.
            (await Call(mcp, "submit_result", Submit(Result(sourceRef, Item(sourceRef, "https://evil.example.com/x"))), fails: true)).ShouldContain("не належить джерелу");
            (await Call(mcp, "submit_result", Submit(Result(sourceRef, Item(sourceRef, $"http://{domain}/x"))), fails: true)).ShouldContain("https");
            await Call(mcp, "submit_result", Submit(Result(sourceRef,
                Item(sourceRef, $"https://{domain}/news/1?utm_source=tg"), Item(sourceRef, $"https://www.{domain}/news/2", "medium", "serving"), Item(sourceRef, $"https://{domain}/news/3", "low"))));
        }
        await fx.Drain();

        var done = (await w.Lead.GetJson($"{Api}/monitoring/runs"))["items"]!.AsArray().First(r => r!["id"]!.GetValue<Guid>() == runId)!;
        done["status"]!.GetValue<string>().ShouldBe("completed");
        done["newCount"]!.GetValue<int>().ShouldBe(3);
        done["draftedCount"]!.GetValue<int>().ShouldBe(2);
        done["reviewedCount"]!.GetValue<int>().ShouldBe(7);
        (await Count($"veterans.found_item where source_id = '{sourceId}'")).ShouldBe(3);
        (await Count($"veterans.found_item where source_id = '{sourceId}' and url = 'https://{domain}/news/1'")).ShouldBe(1);
        // AI лише пропонує: чернетки без публікацій.
        var drafts = await w.Coordinator.GetJson($"{Api}/posts?status=draft");
        var mine = drafts["items"]!.AsArray().Where(p => p!["sourceUrl"]!.GetValue<string>().Contains(domain, StringComparison.Ordinal)).ToList();
        mine.Count.ShouldBe(2);
        mine.ShouldAllBe(p => p!["origin"]!.GetValue<string>() == "ai");
        (await Count($"veterans.publication where post_id in (select p.id from veterans.post p join veterans.found_item f on f.id = p.found_item_id where f.source_id = '{sourceId}')")).ShouldBe(0);
        (await fx.Sql<string>($"select last_status as \"Value\" from veterans.source where id = '{sourceId}'")).ShouldBe("ok");
        // Повідомлення: «нові чернетки» координатору (post.review) й автору запуску — «моніторинг завершено».
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans.run:{runId}:drafts'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.LeadUser.Id}' and dedupe_key = 'ai.task-finished:{taskId}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.run:{runId}:drafts' and body like '%{person.LastName}%'")).ShouldBe(0);
        // Вхідні координатора: один пункт «чернетки на погодження».
        (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain("veterans.post-review");

        // Другий запуск: відомі адреси у вході, повтор адреси — помилка перевірки, другого допису немає.
        var second = await StartRun(w.Lead);
        await using (var mcp = await Claim(agent, second["aiTaskId"]!.GetValue<Guid>()))
        {
            var raw = await Call(mcp, "get_task_input");
            raw.ShouldContain($"https://{domain}/news/1");
            (await Call(mcp, "submit_result", Submit(Result(sourceRef, Item(sourceRef, $"https://{domain}/news/1/"))), fails: true)).ShouldContain("knownUrls");
            await Call(mcp, "submit_result", Submit(new { sources = new[] { new { @ref = sourceRef, status = "no_new", reviewed = 4, note = (string?)null } }, items = Array.Empty<object>(), skipped = 4 }));
        }
        await fx.Drain();
        (await Count($"veterans.found_item where source_id = '{sourceId}'")).ShouldBe(3);
        (await fx.Sql<string>($"select status as \"Value\" from veterans.monitoring_run where id = '{second["id"]!.GetValue<Guid>()}'")).ShouldBe("completed");
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.run:{second["id"]!.GetValue<Guid>()}:drafts'")).ShouldBe(0);
    }

    // ---- Погодження, Telegram вручну, розсилка (перевірки 15–17, критерії 14–15) ----

    [Fact]
    public async Task Approved_post_goes_to_manual_telegram_and_only_to_subscribed_active_cases_of_the_audience_once()
    {
        await using var w = await NewWorld();
        var email = $"sub-{w.Tag}@example.test";
        var (subscribed, subscribedCase) = await NewCase(w, "veteran", true, email);
        await NewCase(w, "veteran", false, $"nosub-{w.Tag}@example.test");
        await NewCase(w, "serving", true, $"serving-{w.Tag}@example.test");
        var (_, closedCase) = await NewCase(w, "demobilized", true, $"closed-{w.Tag}@example.test");
        (await w.Coordinator.Post($"{Api}/cases/{closedCase}/close", new { version = 1, reason = "goals_met" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Особа з карткою має обліковий запис: допис у застосунку отримує вона.
        var veteranUser = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{subscribed.Id}' where id = '{veteranUser.Id}'");

        var body = new
        {
            audience = "veterans", category = "benefits", title = $"Вигадана пільга {w.Tag}", whatHappened = "Вигадане відомство спростило отримання пільги.",
            forWhom = "Ветерани", whatYouGet = "Компенсація витрат", whatToDo = "Подати заяву онлайн", deadlines = "До 2027-03-31",
            sourceUrl = "https://mva.gov.ua/news/vygadana", suggestedChannels = new[] { "telegram", "email", "inapp" }
        };
        var html = await w.Coordinator.Post($"{Api}/posts", body with { title = "<b>Пільга</b>" });
        html.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        await w.Coordinator.EnsureAntiforgery();
        var key = Guid.NewGuid().ToString();
        Task<HttpResponseMessage> Create() => w.Coordinator.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, $"{Api}/posts")
            { Content = JsonContent.Create(body, options: ApiClient.Json), Headers = { { "Idempotency-Key", key } } });
        var created = await Create();
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var replay = await Create();
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        replay.Headers.GetValues("Idempotency-Replayed").ShouldContain("true");
        var post = await w.Coordinator.Read<JsonNode>(created);
        var postId = post["id"]!.GetValue<Guid>();
        post["origin"]!.GetValue<string>().ShouldBe("manual");
        (await Count($"veterans.post where title = 'Вигадана пільга {w.Tag}'")).ShouldBe(1);

        var edited = await w.Coordinator.Put($"{Api}/posts/{postId}", new { version = 1, whatToDo = "Подати заяву в ЦНАП" });
        edited.StatusCode.ShouldBe(HttpStatusCode.OK, await edited.Content.ReadAsStringAsync());
        var stale = await w.Coordinator.Post($"{Api}/posts/{postId}/approve", new { version = 1, channels = new[] { "telegram" } });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Code()).ShouldBe("veteran_post_version_conflict");
        var preview = await w.Coordinator.GetJson($"{Api}/posts/{postId}/preview?channel=telegram");
        preview["text"]!.GetValue<string>().ShouldContain("Що зробити: Подати заяву в ЦНАП");
        preview["text"]!.GetValue<string>().ShouldEndWith("Офіційне джерело: https://mva.gov.ua/news/vygadana");

        var approved = await w.Coordinator.Post($"{Api}/posts/{postId}/approve", new { version = 2, channels = new[] { "telegram", "email", "inapp" } });
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        var view = await w.Coordinator.Read<JsonNode>(approved);
        view["status"]!.GetValue<string>().ShouldBe("approved");
        var telegram = view["publications"]!.AsArray().Single(p => p!["channel"]!.GetValue<string>() == "telegram")!;
        telegram["adapter"]!.GetValue<string>().ShouldBe("manual");
        telegram["status"]!.GetValue<string>().ShouldBe("pending");
        (await w.Coordinator.Put($"{Api}/posts/{postId}", new { version = 3, title = "Інше" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        await fx.Drain();
        var emailPub = await fx.Sql<Guid>($"select id as \"Value\" from veterans.publication where post_id = '{postId}' and channel = 'email'");
        var inappPub = await fx.Sql<Guid>($"select id as \"Value\" from veterans.publication where post_id = '{postId}' and channel = 'inapp'");
        // Один лист підписаній активній картці аудиторії; закрита, без підписки й іншої аудиторії — нічого.
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{emailPub}' and to_email = '{email}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{emailPub}' and to_email like '%-{w.Tag}@example.test' and to_email <> '{email}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.post:{inappPub}' and user_id = '{veteranUser.Id}'")).ShouldBe(1);
        (await fx.Sql<string>($"select status as \"Value\" from veterans.publication where id = '{emailPub}'")).ShouldBe("done");
        // Читання адрес — у журналі доступу (система, distribution) за id картки.
        (await Count($"audit.access_log where entity_type = 'veteran_case' and action = 'distribution' and entity_id = '{subscribedCase}'")).ShouldBeGreaterThanOrEqualTo(2);
        (await Count($"audit.access_log where action = 'distribution' and entity_id = '{closedCase}'")).ShouldBe(0);

        // Повтор події не дублює ні лист, ні повідомлення.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<VeteranPublicationQueued>>().Handle(new VeteranPublicationQueued(emailPub, "email"), CancellationToken.None);
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{emailPub}' and to_email = '{email}'")).ShouldBe(1);
        var retry = await w.Coordinator.Post($"{Api}/publications/{emailPub}/retry");
        retry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await retry.Code()).ShouldBe("veteran_publication_not_failed");

        // Telegram вручну: позначка «Опубліковано» — допис опубліковано.
        var telegramId = telegram["id"]!.GetValue<Guid>();
        (await w.Coordinator.Post($"{Api}/publications/{telegramId}/done", new { externalUrl = "http://t.me/x" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var markDone = await w.Coordinator.Post($"{Api}/publications/{telegramId}/done", new { externalUrl = "https://t.me/vygadanyi_kanal/1" });
        markDone.StatusCode.ShouldBe(HttpStatusCode.OK, await markDone.Content.ReadAsStringAsync());
        (await w.Coordinator.Read<JsonNode>(markDone))["status"]!.GetValue<string>().ShouldBe("published");
        (await w.Coordinator.Post($"{Api}/publications/{telegramId}/done", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Rejection_needs_a_reason_and_distribution_off_leaves_only_telegram()
    {
        await using var w = await NewWorld();
        async Task<Guid> NewPost(string title)
        {
            var r = await w.Coordinator.Post($"{Api}/posts", new
            {
                audience = "both", category = "events", title, whatHappened = "Вигаданий захід для ветеранів.", forWhom = "Усі", whatYouGet = "Консультації",
                whatToDo = "Зареєструватися", sourceUrl = "https://veteranpro.gov.ua/events/vygadanyi"
            });
            r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
            return (await w.Coordinator.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        }
        var rejectMe = await NewPost($"Відхилити {w.Tag}");
        (await w.Coordinator.Post($"{Api}/posts/{rejectMe}/reject", new { version = 1, reason = "" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var rejected = await w.Coordinator.Post($"{Api}/posts/{rejectMe}/reject", new { version = 1, reason = "Не стосується наших працівників" });
        rejected.StatusCode.ShouldBe(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
        var again = await w.Coordinator.Post($"{Api}/posts/{rejectMe}/approve", new { version = 2, channels = new[] { "telegram" } });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("veteran_post_not_editable");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.distribution'");
        var post = await NewPost($"Лише Telegram {w.Tag}");
        var email = await w.Coordinator.Post($"{Api}/posts/{post}/approve", new { version = 1, channels = new[] { "telegram", "email" } });
        email.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await email.Code()).ShouldBe("veteran_channel_unavailable");
        (await w.Coordinator.Post($"{Api}/posts/{post}/approve", new { version = 1, channels = Array.Empty<string>() })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Coordinator.Post($"{Api}/posts/{post}/approve", new { version = 1, channels = new[] { "viber" } })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Coordinator.Post($"{Api}/posts/{post}/approve", new { version = 1, channels = new[] { "telegram" } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"veterans.publication where post_id = '{post}'")).ShouldBe(1);

        // Ретенція: відхилений допис стирається (з історією) після veterans.rejected-post-retention-days від рішення; погоджений лишається.
        await SetSetting("veterans.rejected-post-retention-days", "30");
        await fx.Exec($"update veterans.post set reviewed_at = now() - interval '31 days' where id = '{rejectMe}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunRetention();
        (await Count($"veterans.post where id = '{rejectMe}'")).ShouldBe(0);
        (await Count($"veterans.post_event where post_id = '{rejectMe}'")).ShouldBe(0);
        (await Count($"veterans.post where id = '{post}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Telegram_stub_publishes_at_once_only_with_config_and_toggle()
    {
        await using var w = await NewWorld();
        await using var stub = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Veterans:Telegram:Adapter", "stub"));
        var client = HrmFixture.ClientOn(stub, w.CoordinatorUser);
        async Task<JsonNode> Approve(ApiClient c)
        {
            var r = await c.Post($"{Api}/posts", new
            {
                audience = "serving", category = "legal_aid", title = $"Заглушка {Guid.NewGuid():N}"[..20], whatHappened = "Вигадана безоплатна правова допомога.", forWhom = "Ті, хто служить",
                whatYouGet = "Консультація юриста", whatToDo = "Записатися", sourceUrl = "https://legal100.org.ua/vygadane"
            });
            var id = (await c.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
            return await c.Read<JsonNode>(await c.Post($"{Api}/posts/{id}/approve", new { version = 1, channels = new[] { "telegram" } }));
        }
        var published = await Approve(client);
        published["status"]!.GetValue<string>().ShouldBe("published");
        published["publications"]![0]!["adapter"]!.GetValue<string>().ShouldBe("stub");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.telegram-bot'");
        var manual = await Approve(client);
        manual["status"]!.GetValue<string>().ShouldBe("approved");
        manual["publications"]![0]!["adapter"]!.GetValue<string>().ShouldBe("manual");
        // Без конфігурації stub тогл нічого не змінює.
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.telegram-bot'");
        (await Approve(w.Coordinator))["publications"]![0]!["adapter"]!.GetValue<string>().ShouldBe("manual");
    }

    // ---- Джоба за розкладом (перевірка 18) ----

    [Fact]
    public async Task Scheduled_job_enqueues_once_a_day_after_monitoring_time_without_author()
    {
        await using var w = await NewWorld();
        await NewSource(w);
        // Минулий день: рядки не з майбутнього, не перетинаються з «сьогодні» інших тестів.
        var day = Today().AddDays(-20);
        async Task<int> Run(DateTimeOffset now)
        {
            await using var factory = At(now);
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunMonitoring();
        }

        (await Run(KyivAt(day, 6, 45))).ShouldBe(0);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.monitoring'");
        (await Run(KyivAt(day, 7, 15))).ShouldBe(0);
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.monitoring'");
        (await Run(KyivAt(day, 7, 15))).ShouldBe(1);
        (await Run(KyivAt(day, 9, 30))).ShouldBe(0);
        var run = await fx.Sql<Guid>($"select id as \"Value\" from veterans.monitoring_run where trigger = 'schedule' and run_on = '{day:yyyy-MM-dd}'");
        (await Count($"ai.task where subject_id = '{run}' and requested_by is null and dedupe_key = 'veterans.monitoring:{day:yyyy-MM-dd}'")).ShouldBe(1);

        // Налаштування часу запуску: 10:00 — о 09:30 наступного дня ще рано.
        await SetSetting("veterans.monitoring-time", "10:00");
        await fx.Exec($"update ai.task set status = 'cancelled' where subject_id = '{run}'");
        await fx.Exec($"update veterans.monitoring_run set status = 'failed' where id = '{run}'");
        (await Run(KyivAt(day.AddDays(1), 9, 30))).ShouldBe(0);
        (await Run(KyivAt(day.AddDays(1), 10, 5))).ShouldBe(1);
    }
}
