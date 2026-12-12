using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 1: групові заняття в робочому просторі психолога й учасники від психолога (TDD group-sessions, «Перевірка»,
/// інтеграційні 1–4, 6 для додавання психологом, 11, 13, 14). Усі дані вигадані. Тест прибирає власні заняття, реєстрації, клієнтів;
/// стан тогла відновлює точно.
/// </summary>
[Collection("hrm")]
public class PsychGroupSessionTests(HrmFixture fx) : IAsyncLifetime
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string LinkText = "https://meet.example.test/group-ТЕСТ-ПОСИЛАННЯ-919";

    private readonly List<Guid> _sessions = [];
    private readonly List<Guid> _clients = [];
    private readonly List<Guid> _persons = [];
    private readonly List<Guid> _consultations = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        static string In(IEnumerable<Guid> ids) => string.Join(",", ids.Select(i => $"'{i}'"));
        // Клієнти, заведені за особою Org (зокрема ті, кому не дісталося місця): за HMAC особи.
        var personHashes = fx.Scoped(sp => _persons.Select(p => sp.GetRequiredService<PsychCrypto>().PersonHash(p)).ToList());
        var sql = new List<string>();
        if (_sessions.Count > 0)
        {
            sql.Add($"delete from psych.group_registration where session_id in ({In(_sessions)})");
            sql.Add($"delete from psych.group_session where id in ({In(_sessions)})");
        }
        if (_consultations.Count > 0) sql.Add($"delete from psych.consultation where id in ({In(_consultations)})");
        if (personHashes.Count > 0)
            sql.Add($"delete from psych.client where person_hash in ({string.Join(",", personHashes.Select(h => $"'{h}'"))}) and not exists (select 1 from psych.group_registration r where r.client_id = client.id) and not exists (select 1 from psych.consultation c where c.client_id = client.id) and not exists (select 1 from psych.booking b where b.client_id = client.id)");
        if (_clients.Count > 0)
            sql.Add($"delete from psych.client c where c.id in ({In(_clients)}) and not exists (select 1 from psych.group_registration r where r.client_id = c.id) and not exists (select 1 from psych.consultation x where x.client_id = c.id) and not exists (select 1 from psych.booking b where b.client_id = c.id)");
        if (_persons.Count > 0) sql.Add($"delete from org.person where id in ({In(_persons)})");
        if (sql.Count > 0) await fx.Exec(string.Join(";\n", sql));
    }

    // ---- Допоміжне ----

    private static DateTimeOffset At(double hours)
    {
        var start = DateTimeOffset.UtcNow.AddHours(hours);
        return new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
    }

    private async Task<JsonNode> CreateOk(ApiClient client, int capacity = 8, string kind = "training", string format = "online", string? title = "Стрес-менеджмент (тест)",
        double hours = 72, Guid? hostStaffId = null, string? meetingLink = LinkText)
    {
        var start = At(hours);
        var response = await client.Post(B, new
        {
            kind, title, description = "Вигаданий опис анонсу", goal = "Вигадана мета", startsAt = start, endsAt = start.AddHours(2), format,
            location = format == "in_person" ? "Вінниця, каб. 12 (тест)" : null, meetingLink = format == "online" ? meetingLink : null, capacity, hostStaffId
        });
        var node = await Ok(response, HttpStatusCode.Created);
        _sessions.Add(Id(node));
        return node;
    }

    private async Task<JsonNode> Published(ApiClient client, int capacity = 8)
    {
        var session = await CreateOk(client, capacity);
        return await Ok(await client.Post($"{B}/{Id(session)}/publish", new { version = V(session) }));
    }

    /// <summary>Тіло 404 без traceId (і шляху запиту, якщо він є): чуже заняття й неіснуюче мають відповідати однаково.</summary>
    private static string WithoutTrace(string body) =>
        System.Text.RegularExpressions.Regex.Replace(body, "\"(traceId|instance)\":\"[^\"]*\",?", "");

    private static Guid Id(JsonNode node) => node["id"]!.GetValue<Guid>();

    private static uint V(JsonNode node) => node["version"]!.GetValue<uint>();

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode? status = null)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (status is { } expected) response.StatusCode.ShouldBe(expected, text);
        else response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task Fails(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        (await response.Code()).ShouldBe(code, text);
    }

    private async Task<JsonNode> AddManual(ApiClient client, Guid session, string name, bool over = false)
    {
        var node = await Ok(await client.Post($"{B}/{session}/participants", new { manualClient = new { fullName = name }, allowOverCapacity = over }),
            HttpStatusCode.Created);
        _clients.Add(node["clientId"]!.GetValue<Guid>());
        return node;
    }

    private async Task<Guid> Person()
    {
        var person = Guid.NewGuid();
        _persons.Add(person);
        await fx.Exec($"insert into org.person (id, source, ext_ref, last_name, first_name, created_at) values ('{person}', 'test:psych', '{person:N}', 'Учасник', 'Груповий{person.ToString("N")[..6]}', now())");
        return person;
    }

    private async Task<JsonNode> Get(ApiClient client, Guid session) => await Ok(await client.Get($"{B}/{session}"));

    private Task<int> LogRows(string action, string entityType, Guid id) =>
        fx.Sql<int>($"select count(*)::int from psych.access_log where action = '{action}' and entity_type = '{entityType}' and '{id}' = any(entity_ids)");

    /// <summary>Інваріант TDD «Конкурентність»: лічильники дорівнюють кількості реєстрацій у відповідних станах.</summary>
    private async Task CountersMatch(Guid session)
    {
        (await fx.Sql<bool>($"""
            select s.seats_taken = (select count(*) from psych.group_registration r where r.session_id = s.id and r.status = 'registered')
               and s.waitlisted = (select count(*) from psych.group_registration r where r.session_id = s.id and r.status = 'waitlisted')
            from psych.group_session s where s.id = '{session}'
            """)).ShouldBeTrue();
    }

    // ---- Цикл психолога (інтеграційний 1) ----

    [Fact]
    public async Task Psychologist_creates_publishes_reschedules_and_cancels_a_session_and_every_action_is_logged()
    {
        var p = await _psych.NewPsychologist();
        var draft = await CreateOk(p.Client);
        var id = Id(draft);
        draft["status"]!.GetValue<string>().ShouldBe("draft");
        draft["code"]!.GetValue<long>().ShouldBeGreaterThan(0);
        draft["mode"]!.GetValue<string>().ShouldBe("group");
        draft["meetingLink"]!.GetValue<string>().ShouldBe(LinkText);
        draft["feedbackEnabled"]!.GetValue<bool>().ShouldBeTrue();
        draft["staffId"]!.GetValue<Guid>().ShouldBe(p.StaffId);
        draft["canEdit"]!.GetValue<bool>().ShouldBeTrue();

        // Індивідуальний сеанс БСТ: назва за замовчуванням, анкета вимкнена, місткість 1.
        var bst = await CreateOk(p.Client, capacity: 1, kind: "bst", format: "in_person", title: null);
        bst["title"]!.GetValue<string>().ShouldBe("Сеанс БСТ");
        bst["mode"]!.GetValue<string>().ShouldBe("individual");
        bst["feedbackEnabled"]!.GetValue<bool>().ShouldBeFalse();
        bst["meetingLink"].ShouldBeNull();
        await Fails(await p.Client.Post(B, new { kind = "bst", startsAt = At(48), endsAt = At(49), format = "in_person", capacity = 1 }),
            HttpStatusCode.UnprocessableEntity, "location_required");
        await Fails(await p.Client.Post(B, new { kind = "training", title = "Т", startsAt = At(-1), endsAt = At(1), format = "online", capacity = 5 }),
            HttpStatusCode.UnprocessableEntity, "validation");
        await Fails(await p.Client.Post(B, new { kind = "training", title = "Т", startsAt = At(10), endsAt = At(11), format = "phone", capacity = 5 }),
            HttpStatusCode.UnprocessableEntity, "validation");
        await Fails(await p.Client.Post(B, new { kind = "training", title = "Т", startsAt = At(10), endsAt = At(11), format = "online", capacity = 201 }),
            HttpStatusCode.UnprocessableEntity, "validation");

        var published = await Ok(await p.Client.Post($"{B}/{id}/publish", new { version = V(draft) }));
        published["status"]!.GetValue<string>().ShouldBe("published");
        await Fails(await p.Client.Post($"{B}/{id}/publish", new { version = V(published) }), HttpStatusCode.Conflict, "session_not_draft");
        await Fails(await p.Client.Put($"{B}/{id}", new { kind = "lecture", version = V(published) }), HttpStatusCode.Conflict, "kind_locked");

        var participant = await AddManual(p.Client, id, "Учасник Вигаданий-Цикл");
        var registration = participant["registrationId"]!.GetValue<Guid>();
        await fx.Exec($"update psych.group_registration set reminded_day_at = now() where id = '{registration}'");
        // Лічильник змінив xmin заняття: стара версія — 409 concurrency, перечитане заняття — нова версія.
        await Fails(await p.Client.Put($"{B}/{id}", new { goal = "Нова мета", version = V(published) }), HttpStatusCode.Conflict, "concurrency");
        var current = await Get(p.Client, id);
        current["seatsTaken"]!.GetValue<int>().ShouldBe(1);

        var newStart = At(96);
        var moved = await Ok(await p.Client.Put($"{B}/{id}", new { startsAt = newStart, endsAt = newStart.AddHours(1), version = V(current) }));
        moved["startsAt"]!.GetValue<DateTimeOffset>().ShouldBe(newStart);
        moved["goal"]!.GetValue<string>().ShouldBe("Вигадана мета");
        (await fx.Sql<int>($"select count(*)::int from psych.outbox_message where type = 'psych.group-session-rescheduled' and payload->>'SessionId' = '{id}'")).ShouldBe(1);
        (await fx.Sql<bool>($"select reminded_day_at is null from psych.group_registration where id = '{registration}'")).ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int from psych.outbox_message where type = 'psych.group-registered' and payload->>'RegistrationId' = '{registration}'")).ShouldBe(1);
        // Зміна лише анонсу — не перенесення.
        moved = await Ok(await p.Client.Put($"{B}/{id}", new { description = "", version = V(moved) }));
        moved["description"].ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from psych.outbox_message where type = 'psych.group-session-rescheduled' and payload->>'SessionId' = '{id}'")).ShouldBe(1);

        var cancelled = await Ok(await p.Client.Post($"{B}/{id}/cancel", new { version = V(moved) }));
        cancelled["status"]!.GetValue<string>().ShouldBe("cancelled");
        cancelled["seatsTaken"]!.GetValue<int>().ShouldBe(0);
        (await fx.Sql<string>($"select status from psych.group_registration where id = '{registration}'")).ShouldBe("session_cancelled");
        (await fx.Sql<int>($"select count(*)::int from psych.outbox_message where type = 'psych.group-session-cancelled' and payload->>'SessionId' = '{id}'")).ShouldBe(1);
        await CountersMatch(id);
        await Fails(await p.Client.Put($"{B}/{id}", new { goal = "x", version = V(cancelled) }), HttpStatusCode.Conflict, "session_cancelled");
        await Fails(await p.Client.Post($"{B}/{id}/participants", new { manualClient = new { fullName = "Пізній Учасник" } }), HttpStatusCode.Conflict, "session_cancelled");

        foreach (var action in new[] { "create", "publish", "update", "cancel" })
            (await LogRows(action, "group_session", id)).ShouldBeGreaterThanOrEqualTo(1, action);
        (await LogRows("create", "group_registration", registration)).ShouldBe(1);
        // Події лише в psych.outbox_message; у platform і загальному журналі змін — жодних слідів занять.
        (await fx.Sql<int>("select count(*)::int from platform.outbox_message where type like 'psych.%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from audit.change_log where entity_id in ('{id}', '{registration}')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from psych.change_log where entity_id = '{registration}'")).ShouldBeGreaterThanOrEqualTo(2);

        var page = await Ok(await p.Client.Get($"{B}?staffId={p.StaffId}"));
        page["items"]!.AsArray().Select(x => Id(x!)).ShouldBe([Id(bst), id], ignoreOrder: true);
        page.ToJsonString().ShouldNotContain(LinkText);
        page.ToJsonString().ShouldNotContain("Вигаданий-Цикл");
    }

    // ---- Учасники від психолога (інтеграційні 6 — частина PR 1, 14) ----

    [Fact]
    public async Task Psychologist_adds_participants_by_client_person_or_manually_within_capacity_and_cancels_them()
    {
        var p = await _psych.NewPsychologist();
        var session = await Published(p.Client, capacity: 2);
        var id = Id(session);

        var manual = await AddManual(p.Client, id, "Учасник Вигаданий-Вручну");
        manual["source"]!.GetValue<string>().ShouldBe("staff");
        manual["status"]!.GetValue<string>().ShouldBe("registered");
        manual["hasAccount"]!.GetValue<bool>().ShouldBeFalse();
        manual["fullName"]!.GetValue<string>().ShouldBe("Учасник Вигаданий-Вручну");
        var manualClient = manual["clientId"]!.GetValue<Guid>();
        var person = await Person();
        var byPerson = await Ok(await p.Client.Post($"{B}/{id}/participants", new { personId = person }), HttpStatusCode.Created);
        _clients.Add(byPerson["clientId"]!.GetValue<Guid>());
        // Нові люди, заведені для групи, — group_only (поза клієнтськими списками й статистикою).
        (await fx.Sql<int>($"select count(*)::int from psych.client where group_only and id in ('{manualClient}', '{byPerson["clientId"]}')")).ShouldBe(2);

        await Fails(await p.Client.Post($"{B}/{id}/participants", new { manualClient = new { fullName = "Зайвий Учасник" } }), HttpStatusCode.Conflict, "session_full");
        await Fails(await p.Client.Post($"{B}/{id}/participants", new { clientId = manualClient, allowOverCapacity = true }), HttpStatusCode.Conflict, "already_registered");
        await Fails(await p.Client.Post($"{B}/{id}/participants", new { clientId = manualClient, personId = person }), HttpStatusCode.UnprocessableEntity, "validation");
        var over = await AddManual(p.Client, id, "Учасник Вигаданий-Понад", over: true);
        (await Get(p.Client, id))["seatsTaken"]!.GetValue<int>().ShouldBe(3);
        await CountersMatch(id);

        var list = (await Ok(await p.Client.Get($"{B}/{id}/participants"))).AsArray();
        list.Count.ShouldBe(3);
        list.ShouldAllBe(x => x!["clientCode"]!.GetValue<long>() > 0);
        list.Select(x => x!["fullName"]!.GetValue<string>()).ShouldContain("Учасник Вигаданий-Понад");
        (await LogRows("list", "group_registration", over["registrationId"]!.GetValue<Guid>())).ShouldBe(1);
        (await LogRows("list", "group_registration", manualClient)).ShouldBe(1);

        var current = await Get(p.Client, id);
        await Fails(await p.Client.Put($"{B}/{id}", new { capacity = 2, version = V(current) }), HttpStatusCode.Conflict, "capacity_below_taken");

        var cancel = $"{B}/{id}/participants/{manual["registrationId"]}/cancel";
        (await p.Client.Post(cancel)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Fails(await p.Client.Post(cancel), HttpStatusCode.Conflict, "registration_not_active");
        (await Get(p.Client, id))["seatsTaken"]!.GetValue<int>().ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int from psych.outbox_message where type = 'psych.group-registration-cancelled' and payload->>'RegistrationId' = '{manual["registrationId"]}' and payload->>'By' = 'staff'")).ShouldBe(1);
        (await LogRows("cancel", "group_registration", manual["registrationId"]!.GetValue<Guid>())).ShouldBe(1);
        await CountersMatch(id);
        // Після скасування той самий клієнт може повернутися (унікальність — лише серед активних).
        await Ok(await p.Client.Post($"{B}/{id}/participants", new { clientId = manualClient, allowOverCapacity = true }), HttpStatusCode.Created);
        await CountersMatch(id);
        await Fails(await p.Client.Post($"{B}/{id}/participants/{Guid.NewGuid()}/cancel"), HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Group_only_flag_is_cleared_by_a_consultation_and_never_set_on_an_existing_consultation_client()
    {
        var p = await _psych.NewPsychologist();
        var id = Id(await Published(p.Client));
        var groupOnly = (await AddManual(p.Client, id, "Учасник Вигаданий-Група"))["clientId"]!.GetValue<Guid>();
        (await fx.Sql<bool>($"select group_only from psych.client where id = '{groupOnly}'")).ShouldBeTrue();
        var consultation = await Ok(await p.Client.Post($"{PsychHarness.Base}/consultations", new { clientId = groupOnly }), HttpStatusCode.Created);
        _consultations.Add(Id(consultation));
        (await fx.Sql<bool>($"select group_only from psych.client where id = '{groupOnly}'")).ShouldBeFalse();

        var other = await Ok(await p.Client.Post($"{PsychHarness.Base}/consultations", new { manualClient = new { fullName = "Клієнт Вигаданий-Консультацій" } }), HttpStatusCode.Created);
        _consultations.Add(Id(other));
        var existing = other["client"]!["id"]!.GetValue<Guid>();
        _clients.Add(existing);
        await Ok(await p.Client.Post($"{B}/{id}/participants", new { clientId = existing }), HttpStatusCode.Created);
        (await fx.Sql<bool>($"select group_only from psych.client where id = '{existing}'")).ShouldBeFalse();
    }

    [Fact]
    public async Task Parallel_additions_never_exceed_capacity_and_one_client_gets_one_seat()
    {
        var p = await _psych.NewPsychologist();
        var id = Id(await Published(p.Client, capacity: 5));
        var persons = new List<Guid>();
        for (var i = 0; i < 20; i++) persons.Add(await Person());
        await p.Client.EnsureAntiforgery();
        var responses = await Task.WhenAll(persons.Select(person => p.Client.Post($"{B}/{id}/participants", new { personId = person })));
        var codes = await Task.WhenAll(responses.Select(async r => (r.StatusCode, Code: r.IsSuccessStatusCode ? null : await r.Code())));
        codes.Count(c => c.StatusCode == HttpStatusCode.Created).ShouldBe(5);
        codes.Where(c => c.StatusCode != HttpStatusCode.Created).ShouldAllBe(c => c.StatusCode == HttpStatusCode.Conflict && c.Code == "session_full");
        (await Get(p.Client, id))["seatsTaken"]!.GetValue<int>().ShouldBe(5);
        await CountersMatch(id);

        // Той самий клієнт десять разів паралельно на інше заняття: одне місце, решта already_registered, лічильник +1.
        var second = Id(await Published(p.Client, capacity: 30));
        var person2 = await Person();
        var first = await Ok(await p.Client.Post($"{B}/{second}/participants", new { personId = person2 }), HttpStatusCode.Created);
        var participant = first["registrationId"]!.GetValue<Guid>();
        (await p.Client.Post($"{B}/{second}/participants/{participant}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var clientId = first["clientId"]!.GetValue<Guid>();
        var same = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => p.Client.Post($"{B}/{second}/participants", new { clientId })));
        same.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        foreach (var r in same.Where(r => r.StatusCode != HttpStatusCode.Created)) await Fails(r, HttpStatusCode.Conflict, "already_registered");
        (await Get(p.Client, second))["seatsTaken"]!.GetValue<int>().ShouldBe(1);
        await CountersMatch(second);
    }

    // ---- Права й журнал (інтеграційний 3) ----

    [Fact]
    public async Task Only_the_responsible_the_staff_host_and_the_lead_change_a_session_others_read_and_roles_outside_the_service_see_nothing()
    {
        var owner = await _psych.NewPsychologist();
        var host = await _psych.NewPsychologist();
        var colleague = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var session = await CreateOk(owner.Client, hostStaffId: host.StaffId);
        var id = Id(session);
        session["hostStaffId"]!.GetValue<Guid>().ShouldBe(host.StaffId);
        session["hostStaffName"]!.GetValue<string>().ShouldBe(host.Name);

        foreach (var role in new[] { "hr_admin", "hrbp", "it_admin", "hiring_manager", "recruiter", "security", "employee" })
        {
            var client = fx.ClientFor(await fx.CreateUser(role, role == "employee" ? ScopeKind.Own : ScopeKind.All, null));
            (await client.Get(B)).StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], role);
            (await client.Get($"{B}/{id}/participants")).StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], role);
            (await client.Post(B, new { kind = "lecture" })).StatusCode.ShouldBeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], role);
        }
        var noRow = fx.ClientFor(await fx.CreateUser("psychologist", ScopeKind.All, null));
        await Fails(await noRow.Get($"{B}/{id}"), HttpStatusCode.NotFound, "not_found");

        // Колега бачить заняття й учасників, але змінює — 404, як для неіснуючого.
        var participant = await AddManual(owner.Client, id, "Учасник Вигаданий-Права");
        var seen = await Get(colleague.Client, id);
        seen["canEdit"]!.GetValue<bool>().ShouldBeFalse();
        (await colleague.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var missing = await colleague.Client.Put($"{B}/{Guid.NewGuid()}", new { goal = "x", version = V(seen) });
        foreach (var response in new[]
                 {
                     await colleague.Client.Put($"{B}/{id}", new { goal = "x", version = V(seen) }),
                     await colleague.Client.Post($"{B}/{id}/publish", new { version = V(seen) }),
                     await colleague.Client.Post($"{B}/{id}/cancel", new { version = V(seen) }),
                     await colleague.Client.Delete($"{B}/{id}?version={V(seen)}"),
                     await colleague.Client.Post($"{B}/{id}/participants", new { manualClient = new { fullName = "Чужий Учасник" } }),
                     await colleague.Client.Post($"{B}/{id}/participants/{participant["registrationId"]}/cancel")
                 })
        {
            await Fails(response, HttpStatusCode.NotFound, "not_found");
            WithoutTrace(await response.Content.ReadAsStringAsync()).ShouldBe(WithoutTrace(await missing.Content.ReadAsStringAsync()));
        }

        // Ведучий-психолог і головний змінюють.
        var byHost = await Ok(await host.Client.Put($"{B}/{id}", new { goal = "Мета від ведучого", version = V(await Get(host.Client, id)) }));
        byHost["canEdit"]!.GetValue<bool>().ShouldBeTrue();
        await Ok(await lead.Put($"{B}/{id}", new { goal = "Мета від головного", version = V(byHost) }));

        // Журнал: відповідальний і ведучий бачать рядки свого заняття, колега — ні; entityIds обрізано до «своїх» (без id клієнтів).
        var registration = participant["registrationId"]!.GetValue<Guid>();
        (await owner.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.OK);
        async Task<JsonArray> Log(ApiClient client, Guid entity) =>
            (await Ok(await client.Get($"{PsychHarness.Base}/access-log?entityId={entity}"))).AsArray();
        (await Log(owner.Client, id)).Count.ShouldBeGreaterThanOrEqualTo(1);
        (await Log(host.Client, id)).Count.ShouldBeGreaterThanOrEqualTo(1);
        (await Log(colleague.Client, id)).Count.ShouldBe(0);
        (await Log(colleague.Client, registration)).Count.ShouldBe(0);
        var listRows = (await Log(owner.Client, registration)).Where(r => r!["action"]!.GetValue<string>() == "list").ToList();
        listRows.Count.ShouldBeGreaterThanOrEqualTo(1);
        listRows.ShouldAllBe(r => r!["entityIds"]!.AsArray().All(x => x!.GetValue<Guid>() == registration));
        var leadRows = (await Log(lead, registration)).Where(r => r!["action"]!.GetValue<string>() == "list").ToList();
        leadRows.ShouldContain(r => r!["entityIds"]!.AsArray().Any(x => x!.GetValue<Guid>() == participant["clientId"]!.GetValue<Guid>()));
    }

    // ---- Журнал fail-closed і сирі значення (інтеграційні 2, 4) ----

    [Fact]
    public async Task Participants_and_the_meeting_link_are_shown_only_after_the_log_row_and_the_link_is_bound_to_its_row()
    {
        var p = await _psych.NewPsychologist();
        var session = await CreateOk(p.Client);
        var id = Id(session);
        var other = Id(await CreateOk(p.Client));
        var person = await Person();
        var participant = await Ok(await p.Client.Post($"{B}/{id}/participants", new { personId = person }), HttpStatusCode.Created);
        _clients.Add(participant["clientId"]!.GetValue<Guid>());
        (await LogRows("view", "group_session", id)).ShouldBe(0);
        (await Get(p.Client, id))["meetingLink"]!.GetValue<string>().ShouldBe(LinkText);
        (await LogRows("view", "group_session", id)).ShouldBe(1);

        await fx.Exec("revoke insert on psych.access_log from hrm_psych");
        try
        {
            foreach (var url in new[] { $"{B}/{id}", $"{B}/{id}/participants" })
            {
                var response = await p.Client.Get(url);
                var text = await response.Content.ReadAsStringAsync();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{url}: {text}");
                (await response.Code()).ShouldBe("access_log_unavailable");
                text.ShouldNotContain(LinkText);
                text.ShouldNotContain("Груповий");
            }
        }
        finally { await fx.Exec("grant select, insert on psych.access_log to hrm_psych"); }

        // Посилання в БД — шифротекст, прив'язаний до рядка й поля: з контекстом іншого заняття не розшифровується.
        var cipher = await fx.Sql<string>($"select meeting_link_protected from psych.group_session where id = '{id}'");
        cipher.ShouldNotContain("meet.example");
        fx.Scoped(sp => sp.GetRequiredService<PsychCrypto>().Unprotect("group_session", id, "meeting_link", cipher)).ShouldBe(LinkText);
        Should.Throw<Exception>(() => fx.Scoped(sp => sp.GetRequiredService<PsychCrypto>().Unprotect("group_session", other, "meeting_link", cipher)));
        Should.Throw<Exception>(() => fx.Scoped(sp => sp.GetRequiredService<PsychCrypto>().Unprotect("group_session", id, "summary", cipher)));
        // У колонках group_* немає відкритого id особи Org.
        foreach (var table in new[] { "group_session", "group_registration" })
            (await fx.Sql<int>($"select count(*)::int from psych.{table} t where t::text ilike '%{person}%'")).ShouldBe(0, table);
        (await fx.Sql<int>($"select count(*)::int from psych.change_log where changes::text ilike '%meet.example%'")).ShouldBe(0);
    }

    // ---- Видалення чернетки ----

    [Fact]
    public async Task Only_a_draft_without_active_participants_is_deleted_and_its_cancelled_registrations_go_to_the_change_log()
    {
        var p = await _psych.NewPsychologist();
        var draft = await CreateOk(p.Client);
        var id = Id(draft);
        var participant = await AddManual(p.Client, id, "Учасник Вигаданий-Чернетки");
        var registration = participant["registrationId"]!.GetValue<Guid>();
        var current = await Get(p.Client, id);
        await Fails(await p.Client.Delete($"{B}/{id}?version={V(current)}"), HttpStatusCode.Conflict, "session_has_participants");
        (await p.Client.Post($"{B}/{id}/participants/{registration}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        current = await Get(p.Client, id);
        current["seatsTaken"]!.GetValue<int>().ShouldBe(0);
        await Fails(await p.Client.Delete($"{B}/{id}?version={V(current) + 1}"), HttpStatusCode.Conflict, "concurrency");
        (await p.Client.Delete($"{B}/{id}?version={V(current)}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fx.Sql<int>($"select count(*)::int from psych.group_session where id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from psych.change_log where entity_id = '{registration}' and action = 'delete'")).ShouldBe(1);
        (await LogRows("delete", "group_session", id)).ShouldBe(1);
        await Fails(await p.Client.Get($"{B}/{id}"), HttpStatusCode.NotFound, "not_found");

        var published = await Published(p.Client);
        await Fails(await p.Client.Delete($"{B}/{Id(published)}?version={V(published)}"), HttpStatusCode.Conflict, "session_not_draft");
    }

    // ---- Тогл і ідемпотентність (інтеграційний 13) ----

    [Fact]
    public async Task With_the_toggle_off_group_endpoints_answer_404_and_an_idempotency_key_stores_nothing()
    {
        var p = await _psych.NewPsychologist();
        var enabled = await fx.Sql<bool>("select enabled from settings.feature_toggle where key = 'psych.groups'");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups'");
        try
        {
            await Fails(await p.Client.Get(B), HttpStatusCode.NotFound, "feature_disabled");
            await Fails(await p.Client.Post(B, new { kind = "lecture" }), HttpStatusCode.NotFound, "feature_disabled");
            await Fails(await p.Client.Get($"{B}/{Guid.NewGuid()}/participants"), HttpStatusCode.NotFound, "feature_disabled");
        }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {(enabled ? "true" : "false")} where key = 'psych.groups'"); }

        if (!enabled) return;
        var key = $"group-{Guid.NewGuid():N}";
        await p.Client.EnsureAntiforgery();
        var start = At(80);
        using var request = new HttpRequestMessage(HttpMethod.Post, B)
        {
            Content = JsonContent.Create(new { kind = "lecture", title = "Лекція (тест)", startsAt = start, endsAt = start.AddHours(1), format = "online", capacity = 30 },
                options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", key);
        var created = await p.Client.Http.SendAsync(request);
        _sessions.Add(Id(await Ok(created, HttpStatusCode.Created)));
        (await fx.Sql<int>($"select count(*)::int from platform.idempotency_key where key = '{key}'")).ShouldBe(0);
    }
}
