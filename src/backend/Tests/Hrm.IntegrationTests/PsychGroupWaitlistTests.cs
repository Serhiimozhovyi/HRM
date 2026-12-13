using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 4: лист очікування, пропозиція звільненого місця, прострочення, вихід з черги, сповіщення без змісту,
/// нагадування учасникам і розсилка скасування заходу з рознесенням (TDD group-events, «Місткість і черга»). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychGroupWaitlistTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string My = PsychHarness.Base + "/my/groups";
    private const string Title = "ТЕСТ-НАЗВА-ЧЕРГИ-717";
    private const string Description = "ТЕСТ-ОПИС-ЧЕРГИ-818";

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(code, body);
        return JsonNode.Parse(body)!;
    }

    private static async Task Code(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        if (code is not null) body.ShouldContain(code);
    }

    private async Task<(PsychUser Host, Guid Id)> Announced(int capacity, double hours = 72)
    {
        var host = await _psych.NewPsychologist();
        var start = DateTimeOffset.UtcNow.AddHours(hours);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
        var created = await Ok(await host.Client.Post(B, Card(host, start, capacity, null)), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        await Ok(await host.Client.Post($"{B}/{id}/announce"));
        return (host, id);
    }

    private static object Card(PsychUser host, DateTimeOffset start, int capacity, uint? version) => new
    {
        kind = "support_group", title = Title, description = Description, goal = "Мета", hostStaffId = host.StaffId, hostExternal = (string?)null,
        startsAt = start, endsAt = start.AddHours(1), format = "online", location = (string?)null, meetingLink = "https://meet.example.test/черга",
        capacity, audienceEnterpriseIds = Array.Empty<Guid>(), selfRegistration = true, registrationClosesAt = (DateTimeOffset?)null, version
    };

    private static Task<HttpResponseMessage> Register(ApiClient e, Guid id) => e.Post($"{My}/{id}/register", new { consentVersion = 1 });

    private static async Task<JsonNode> Find(ApiClient e, Guid id) =>
        (await Ok(await e.Get(My))).AsArray().First(x => x!["id"]!.GetValue<Guid>() == id)!;

    private Task<int> Taken(Guid id) => fx.Sql<int>($"select taken as \"Value\" from psych.group_event where id = '{id}'");

    private Task<int> Count(Guid id, string status) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{id}' and status = '{status}'");

    private async Task<List<(Guid UserId, ApiClient Client)>> Employees(int n)
    {
        var list = new List<(Guid, ApiClient)>();
        for (var i = 0; i < n; i++)
        {
            var (user, client) = await _psych.NewEmployee();
            await client.EnsureAntiforgery();
            list.Add((user.Id, client));
        }
        return list;
    }

    private Task<string?> InboxText(Guid userId, string template) => fx.Sql<string?>($"""
        select string_agg(title || ' ' || body, ' | ') as "Value" from notify.inbox_item where user_id = '{userId}' and template_code = '{template}'
        """);

    [Fact]
    public async Task Full_event_queues_and_freed_seat_is_offered_and_accepted_without_content_in_the_notice()
    {
        var (host, id) = await Announced(1);
        var people = await Employees(3);
        var (a, w1, w2) = (people[0].Client, people[1], people[2].Client);
        (await Ok(await Register(a, id), HttpStatusCode.Created))["myStatus"]!.GetValue<string>().ShouldBe("registered");
        var queued = await Ok(await Register(w1.Client, id), HttpStatusCode.Created);
        queued["myStatus"]!.GetValue<string>().ShouldBe("waitlisted");
        queued["waitlistPosition"]!.GetValue<int>().ShouldBe(1);
        queued["description"].ShouldBeNull();
        (await Ok(await Register(w2, id), HttpStatusCode.Created))["waitlistPosition"]!.GetValue<int>().ShouldBe(2);
        await Code(await Register(w2, id), HttpStatusCode.Conflict, "already_registered");
        (await Find(w2, id))["canCancel"]!.GetValue<bool>().ShouldBeTrue();

        // Психолог бачить чергу в списку учасників.
        var list = (await Ok(await host.Client.Get($"{B}/{id}/participants"))).AsArray();
        list.Select(x => x!["status"]!.GetValue<string>()).ShouldBe(["registered", "waitlisted", "waitlisted"]);
        list[2]!["waitlistPosition"]!.GetValue<int>().ShouldBe(2);

        await Code(await w1.Client.Post($"{My}/{id}/accept-offer"), HttpStatusCode.Conflict, "no_offer");
        (await a.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var offered = await Find(w1.Client, id);
        offered["myStatus"]!.GetValue<string>().ShouldBe("offered");
        offered["canAcceptOffer"]!.GetValue<bool>().ShouldBeTrue();
        offered["offerExpiresAt"].ShouldNotBeNull();
        offered["meetingLink"].ShouldBeNull();
        (await Taken(id)).ShouldBe(1);
        (await Find(w2, id))["waitlistPosition"]!.GetValue<int>().ShouldBe(1);
        // Сповіщення про пропозицію доставляється, поки учасник ще «offered».
        await _psych.DispatchPsych();
        var text = await InboxText(w1.UserId, "care.seat-offered");

        (await Ok(await w1.Client.Post($"{My}/{id}/accept-offer")))["myStatus"]!.GetValue<string>().ShouldBe("registered");
        await Code(await w1.Client.Post($"{My}/{id}/accept-offer"), HttpStatusCode.Conflict, "no_offer");
        (await Taken(id)).ShouldBe(1);

        await _psych.DispatchPsych();
        text.ShouldNotBeNullOrEmpty();
        text.ShouldContain("Підтвердіть до");
        foreach (var t in new[] { await InboxText(w1.UserId, "care.booking-confirmed"), text })
        {
            t.ShouldNotBeNull();
            t.ShouldNotContain(Title);
            t.ShouldNotContain(Description);
            t.ShouldNotContain(host.Name);
        }
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where type = 'psych.group-offered' and payload::text like '%{id}%'")).ShouldBe(0);
        // Дія клієнта в журналі доступу — HMAC, без user_id.
        (await fx.Sql<int>($"""
            select count(*)::int as "Value" from psych.access_log where staff_kind = 'client' and '{id}' = any(entity_ids) and user_id is not null
            """)).ShouldBe(0);
    }

    [Fact]
    public async Task Expired_offer_passes_to_the_next_in_line()
    {
        var (_, id) = await Announced(1);
        var people = await Employees(3);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[2].Client, id), HttpStatusCode.Created);
        (await people[0].Client.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Count(id, "offered")).ShouldBe(1);

        await fx.Exec($"update psych.group_participant set offer_expires_at = now() - interval '1 minute' where event_id = '{id}' and status = 'offered'");
        await Code(await people[1].Client.Post($"{My}/{id}/accept-offer"), HttpStatusCode.Conflict, "offer_expired");
        (await _psych.Jobs(j => j.RunGroupOffers(CancellationToken.None))).ShouldBeGreaterThanOrEqualTo(1);
        (await Find(people[2].Client, id))["myStatus"]!.GetValue<string>().ShouldBe("offered");
        (await people[1].Client.Post($"{My}/{id}/accept-offer")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Taken(id)).ShouldBe(1);
        (await Count(id, "waitlisted")).ShouldBe(0);
    }

    [Fact]
    public async Task Parallel_cancels_accepts_and_expiry_never_exceed_capacity()
    {
        const int capacity = 2;
        var (_, id) = await Announced(capacity);
        var people = await Employees(7);
        foreach (var p in people) await Ok(await Register(p.Client, id), HttpStatusCode.Created);
        (await Count(id, "waitlisted")).ShouldBe(5);

        // Обидва зареєстровані скасовують одночасно: дві пропозиції першим двом у черзі.
        await Task.WhenAll(people.Take(2).Select(p => p.Client.Post($"{My}/{id}/cancel")));
        (await Count(id, "offered")).ShouldBe(2);
        (await Taken(id)).ShouldBe(capacity);

        // Одночасно: прийняття, прострочення однієї пропозиції джобою, відмова, вихід з черги й нова реєстрація.
        await fx.Exec($"update psych.group_participant set offer_expires_at = now() - interval '1 second' where id = (select id from psych.group_participant where event_id = '{id}' and status = 'offered' order by waitlist_seq limit 1)");
        var tasks = people.Skip(2).Select(p => p.Client.Post($"{My}/{id}/accept-offer")).ToList();
        tasks.Add(people[6].Client.Post($"{My}/{id}/cancel"));
        var job = _psych.Jobs(j => j.RunGroupOffers(CancellationToken.None));
        await Task.WhenAll(tasks);
        await job;
        await _psych.Jobs(j => j.RunGroupOffers(CancellationToken.None));

        var holding = await Count(id, "registered") + await Count(id, "offered");
        holding.ShouldBeLessThanOrEqualTo(capacity);
        (await Taken(id)).ShouldBe(holding);
        holding.ShouldBe(capacity);
    }

    [Fact]
    public async Task Without_the_toggle_a_full_event_answers_group_full_and_is_hidden()
    {
        var (_, id) = await Announced(1);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.waitlist'");
        try
        {
            await Code(await Register(people[1].Client, id), HttpStatusCode.Conflict, "group_full");
            (await Ok(await people[1].Client.Get(My))).AsArray().Any(x => x!["id"]!.GetValue<Guid>() == id).ShouldBeFalse();
            (await Count(id, "waitlisted")).ShouldBe(0);
        }
        finally { await fx.EnableAllToggles(); }
        (await Find(people[1].Client, id))["canRegister"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Employee_leaves_the_queue_even_late_and_declining_an_offer_passes_it_on()
    {
        // До початку 1 година: скасувати місце пізно, а вийти з черги — можна.
        var (_, soon) = await Announced(1, hours: 1);
        var people = await Employees(3);
        await Ok(await Register(people[0].Client, soon), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, soon), HttpStatusCode.Created);
        await Code(await people[0].Client.Post($"{My}/{soon}/cancel"), HttpStatusCode.UnprocessableEntity, "too_late_to_change");
        (await people[1].Client.Post($"{My}/{soon}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Count(soon, "waitlisted")).ShouldBe(0);
        (await Taken(soon)).ShouldBe(1);

        // Відмова від пропозиції — місце наступному.
        var (_, id) = await Announced(1);
        foreach (var p in people) await Ok(await Register(p.Client, id), HttpStatusCode.Created);
        (await people[0].Client.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await people[1].Client.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Find(people[2].Client, id))["myStatus"]!.GetValue<string>().ShouldBe("offered");
        (await Taken(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Event_cancellation_is_spread_over_time_and_reminders_carry_no_content()
    {
        var (host, id) = await Announced(1, hours: 20);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, id), HttpStatusCode.Created);

        // Нагадування «за день» — лише зареєстрованому (не черзі); зареєстрований раніше за вікно нагадування.
        await fx.Exec($"update psych.group_participant set created_at = now() - interval '3 days', updated_at = null where event_id = '{id}'");
        (await _psych.Jobs(j => j.RunGroupReminders(CancellationToken.None))).ShouldBeGreaterThanOrEqualTo(1);
        await _psych.Jobs(j => j.RunGroupReminders(CancellationToken.None));
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{id}' and reminded_day_at is not null")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where type = 'psych.group-reminder-due'")).ShouldBeGreaterThanOrEqualTo(1);
        await _psych.DispatchPsych();
        var reminder = await InboxText(people[0].UserId, "care.reminder");
        reminder.ShouldNotBeNullOrEmpty();
        reminder.ShouldNotContain(Title);
        (await InboxText(people[1].UserId, "care.reminder")).ShouldBeNull();

        var version = (await Ok(await host.Client.Get($"{B}/{id}")))["version"]!.GetValue<uint>();
        await Ok(await host.Client.Post($"{B}/{id}/cancel", new { reason = "Тестова причина", version }));
        var spread = await fx.Sql<int>($"""
            select count(*)::int as "Value" from psych.outbox_message where type = 'psych.group-cancelled'
              and next_attempt_at >= created_at and next_attempt_at <= created_at + interval '10 minutes'
              and payload::text like any (array(select '%' || id || '%' from psych.group_participant where event_id = '{id}'))
            """);
        spread.ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where payload::text like '%{Title}%'")).ShouldBe(0);
        await fx.Exec("update psych.outbox_message set next_attempt_at = now() where type = 'psych.group-cancelled' and status = 'pending'");
        await _psych.DispatchPsych();
        foreach (var (userId, _) in people)
        {
            var text = await InboxText(userId, "care.booking-cancelled");
            text.ShouldNotBeNullOrEmpty();
            text.ShouldNotContain(Title);
            text.ShouldNotContain("Тестова причина");
        }
    }

    [Fact]
    public async Task Without_the_toggle_parallel_registration_fills_exactly_the_capacity()
    {
        const int capacity = 3;
        var (_, id) = await Announced(capacity);
        var people = await Employees(8);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.waitlist'");
        try
        {
            var results = await Task.WhenAll(people.Select(p => Register(p.Client, id)));
            results.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(capacity);
            foreach (var r in results.Where(r => r.StatusCode != HttpStatusCode.Created)) await Code(r, HttpStatusCode.Conflict, "group_full");
        }
        finally { await fx.EnableAllToggles(); }
        (await Taken(id)).ShouldBe(capacity);
        (await Count(id, "registered")).ShouldBe(capacity);
        (await Count(id, "waitlisted")).ShouldBe(0);
    }

    [Fact]
    public async Task Rescheduling_clamps_offers_and_late_acceptance_is_refused()
    {
        var (host, id) = await Announced(1);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, id), HttpStatusCode.Created);
        (await people[0].Client.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Count(id, "offered")).ShouldBe(1);

        var version = (await Ok(await host.Client.Get($"{B}/{id}")))["version"]!.GetValue<uint>();
        var start = DateTimeOffset.UtcNow.AddHours(3);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
        await Ok(await host.Client.Put($"{B}/{id}", Card(host, start, 1, version)));
        (await fx.Sql<int>($"""
            select count(*)::int as "Value" from psych.group_participant p join psych.group_event e on e.id = p.event_id
            where p.event_id = '{id}' and p.status = 'offered' and p.offer_expires_at <= e.starts_at - interval '2 hours'
            """)).ShouldBe(1);
        // Захід зсунули ближче (в обхід API): строк пропозиції ще не минув, але до початку менше за cancel-min-hours.
        await fx.Exec($"update psych.group_event set starts_at = now() + interval '1 hour', ends_at = now() + interval '2 hours' where id = '{id}'");
        await Code(await people[1].Client.Post($"{My}/{id}/accept-offer"), HttpStatusCode.Conflict, "offer_expired");
    }

    [Fact]
    public async Task Queued_employee_takes_a_late_freed_seat_by_registering()
    {
        var (host, id) = await Announced(1, hours: 1);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, id), HttpStatusCode.Created);
        var seat = (await Ok(await host.Client.Get($"{B}/{id}/participants"))).AsArray()
            .First(x => x!["status"]!.GetValue<string>() == "registered")!["id"]!.GetValue<Guid>();
        (await host.Client.Delete($"{B}/{id}/participants/{seat}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // Пізно: пропозиції немає, місце вільне для самозапису — учасник черги реєструється сам.
        (await Count(id, "offered")).ShouldBe(0);
        (await Find(people[1].Client, id))["canRegister"]!.GetValue<bool>().ShouldBeTrue();
        (await Ok(await Register(people[1].Client, id), HttpStatusCode.Created))["myStatus"]!.GetValue<string>().ShouldBe("registered");
        (await Taken(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Cancelling_the_event_withdraws_offers_at_once()
    {
        var (host, id) = await Announced(1);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, id), HttpStatusCode.Created);
        await Ok(await Register(people[1].Client, id), HttpStatusCode.Created);
        (await people[0].Client.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var version = (await Ok(await host.Client.Get($"{B}/{id}")))["version"]!.GetValue<uint>();
        await Ok(await host.Client.Post($"{B}/{id}/cancel", new { reason = "Тестова причина", version }));
        (await Count(id, "offered")).ShouldBe(0);
        (await Taken(id)).ShouldBe(0);
        await Code(await people[1].Client.Post($"{My}/{id}/accept-offer"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Many_skipped_participants_do_not_block_reminders_of_later_events()
    {
        // Ранній захід (через 5 год) з учасником, зареєстрованим уже у вікні «за день», — 230 копій: усі пропускаються.
        var (_, early) = await Announced(1, hours: 5);
        var people = await Employees(2);
        await Ok(await Register(people[0].Client, early), HttpStatusCode.Created);
        var marker = $"ТЕСТ-ПРОПУСК-{Guid.NewGuid():N}"[..24];
        await fx.Exec($"update psych.group_event set title = '{marker}' where id = '{early}'");
        var eventColumns = await fx.Sql<string>("""
            select string_agg(quote_ident(column_name), ',') as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_event' and column_name not in ('id')
            """);
        var participantColumns = await fx.Sql<string>("""
            select string_agg('p.' || quote_ident(column_name), ',') as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_participant' and column_name not in ('id', 'event_id')
            """);
        await fx.Exec($"insert into psych.group_event (id, {eventColumns}) select gen_random_uuid(), {eventColumns} from psych.group_event, generate_series(1, 230) where id = '{early}'");
        await fx.Exec($"""
            insert into psych.group_participant (id, event_id, {participantColumns.Replace("p.", "")})
            select gen_random_uuid(), e.id, {participantColumns} from psych.group_participant p, psych.group_event e
            where p.event_id = '{early}' and e.title = '{marker}' and e.id <> '{early}'
            """);
        await fx.Exec($"update psych.group_participant set created_at = now(), updated_at = null where event_id in (select id from psych.group_event where title = '{marker}')");

        var (_, later) = await Announced(1, hours: 20);
        await Ok(await Register(people[1].Client, later), HttpStatusCode.Created);
        await fx.Exec($"update psych.group_participant set created_at = now() - interval '3 days', updated_at = null where event_id = '{later}'");
        try
        {
            await _psych.Jobs(j => j.RunGroupReminders(CancellationToken.None));
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{later}' and reminded_day_at is not null")).ShouldBe(1);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant p join psych.group_event e on e.id = p.event_id where e.title = '{marker}' and p.reminded_day_at is not null")).ShouldBe(0);
        }
        finally
        {
            await fx.Exec($"delete from psych.group_participant where event_id in (select id from psych.group_event where title = '{marker}')");
            await fx.Exec($"delete from psych.group_event where title = '{marker}'");
        }
    }
}
