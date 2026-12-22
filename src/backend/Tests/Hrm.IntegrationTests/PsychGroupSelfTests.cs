using Hrm.Platform.Security;
using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 3: самозапис працівника на групові заходи (TDD group-events): аудиторія за підприємством, опис і посилання лише
/// зареєстрованому, місткість під паралельним самозаписом, пізнє скасування, повторна реєстрація, згода, тогл, сповіщення без змісту.
/// Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychGroupSelfTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string My = PsychHarness.Base + "/my/groups";
    private const string Title = "ТЕСТ-НАЗВА-ЗАХОДУ-414";
    private const string Description = "ТЕСТ-ОПИС-ЗАХОДУ-515";
    private const string Link = "https://meet.example.test/ТЕСТ-ПОСИЛАННЯ-616";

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

    /// <summary>Анонсований захід із самозаписом; <paramref name="hours"/> — початок від зараз.</summary>
    private async Task<(PsychUser Host, Guid Id)> Announced(int? capacity, Guid[]? audience = null, double hours = 72, DateTimeOffset? closes = null, bool self = true, PsychUser? by = null)
    {
        var host = by ?? await _psych.NewPsychologist();
        var start = DateTimeOffset.UtcNow.AddHours(hours);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
        var created = await Ok(await host.Client.Post(B, new
        {
            kind = "support_group", title = Title, description = Description, goal = "Мета", hostStaffId = host.StaffId, hostExternal = (string?)null,
            startsAt = start, endsAt = start.AddHours(1), format = "online", location = (string?)null, meetingLink = Link, capacity,
            audienceEnterpriseIds = audience ?? [], selfRegistration = self, registrationClosesAt = closes, version = (uint?)null
        }), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        await Ok(await host.Client.Post($"{B}/{id}/announce"));
        return (host, id);
    }

    private static Task<HttpResponseMessage> Register(ApiClient e, Guid id, int consent = 1) =>
        e.Post($"{My}/{id}/register", new { consentVersion = consent });

    private static async Task<JsonNode?> Find(ApiClient e, Guid id) =>
        (await Ok(await e.Get(My))).AsArray().FirstOrDefault(x => x!["id"]!.GetValue<Guid>() == id);

    /// <summary>Працівник, пов'язаний з особою Org на підприємстві <c>org</c>.</summary>
    private async Task<(TestUser User, ApiClient Client)> EmployeeAt(OrgData org)
    {
        var dept = await org.Dept($"Підрозділ-{Guid.NewGuid():N}"[..16]);
        var pos = await org.Position("Посада Заходи");
        var unit = await org.Unit(dept, pos, 1m);
        var person = await org.Person($"Учасник{Guid.NewGuid():N}"[..14], "Тест");
        await org.Employ(person, unit, DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-100));
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    [Fact]
    public async Task Calendar_file_of_a_group_is_neutral_and_only_for_a_confirmed_seat()
    {
        var (host, id) = await Announced(1);
        var (_, e) = await _psych.NewEmployee();
        var (_, queued) = await _psych.NewEmployee();
        await Code(await e.Get($"{My}/{id}/calendar"), HttpStatusCode.NotFound);
        await Ok(await Register(e, id), HttpStatusCode.Created);
        await Ok(await Register(queued, id), HttpStatusCode.Created);

        var ics = (await (await e.Get($"{My}/{id}/calendar")).Content.ReadAsStringAsync()).Replace("\r\n ", "");
        ics.ShouldContain("SUMMARY:Зустріч\r\n");
        ics.ShouldNotContain("сихолог", Case.Insensitive);
        foreach (var hidden in new[] { Title, Description, Link, host.Name, id.ToString() }) ics.ShouldNotContain(hidden);
        // Лист очікування — ще не місце.
        await Code(await queued.Get($"{My}/{id}/calendar"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Audience_hides_foreign_events_and_details_are_shown_only_to_the_registered()
    {
        var org = await OrgData.Create(fx);
        var (_, mine) = await Announced(10, [org.EnterpriseId]);
        var (_, foreign) = await Announced(10, [Guid.NewGuid()]);
        var (_, all) = await Announced(10);
        var (_, noSelf) = await Announced(10, self: false);
        var (_, employee) = await EmployeeAt(org);
        var (_, outsider) = await _psych.NewEmployee();

        (await Find(employee, mine)).ShouldNotBeNull();
        (await Find(employee, all)).ShouldNotBeNull();
        (await Find(employee, foreign)).ShouldBeNull();
        (await Find(employee, noSelf)).ShouldBeNull();
        // Без особи Org — лише заходи для всіх.
        (await Find(outsider, mine)).ShouldBeNull();
        (await Find(outsider, all)).ShouldNotBeNull();
        await Code(await Register(employee, foreign), HttpStatusCode.NotFound);
        await Code(await Register(outsider, mine), HttpStatusCode.NotFound);
        await Code(await Register(employee, noSelf), HttpStatusCode.NotFound);
        await Code(await Register(employee, Guid.NewGuid()), HttpStatusCode.NotFound);

        var before = (await Find(employee, mine))!;
        before["description"].ShouldBeNull();
        before["meetingLink"].ShouldBeNull();
        before["canRegister"]!.GetValue<bool>().ShouldBeTrue();
        var reg = await Ok(await Register(employee, mine), HttpStatusCode.Created);
        reg["myStatus"]!.GetValue<string>().ShouldBe("registered");
        reg["description"]!.GetValue<string>().ShouldBe(Description);
        reg["meetingLink"]!.GetValue<string>().ShouldBe(Link);
        var after = (await Find(employee, mine))!;
        after["meetingLink"]!.GetValue<string>().ShouldBe(Link);
        after["freeSeats"]!.GetValue<int>().ShouldBe(9);
        await Code(await Register(employee, mine), HttpStatusCode.Conflict, "already_registered");

        // Перегляд з розшифруванням — у журналі як дія клієнта (HMAC), без user_id.
        (await fx.Sql<int>($"""
            select count(*)::int as "Value" from psych.access_log where staff_kind = 'client' and entity_type = 'group_event'
              and '{mine}' = any(entity_ids) and user_id is null and subject_hash is not null
            """)).ShouldBeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Host_sees_self_source_and_registration_closes_on_time()
    {
        var (host, id) = await Announced(5, closes: DateTimeOffset.UtcNow.AddHours(48));
        var (_, e) = await _psych.NewEmployee();
        await Ok(await Register(e, id), HttpStatusCode.Created);
        var participants = await Ok(await host.Client.Get($"{B}/{id}/participants"));
        participants.AsArray().Single()!["source"]!.GetValue<string>().ShouldBe("self");

        var (_, closed) = await Announced(5, hours: 72, closes: DateTimeOffset.UtcNow.AddMinutes(1));
        await fx.Exec($"update psych.group_event set registration_closes_at = now() - interval '1 minute' where id = '{closed}'");
        await Code(await Register(e, closed), HttpStatusCode.UnprocessableEntity, "registration_closed");
    }

    [Fact]
    public async Task Parallel_self_registration_fills_exactly_the_capacity()
    {
        const int capacity = 3;
        var (_, id) = await Announced(capacity);
        var employees = new List<ApiClient>();
        for (var i = 0; i < 8; i++) employees.Add((await _psych.NewEmployee()).Client);
        foreach (var e in employees) await e.EnsureAntiforgery();
        // PR 4: тести вмикають усі тогли, тож понад місткість — лист очікування з різними номерами черги.
        var results = await Task.WhenAll(employees.Select(e => Register(e, id)));
        foreach (var r in results) await Ok(r, HttpStatusCode.Created);
        (await fx.Sql<int>($"select taken as \"Value\" from psych.group_event where id = '{id}'")).ShouldBe(capacity);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{id}' and status = 'registered'")).ShouldBe(capacity);
        (await fx.Sql<int>($"select count(distinct waitlist_seq)::int as \"Value\" from psych.group_participant where event_id = '{id}' and status = 'waitlisted'")).ShouldBe(8 - capacity);
    }

    [Fact]
    public async Task Cancel_is_refused_late_and_reregistration_reuses_the_row()
    {
        // Без листа очікування (PR 4 — окремі тести).
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.waitlist'");
        try { await CancelLateAndReregister(); }
        finally { await fx.EnableAllToggles(); }
    }

    private async Task CancelLateAndReregister()
    {
        var (_, id) = await Announced(1);
        var (_, e) = await _psych.NewEmployee();
        var (_, other) = await _psych.NewEmployee();
        await Ok(await Register(e, id), HttpStatusCode.Created);
        await Code(await Register(other, id), HttpStatusCode.Conflict, "group_full");
        (await Find(other, id)).ShouldBeNull();

        (await e.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await e.Post($"{My}/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.Sql<int>($"select taken as \"Value\" from psych.group_event where id = '{id}'")).ShouldBe(0);
        await Ok(await Register(e, id), HttpStatusCode.Created);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{id}'")).ShouldBe(1);

        var (_, soon) = await Announced(5, hours: 1);
        await Ok(await Register(e, soon), HttpStatusCode.Created);
        (await Find(e, soon))!["canCancel"]!.GetValue<bool>().ShouldBeFalse();
        await Code(await e.Post($"{My}/{soon}/cancel"), HttpStatusCode.UnprocessableEntity, "too_late_to_change");
    }

    [Fact]
    public async Task Consent_of_the_current_version_is_required()
    {
        var (_, id) = await Announced(5);
        var (user, e) = await _psych.NewEmployee();
        await Code(await Register(e, id, consent: 0), HttpStatusCode.UnprocessableEntity, "consent_required");
        await Code(await Register(e, id, consent: 99), HttpStatusCode.UnprocessableEntity, "consent_required");
        // Відмова не створює клієнта.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_participant where event_id = '{id}'")).ShouldBe(0);
        await Ok(await Register(e, id), HttpStatusCode.Created);
        (await fx.Sql<string>($"select consent_source as \"Value\" from psych.group_participant where event_id = '{id}'")).ShouldBe("self");
        _ = user;
    }

    [Fact]
    public async Task Disabled_toggle_answers_404()
    {
        var (_, id) = await Announced(5);
        var (_, e) = await _psych.NewEmployee();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.self-registration'");
        try
        {
            (await e.Get(My)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Register(e, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally
        {
            await fx.Exec("update settings.feature_toggle set enabled = true where key = 'psych.groups.self-registration'");
        }
    }

    [Fact]
    public async Task Confirmation_has_no_event_content_and_managers_see_nothing()
    {
        var (host, id) = await Announced(5);
        var (user, e) = await _psych.NewEmployee();
        await Ok(await Register(e, id), HttpStatusCode.Created);
        (await _psych.DispatchPsych()).ShouldBeGreaterThan(0);
        var text = await fx.Sql<string>($"""
            select string_agg(title || ' ' || body, ' | ') as "Value" from notify.inbox_item where user_id = '{user.Id}' and template_code = 'care.booking-confirmed'
            """);
        text.ShouldNotBeNullOrEmpty();
        text.ShouldNotContain(Title);
        text.ShouldNotContain(Description);
        text.ShouldNotContain("група");
        text.ShouldNotContain(host.Name);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.outbox_message where type = 'psych.group-registered'")).ShouldBeGreaterThan(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where payload::text like '%{Title}%'")).ShouldBe(0);

        // Керівник і HR не мають доступу до ендпоінтів працівника-учасника й до заходів служби.
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        (await hr.Get($"{B}/{id}/participants")).StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (await hr.Get($"{B}/{id}")).StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Participation_added_by_the_psychologist_cannot_be_cancelled_by_the_employee()
    {
        var (host, first) = await Announced(5);
        var (_, e) = await _psych.NewEmployee();
        await Ok(await Register(e, first), HttpStatusCode.Created);
        var clientId = (await Ok(await host.Client.Get($"{B}/{first}/participants"))).AsArray().Single()!["client"]!["id"]!.GetValue<Guid>();
        var (_, second) = await Announced(5, by: host);
        await Ok(await host.Client.Post($"{B}/{second}/participants", new { clientId, consentGiven = true }), HttpStatusCode.Created);

        var row = (await Find(e, second))!;
        row["myStatus"]!.GetValue<string>().ShouldBe("registered");
        row["canCancel"]!.GetValue<bool>().ShouldBeFalse();
        await Code(await e.Post($"{My}/{second}/cancel"), HttpStatusCode.UnprocessableEntity, "added_by_staff");
        (await fx.Sql<int>($"select taken as \"Value\" from psych.group_event where id = '{second}'")).ShouldBe(1);
        // Власний самозапис скасовується.
        (await e.Post($"{My}/{first}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Foreign_audience_announcements_do_not_push_own_events_out_of_the_list()
    {
        var org = await OrgData.Create(fx);
        var (_, e) = await EmployeeAt(org);
        var (_, template) = await Announced(10, [Guid.NewGuid()], hours: 24);
        var (_, mine) = await Announced(10, [org.EnterpriseId], hours: 200);
        await Ok(await Register(e, mine), HttpStatusCode.Created);
        var (_, offer) = await Announced(10, [org.EnterpriseId], hours: 190);
        var columns = await fx.Sql<string>("""
            select string_agg(quote_ident(column_name), ',') as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_event' and column_name not in ('id')
            """);
        // Понад ліміт списку (200) анонсів чужої аудиторії, що починаються раніше за мої.
        await fx.Exec($"insert into psych.group_event (id, {columns}) select gen_random_uuid(), {columns} from psych.group_event, generate_series(1, 230) where id = '{template}'");
        var list = (await Ok(await e.Get(My))).AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ToList();
        list.ShouldContain(mine);
        list.ShouldContain(offer);
        list.ShouldNotContain(template);
        await fx.Exec($"delete from psych.group_event where id <> '{template}' and title = (select title from psych.group_event where id = '{template}') and audience_enterprise_ids = (select audience_enterprise_ids from psych.group_event where id = '{template}')");
    }
}
