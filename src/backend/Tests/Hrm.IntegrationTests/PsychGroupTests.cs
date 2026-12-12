using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 1: групові заходи й учасники (TDD group-events, «Перевірка»): ізоляція нових таблиць, учасників не бачить
/// сторонній психолог, місткість під паралельним додаванням, зменшення місткості нижче зайнятих, згода. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychGroupTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string LinkText = "https://meet.example.test/ТЕСТ-ПОСИЛАННЯ-919";

    private static object Card(Guid? host, int? capacity, string? external = null, uint? version = null)
    {
        var start = DateTimeOffset.UtcNow.AddDays(5);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, 9, 0, 0, TimeSpan.Zero);
        return new
        {
            kind = "training", title = "Тестовий тренінг", description = "Опис", goal = "Мета", hostStaffId = host, hostExternal = external,
            startsAt = start, endsAt = start.AddHours(2), format = "online", location = (string?)null, meetingLink = LinkText,
            capacity, audienceEnterpriseIds = Array.Empty<Guid>(), selfRegistration = false, registrationClosesAt = (DateTimeOffset?)null, version
        };
    }

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(code, body);
        return JsonNode.Parse(body)!;
    }

    private async Task<(PsychUser Host, Guid Id)> NewEvent(int? capacity)
    {
        var host = await _psych.NewPsychologist();
        var created = await Ok(await host.Client.Post(B, Card(host.StaffId, capacity)), HttpStatusCode.Created);
        return (host, created["id"]!.GetValue<Guid>());
    }

    private static object Manual(string name) => new { manualClient = new { fullName = name }, consentGiven = true };

    [Fact]
    public async Task Every_psych_table_including_groups_is_closed_to_the_application_role()
    {
        var tables = (await fx.Sql<string>("""
            select string_agg(table_name, ',') from information_schema.tables where table_schema = 'psych' and table_type = 'BASE TABLE'
            """)).Split(',');
        tables.ShouldContain("group_event");
        tables.ShouldContain("group_participant");
        foreach (var table in tables)
        {
            (await fx.Sql<bool>($"select has_table_privilege('hrm_app', 'psych.\"{table}\"', 'select,insert,update,delete')"))
                .ShouldBeFalse($"hrm_app має доступ до psych.{table}");
            var ex = await Should.ThrowAsync<Npgsql.PostgresException>(() => fx.ExecAs(fx.AppConnectionString, $"select count(*) from psych.\"{table}\""));
            ex.SqlState.ShouldBe("42501");
        }
    }

    [Fact]
    public async Task Participants_are_visible_only_to_the_host_and_the_lead_and_every_view_is_logged()
    {
        var (host, id) = await NewEvent(10);
        var other = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var added = await Ok(await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Перший")), HttpStatusCode.Created);
        var pid = added["id"]!.GetValue<Guid>();

        // Картку бачить кожен психолог, але без посилання й без права на учасників.
        var seen = await Ok(await other.Client.Get($"{B}/{id}"));
        seen["canSeeParticipants"]!.GetValue<bool>().ShouldBeFalse();
        seen["meetingLink"].ShouldBeNull();
        seen["taken"]!.GetValue<int>().ShouldBe(1);
        (await other.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Другий"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.Delete($"{B}/{id}/participants/{pid}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Client.Put($"{B}/{id}", Card(host.StaffId, 5))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await Ok(await host.Client.Get($"{B}/{id}")))["meetingLink"]!.GetValue<string>().ShouldBe(LinkText);
        (await Ok(await host.Client.Get($"{B}/{id}/participants"))).AsArray().Count.ShouldBe(1);
        (await Ok(await lead.Get($"{B}/{id}/participants"))).AsArray().Count.ShouldBe(1);

        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'list' and entity_type = 'group_participant' and '{pid}' = any(entity_ids)"))
            .ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int from psych.access_log where action = 'create' and entity_type = 'group_participant' and '{pid}' = any(entity_ids)"))
            .ShouldBe(1);
        // Посилання — шифротекст, у change_log лише назви полів.
        (await fx.Sql<string>($"select meeting_link_protected from psych.group_event where id = '{id}'")).ShouldNotContain("ТЕСТ-ПОСИЛАННЯ");
        (await fx.Sql<string>($"select coalesce(string_agg(changes::text, ' '), '') from psych.change_log where entity_id = '{id}'")).ShouldNotContain("ТЕСТ-ПОСИЛАННЯ");

        (await host.Client.Delete($"{B}/{id}/participants/{pid}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Ok(await host.Client.Get($"{B}/{id}")))["taken"]!.GetValue<int>().ShouldBe(0);
        (await Ok(await host.Client.Get($"{B}/{id}/participants"))).AsArray().Count.ShouldBe(0);
    }

    [Fact]
    public async Task External_host_participants_belong_to_the_author_of_the_card()
    {
        var author = await _psych.NewPsychologist();
        var other = await _psych.NewPsychologist();
        var created = await Ok(await author.Client.Post(B, Card(null, null, external: "Зовнішній Тренер")), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        created["canSeeParticipants"]!.GetValue<bool>().ShouldBeTrue();
        (await author.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await other.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Parallel_additions_over_capacity_give_exactly_capacity_successes()
    {
        const int capacity = 3;
        var (host, id) = await NewEvent(capacity);
        var clientsBefore = await fx.Sql<long>("select count(*) from psych.client");
        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => host.Client.Post($"{B}/{id}/participants", Manual($"Учасник Вигаданий Паралельний{i}"))));
        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(capacity);
        foreach (var r in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            r.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await r.Code()).ShouldBe("group_full");
        }
        (await fx.Sql<int>($"select taken from psych.group_event where id = '{id}'")).ShouldBe(capacity);
        (await fx.Sql<int>($"select count(*)::int from psych.group_participant where event_id = '{id}' and status = 'registered'")).ShouldBe(capacity);
        // Відмовлені запити не лишили клієнтів з ПІБ: нових клієнтів рівно стільки, скільки учасників.
        (await fx.Sql<long>("select count(*) from psych.client")).ShouldBe(clientsBefore + capacity);
    }

    [Fact]
    public async Task A_full_event_leaves_no_orphan_client()
    {
        var (host, id) = await NewEvent(1);
        (await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Перший"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var before = await fx.Sql<long>("select count(*) from psych.client");
        var response = await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Зайвий"));
        (await response.Code()).ShouldBe("group_full");
        (await fx.Sql<long>("select count(*) from psych.client")).ShouldBe(before);
    }

    [Fact]
    public async Task Remove_then_add_reuses_the_row_and_duplicates_are_rejected_for_client_and_person_ids()
    {
        var (host, id) = await NewEvent(5);
        var added = await Ok(await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Повторний")), HttpStatusCode.Created);
        var pid = added["id"]!.GetValue<Guid>();
        var clientId = added["client"]!["id"]!.GetValue<Guid>();
        (await (await host.Client.Post($"{B}/{id}/participants", new { clientId, consentGiven = true })).Code()).ShouldBe("participant_exists");
        (await host.Client.Delete($"{B}/{id}/participants/{pid}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var again = await Ok(await host.Client.Post($"{B}/{id}/participants", new { clientId, consentGiven = true }), HttpStatusCode.Created);
        again["id"]!.GetValue<Guid>().ShouldBe(pid);
        again["status"]!.GetValue<string>().ShouldBe("registered");
        (await fx.Sql<int>($"select taken from psych.group_event where id = '{id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from psych.group_participant where event_id = '{id}'")).ShouldBe(1);

        var (_, _, personId) = await _psych.NewLinkedEmployee();
        (await host.Client.Post($"{B}/{id}/participants", new { personId, consentGiven = true })).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await (await host.Client.Post($"{B}/{id}/participants", new { personId, consentGiven = true })).Code()).ShouldBe("participant_exists");
        (await fx.Sql<int>($"select taken from psych.group_event where id = '{id}'")).ShouldBe(2);
    }

    [Fact]
    public async Task Only_the_current_host_or_the_lead_changes_the_host()
    {
        var author = await _psych.NewPsychologist();
        var host = await _psych.NewPsychologist();
        var created = await Ok(await author.Client.Post(B, Card(host.StaffId, 5)), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        var response = await author.Client.Put($"{B}/{id}", Card(author.StaffId, 5));
        (await response.Code()).ShouldBe("host_change_forbidden");
        (await author.Client.Get($"{B}/{id}/participants")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Інші поля автор змінює.
        (await author.Client.Put($"{B}/{id}", Card(host.StaffId, 6))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.Client.Put($"{B}/{id}", Card(author.StaffId, 6))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task List_returns_real_versions_and_a_stale_version_gives_409()
    {
        var (host, id) = await NewEvent(5);
        var row = (await Ok(await host.Client.Get(B))).AsArray().Single(x => x!["id"]!.GetValue<Guid>() == id)!;
        var version = row["version"]!.GetValue<uint>();
        version.ShouldNotBe(0u);
        (await host.Client.Put($"{B}/{id}", Card(host.StaffId, 6, version: version))).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await host.Client.Put($"{B}/{id}", Card(host.StaffId, 7, version: version))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Capacity_cannot_go_below_taken_seats()
    {
        var (host, id) = await NewEvent(5);
        for (var i = 0; i < 3; i++)
            (await host.Client.Post($"{B}/{id}/participants", Manual($"Учасник Вигаданий Місткість{i}"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var response = await host.Client.Put($"{B}/{id}", Card(host.StaffId, 2));
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Code()).ShouldBe("capacity_below_taken");
        (await host.Client.Put($"{B}/{id}", Card(host.StaffId, 3))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Manual_addition_requires_consent_and_leaves_no_client_without_it()
    {
        var (host, id) = await NewEvent(5);
        var before = await fx.Sql<long>("select count(*) from psych.client");
        var response = await host.Client.Post($"{B}/{id}/participants", new { manualClient = new { fullName = "Учасник Вигаданий Беззгоди" }, consentGiven = false });
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Code()).ShouldBe("consent_required");
        (await fx.Sql<long>("select count(*) from psych.client")).ShouldBe(before);

        var ok = await Ok(await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Зізгодою")), HttpStatusCode.Created);
        ok["consentSource"]!.GetValue<string>().ShouldBe("psychologist");
        ok["source"]!.GetValue<string>().ShouldBe("staff");
    }

    [Fact]
    public async Task Announce_copy_and_cancel_follow_the_lifecycle()
    {
        var (host, id) = await NewEvent(5);
        (await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Цикл"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Ok(await host.Client.Post($"{B}/{id}/announce")))["status"]!.GetValue<string>().ShouldBe("announced");
        (await (await host.Client.Post($"{B}/{id}/announce")).Code()).ShouldBe("group_not_draft");

        var copy = await Ok(await host.Client.Post($"{B}/{id}/copy"), HttpStatusCode.Created);
        copy["status"]!.GetValue<string>().ShouldBe("draft");
        copy["taken"]!.GetValue<int>().ShouldBe(0);
        copy["meetingLink"].ShouldBeNull();

        (await (await host.Client.Post($"{B}/{id}/cancel", new { reason = " " })).Code()).ShouldBe("reason_required");
        var cancelled = await Ok(await host.Client.Post($"{B}/{id}/cancel", new { reason = "Тестова причина" }));
        cancelled["status"]!.GetValue<string>().ShouldBe("cancelled");
        cancelled["cancelledReason"]!.GetValue<string>().ShouldBe("Тестова причина");
        (await (await host.Client.Post($"{B}/{id}/participants", Manual("Учасник Вигаданий Пізній"))).Code()).ShouldBe("group_closed");

        var list = await Ok(await host.Client.Get($"{B}?status=cancelled"));
        list.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldContain(id);
    }

    [Fact]
    public async Task Groups_answer_404_when_the_toggle_is_off()
    {
        var host = await _psych.NewPsychologist();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups'");
        try
        {
            (await host.Client.Get(B)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally
        {
            await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.groups'");
        }
    }
}
