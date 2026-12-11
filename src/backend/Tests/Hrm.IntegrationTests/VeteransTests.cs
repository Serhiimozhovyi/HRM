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
        return new World
        {
            Org = org, Dept = dept, Other = other, Unit = unit, OtherUnit = otherUnit, Tag = tag,
            CoordinatorUser = coordinator, Coordinator = fx.ClientFor(coordinator),
            Coordinator2User = coordinator2, Coordinator2 = fx.ClientFor(coordinator2),
            LeadUser = lead, Lead = fx.ClientFor(lead),
            Foreign = fx.ClientFor(await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, other.Id)),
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

        (await w.Lead.GetJson($"{Api}/cases?view=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await w.Lead.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_card_without_a_department_is_visible_only_to_the_all_scope_user()
    {
        await using var w = await NewWorld();
        var s = await NewStaff(w);
        var id = (await CreateCase(w.Coordinator, s.Person.Id))["id"]!.GetValue<Guid>();
        await fx.Exec($"update veterans.veteran_case set department_id = null where id = '{id}'");

        (await w.Coordinator.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Lead.Get($"{Api}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Coordinator.GetJson($"{Api}/cases?view=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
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
        foreach (var secret in new[] { title, action, note, s.LastName, "Вигадана" })
        {
            outbox.ShouldNotContain(secret);
            notices.ShouldNotContain(secret);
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

        var version = (await w.Coordinator.GetJson($"{Api}/cases/{id}"))["version"]!.GetValue<int>();
        version.ShouldBe(1, "джоба не піднімає версію картки");
        (await Send(w.Coordinator, HttpMethod.Put, $"{Api}/cases/{id}", new { version, stage = "active" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"notify.inbox_item where dedupe_key like 'veterans:{id}:meeting:%'")).ShouldBe(1);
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
