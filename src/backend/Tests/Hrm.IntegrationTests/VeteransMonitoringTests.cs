using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Notifications.Contracts;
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
/// AI Tasks і MCP (агента грає тест) без ПД у вході, лише домени джерел, смислова перевірка й дедуплікація; погодження людиною, ручний Telegram і бот (заглушка);
/// розсилка через Notifications лише підписаним активним карткам аудиторії, без дублів; джоба за розкладом раз на день без автора. Усі дані вигадані; тест
/// прибирає створене за id, повертає тогли й налаштування.
/// </summary>
[Collection("hrm")]
public class VeteransMonitoringTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/veterans";
    private const string TaskType = "veterans.monitoring";

    /// <summary>Усі тогли, від яких залежать сценарії: на час тесту ввімкнені явно, у Dispose — точний попередній стан (і відсутність рядка).</summary>
    private static readonly string[] Toggles = ["veterans", "veterans.support", "veterans.monitoring", "veterans.distribution", "veterans.telegram-bot", "notifications.telegram", "ai.tasks"];

    private static readonly string[] Settings =
    [
        "veterans.monitoring-time", "veterans.rejected-post-retention-days", "veterans.post-retention-days", "veterans.post-mail-retention-days",
        "veterans.case-retention-days", "veterans.monitoring.max-active-sources"
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, bool?> _togglesBefore = [];
    private readonly Dictionary<string, string?> _settingsBefore = [];
    private string _activeBefore = "";

    // Рядки, створені тестом (прибирання — лише за ними).
    private readonly List<Guid> _sources = [];
    private readonly List<Guid> _runs = [];
    private readonly List<Guid> _posts = [];

    private static string Ids(IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().Select(i => $"'{i}'").ToList();
        return list.Count == 0 ? "null" : string.Join(", ", list);
    }

    private static string List(string table, string where = "true") =>
        $"select coalesce(string_agg(id::text, ','), '') as \"Value\" from {table} where {where}";

    public async ValueTask InitializeAsync()
    {
        foreach (var key in Toggles)
        {
            var present = await fx.Sql<int>($"select count(*)::int as \"Value\" from settings.feature_toggle where key = '{key}'") > 0;
            _togglesBefore[key] = present ? await fx.Sql<bool>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'") : null;
            if (present) await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{key}'");
            else
                await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', '{key}', 'test', true, now())");
        }
        foreach (var key in Settings)
            _settingsBefore[key] = await fx.Sql<int>($"select count(*)::int as \"Value\" from settings.setting where key = '{key}'") > 0
                ? await fx.Sql<string>($"select value as \"Value\" from settings.setting where key = '{key}'")
                : null;
        await SetSetting("veterans.monitoring-time", "07:00");
        // Інші активні джерела (з інших тестів чи середовища) не впливають на вхід: на час тесту — лише створені тут; у Dispose вмикаються знову.
        _activeBefore = await fx.Sql<string>(List("veterans.source", "active"));
        await fx.Exec("update veterans.source set active = false where active");
    }

    public async ValueTask DisposeAsync()
    {
        // Запуски тесту: ручні й за розкладом (за джерелами тесту не знайти — за id).
        var runs = Ids(_runs);
        var tasks = $"select id from ai.task where type = '{TaskType}' and subject_id in ({runs})";
        // Активні задачі запусків тесту скасовуються прямо в БД (не через подію): інакше ключ дедуплікації заблокував би наступні запуски.
        await fx.Exec($"update ai.task set status = 'cancelled' where id in ({tasks}) and status in ('queued', 'claimed')");
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        var sources = Ids(_sources);
        var posts = $"select id from veterans.post where id in ({Ids(_posts)}) or found_item_id in (select id from veterans.found_item where source_id in ({sources}))";
        var postIds = await fx.Sql<string>($"select coalesce(string_agg(id::text, ','), '') as \"Value\" from ({posts}) p");
        var postList = Ids(postIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse));
        var pubIds = (await fx.Sql<string>(List("veterans.publication", $"post_id in ({postList})"))).Split(',', StringSplitOptions.RemoveEmptyEntries);
        var taskIds = (await fx.Sql<string>($"select coalesce(string_agg(id::text, ','), '') as \"Value\" from ({tasks}) t")).Split(',', StringSplitOptions.RemoveEmptyEntries);
        // Листи й повідомлення лише цього тесту: розсилка його публікацій, повідомлення його запусків і задач.
        var keys = pubIds.Select(id => $"dedupe_key like 'veterans.post:{id}:%'")
            .Concat(_runs.Select(id => $"dedupe_key like 'veterans.run:{id}:%'"))
            .Concat(taskIds.Select(id => $"dedupe_key = 'ai.task-finished:{id}'")).ToList();
        if (keys.Count > 0)
        {
            await fx.Exec($"delete from notify.email_outbox where {string.Join(" or ", keys)}");
            await fx.Exec($"delete from notify.inbox_item where {string.Join(" or ", keys)}");
        }
        await fx.Exec($"delete from veterans.post_event where post_id in ({postList})");
        await fx.Exec($"delete from veterans.publication where post_id in ({postList})");
        await fx.Exec($"delete from veterans.post where id in ({postList})");
        await fx.Exec($"delete from veterans.found_item where source_id in ({sources})");
        await fx.Exec($"delete from veterans.monitoring_run where id in ({runs})");
        await fx.Exec($"delete from veterans.source where id in ({sources})");
        await fx.Exec($"update veterans.source set active = true where id::text = any(string_to_array('{_activeBefore}', ','))");
        foreach (var (key, enabled) in _togglesBefore)
            await fx.Exec(enabled is { } on
                ? $"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'"
                : $"delete from settings.feature_toggle where key = '{key}'");
        foreach (var (key, value) in _settingsBefore)
        {
            await fx.Exec($"delete from settings.setting where key = '{key}'");
            if (value is not null) await SetSetting(key, value);
        }
    }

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
        _sources.Add(body["id"]!.GetValue<Guid>());
        return (body["id"]!.GetValue<Guid>(), body["url"]!.GetValue<string>(), domain);
    }

    /// <summary>Запуск за id: журнал гортається сторінками до кінця (не лише перша сторінка).</summary>
    private static async Task<JsonNode> FindRun(ApiClient client, Guid id)
    {
        string? cursor = null;
        do
        {
            var page = await client.GetJson($"{Api}/monitoring/runs" + (cursor is null ? "" : $"?cursor={Uri.EscapeDataString(cursor)}"));
            if (page["items"]!.AsArray().FirstOrDefault(r => r!["id"]!.GetValue<Guid>() == id) is { } found) return found;
            cursor = page["nextCursor"]?.GetValue<string>();
        } while (cursor is not null);
        throw new InvalidOperationException($"Запуск {id} не знайдено в журналі.");
    }

    private async Task<Guid> NewPost(ApiClient client, object body)
    {
        var r = await client.Post($"{Api}/posts", body);
        r.StatusCode.ShouldBe(HttpStatusCode.Created, await r.Content.ReadAsStringAsync());
        var id = (await client.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        _posts.Add(id);
        return id;
    }

    private static object PostBody(string tag, string audience = "veterans") => new
    {
        audience, category = "benefits", title = $"Вигадана пільга {tag}", whatHappened = "Вигадане відомство спростило отримання пільги.",
        forWhom = "Ветерани", whatYouGet = "Компенсація витрат", whatToDo = "Подати заяву онлайн", sourceUrl = $"https://mva.gov.ua/news/vygadana-{tag}"
    };

    private async Task<Guid> PublicationId(Guid postId, string channel) =>
        await fx.Sql<Guid>($"select id as \"Value\" from veterans.publication where post_id = '{postId}' and channel = '{channel}'");

    private Task<string> PostStatus(Guid postId) => fx.Sql<string>($"select status as \"Value\" from veterans.post where id = '{postId}'");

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
        var run = await client.Read<JsonNode>(response);
        _runs.Add(run["id"]!.GetValue<Guid>());
        return run;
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
            (await FindRun(w.Lead, runId))["status"]!.GetValue<string>().ShouldBe("running");

            // Чужий домен, http і HTML — смислова перевірка відхиляє, задача лишається в агента.
            (await Call(mcp, "submit_result", Submit(Result(sourceRef, Item(sourceRef, "https://evil.example.com/x"))), fails: true)).ShouldContain("не належить джерелу");
            (await Call(mcp, "submit_result", Submit(Result(sourceRef, Item(sourceRef, $"http://{domain}/x"))), fails: true)).ShouldContain("https");
            await Call(mcp, "submit_result", Submit(Result(sourceRef,
                Item(sourceRef, $"https://{domain}/news/1?utm_source=tg"), Item(sourceRef, $"https://www.{domain}/news/2", "medium", "serving"), Item(sourceRef, $"https://{domain}/news/3", "low"))));
        }
        await fx.Drain();

        var done = await FindRun(w.Lead, runId);
        done["status"]!.GetValue<string>().ShouldBe("completed");
        done["newCount"]!.GetValue<int>().ShouldBe(3);
        done["draftedCount"]!.GetValue<int>().ShouldBe(2);
        done["reviewedCount"]!.GetValue<int>().ShouldBe(7);
        (await Count($"veterans.found_item where source_id = '{sourceId}'")).ShouldBe(3);
        (await Count($"veterans.found_item where source_id = '{sourceId}' and url = 'https://{domain}/news/1'")).ShouldBe(1);
        // AI лише пропонує: чернетки без публікацій (за id, не за першою сторінкою списку).
        var draftIds = (await fx.Sql<string>($"select coalesce(string_agg(p.id::text, ',' order by f.url), '') as \"Value\" from veterans.post p join veterans.found_item f on f.id = p.found_item_id where f.source_id = '{sourceId}'"))
            .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToList();
        draftIds.Count.ShouldBe(2);
        var mine = new List<JsonNode>();
        foreach (var id in draftIds) mine.Add(await w.Coordinator.GetJson($"{Api}/posts/{id}"));
        mine.ShouldAllBe(p => p["origin"]!.GetValue<string>() == "ai" && p["status"]!.GetValue<string>() == "draft");
        mine.ShouldAllBe(p => p["sourceUrl"]!.GetValue<string>().Contains(domain, StringComparison.Ordinal));
        var listed = await w.Coordinator.GetJson($"{Api}/posts?status=draft");
        listed["total"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(2);
        (await Count($"veterans.publication where post_id in (select p.id from veterans.post p join veterans.found_item f on f.id = p.found_item_id where f.source_id = '{sourceId}')")).ShouldBe(0);
        (await fx.Sql<string>($"select last_status as \"Value\" from veterans.source where id = '{sourceId}'")).ShouldBe("ok");
        // Повідомлення: «нові чернетки» координатору (post.review) й автору запуску — «моніторинг завершено».
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans.run:{runId}:drafts'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.LeadUser.Id}' and dedupe_key = 'ai.task-finished:{taskId}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.run:{runId}:drafts' and body like '%{person.LastName}%'")).ShouldBe(0);
        // Вхідні координатора: один пункт «чернетки на погодження».
        (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain("veterans.post-review");

        // AI-чернетка → правка координатором (origin = ai_edited) → погодження людиною.
        var aiPost = draftIds[0];
        var edit = await w.Coordinator.Put($"{Api}/posts/{aiPost}", new { version = 1, whatToDo = "Звернутися до координатора в компанії" });
        edit.StatusCode.ShouldBe(HttpStatusCode.OK, await edit.Content.ReadAsStringAsync());
        var edited = await w.Coordinator.Read<JsonNode>(edit);
        edited["origin"]!.GetValue<string>().ShouldBe("ai_edited");
        edited["ai"]!["model"]!.GetValue<string>().ShouldBe("test-model");
        var approvedAi = await w.Coordinator.Post($"{Api}/posts/{aiPost}/approve", new { version = 2, channels = new[] { "telegram" } });
        approvedAi.StatusCode.ShouldBe(HttpStatusCode.OK, await approvedAi.Content.ReadAsStringAsync());
        var approvedView = await w.Coordinator.Read<JsonNode>(approvedAi);
        approvedView["status"]!.GetValue<string>().ShouldBe("approved");
        approvedView["origin"]!.GetValue<string>().ShouldBe("ai_edited");
        approvedView["history"]!.AsArray().Select(e => e!["kind"]!.GetValue<string>()).ShouldBe(["drafted", "edited", "approved"]);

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
        _posts.Add(postId);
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
        // Один лист підписаній активній картці аудиторії (ключ — публікація й картка); закрита, без підписки й іншої аудиторії — нічого.
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{emailPub}:{subscribedCase}' and to_email = '{email}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans.post:{emailPub}:%' and to_email like '%-{w.Tag}@example.test'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.post:{inappPub}:{subscribedCase}' and user_id = '{veteranUser.Id}'")).ShouldBe(1);
        (await fx.Sql<string>($"select status as \"Value\" from veterans.publication where id = '{emailPub}'")).ShouldBe("done");
        // Читання адрес — у журналі доступу (система, distribution) за id картки.
        (await Count($"audit.access_log where entity_type = 'veteran_case' and action = 'distribution' and entity_id = '{subscribedCase}'")).ShouldBeGreaterThanOrEqualTo(2);
        (await Count($"audit.access_log where action = 'distribution' and entity_id = '{closedCase}'")).ShouldBe(0);

        // Повтор події не дублює ні лист, ні повідомлення.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<VeteranPublicationQueued>>().Handle(new VeteranPublicationQueued(emailPub, "email"), CancellationToken.None);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans.post:{emailPub}:%' and to_email like '%-{w.Tag}@example.test'")).ShouldBe(1);
        // Повтор виконаної публікації не дописує картку, підписану після неї.
        var (_, lateCase) = await NewCase(w, "veteran", true, $"late-{w.Tag}@example.test");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<VeteranPublicationQueued>>().Handle(new VeteranPublicationQueued(emailPub, "email"), CancellationToken.None);
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{emailPub}:{lateCase}'")).ShouldBe(0);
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
            var id = (await w.Coordinator.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
            _posts.Add(id);
            return id;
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
    public async Task Bot_publishes_an_approved_post_once_and_a_failure_is_left_to_a_person()
    {
        await using var w = await NewWorld();
        WebApplicationFactory<Program> Stub(string channel) => fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting(TelegramAdapters.AdapterKey, "stub");
            b.UseSetting(TelegramAdapters.AllowStubKey, "true");
            b.UseSetting(TelegramAdapters.VeteransChannelKey, channel);
        });
        var channel = $"@vet{w.Tag}";
        await using var stub = Stub(channel);
        await using var broken = Stub("@fail-channel");
        async Task Work(WebApplicationFactory<Program> app)
        {
            await using var scope = app.Services.CreateAsyncScope();
            // Події — у фабриці з ботом (у звичайній канал ручний); повтор події другого повідомлення не створює.
            await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
            for (var i = 0; i < 50 && await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None) > 0; i++) { }
            foreach (var id in (await fx.Sql<string>(List("veterans.publication", $"channel = 'telegram' and status = 'queued' and post_id in ({Ids(_posts)})"))).Split(',', StringSplitOptions.RemoveEmptyEntries))
                for (var i = 0; i < 2; i++)
                    await scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<VeteranPublicationQueued>>().Handle(new VeteranPublicationQueued(Guid.Parse(id), "telegram"), CancellationToken.None);
            await scope.ServiceProvider.GetRequiredService<ITelegramJobs>().SendPending();
            await scope.ServiceProvider.GetRequiredService<ITelegramJobs>().SendPending();
        }
        async Task<(Guid Id, JsonNode View)> Approve(ApiClient c, string title)
        {
            var r = await c.Post($"{Api}/posts", new
            {
                audience = "serving", category = "legal_aid", title, whatHappened = "Вигадана безоплатна правова допомога.", forWhom = "Ті, хто служить",
                whatYouGet = "Консультація юриста", whatToDo = "Записатися", sourceUrl = "https://legal100.org.ua/vygadane"
            });
            var id = (await c.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
            _posts.Add(id);
            return (id, await c.Read<JsonNode>(await c.Post($"{Api}/posts/{id}/approve", new { version = 1, channels = new[] { "telegram" } })));
        }
        Task<int> Sent(string title) => Count($"notify.telegram_stub_message where chat_id = '{channel}' and text like '%{title}%'");
        static JsonNode Publication(JsonNode view) => view["publications"]![0]!;
        var client = HrmFixture.ClientOn(stub, w.CoordinatorUser);

        // Погодження ставить у чергу; допис опубліковано лише після надсилання, один раз.
        var (first, queued) = await Approve(client, $"Перший {w.Tag}");
        queued["status"]!.GetValue<string>().ShouldBe("approved");
        Publication(queued)["adapter"]!.GetValue<string>().ShouldBe("stub");
        Publication(queued)["status"]!.GetValue<string>().ShouldBe("queued");
        (await client.Post($"{Api}/publications/{Publication(queued)["id"]}/done", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict, "поки бот публікує, позначити вручну не можна");
        await Work(stub);
        await Work(stub);
        var published = await client.GetJson($"{Api}/posts/{first}");
        published["status"]!.GetValue<string>().ShouldBe("published");
        Publication(published)["externalUrl"]!.GetValue<string>().ShouldStartWith($"https://t.me/vet{w.Tag}/");
        (await Sent($"Перший {w.Tag}")).ShouldBe(1);

        // Збій: одна спроба, причина видна; людина або повторює, або публікує сама й позначає.
        var (second, _) = await Approve(client, $"Другий {w.Tag}");
        await Work(broken);
        var failed = Publication(await client.GetJson($"{Api}/posts/{second}"));
        failed["status"]!.GetValue<string>().ShouldBe("failed");
        failed["failureReason"]!.GetValue<string>().ShouldBe("telegram_unavailable");
        (await client.Post($"{Api}/publications/{failed["id"]}/retry")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Work(stub);
        (await client.GetJson($"{Api}/posts/{second}"))["status"]!.GetValue<string>().ShouldBe("published");
        (await Sent($"Другий {w.Tag}")).ShouldBe(1);

        var (third, _) = await Approve(client, $"Третій {w.Tag}");
        await Work(broken);
        var id = Publication(await client.GetJson($"{Api}/posts/{third}"))["id"]!.GetValue<Guid>();
        (await client.Post($"{Api}/publications/{id}/done", new { externalUrl = "https://t.me/vygadanyi_kanal/3" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Work(stub);
        (await client.GetJson($"{Api}/posts/{third}"))["status"]!.GetValue<string>().ShouldBe("published");
        (await Sent($"Третій {w.Tag}")).ShouldBe(0, "опубліковане вручну бот не дублює");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.telegram-bot'");
        Publication((await Approve(client, $"Четвертий {w.Tag}")).View)["adapter"]!.GetValue<string>().ShouldBe("manual");
        // Без підключеного бота тогл нічого не змінює.
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.telegram-bot'");
        Publication((await Approve(w.Coordinator, $"П''ятий {w.Tag}")).View)["adapter"]!.GetValue<string>().ShouldBe("manual");
    }

    // ---- Джоба за розкладом (перевірка 18) ----

    [Fact]
    public async Task Scheduled_job_enqueues_once_a_day_after_monitoring_time_without_author_and_waits_for_a_manual_run()
    {
        await using var w = await NewWorld();
        await NewSource(w);
        // Минулий день, свій для кожного прогону (рядки не з майбутнього й не перетинаються з «сьогодні» інших тестів); рядки, що лишились на ці дні від
        // перерваних прогонів, прибираються, а їхні задачі скасовуються.
        var day = Today().AddDays(-20 - Random.Shared.Next(0, 3000));
        var days = $"run_on in ('{day:yyyy-MM-dd}', '{day.AddDays(1):yyyy-MM-dd}') and trigger = 'schedule'";
        await fx.Exec($"update ai.task set status = 'cancelled' where status in ('queued', 'claimed') and subject_id in (select id from veterans.monitoring_run where {days})");
        await fx.Exec($"delete from veterans.monitoring_run where {days}");
        async Task<int> Run(DateTimeOffset now)
        {
            await using var factory = At(now);
            await using var scope = factory.Services.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunMonitoring();
            _runs.AddRange((await fx.Sql<string>(List("veterans.monitoring_run", days))).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse));
            // Задача поставлена «в минулому»: строк виконання переноситься в майбутнє, щоб джоба строків її не закрила.
            await fx.Exec($"update ai.task set deadline_at = now() + interval '2 hours' where status = 'queued' and subject_id in (select id from veterans.monitoring_run where {days})");
            return result;
        }

        (await Run(KyivAt(day, 6, 45))).ShouldBe(0);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.monitoring'");
        (await Run(KyivAt(day, 7, 15))).ShouldBe(0);
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.monitoring'");

        // Ручна перевірка триває: запуск дня не ставиться (і рядка дня немає), дві задачі не йдуть паралельно.
        var manual = await StartRun(w.Lead);
        (await Run(KyivAt(day, 7, 15))).ShouldBe(0);
        (await Count($"veterans.monitoring_run where {days}")).ShouldBe(0);
        // Скасувати задачу моніторингу може лише керівник моніторингу (не той, хто лише бачить задачу); автор — завжди.
        var manualTask = manual["aiTaskId"]!.GetValue<Guid>();
        await fx.Grant(w.CoordinatorUser, "recruiter", ScopeKind.All, null);
        var lead2User = await fx.CreateUser("veteran_lead", ScopeKind.All, null);
        await fx.Grant(lead2User, "recruiter", ScopeKind.All, null);
        (await w.Coordinator.GetJson($"/api/v1/ai/tasks/{manualTask}"))["status"]!.GetValue<string>().ShouldBe("queued");
        var forbidden = await w.Coordinator.Post($"/api/v1/ai/tasks/{manualTask}/cancel");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await forbidden.Content.ReadAsStringAsync());
        var cancelled = await fx.ClientFor(lead2User).Post($"/api/v1/ai/tasks/{manualTask}/cancel");
        cancelled.StatusCode.ShouldBe(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        await fx.Drain();
        (await FindRun(w.Lead, manual["id"]!.GetValue<Guid>()))["status"]!.GetValue<string>().ShouldBe("failed");

        (await Run(KyivAt(day, 7, 15))).ShouldBe(1);
        (await Run(KyivAt(day, 9, 30))).ShouldBe(0);
        var run = await fx.Sql<Guid>($"select id as \"Value\" from veterans.monitoring_run where trigger = 'schedule' and run_on = '{day:yyyy-MM-dd}'");
        (await Count($"ai.task where subject_id = '{run}' and requested_by is null and dedupe_key = 'veterans.monitoring:{day:yyyy-MM-dd}'")).ShouldBe(1);
        // Запуск за розкладом активний: ручний — 409 з його id.
        var busy = await w.Lead.Post($"{Api}/monitoring/runs");
        busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        JsonNode.Parse(await busy.Content.ReadAsStringAsync())!["runId"]!.GetValue<Guid>().ShouldBe(run);

        // Налаштування часу запуску: 10:00 — о 09:30 наступного дня ще рано.
        await SetSetting("veterans.monitoring-time", "10:00");
        await fx.Exec($"update ai.task set status = 'cancelled' where subject_id = '{run}'");
        await fx.Exec($"update veterans.monitoring_run set status = 'failed' where id = '{run}'");
        (await Run(KyivAt(day.AddDays(1), 9, 30))).ShouldBe(0);
        (await Run(KyivAt(day.AddDays(1), 10, 5))).ShouldBe(1);
    }

    // ---- Завислі запуски (рев'ю PR 3) ----

    [Fact]
    public async Task Stale_queued_runs_do_not_block_a_manual_check()
    {
        await using var w = await NewWorld();
        await NewSource(w);
        // 1. Задача завершилась (скасовано в БД без події) понад кілька хвилин тому — запуск failed, нова перевірка стартує.
        var first = await StartRun(w.Lead);
        await fx.Exec($"update ai.task set status = 'cancelled', finished_at = now() - interval '10 minutes' where id = '{first["aiTaskId"]!.GetValue<Guid>()}'");
        var second = await StartRun(w.Lead);
        (await fx.Sql<string>($"select status as \"Value\" from veterans.monitoring_run where id = '{first["id"]!.GetValue<Guid>()}'")).ShouldBe("failed");

        // 2. Запуск без задачі (збій між збереженням і постановкою), старший за кілька хвилин — failed; свіжий без задачі ще вважається активним.
        await fx.Exec($"update ai.task set status = 'cancelled', finished_at = now() - interval '10 minutes' where id = '{second["aiTaskId"]!.GetValue<Guid>()}'");
        var orphan = Guid.NewGuid();
        _runs.Add(orphan);
        await fx.Exec($"insert into veterans.monitoring_run (id, trigger, requested_by, run_on, status, reviewed_count, new_count, drafted_count, skipped_count, created_at) values ('{orphan}', 'manual', '{w.LeadUser.Id}', current_date, 'queued', 0, 0, 0, 0, now())");
        var blocked = await w.Lead.Post($"{Api}/monitoring/runs");
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        JsonNode.Parse(await blocked.Content.ReadAsStringAsync())!["runId"]!.GetValue<Guid>().ShouldBe(orphan);
        await fx.Exec($"update veterans.monitoring_run set created_at = now() - interval '10 minutes' where id = '{orphan}'");
        var third = await StartRun(w.Lead);
        (await fx.Sql<string>($"select status as \"Value\" from veterans.monitoring_run where id = '{orphan}'")).ShouldBe("failed");
        (await fx.Sql<string>($"select status as \"Value\" from veterans.monitoring_run where id = '{third["id"]!.GetValue<Guid>()}'")).ShouldBe("queued");
        await fx.Drain();
        // Керівник моніторингу отримує «моніторинг не виконано» за завислий запуск, але не за скасований.
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.run:{orphan}:failed' and user_id = '{w.LeadUser.Id}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.run:{first["id"]!.GetValue<Guid>()}:failed'")).ShouldBe(0);
    }

    // ---- Джерела (рев'ю PR 3) ----

    [Fact]
    public async Task Sources_reject_facebook_service_addresses_public_zones_and_too_many_active()
    {
        await using var w = await NewWorld();
        async Task<HttpResponseMessage> Create(object body)
        {
            var r = await w.Lead.Post($"{Api}/sources", body);
            if (r.StatusCode == HttpStatusCode.Created) _sources.Add((await w.Lead.Read<JsonNode>(r))["id"]!.GetValue<Guid>());
            return r;
        }
        foreach (var url in new[] { "https://www.facebook.com/groups/veteransua", "https://www.facebook.com/permalink.php?story_fbid=1&id=2", "https://www.facebook.com/profile.php", "https://www.facebook.com/" })
        {
            var r = await Create(new { name = "Сторінка", url, kind = "facebook", domains = new[] { "facebook.com" } });
            r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, url);
            (await r.Code()).ShouldBe("veteran_source_url_invalid");
        }
        (await Create(new { name = $"Профіль {w.Tag}", url = "https://www.facebook.com/profile.php?id=100064", kind = "facebook", domains = new[] { "facebook.com" }, active = false }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        var zone = await Create(new { name = "Зона", url = "https://mva.gov.ua/news", domains = new[] { "gov.ua" } });
        zone.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await zone.Code()).ShouldBe("veteran_source_url_invalid");
        // IDN-домен зберігається в punycode.
        var idn = await Create(new { name = $"Кирилиця {w.Tag}", url = "https://мінвет.укр/novyny", domains = new[] { "Мінвет.укр" }, active = false });
        idn.StatusCode.ShouldBe(HttpStatusCode.Created, await idn.Content.ReadAsStringAsync());
        var punycode = new System.Globalization.IdnMapping().GetAscii("мінвет.укр");
        (await w.Lead.Read<JsonNode>(idn))["domains"]!.AsArray().Select(d => d!.GetValue<string>()).ShouldBe([punycode]);

        // Межа активних джерел (схема результату агента): понад неї — 422 veteran_sources_limit; неактивне можна, увімкнути — ні.
        var (first, _, _) = await NewSource(w);
        await SetSetting("veterans.monitoring.max-active-sources", "1");
        var limit = await Create(new { name = $"Друге {w.Tag}", url = $"https://second{w.Tag}.example.org/" });
        limit.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await limit.Code()).ShouldBe("veteran_sources_limit");
        var off = await Create(new { name = $"Друге {w.Tag}", url = $"https://second{w.Tag}.example.org/", active = false });
        off.StatusCode.ShouldBe(HttpStatusCode.Created);
        var offId = (await w.Lead.Read<JsonNode>(off))["id"]!.GetValue<Guid>();
        (await (await w.Lead.Put($"{Api}/sources/{offId}", new { active = true })).Code()).ShouldBe("veteran_sources_limit");
        (await w.Lead.Put($"{Api}/sources/{first}", new { active = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Lead.Put($"{Api}/sources/{offId}", new { active = true })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- Розсилка: відмова, повтор, паралельне завершення, стирання (рев'ю PR 3) ----

    [Fact]
    public async Task Delivery_denied_when_distribution_is_off_after_approval_then_retry_publishes()
    {
        await using var w = await NewWorld();
        var email = $"retry-{w.Tag}@example.test";
        var (_, caseId) = await NewCase(w, "veteran", true, email);
        var postId = await NewPost(w.Coordinator, PostBody(w.Tag));
        (await w.Coordinator.Post($"{Api}/posts/{postId}/approve", new { version = 1, channels = new[] { "email" } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var pub = await PublicationId(postId, "email");

        // Розсилку вимкнули після погодження: доставка відмовляє, публікація failed з кодом причини, допис approved, листів немає.
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.distribution'");
        await fx.Drain();
        var failed = (await w.Coordinator.GetJson($"{Api}/posts/{postId}"))["publications"]!.AsArray().Single()!;
        failed["status"]!.GetValue<string>().ShouldBe("failed");
        failed["failureReason"]!.GetValue<string>().ShouldBe("distribution_disabled");
        (await PostStatus(postId)).ShouldBe("approved");
        (await Count($"notify.email_outbox where dedupe_key like 'veterans.post:{pub}:%'")).ShouldBe(0);
        var off = await w.Coordinator.Post($"{Api}/publications/{pub}/retry");
        off.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await off.Code()).ShouldBe("veteran_channel_unavailable");

        // Повтор: failed → queued → (доставка) done, допис published, один лист картці.
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.distribution'");
        var retried = await w.Coordinator.Post($"{Api}/publications/{pub}/retry");
        retried.StatusCode.ShouldBe(HttpStatusCode.OK, await retried.Content.ReadAsStringAsync());
        (await w.Coordinator.Read<JsonNode>(retried))["publications"]!.AsArray().Single()!["status"]!.GetValue<string>().ShouldBe("queued");
        await fx.Drain();
        var done = await w.Coordinator.GetJson($"{Api}/posts/{postId}");
        done["status"]!.GetValue<string>().ShouldBe("published");
        done["publications"]!.AsArray().Single()!["status"]!.GetValue<string>().ShouldBe("done");
        // Одержувачі — усі підписані активні картки аудиторії в БД (і з інших тестів), щонайменше картка цього тесту.
        done["publications"]!.AsArray().Single()!["recipientsCount"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{pub}:{caseId}' and to_email = '{email}'")).ShouldBe(1);
        done["history"]!.AsArray().Select(e => e!["kind"]!.GetValue<string>()).ShouldBe(["drafted", "approved", "publication_failed", "publication_done"]);
    }

    [Fact]
    public async Task Post_is_published_when_two_publications_complete_concurrently()
    {
        await using var w = await NewWorld();
        for (var i = 0; i < 4; i++)
        {
            var postId = await NewPost(w.Coordinator, PostBody($"{w.Tag}-{i}"));
            (await w.Coordinator.Post($"{Api}/posts/{postId}/approve", new { version = 1, channels = new[] { "telegram", "email" } })).StatusCode.ShouldBe(HttpStatusCode.OK);
            var telegram = await PublicationId(postId, "telegram");
            var email = await PublicationId(postId, "email");
            // Ручна позначка Telegram і завершення розсилки — одночасно, кожне у своїй транзакції.
            async Task Deliver()
            {
                await using var scope = fx.Factory.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IVeteranPostDelivery>().MarkQueued(email, 0);
            }
            var mark = w.Coordinator.Post($"{Api}/publications/{telegram}/done", new { });
            await Task.WhenAll(mark, Deliver());
            (await mark).StatusCode.ShouldBe(HttpStatusCode.OK, await (await mark).Content.ReadAsStringAsync());
            (await PostStatus(postId)).ShouldBe("published", $"спроба {i}");
            (await Count($"veterans.post where id = '{postId}' and published_at is not null")).ShouldBe(1);
        }
        await fx.Drain();
    }

    [Fact]
    public async Task Distribution_mail_and_inbox_are_redacted_and_deleted_with_the_post_and_with_the_case()
    {
        await using var w = await NewWorld();
        var email = $"purge-{w.Tag}@example.test";
        var (person, caseId) = await NewCase(w, "veteran", true, email);
        var veteranUser = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{veteranUser.Id}'");
        async Task<(Guid Post, Guid Email, Guid InApp)> Publish(string tag)
        {
            var postId = await NewPost(w.Coordinator, PostBody(tag));
            (await w.Coordinator.Post($"{Api}/posts/{postId}/approve", new { version = 1, channels = new[] { "email", "inapp" } })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await fx.Drain();
            (await PostStatus(postId)).ShouldBe("published");
            return (postId, await PublicationId(postId, "email"), await PublicationId(postId, "inapp"));
        }
        var old = await Publish($"{w.Tag}-old");
        var kept = await Publish($"{w.Tag}-kept");
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{old.Email}:{caseId}' and to_email = '{email}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.post:{old.InApp}:{caseId}' and user_id = '{veteranUser.Id}'")).ShouldBe(1);

        // Надісланий лист розсилки старший за veterans.post-mail-retention-days: адреса, тема й тіло стираються, ключ лишається.
        await SetSetting("veterans.post-mail-retention-days", "30");
        await fx.Exec($"update notify.email_outbox set status = 'sent', sent_at = now() - interval '31 days' where dedupe_key = 'veterans.post:{kept.Email}:{caseId}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<INotificationJobs>().RedactVeteranPostMail()).ShouldBeGreaterThanOrEqualTo(1);
        (await Count($"notify.email_outbox where dedupe_key = 'veterans.post:{kept.Email}:{caseId}' and to_email like 'redacted:%' and body = '' and subject = ''")).ShouldBe(1);
        (await Count($"notify.email_outbox where to_email = '{email}' and dedupe_key = 'veterans.post:{old.Email}:{caseId}'")).ShouldBe(1);

        // Допис стерто за ретенцією: листи й повідомлення його публікацій видаляються (подія veterans.post-purged).
        await SetSetting("veterans.post-retention-days", "30");
        await fx.Exec($"update veterans.post set published_at = now() - interval '31 days' where id = '{old.Post}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunRetention();
        await fx.Drain();
        (await Count($"veterans.post where id = '{old.Post}'")).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans.post:{old.Email}:%'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'veterans.post:{old.InApp}:%'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key = 'veterans.post:{kept.InApp}:{caseId}'")).ShouldBe(1);

        // Картку стерто за ретенцією: листи й повідомлення розсилки цій картці видаляються (ключ …:{caseId}).
        (await w.Coordinator.Post($"{Api}/cases/{caseId}/close", new { version = 1, reason = "goals_met" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await SetSetting("veterans.case-retention-days", "30");
        await fx.Exec($"update veterans.veteran_case set closed_on = current_date - 40 where id = '{caseId}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunRetention();
        await fx.Drain();
        (await Count($"veterans.veteran_case where id = '{caseId}'")).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans.post:%:{caseId}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'veterans.post:%:{caseId}'")).ShouldBe(0);
    }
}
