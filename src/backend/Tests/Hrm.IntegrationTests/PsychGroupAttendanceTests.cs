using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 2 (TDD group-events): відвідування й підсумок лише ведучому, не раніше початку, перехід у held, версія повторного
/// збереження; плитки головної; розділ groups у /stats з порогом малих груп і без імен; ретенція заходів. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychGroupAttendanceTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string SummaryText = "ТЕСТ-ПІДСУМОК-313";

    private static object Card(Guid host, DateTimeOffset start, int? capacity = 20) => new
    {
        kind = "support_group", title = "Тестова група", description = "Опис", goal = (string?)null, hostStaffId = host, hostExternal = (string?)null,
        startsAt = start, endsAt = start.AddHours(1), format = "in_person", location = "Кімната 1", meetingLink = "https://meet.example.test/x",
        capacity, audienceEnterpriseIds = Array.Empty<Guid>(), selfRegistration = false, registrationClosesAt = (DateTimeOffset?)null, version = (uint?)null
    };

    private static DateTimeOffset Minute(DateTimeOffset t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero);

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(code, body);
        return JsonNode.Parse(body)!;
    }

    private async Task<Guid> Event(PsychUser host, DateTimeOffset start) =>
        (await Ok(await host.Client.Post(B, Card(host.StaffId, start)), HttpStatusCode.Created))["id"]!.GetValue<Guid>();

    private static async Task<Guid> Add(PsychUser host, Guid id, string name, Guid? enterpriseId = null) =>
        (await Ok(await host.Client.Post($"{B}/{id}/participants", new { manualClient = new { fullName = name, enterpriseId }, consentGiven = true }),
            HttpStatusCode.Created))["id"]!.GetValue<Guid>();

    [Fact]
    public async Task Attendance_is_for_the_host_only_after_start_and_moves_the_event_to_held()
    {
        var host = await _psych.NewPsychologist();
        var other = await _psych.NewPsychologist();
        var future = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(2)));
        var p0 = await Add(host, future, "Учасник Вигаданий Ранній");
        var early = await host.Client.Post($"{B}/{future}/attendance", new { items = new[] { new { participantId = p0, attended = true } } });
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await early.Code()).ShouldBe("group_not_started");

        var id = await Event(host, Minute(DateTimeOffset.UtcNow.AddHours(-2)));
        var p1 = await Add(host, id, "Учасник Вигаданий Присутній");
        var p2 = await Add(host, id, "Учасник Вигаданий Відсутній");
        var body = new { items = new[] { new { participantId = p1, attended = true }, new { participantId = p2, attended = false } }, summary = SummaryText };
        (await other.Client.Post($"{B}/{id}/attendance", body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var held = await Ok(await host.Client.Post($"{B}/{id}/attendance", body));
        held["status"]!.GetValue<string>().ShouldBe("held");
        held["heldCount"]!.GetValue<int>().ShouldBe(1);
        held["summary"]!.GetValue<string>().ShouldBe(SummaryText);
        held["taken"]!.GetValue<int>().ShouldBe(2);
        (await fx.Sql<string>($"select status from psych.group_participant where id = '{p2}'")).ShouldBe("no_show");
        (await fx.Sql<string>($"select summary_protected from psych.group_event where id = '{id}'")).ShouldNotContain("ТЕСТ-ПІДСУМОК");
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'update' and entity_type = 'group_participant' and '{p1}' = any(entity_ids)"))
            .ShouldBe(1);
        // Інший психолог бачить картку, але не нотатку.
        (await Ok(await other.Client.Get($"{B}/{id}")))["summary"].ShouldBeNull();

        // Повторне збереження — лише з актуальною версією.
        var version = held["version"]!.GetValue<uint>();
        (await (await host.Client.Post($"{B}/{id}/attendance", new { heldCount = 30 })).Code()).ShouldBe("concurrency");
        var again = await Ok(await host.Client.Post($"{B}/{id}/attendance", new { heldCount = 30, summary = "Інша нотатка", version }));
        again["heldCount"]!.GetValue<int>().ShouldBe(30);
        (await host.Client.Post($"{B}/{id}/attendance", new { heldCount = 31, summary = "Ще інша", version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Застаріла версія, змінено лише позначки (heldCount і нотатка ті самі) — теж 409, позначки не перезаписано.
        var fresh = again["version"]!.GetValue<uint>();
        var stale = await host.Client.Post($"{B}/{id}/attendance",
            new { items = new[] { new { participantId = p1, attended = false } }, heldCount = 30, summary = "Інша нотатка", version });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Code()).ShouldBe("concurrency");
        (await fx.Sql<string>($"select status from psych.group_participant where id = '{p1}'")).ShouldBe("attended");

        // Фактична кількість не менша за позначених «був»; без heldCount — кількість «був», а не попереднє значення.
        var below = await host.Client.Post($"{B}/{id}/attendance", new { items = new[] { new { participantId = p2, attended = true } }, heldCount = 1, version = fresh });
        below.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await below.Code()).ShouldBe("held_count_below_attended");
        var recount = await Ok(await host.Client.Post($"{B}/{id}/attendance", new { summary = "Інша нотатка", version = fresh }));
        recount["heldCount"]!.GetValue<int>().ShouldBe(1);

        // Головний теж зберігає підсумок.
        var lead = await _psych.Lead();
        var leadEvent = await Event(host, Minute(DateTimeOffset.UtcNow.AddHours(-1)));
        (await lead.Post($"{B}/{leadEvent}/attendance", new { heldCount = 12 })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Dashboard_shows_upcoming_events_and_events_without_summary()
    {
        var host = await _psych.NewPsychologist();
        var upcoming = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(1)));
        var pending = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(-10)));
        var held = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(-9)));
        (await host.Client.Post($"{B}/{held}/attendance", new { heldCount = 3 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var dash = await Ok(await host.Client.Get($"{PsychHarness.Base}/dashboard"));
        var groups = dash["groups"]!;
        groups["upcoming"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldContain(upcoming);
        var without = groups["withoutSummary"]!.AsArray();
        without.Select(x => x!["id"]!.GetValue<Guid>()).ShouldBe([pending]);
        without[0]!["overdue"]!.GetValue<bool>().ShouldBeTrue();
        groups["withoutSummaryCount"]!.GetValue<int>().ShouldBe(1);
        // Статус автоматично не змінюється.
        (await fx.Sql<string>($"select status from psych.group_event where id = '{pending}'")).ShouldBe("draft");
    }

    [Fact]
    public async Task Stats_groups_hide_small_cells_have_no_names_and_count_only_held_events()
    {
        var enterprise = Guid.NewGuid();
        var name = $"Вигадане підприємство заходів {enterprise.ToString("N")[..6]}";
        await fx.Exec($"insert into org.enterprise (id, name, source, ext_ref, created_at) values ('{enterprise}', '{name}', 'test:psych', '{enterprise:N}', now())");
        var host = await _psych.NewPsychologist();
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var start = Minute(DateTimeOffset.UtcNow.AddHours(-3));
        var kyiv = TimeZoneInfo.ConvertTime(start, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var query = $"{PsychHarness.Base}/stats?period=month&from={kyiv:yyyy-MM}-01";

        JsonNode? Mine(JsonNode stats) => stats["groups"]!.AsArray().SingleOrDefault(g => g!["enterpriseId"]!.GetValue<Guid>() == enterprise);

        var id = await Event(host, start);
        var items = new List<object>();
        for (var i = 0; i < 4; i++)
            items.Add(new { participantId = await Add(host, id, $"Учасник Вигаданий Статистика{i}", enterprise), attended = true });
        // Не проведений захід не рахується; підприємство без учасників — той самий прихований рядок, що й мала група.
        var none = Mine(await Ok(await hr.Get(query)))!;
        none["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        none["participants"].ShouldBeNull();

        (await host.Client.Post($"{B}/{id}/attendance", new { items })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var small = Mine(await Ok(await hr.Get(query)))!;
        small["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        small["participants"].ShouldBeNull();

        var second = await Event(host, start);
        var more = new List<object>();
        for (var i = 0; i < 2; i++)
            more.Add(new { participantId = await Add(host, second, $"Учасник Вигаданий Другий{i}", enterprise), attended = true });
        (await host.Client.Post($"{B}/{second}/attendance", new { items = more })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await hr.Get(query);
        var raw = await response.Content.ReadAsStringAsync();
        raw.ShouldNotContain("Учасник Вигаданий");
        var shown = Mine(JsonNode.Parse(raw)!)!;
        shown["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        shown["events"]!.GetValue<int>().ShouldBe(2);
        shown["participants"]!.GetValue<int>().ShouldBe(6);
        shown["byKind"]!["support_group"]!["participants"]!.GetValue<int>().ShouldBe(6);
    }

    [Fact]
    public async Task Retention_removes_participants_and_content_but_keeps_aggregates()
    {
        var host = await _psych.NewPsychologist();
        var id = await Event(host, Minute(DateTimeOffset.UtcNow.AddHours(-2)));
        var p = await Add(host, id, "Учасник Вигаданий Ретенція");
        (await host.Client.Post($"{B}/{id}/attendance", new { items = new[] { new { participantId = p, attended = true } }, heldCount = 7, summary = SummaryText }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var clientId = await fx.Sql<Guid>($"select client_id from psych.group_participant where id = '{p}'");
        await fx.Exec($"update psych.group_event set starts_at = now() - interval '4 years', ends_at = now() - interval '4 years' + interval '1 hour' where id = '{id}'");
        await fx.Exec($"update psych.client set created_at = now() - interval '4 years' where id = '{clientId}'");

        var external = await Ok(await host.Client.Post(B, new
        {
            kind = "lecture", title = "Тестова лекція", description = (string?)null, goal = (string?)null, hostStaffId = (Guid?)null, hostExternal = "Зовнішній Тестовий",
            startsAt = Minute(DateTimeOffset.UtcNow.AddHours(-2)), endsAt = Minute(DateTimeOffset.UtcNow.AddHours(-1)), format = "online", location = (string?)null,
            meetingLink = (string?)null, capacity = (int?)null, audienceEnterpriseIds = Array.Empty<Guid>(), selfRegistration = false,
            registrationClosesAt = (DateTimeOffset?)null, version = (uint?)null
        }), HttpStatusCode.Created);
        var externalId = external["id"]!.GetValue<Guid>();
        (await host.Client.Post($"{B}/{externalId}/attendance", new { heldCount = 40 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await fx.Exec($"update psych.group_event set starts_at = now() - interval '4 years', ends_at = now() - interval '4 years' + interval '1 hour' where id = '{externalId}'");

        var draft = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(3)));
        await fx.Exec($"update psych.group_event set starts_at = now() - interval '200 days', ends_at = now() - interval '200 days' + interval '1 hour' where id = '{draft}'");

        var cancelled = await Event(host, Minute(DateTimeOffset.UtcNow.AddDays(3)));
        (await host.Client.Post($"{B}/{cancelled}/cancel", new { reason = "Тестова причина" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await fx.Exec($"update psych.group_event set cancelled_at = now() - interval '200 days' where id = '{cancelled}'");

        var result = await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
        result.GroupEvents.ShouldBeGreaterThanOrEqualTo(1);
        result.GroupDrafts.ShouldBeGreaterThanOrEqualTo(1);

        (await fx.Sql<int>($"select count(*)::int from psych.group_participant where event_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from psych.client where id = '{clientId}'")).ShouldBe(0);
        (await fx.Sql<bool>($"select summary_protected is null and meeting_link_protected is null and description is null from psych.group_event where id = '{id}'"))
            .ShouldBeTrue();
        (await fx.Sql<int>($"select held_count from psych.group_event where id = '{id}'")).ShouldBe(7);
        (await fx.Sql<string>($"select kind from psych.group_event where id = '{id}'")).ShouldBe("support_group");
        (await fx.Sql<int>($"select count(*)::int from psych.group_event where id = '{cancelled}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from psych.group_event where id = '{draft}'")).ShouldBe(0);
        (await fx.Sql<bool>($"select host_external is null and held_count = 40 from psych.group_event where id = '{externalId}'")).ShouldBeTrue();

        // Ідемпотентність: повторний прогін не чіпає вже очищені заходи й не пише про них новий purge.
        var updatedAt = await fx.Sql<string>($"select updated_at::text from psych.group_event where id = '{id}'");
        await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
        (await fx.Sql<string>($"select updated_at::text from psych.group_event where id = '{id}'")).ShouldBe(updatedAt);
        (await fx.Sql<int>($"select held_count from psych.group_event where id = '{id}'")).ShouldBe(7);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'purge' and entity_type = 'group_event' and '{id}' = any(entity_ids)"))
            .ShouldBe(1);
    }
}
