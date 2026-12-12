using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Ветеранський напрям, зріз 1 (SDR-0001, TDD veterans-support): картки, запити, наступні дії, передача, журнал доступу до ПІБ, шифрування,
/// нагадування джобою, звірка з Org, тогли й юридичний замок. Усі дані вигадані; кожен тест створює власні підрозділи, користувачів і особи.
/// </summary>
[Collection("hrm")]
public class VeteransTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/veterans";
    private string _started = "";

    public async ValueTask InitializeAsync() => _started = await fx.Sql<string>("select now()::text");

    public async ValueTask DisposeAsync()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'veterans:%' or (status = 'pending' and created_at >= '{_started}'::timestamptz)");
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private static DateTimeOffset KyivAt(DateOnly day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private sealed class World : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required Department Other { get; init; }
        public required StaffingUnit Unit { get; init; }
        public required StaffingUnit OtherUnit { get; init; }
        public required TestUser CoordinatorUser { get; init; }
        public required ApiClient Coordinator { get; init; }
        public required TestUser Coordinator2User { get; init; }
        public required ApiClient Coordinator2 { get; init; }
        public required TestUser LeadUser { get; init; }
        public required ApiClient Lead { get; init; }
        public required TestUser ForeignUser { get; init; }
        public required ApiClient Foreign { get; init; }
        public required ApiClient HrAdmin { get; init; }
        public required ApiClient Hrbp { get; init; }
        public required ApiClient Manager { get; init; }
        public required ApiClient Clerk { get; init; }
        public required string Tag { get; init; }

        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<World> NewWorld()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var org = await OrgData.Create(fx);
        var dept = await org.Dept($"Підрозділ Супроводу {tag}");
        var other = await org.Dept($"Чужий Супровід {tag}");
        var pos = await org.Position($"Водій Супроводу {tag}");
        var unit = await org.Unit(dept, pos, 10m);
        var otherUnit = await org.Unit(other, pos, 10m);
        var coordinator = await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, dept.Id);
        var coordinator2 = await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, dept.Id);
        var lead = await fx.CreateUser("veteran_lead", ScopeKind.All, null);
        var foreign = await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, other.Id);
        return new World
        {
            Org = org, Dept = dept, Other = other, Unit = unit, OtherUnit = otherUnit, Tag = tag,
            CoordinatorUser = coordinator, Coordinator = fx.ClientFor(coordinator),
            Coordinator2User = coordinator2, Coordinator2 = fx.ClientFor(coordinator2),
            LeadUser = lead, Lead = fx.ClientFor(lead),
            ForeignUser = foreign, Foreign = fx.ClientFor(foreign),
            HrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null)),
            Hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, dept.Id)),
            Manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id)),
            Clerk = fx.ClientFor(await fx.CreateUser("military_clerk", ScopeKind.All, null))
        };
    }

    private sealed record Staff(Person Person, Employment Employment, string LastName);

    private static async Task<Staff> NewStaff(World w, StaffingUnit? unit = null)
    {
        var last = $"Супровідний{Guid.NewGuid():N}"[..16];
        var person = await w.Org.Person(last, "Тест");
        return new Staff(person, await w.Org.Employ(person, unit ?? w.Unit, Today().AddDays(-400)), last);
    }

    private static object CaseBody(Guid personId, string? email = null, DateOnly? meeting = null) => new
    {
        personId, consentGivenOn = Today().AddDays(-3), category = "veteran", stage = "intake", preferredContact = "in_person", deliveryEmail = email, nextMeetingOn = meeting
    };

    private static async Task<HttpResponseMessage> Send(ApiClient client, HttpMethod method, string url, object? body, string? key = null)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, options: ApiClient.Json);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonNode> CreateCase(ApiClient client, Guid personId, string? email = null, DateOnly? meeting = null, string? key = null)
    {
        var response = await Send(client, HttpMethod.Post, $"{Api}/cases", CaseBody(personId, email, meeting), key);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static async Task<JsonNode> CreateRequest(ApiClient client, Guid caseId, string title, string? action = null, Guid? assignee = null, string? label = null, DateOnly? due = null)
    {
        var response = await client.Post($"{Api}/cases/{caseId}/requests", new { topic = "workplace", title, nextActionText = action, assigneeUserId = assignee, assigneeLabel = label, dueOn = due });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int from {sql}");

    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
    }

    private WebApplicationFactory<Program> AtTime(DateTimeOffset now, Action<IWebHostBuilder>? configure = null) =>
        fx.Factory.WithWebHostBuilder(b =>
        {
            configure?.Invoke(b);
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTime(now));
            });
        });

    private static async Task<int> Run(WebApplicationFactory<Program> factory, Func<IVeteransJobs, Task<int>> job)
    {
        using var scope = factory.Services.CreateScope();
        return await job(scope.ServiceProvider.GetRequiredService<IVeteransJobs>());
    }

    private async Task<int> Reminders(DateTimeOffset at)
    {
        await using var factory = AtTime(at);
        return await Run(factory, j => j.RunReminders());
    }

    private static async Task<List<string>> InboxKeys(ApiClient client) =>
        (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();

    // ---- Життєвий цикл ----

    [Fact]
    public async Task Full_cycle_replays_create_by_key_rejects_a_second_active_card_and_allows_a_new_one_after_closing()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var key = $"k{Guid.NewGuid():N}";

        var first = await CreateCase(w.Coordinator, s.Person.Id, key: key);
        first["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
        first["version"]!.GetValue<int>().ShouldBe(1);
        first["coordinator"]!["userId"]!.GetValue<Guid>().ShouldBe(w.CoordinatorUser.Id);
        var id = first["id"]!.GetValue<Guid>();

        var replay = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases", CaseBody(s.Person.Id), key);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await w.Coordinator.Read<JsonNode>(replay))["id"]!.GetValue<Guid>().ShouldBe(id);
        (await Count($"veterans.veteran_case where person_id = '{s.Person.Id}'")).ShouldBe(1);

        var again = await w.Coordinator.Post($"{Api}/cases", CaseBody(s.Person.Id));
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("veteran_case_exists");

        var request = await CreateRequest(w.Coordinator, id, "Вигадане облаштування місця", "Вигадана дія", w.CoordinatorUser.Id, null, Today().AddDays(3));
        var requestId = request["id"]!.GetValue<Guid>();
        request["number"]!.GetValue<long>().ShouldBeGreaterThan(0);
        request["status"]!.GetValue<string>().ShouldBe("new");

        var inProgress = await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 1, status = "in_progress" });
        inProgress.StatusCode.ShouldBe(HttpStatusCode.OK, await inProgress.Content.ReadAsStringAsync());
        var noOutcome = await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 2, status = "done" });
        noOutcome.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var stale = await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 1, status = "waiting" });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Code()).ShouldBe("veteran_request_version_conflict");

        var closeOpen = await w.Coordinator.Post($"{Api}/cases/{id}/close", new { version = 1, reason = "goals_met" });
        closeOpen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await closeOpen.Code()).ShouldBe("veteran_case_open_requests");

        (await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 2, status = "done", outcome = "resolved" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var closed = await w.Coordinator.Post($"{Api}/cases/{id}/close", new { version = 1, reason = "goals_met" });
        closed.StatusCode.ShouldBe(HttpStatusCode.OK, await closed.Content.ReadAsStringAsync());
        var card = await w.Coordinator.GetJson($"{Api}/cases/{id}");
        card["stage"]!.GetValue<string>().ShouldBe("closed");
        (await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = card["version"]!.GetValue<int>(), stage = "active" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var second = await CreateCase(w.Coordinator, s.Person.Id);
        second["id"]!.GetValue<Guid>().ShouldNotBe(id);
        (await w.Coordinator.GetJson($"{Api}/cases?view=closed"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);

        var history = await w.Coordinator.GetJson($"{Api}/cases/{id}/history");
        history["items"]!.AsArray().Select(i => i!["kind"]!.GetValue<string>()).ShouldContain("closed");
    }

    [Fact]
    public async Task Notes_are_idempotent_and_the_card_update_needs_the_current_version()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var card = await CreateCase(w.Coordinator, s.Person.Id);
        var id = card["id"]!.GetValue<Guid>();
        var key = $"n{Guid.NewGuid():N}";

        var first = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Вигадана нотатка" }, key);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var second = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Вигадана нотатка" }, key);
        second.StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'note'")).ShouldBe(1);

        var ok = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 1, stage = "active", nextMeetingOn = Today().AddDays(5) });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await w.Coordinator.Read<JsonNode>(ok))["version"]!.GetValue<int>().ShouldBe(2);
        var stale = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 1, stage = "adaptation" });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Code()).ShouldBe("veteran_case_version_conflict");
    }

    // ---- Видимість ----

    [Fact]
    public async Task Only_veteran_roles_see_cards_and_a_foreign_card_is_the_same_404_as_a_random_id()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();

        foreach (var client in new[] { w.HrAdmin, w.Hrbp, w.Manager, w.Clerk })
        {
            (await client.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Post($"{Api}/cases", CaseBody(s.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Post($"{Api}/people/search", new { q = s.LastName })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }
        (await fx.Anonymous().Get($"{Api}/cases")).StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Redirect);

        var foreign = await w.Foreign.Get($"{Api}/cases/{id}");
        var random = await w.Foreign.Get($"{Api}/cases/{Guid.NewGuid()}");
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        random.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Code()).ShouldBe(await random.Code());
        (await w.Foreign.Post($"{Api}/cases/{id}/person/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Foreign.Post($"{Api}/cases/{id}/close", new { version = 1, reason = "other" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Foreign.Post($"{Api}/cases/{id}/requests", new { topic = "other", title = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Foreign.GetJson($"{Api}/cases?view=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(id);

        // Особа з чужого підрозділу не створюється координатором області A: така сама 404, як для неіснуючої.
        var outsider = await NewStaff(w, w.OtherUnit);
        (await w.Coordinator.Post($"{Api}/cases", CaseBody(outsider.Person.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await w.Lead.GetJson($"{Api}/cases?view=all&coordinatorId={w.CoordinatorUser.Id}"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await w.Lead.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_card_without_a_department_is_visible_only_to_the_all_scope_user_and_its_own_coordinator()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        await fx.Exec($"update veterans.veteran_case set department_id = null where id = '{id}'");

        (await w.Coordinator2.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Coordinator2.GetJson($"{Api}/cases?view=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
        (await w.Lead.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Власну картку координатор веде й без підрозділу в області (посилання нагадувань і передачі лишаються дійсними).
        (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Coordinator.GetJson($"{Api}/cases?view=mine"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
    }

    [Fact]
    public async Task Veterans_inbox_items_never_reach_managers_and_the_coordinator_sees_only_own_actions()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var request = await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today().AddDays(1));
        var requestId = request["id"]!.GetValue<Guid>();

        (await InboxKeys(w.Manager)).ShouldNotContain(k => k.StartsWith("veterans", StringComparison.Ordinal));
        (await InboxKeys(w.HrAdmin)).ShouldNotContain(k => k.StartsWith("veterans", StringComparison.Ordinal));
        (await InboxKeys(w.Foreign)).ShouldNotContain(k => k.StartsWith("veterans", StringComparison.Ordinal));
        var items = (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray();
        var own = items.Where(i => i!["key"]!.GetValue<string>().StartsWith("veterans", StringComparison.Ordinal)).ToList();
        own.ShouldNotBeEmpty();
        foreach (var item in own) item!.ToJsonString().ShouldNotContain(s.LastName);
        own.Select(i => i!.ToJsonString()).ShouldContain(t => t.Contains(requestId.ToString()) || t.Contains("/veterans/cases/" + id));
    }

    // ---- Журнал доступу ----

    [Fact]
    public async Task Lists_hide_names_and_every_read_of_the_card_the_name_and_the_history_is_logged_and_fails_closed()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        Task<int> Rows(string action) => Count($"audit.access_log where entity_type = 'veteran_case' and entity_id = '{id}' and action = '{action}'");

        var list = await w.Coordinator.Get($"{Api}/cases?view=all");
        var listText = await list.Content.ReadAsStringAsync();
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listText);
        listText.ShouldNotContain(s.LastName);
        (await Rows("list")).ShouldBe(1);

        var get = await w.Coordinator.Get($"{Api}/cases/{id}");
        (await get.Content.ReadAsStringAsync()).ShouldNotContain(s.LastName);
        (await Rows("view")).ShouldBeGreaterThanOrEqualTo(1);
        (await get.Content.ReadAsStringAsync()).ShouldNotContain("workEmail");

        var person = await w.Coordinator.Post($"{Api}/cases/{id}/person/read");
        person.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Coordinator.Read<JsonNode>(person))["fullName"]!.GetValue<string>().ShouldContain(s.LastName);
        (await Rows("view_person")).ShouldBe(1);
        (person.Headers.CacheControl?.NoStore).ShouldBe(true);

        (await w.Coordinator.Get($"{Api}/cases/{id}/history")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Rows("view_history")).ShouldBe(1);

        var search = await w.Coordinator.Post($"{Api}/people/search", new { q = s.LastName });
        search.StatusCode.ShouldBe(HttpStatusCode.OK);

        // Збій журналу: 503 і жодних даних, зміна не виконується.
        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            foreach (var response in new[] { await w.Coordinator.Get($"{Api}/cases/{id}"), await w.Coordinator.Post($"{Api}/cases/{id}/person/read"), await w.Coordinator.Get($"{Api}/cases/{id}/history") })
            {
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, text);
                JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("access_log_unavailable");
                text.ShouldNotContain(s.LastName);
            }
            var update = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 1, stage = "active" });
            update.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }
        (await fx.Sql<int>($"select version from veterans.veteran_case where id = '{id}'")).ShouldBe(1);
    }

    // ---- Шифрування ----

    [Fact]
    public async Task Free_text_is_encrypted_at_rest_and_never_appears_in_change_log_outbox_or_notifications()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var email = $"veteran.{w.Tag}@example.test";
        var title = $"Вигадана_тема_{w.Tag}";
        var action = $"Вигадана_дія_{w.Tag}";
        var note = $"Вигадана_нотатка_{w.Tag}";
        var id = (await CreateCase(w.Coordinator, s.Person.Id, email))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, title, action, w.CoordinatorUser.Id, null, Today()))["id"]!.GetValue<Guid>();
        (await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = note })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await w.Coordinator2.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Lead.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1, note })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Reminders(KyivAt(Today(), 8, 0));
        await Deliver();

        (await fx.Sql<string>($"select title from veterans.support_request where id = '{requestId}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select next_action_text from veterans.support_request where id = '{requestId}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select delivery_email from veterans.veteran_case where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select string_agg(data, ' ') from veterans.case_event where case_id = '{id}'")).ShouldNotContain(note);

        var changeLog = await fx.Sql<string>("select coalesce(string_agg(changes::text, ' '), '') from audit.change_log where module = 'veterans' or entity_type in ('VeteranCase', 'SupportRequest', 'CaseEvent', 'ReminderStep')");
        changeLog.ShouldContain("masked");
        foreach (var secret in new[] { email, title, action, note, s.LastName }) changeLog.ShouldNotContain(secret);

        var outbox = await fx.Sql<string>("select coalesce(string_agg(payload::text, ' '), '') from platform.outbox_message where type like 'veterans.%'");
        outbox.ShouldNotBeEmpty();
        var notices = await fx.Sql<string>(
            "select coalesce((select string_agg(title, ' ') from notify.inbox_item where dedupe_key like 'veterans:%'), '') || ' ' || " +
            "coalesce((select string_agg(subject || ' ' || to_email, ' ') from notify.email_outbox where dedupe_key like 'veterans:%'), '')");
        var bodies = await fx.Sql<string>(
            $"select coalesce((select string_agg(body, ' ') from notify.inbox_item where dedupe_key like 'veterans:{requestId}:%' or dedupe_key like 'veterans:{id}:%'), '') || ' ' || " +
            $"coalesce((select string_agg(body, ' ') from notify.email_outbox where dedupe_key like 'veterans:{requestId}:%' or dedupe_key like 'veterans:{id}:%'), '')");
        bodies.ShouldContain(VeteranCaseCode.Format(await fx.Sql<long>($"select code from veterans.veteran_case where id = '{id}'")), Case.Sensitive, "тіло листа й повідомлення відрендерено з кодом");
        (await Count($"notify.email_outbox where dedupe_key like 'veterans:{requestId}:%' and body <> ''")).ShouldBeGreaterThan(0);
        foreach (var secret in new[] { title, action, note, s.LastName, "Вигадана", email })
        {
            outbox.ShouldNotContain(secret);
            notices.ShouldNotContain(secret);
            bodies.ShouldNotContain(secret);
        }
    }

    // ---- Нагадування ----

    [Fact]
    public async Task Reminders_are_sent_once_per_step_with_kyiv_dates_and_a_new_due_date_starts_a_new_step()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var due = Today();
        var request = await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, due);
        var requestId = request["id"]!.GetValue<Guid>();
        string Steps(string kind) => $"veterans.reminder_step where subject_key = 'request:{requestId}' and kind = '{kind}'";
        string Events() => $"platform.outbox_message where type = 'veterans.next-action-due' and payload->>'RequestId' = '{requestId}'";

        (await Reminders(KyivAt(due.AddDays(-1), 23, 59))).ShouldBe(0);
        (await Reminders(KyivAt(due, 0, 1))).ShouldBeGreaterThanOrEqualTo(1);
        await Reminders(KyivAt(due, 18, 0));
        (await Count(Steps("due"))).ShouldBe(1);
        (await Count(Events())).ShouldBe(1);
        (await Count(Steps("overdue"))).ShouldBe(0);

        await Reminders(KyivAt(due.AddDays(1), 0, 1));
        await Reminders(KyivAt(due.AddDays(1), 12, 0));
        await Reminders(KyivAt(due.AddDays(2), 9, 0));
        (await Count(Steps("overdue"))).ShouldBe(1);
        (await Count(Events())).ShouldBe(2);

        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans:{requestId}:due:{due:yyyyMMdd}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans:{requestId}:overdue:{due:yyyyMMdd}'")).ShouldBe(1);

        // Новий строк — новий крок.
        var next = due.AddDays(10);
        var set = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/requests/{requestId}/next-action", new { version = 1, text = "Нова вигадана дія", assigneeUserId = w.CoordinatorUser.Id, dueOn = next });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        await Reminders(KyivAt(next, 9, 0));
        await Reminders(KyivAt(next, 15, 0));
        (await Count($"veterans.reminder_step where subject_key = 'request:{requestId}' and kind = 'due' and due_on = '{next:yyyy-MM-dd}'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_text_role_gets_the_reminder_at_the_coordinator_and_a_job_run_does_not_cause_a_version_conflict()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var card = await CreateCase(w.Coordinator, s.Person.Id, null, Today());
        var id = card["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", null, "Вигаданий юрист", Today()))["id"]!.GetValue<Guid>();

        (await Reminders(KyivAt(Today(), 8, 0))).ShouldBeGreaterThanOrEqualTo(1);
        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans:{requestId}:due:{Today():yyyyMMdd}'")).ShouldBe(1);
        (await Count($"veterans.case_event where case_id = '{id}'")).ShouldBeGreaterThan(0);

        (await Count($"notify.inbox_item where dedupe_key like 'veterans:{id}:meeting:%'")).ShouldBe(1);

        // Версія, прочитана до запуску джоби, що справді пише рядок картки (звірка з Org змінює підрозділ), лишається чинною: 409 немає.
        var version = (await w.Coordinator.GetJson($"{Api}/cases/{id}"))["version"]!.GetValue<int>();
        await fx.Exec($"update org.employment set staffing_unit_id = '{w.OtherUnit.Id}' where id = '{s.Employment.Id}'");
        await using (var factory = AtTime(KyivAt(Today(), 5, 30))) (await Run(factory, j => j.RunSync())).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<string>($"select department_id::text from veterans.veteran_case where id = '{id}'")).ShouldBe(w.Other.Id.ToString());
        (await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version, stage = "active" })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_nightly_sync_marks_the_end_of_service_without_closing_the_card_or_changing_the_version()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var ended = Today().AddDays(-1);
        await fx.Exec($"update org.employment set end_date = '{ended:yyyy-MM-dd}' where id = '{s.Employment.Id}'");

        await using var factory = AtTime(KyivAt(Today(), 5, 30));
        (await Run(factory, j => j.RunSync())).ShouldBeGreaterThanOrEqualTo(1);
        (await Run(factory, j => j.RunSync())).ShouldBe(0);

        var card = await w.Coordinator.GetJson($"{Api}/cases/{id}");
        card["employmentEnded"]!.GetValue<bool>().ShouldBeTrue();
        card["stage"]!.GetValue<string>().ShouldNotBe("closed");
        card["version"]!.GetValue<int>().ShouldBe(1);
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'employment_ended'")).ShouldBe(1);
    }

    // ---- Передача ----

    [Fact]
    public async Task Handover_needs_the_assign_permission_a_valid_recipient_and_moves_the_actions_and_notifies_neutrally()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today().AddDays(2)))["id"]!.GetValue<Guid>();

        (await w.Coordinator2.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var bad = await w.Lead.Post($"{Api}/cases/{id}/handover", new { toUserId = Guid.NewGuid(), version = 1 });
        bad.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await bad.Code()).ShouldBe("veteran_coordinator_invalid");
        var coordinators = await w.Lead.GetJson($"{Api}/coordinators?caseId={id}");
        coordinators.AsArray().Select(c => c!["userId"]!.GetValue<Guid>()).ShouldContain(w.Coordinator2User.Id);

        var handed = await w.Lead.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 });
        handed.StatusCode.ShouldBe(HttpStatusCode.OK, await handed.Content.ReadAsStringAsync());
        var card = await w.Coordinator2.GetJson($"{Api}/cases/{id}");
        card["coordinator"]!["userId"]!.GetValue<Guid>().ShouldBe(w.Coordinator2User.Id);
        card["requests"]![0]!["nextAction"]!["assignee"]!["userId"]!.GetValue<Guid>().ShouldBe(w.Coordinator2User.Id);

        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{w.Coordinator2User.Id}' and dedupe_key like 'veterans:{id}:handover:%'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key like 'veterans:{id}:handover:%'")).ShouldBe(0);
        (await fx.Sql<string>($"select title from notify.inbox_item where user_id = '{w.Coordinator2User.Id}' and dedupe_key like 'veterans:{id}:handover:%'")).ShouldNotContain(s.LastName);
        requestId.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task A_coordinator_hands_over_an_own_card_without_assign_and_the_notice_goes_only_to_the_current_coordinator_once_per_version()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();

        // Q-132 (як реалізовано): свою картку координатор передає без veterans.case.assign.
        var first = await w.Coordinator.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 });
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        (await w.Coordinator.Read<JsonNode>(first))["version"]!.GetValue<int>().ShouldBe(2);
        // Тепер чужа для першого координатора: без assign — 403.
        (await w.Coordinator.Post($"{Api}/cases/{id}/handover", new { toUserId = w.CoordinatorUser.Id, version = 2 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Новий координатор повертає її до доставки першої події.
        (await w.Coordinator2.Post($"{Api}/cases/{id}/handover", new { toUserId = w.CoordinatorUser.Id, version = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"platform.outbox_message where type = 'veterans.case-handed-over' and payload->>'CaseId' = '{id}'")).ShouldBe(2);

        await Deliver();
        (await Count($"notify.inbox_item where user_id = '{w.Coordinator2User.Id}' and dedupe_key like 'veterans:{id}:handover:%'")).ShouldBe(0, "одержувач уже не координатор");
        (await Count($"notify.inbox_item where user_id = '{w.CoordinatorUser.Id}' and dedupe_key = 'veterans:{id}:handover:3'")).ShouldBe(1);
        // Повтор події (та сама версія) нічого не дублює.
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now() where type = 'veterans.case-handed-over' and payload->>'CaseId' = '{id}'");
        await fx.Exec($"delete from platform.inbox_message where message_id in (select id from platform.outbox_message where type = 'veterans.case-handed-over' and payload->>'CaseId' = '{id}')");
        await Deliver();
        (await Count($"notify.inbox_item where dedupe_key like 'veterans:{id}:handover:%'")).ShouldBe(1);
    }

    // ---- Зміни після рев'ю PR 1 ----

    [Fact]
    public async Task People_search_returns_only_in_scope_names_logs_ids_and_count_before_answering_and_fails_closed()
    {
        await using var w = await NewWorld();
        var prefix = $"Пошуковий{w.Tag}";
        var inside = await w.Org.Person($"{prefix}Свій", "Тест");
        await w.Org.Employ(inside, w.Unit, Today().AddDays(-100));
        var outside = await w.Org.Person($"{prefix}Чужий", "Тест");
        await w.Org.Employ(outside, w.OtherUnit, Today().AddDays(-100));
        var withCase = await w.Org.Person($"{prefix}Зкарткою", "Тест");
        await w.Org.Employ(withCase, w.Unit, Today().AddDays(-100));
        var caseId = (await CreateCase(w.Coordinator, withCase.Id))["id"]!.GetValue<Guid>();

        var response = await w.Coordinator.Post($"{Api}/people/search", new { q = prefix });
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        var items = JsonNode.Parse(text)!.AsArray();
        items.Select(i => i!["personId"]!.GetValue<Guid>()).Order().ShouldBe(new[] { inside.Id, withCase.Id }.Order());
        text.ShouldNotContain($"{prefix}Чужий");
        items.Single(i => i!["personId"]!.GetValue<Guid>() == withCase.Id)!["hasActiveCase"]!.GetValue<bool>().ShouldBeTrue();
        items.Single(i => i!["personId"]!.GetValue<Guid>() == inside.Id)!["hasActiveCase"]!.GetValue<bool>().ShouldBeFalse();

        string Log(Guid person) => $"audit.access_log where entity_type = 'veteran_person_search' and action = 'list' and entity_id = '{person}'";
        (await Count(Log(inside.Id))).ShouldBe(1);
        (await Count(Log(withCase.Id))).ShouldBe(1);
        (await Count(Log(outside.Id))).ShouldBe(0);
        (await fx.Sql<string>($"select details from {Log(inside.Id)} limit 1")).ShouldBe("count=2", "у журналі лише кількість, без рядка пошуку");

        // Координатор іншої області бачить лише свою особу; про картку з області A не дізнається.
        var foreign = JsonNode.Parse(await (await w.Foreign.Post($"{Api}/people/search", new { q = prefix })).Content.ReadAsStringAsync())!.AsArray();
        foreign.Select(i => i!["personId"]!.GetValue<Guid>()).ShouldBe(new[] { outside.Id });

        // 409 з existingCaseId лише тому, хто бачить картку; рядок view пишеться до відповіді.
        var exists = await w.Coordinator2.Post($"{Api}/cases", CaseBody(withCase.Id));
        exists.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        JsonNode.Parse(await exists.Content.ReadAsStringAsync())!["existingCaseId"]!.GetValue<Guid>().ShouldBe(caseId);
        // Координатор іншої області отримує 404 особи (поза областю), без id картки.
        (await w.Foreign.Post($"{Api}/cases", CaseBody(withCase.Id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"audit.access_log where entity_type = 'veteran_case' and entity_id = '{caseId}' and action = 'view' and user_id = '{w.Coordinator2User.Id}'")).ShouldBe(1);

        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            var failed = await w.Coordinator.Post($"{Api}/people/search", new { q = prefix });
            var failedText = await failed.Content.ReadAsStringAsync();
            failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, failedText);
            failedText.ShouldNotContain(prefix);
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }
    }

    [Fact]
    public async Task Every_mutation_and_the_list_fail_closed_without_the_access_log_and_change_nothing()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var fresh = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today().AddDays(3)))["id"]!.GetValue<Guid>();
        var events = await Count($"veterans.case_event where case_id = '{id}'");

        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            var responses = new Dictionary<string, HttpResponseMessage>
            {
                ["list"] = await w.Coordinator.Get($"{Api}/cases?view=all"),
                ["create"] = await w.Coordinator.Post($"{Api}/cases", CaseBody(fresh.Person.Id)),
                ["note"] = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Вигадана нотатка" }),
                ["noteWithKey"] = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Вигадана нотатка" }, $"f{Guid.NewGuid():N}"),
                ["handover"] = await w.Coordinator.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 }),
                ["close"] = await w.Coordinator.Post($"{Api}/cases/{id}/close", new { version = 1, reason = "other" }),
                ["requestCreate"] = await w.Coordinator.Post($"{Api}/cases/{id}/requests", new { topic = "other", title = "Вигадана" }),
                ["requestUpdate"] = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/requests/{requestId}", new { version = 1, title = "Інша вигадана" }),
                ["nextAction"] = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/requests/{requestId}/next-action", new { version = 1, text = "" }),
                ["status"] = await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 1, status = "in_progress" })
            };
            foreach (var (name, response) in responses)
            {
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{name}: {text}");
                JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("access_log_unavailable", name);
                text.ShouldNotContain("Вигадана", Case.Sensitive, name);
            }
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }

        (await Count($"veterans.veteran_case where person_id = '{fresh.Person.Id}'")).ShouldBe(0);
        (await Count($"veterans.case_event where case_id = '{id}'")).ShouldBe(events);
        (await Count($"veterans.support_request where case_id = '{id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select version from veterans.veteran_case where id = '{id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select version from veterans.support_request where id = '{requestId}'")).ShouldBe(1);
        (await fx.Sql<string>($"select coordinator_user_id::text from veterans.veteran_case where id = '{id}'")).ShouldBe(w.CoordinatorUser.Id.ToString());
    }

    [Fact]
    public async Task Foreign_request_ids_are_the_same_404_as_random_ones_for_every_request_action()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today().AddDays(3)))["id"]!.GetValue<Guid>();

        foreach (var target in new[] { requestId, Guid.NewGuid() })
        {
            var responses = new[]
            {
                await Send(w.Foreign, HttpMethod.Put, $"{Api}/requests/{target}", new { version = 1, title = "Чужа" }),
                await Send(w.Foreign, HttpMethod.Put, $"{Api}/requests/{target}/next-action", new { version = 1, text = "" }),
                await w.Foreign.Post($"{Api}/requests/{target}/status", new { version = 1, status = "cancelled" })
            };
            foreach (var response in responses)
            {
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.NotFound, text);
                JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("veteran_request_not_found");
                text.ShouldNotContain("Вигадана");
            }
        }
        // Нотатка з requestId чужої картки: 404 запиту, нотатка не пишеться.
        var other = await NewStaff(w);
        var otherCase = (await CreateCase(w.Coordinator, other.Person.Id))["id"]!.GetValue<Guid>();
        var cross = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{otherCase}/notes", new { text = "Вигадана", requestId });
        cross.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.Sql<string>($"select status from veterans.support_request where id = '{requestId}'")).ShouldBe("new");
    }

    [Fact]
    public async Task The_same_idempotency_key_of_another_user_never_replays_a_foreign_note_and_a_replay_is_logged_first()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var key = $"same{Guid.NewGuid():N}";

        var mine = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Нотатка першого" }, key);
        mine.StatusCode.ShouldBe(HttpStatusCode.Created);
        var theirs = await Send(w.Coordinator2, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Нотатка другого" }, key);
        var theirsText = await theirs.Content.ReadAsStringAsync();
        theirs.StatusCode.ShouldBe(HttpStatusCode.Created, theirsText);
        theirsText.ShouldNotContain("Нотатка першого");
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'note'")).ShouldBe(2);
        (await fx.Sql<string>($"select string_agg(created_with_key, ',') from veterans.case_event where case_id = '{id}' and kind = 'note'")).ShouldNotContain(key, Case.Sensitive, "сирий ключ у БД не зберігається");

        // Те саме для запиту.
        var requestKey = $"req{Guid.NewGuid():N}";
        (await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/requests", new { topic = "other", title = "Запит першого" }, requestKey)).StatusCode.ShouldBe(HttpStatusCode.Created);
        var second = await Send(w.Coordinator2, HttpMethod.Post, $"{Api}/cases/{id}/requests", new { topic = "other", title = "Запит другого" }, requestKey);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await second.Content.ReadAsStringAsync()).ShouldNotContain("Запит першого");

        // Платформний повтор того самого користувача теж іде після рядка view; збій журналу — 503 і без тексту нотатки.
        var views = await Count($"audit.access_log where entity_type = 'veteran_case' and entity_id = '{id}' and action = 'view' and user_id = '{w.CoordinatorUser.Id}'");
        var replay = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Нотатка першого" }, key);
        replay.StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Count($"audit.access_log where entity_type = 'veteran_case' and entity_id = '{id}' and action = 'view' and user_id = '{w.CoordinatorUser.Id}'")).ShouldBe(views + 1);
        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            var failed = await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Нотатка першого" }, key);
            failed.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await failed.Content.ReadAsStringAsync()).ShouldNotContain("Нотатка першого");
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }
        // Чужа картка з ключем: 404 до платформного сховища.
        (await Send(w.Foreign, HttpMethod.Post, $"{Api}/cases/{id}/notes", new { text = "Нотатка першого" }, key)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_partial_update_keeps_the_meeting_and_only_clear_meeting_erases_it()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var meeting = Today().AddDays(5);
        var id = (await CreateCase(w.Coordinator, s.Person.Id, meeting: meeting))["id"]!.GetValue<Guid>();

        var partial = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 1, stage = "active" });
        partial.StatusCode.ShouldBe(HttpStatusCode.OK, await partial.Content.ReadAsStringAsync());
        (await w.Coordinator.Read<JsonNode>(partial))["nextMeetingOn"]!.GetValue<string>().ShouldBe(meeting.ToString("yyyy-MM-dd"));

        var both = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 2, clearMeeting = true, nextMeetingOn = meeting.AddDays(1) });
        both.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var cleared = await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version = 2, clearMeeting = true });
        cleared.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Coordinator.Read<JsonNode>(cleared))["nextMeetingOn"].ShouldBeNull();
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'meeting_set'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_sync_that_moves_a_card_out_of_the_coordinator_scope_keeps_it_reachable_writes_history_and_flags_the_lead()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today())).ShouldNotBeNull();
        await fx.Exec($"update org.employment set staffing_unit_id = '{w.OtherUnit.Id}' where id = '{s.Employment.Id}'");

        await using (var factory = AtTime(KyivAt(Today(), 5, 30)))
        {
            (await Run(factory, j => j.RunSync())).ShouldBeGreaterThanOrEqualTo(1);
            (await Run(factory, j => j.RunSync())).ShouldBe(0);
        }
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'department_changed'")).ShouldBe(1);
        (await Count($"veterans.case_event where case_id = '{id}' and kind = 'coordinator_out_of_scope'")).ShouldBe(1);

        // Координатор і далі бачить і веде свою картку; колега з тієї самої області — ні; координатор нової області — так.
        var card = await w.Coordinator.GetJson($"{Api}/cases/{id}");
        card["version"]!.GetValue<int>().ShouldBe(1);
        (await w.Coordinator.Post($"{Api}/cases/{id}/notes", new { text = "Вигадана" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await w.Coordinator2.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Foreign.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await InboxKeys(w.Coordinator)).ShouldContain(k => k.StartsWith("veterans.next-action:", StringComparison.Ordinal));
        (await InboxKeys(w.Lead)).ShouldContain($"veterans.coordinator-out-of-scope:{id}");
        (await InboxKeys(w.Coordinator)).ShouldNotContain($"veterans.coordinator-out-of-scope:{id}");

        // Новий координатор області — лише в області картки; передача знімає позначку.
        (await w.Lead.Post($"{Api}/cases/{id}/handover", new { toUserId = w.Coordinator2User.Id, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Lead.Post($"{Api}/cases/{id}/handover", new { toUserId = w.ForeignUser.Id, version = 1 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await InboxKeys(w.Lead)).ShouldNotContain($"veterans.coordinator-out-of-scope:{id}");
        (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Rehire_clears_the_end_of_employment_with_a_history_event()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-10):yyyy-MM-dd}' where id = '{s.Employment.Id}'");
        await using var factory = AtTime(KyivAt(Today(), 5, 30));
        await Run(factory, j => j.RunSync());
        (await w.Coordinator.GetJson($"{Api}/cases/{id}"))["employmentEnded"]!.GetValue<bool>().ShouldBeTrue();

        await w.Org.Employ(s.Person, w.Unit, Today().AddDays(-1));
        (await Run(factory, j => j.RunSync())).ShouldBeGreaterThanOrEqualTo(1);
        var card = await w.Coordinator.GetJson($"{Api}/cases/{id}");
        card["employmentEnded"]!.GetValue<bool>().ShouldBeFalse();
        card["version"]!.GetValue<int>().ShouldBe(1);
        var history = await w.Coordinator.GetJson($"{Api}/cases/{id}/history");
        history["items"]!.AsArray().Select(i => i!["kind"]!.GetValue<string>()).ShouldContain("employment_resumed");
    }

    [Fact]
    public async Task Coordinator_workload_counts_only_cards_in_the_caller_scope()
    {
        await using var w = await NewWorld();
        var mine = await NewStaff(w);
        var theirs = await NewStaff(w, w.OtherUnit);
        var mineId = (await CreateCase(w.Coordinator, mine.Person.Id))["id"]!.GetValue<Guid>();
        // Картка іншої області, яку веде той самий координатор (призначив керівник з областю «все»).
        (await Send(w.Lead, HttpMethod.Post, $"{Api}/cases", new
        {
            personId = theirs.Person.Id, consentGivenOn = Today().AddDays(-1), category = "veteran", preferredContact = "phone", coordinatorUserId = w.ForeignUser.Id
        })).StatusCode.ShouldBe(HttpStatusCode.Created);
        await fx.Exec($"update veterans.veteran_case set coordinator_user_id = '{w.CoordinatorUser.Id}' where person_id = '{theirs.Person.Id}'");

        var list = (await w.Coordinator.GetJson($"{Api}/coordinators")).AsArray();
        list.Single(c => c!["userId"]!.GetValue<Guid>() == w.CoordinatorUser.Id)!["activeCases"]!.GetValue<int>().ShouldBe(1);
        var all = (await w.Lead.GetJson($"{Api}/coordinators?caseId={mineId}")).AsArray();
        all.Single(c => c!["userId"]!.GetValue<Guid>() == w.CoordinatorUser.Id)!["activeCases"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Retention_purges_old_closed_cards_with_requests_history_steps_and_notifications_and_keeps_newer_ones()
    {
        await using var w = await NewWorld();
        var old = await NewStaff(w);
        var recent = await NewStaff(w);
        var oldId = (await CreateCase(w.Coordinator, old.Person.Id))["id"]!.GetValue<Guid>();
        var recentId = (await CreateCase(w.Coordinator, recent.Person.Id))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, oldId, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today()))["id"]!.GetValue<Guid>();
        (await Send(w.Coordinator, HttpMethod.Post, $"{Api}/cases/{oldId}/notes", new { text = "Вигадана" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        await Reminders(KyivAt(Today(), 8, 0));
        await Deliver();
        (await Count($"veterans.reminder_step where subject_key = 'request:{requestId}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key like 'veterans:{requestId}:%'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans:{requestId}:%'")).ShouldBe(1);

        (await w.Coordinator.Post($"{Api}/requests/{requestId}/status", new { version = 1, status = "cancelled" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var id in new[] { oldId, recentId })
            (await w.Coordinator.Post($"{Api}/cases/{id}/close", new { version = 1, reason = "goals_met" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var days = await fx.Sql<int>("select coalesce((select value::int from settings.setting where key = 'veterans.case-retention-days'), 1095)");
        await fx.Exec($"update veterans.veteran_case set closed_on = '{Today().AddDays(-days - 1):yyyy-MM-dd}' where id = '{oldId}'");
        await fx.Exec($"update veterans.veteran_case set closed_on = '{Today().AddDays(-days):yyyy-MM-dd}' where id = '{recentId}'");

        await using (var factory = AtTime(KyivAt(Today(), 3, 45)))
        {
            (await Run(factory, j => j.RunRetention())).ShouldBeGreaterThanOrEqualTo(1);
            (await Run(factory, j => j.RunRetention())).ShouldBe(0);
        }
        (await Count($"veterans.veteran_case where id = '{oldId}'")).ShouldBe(0);
        (await Count($"veterans.support_request where case_id = '{oldId}'")).ShouldBe(0);
        (await Count($"veterans.case_event where case_id = '{oldId}'")).ShouldBe(0);
        (await Count($"veterans.reminder_step where subject_key in ('request:{requestId}', 'meeting:{oldId}')")).ShouldBe(0);
        (await Count($"veterans.veteran_case where id = '{recentId}'")).ShouldBe(1, "межа строку: картка рівно N днів тому лишається");
        (await Count($"veterans.case_event where case_id = '{recentId}'")).ShouldBeGreaterThan(0);
        (await Count($"audit.access_log where entity_type = 'veteran_case' and entity_id = '{oldId}'")).ShouldBeGreaterThan(0, "журнал доступу лише на вставку й лишається");

        await Deliver();
        (await Count($"notify.inbox_item where dedupe_key like 'veterans:{requestId}:%' or dedupe_key like 'veterans:{oldId}:%'")).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key like 'veterans:{requestId}:%' or dedupe_key like 'veterans:{oldId}:%'")).ShouldBe(0);
    }

    // ---- Тогли й юридичний замок ----

    [Fact]
    public async Task Toggles_off_give_404_and_the_reminders_toggle_stops_only_the_jobs_and_notices()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        var requestId = (await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today()))["id"]!.GetValue<Guid>();

        async Task Off(string key, Func<Task> action)
        {
            await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{key}'");
            try { await action(); }
            finally { await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{key}'"); }
        }

        foreach (var key in new[] { "veterans", "veterans.support" })
            await Off(key, async () =>
            {
                (await w.Coordinator.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await w.Lead.Post($"{Api}/cases/{id}/person/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                (await Reminders(KyivAt(Today(), 8, 0))).ShouldBe(0);
            });

        await Off("veterans.reminders", async () =>
        {
            (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await Reminders(KyivAt(Today(), 8, 0))).ShouldBe(0);
            (await Count($"veterans.reminder_step where subject_key = 'request:{requestId}'")).ShouldBe(0);
        });
        (await Reminders(KyivAt(Today(), 8, 0))).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Without_the_legal_approval_outside_test_environments_support_behaves_as_disabled_and_the_toggle_is_locked()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        await CreateRequest(w.Coordinator, id, "Вигадана тема", "Вигадана дія", w.CoordinatorUser.Id, null, Today());

        var approvalType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "VeteransFeatureGuard").GetType().Assembly
            .GetType("Hrm.Modules.Veterans.Application.VeteransApproval", throwOnError: true)!;
        var empty = new ConfigurationBuilder().Build();
        var denied = Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Production"))!;
        ((bool)approvalType.GetProperty("Approved")!.GetValue(denied)!).ShouldBeFalse();
        ((bool)approvalType.GetProperty("Approved")!.GetValue(Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Testing"))!)!).ShouldBeTrue();
        var fromEnv = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Veterans:PersonalSupport:Approval"] = "лише змінна" }).Build();
        ((bool)approvalType.GetProperty("Approved")!.GetValue(Activator.CreateInstance(approvalType, fromEnv, new FakeEnvironment("Production")))!).ShouldBeFalse("лише змінна чи пам'ять: висновок має бути у файлі конфігурації");

        // Замок під час увімкнення тоглу: 409 veterans_support_not_approved.
        var guardType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "VeteransFeatureGuard").GetType();
        var guard = (IFeatureGuard)Activator.CreateInstance(guardType, denied)!;
        var refused = await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => guard.EnsureCanEnable(VeteransFeatureKeys.Support));
        refused.Code.ShouldBe("veterans_support_not_approved");
        refused.Status.ShouldBe(409);
        await guard.EnsureCanEnable(VeteransFeatureKeys.Reminders);

        await using var locked = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll(approvalType);
            services.AddSingleton(approvalType, denied);
        }));
        var client = HrmFixture.ClientOn(locked, w.CoordinatorUser);
        (await client.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Run(locked, j => j.RunReminders())).ShouldBe(0);
        (await Run(locked, j => j.RunSync())).ShouldBe(0);

        (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Hrm.Tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
