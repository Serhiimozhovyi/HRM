extern alias worker;
using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Psychology;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Features;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PsychRemindersJob = worker::Hrm.Worker.Jobs.PsychRemindersJob;
using PsychOutboxJob = worker::Hrm.Worker.Jobs.PsychOutboxJob;

namespace Hrm.IntegrationTests;

/// <summary>Зміни після рев'ю зрізу психології (TDD «Зміни після рев'ю», 2026-12-09). Дані вигадані й без змісту.</summary>
[Collection("hrm")]
public class PsychReviewTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base;

    [Fact]
    public async Task Care_signals_leave_no_trace_in_the_shared_audit_and_notify_keys_carry_no_booking_ids()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 30));
        await fx.Exec($"update psych.booking set created_at = now() - interval '2 days', starts_at = now() + interval '23 hours' where id = '{booking}'");
        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        await _psych.DispatchPsych();
        (await e.Post($"{B}/my/bookings/{booking}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, booking, "created")).ShouldBe(1);
        (await _psych.Inbox(user.Id, booking, "reminder-day")).ShouldBe(1);
        (await _psych.Inbox(p.User.Id, booking, "cancelled", PsychNotifier.StaffRecipient)).ShouldBe(1);

        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where changes::text like '%care.%' or changes::text like '%psych:%' or changes::text like '%/care/%' or changes::text like '%/psych/%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log c where c::text like '%{booking}%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type in ('InboxItem', 'EmailOutboxItem') and (changes::text like '%{user.Id}%' or changes::text like '%{p.User.Id}%')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item i where i::text like '%{booking}%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox m where m::text like '%{booking}%'")).ShouldBe(0);
        // Ключ на одержувача: у клієнта й психолога ключі різні й не виводяться один з одного без ключа Psychology.
        _psych.Key(booking, "created").ShouldNotBe(_psych.Key(booking, "created", PsychNotifier.StaffRecipient));
    }

    [Fact]
    public async Task No_psych_table_holds_the_employee_user_id_or_person_id_in_the_clear()
    {
        var p = await _psych.NewPsychologist();
        var (user, e, person) = await _psych.NewLinkedEmployee();
        var first = await _psych.BookOk(e, await _psych.Slot(p, 40));
        var second = await _psych.BookOk(e, await _psych.Slot(p, 41));
        (await e.Post($"{B}/my/bookings/{second}/reschedule", new { slotId = await _psych.Slot(p, 42) })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await e.Get($"{B}/my/bookings")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var card = await _psych.OpenConsultation(p, first);
        (await p.Client.Put($"{B}/consultations/{card}/notes", new { notes = PsychHarness.NotesText })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();

        var columns = new List<(string Table, string Column)>();
        await using (var connection = new NpgsqlConnection(fx.AdminConnectionString))
        {
            await connection.OpenAsync();
            await using var cmd = new NpgsqlCommand("""
                select table_name, column_name from information_schema.columns
                where table_schema = 'psych' and data_type in ('uuid', 'text', 'character varying', 'jsonb', 'ARRAY', 'inet')
                order by table_name, column_name
                """, connection);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync()) columns.Add((reader.GetString(0), reader.GetString(1)));
        }
        columns.Count.ShouldBeGreaterThan(20);
        foreach (var (table, column) in columns)
            foreach (var secret in new[] { user.Id, person })
                (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.\"{table}\" where \"{column}\"::text ilike '%{secret}%'"))
                    .ShouldBe(0, $"psych.{table}.{column} містить відкритий id працівника");

        // Дії клієнта в журналі — без UserId і IP, лише HMAC; дії психолога — з його id.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where staff_kind = 'client' and (user_id is not null or ip is not null or subject_hash is null) and '{first}' = any(entity_ids)")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where staff_kind = 'client' and '{first}' = any(entity_ids)")).ShouldBe(1);
        (await fx.Sql<string>($"select created_by::text as \"Value\" from psych.consultation where id = '{card}'")).ShouldBe(p.StaffId.ToString());
        (await fx.Sql<bool>($"select created_by is null as \"Value\" from psych.booking where id = '{first}'")).ShouldBeTrue();
    }

    [Fact]
    public async Task A_consultation_from_a_booking_is_opened_only_by_the_psychologist_of_that_booking()
    {
        var owner = await _psych.NewPsychologist();
        var other = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var (_, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(owner, 50));

        (await other.Client.Post($"{B}/consultations", new { bookingId = booking })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await lead.Post($"{B}/consultations", new { bookingId = booking })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.Sql<string>($"select status as \"Value\" from psych.booking where id = '{booking}'")).ShouldBe("booked");
        await _psych.OpenConsultation(owner, booking);
    }

    [Fact]
    public async Task Self_booking_attaches_to_the_client_the_psychologist_created_from_org()
    {
        var p = await _psych.NewPsychologist();
        var (_, e, person) = await _psych.NewLinkedEmployee();
        var created = await p.Client.Read<JsonNode>(await p.Client.Post($"{B}/consultations", new { personId = person }));
        var clientId = created["client"]!["id"]!.GetValue<Guid>();

        var booking = await _psych.BookOk(e, await _psych.Slot(p, 60));

        (await fx.Sql<Guid>($"select client_id as \"Value\" from psych.booking where id = '{booking}'")).ShouldBe(clientId);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.client where person_hash = (select person_hash from psych.client where id = '{clientId}')")).ShouldBe(1);
        (await e.Read<JsonNode>(await e.Get($"{B}/my/bookings"))).AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Lead_notes_are_read_with_a_post_body_and_never_with_a_reason_in_the_url()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        var card = await _psych.OpenConsultation(p, await _psych.BookOk(e, await _psych.Slot(p, 70)));
        var lead = await _psych.Lead();

        (await lead.Get($"{B}/consultations/{card}/notes?reason=Скарга%20на%20якість%20роботи")).StatusCode
            .ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        (await (await lead.Post($"{B}/consultations/{card}/notes/read", new { })).Code()).ShouldBe("reason_required");
        (await lead.Post($"{B}/consultations/{card}/notes/read", new { reason = "Скарга на якість роботи" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Post($"{B}/consultations/{card}/notes/read", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Settings_cannot_weaken_the_hard_floors_of_retention_and_aggregates()
    {
        var p = await _psych.NewPsychologist();
        var twoYears = await _psych.ManualConsultation(p, "Вигаданий Дворічний", null, finalize: true);
        await fx.Exec($"update psych.consultation set held_on = current_date - interval '2 years' where id = '{twoYears}'");
        await fx.Exec("""
            update settings.setting set value = '1' where key in ('psych.retention.years', 'psych.cancelled-booking-retention-days');
            update settings.setting set value = '2' where key = 'psych.stats.min-group';
            """);
        try
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<PsychSettings>();
            (await settings.Years(CancellationToken.None)).ShouldBe(3);
            (await settings.MinGroup(CancellationToken.None)).ShouldBe(5);
            (await settings.CancelledDays(CancellationToken.None)).ShouldBe(90);

            await _psych.Jobs(j => j.RunRetention(CancellationToken.None));
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.consultation where id = '{twoYears}'")).ShouldBe(1);
            // Функція власника теж не скорочує строк журналів нижче 3 років, хоч би що передала роль hrm_psych.
            (await Should.ThrowAsync<PostgresException>(() => fx.ExecAs(fx.PsychConnectionString, "select psych.purge_logs(2)"))).MessageText.ShouldContain("3");
        }
        finally
        {
            await fx.Exec("""
                update settings.setting set value = '3' where key = 'psych.retention.years';
                update settings.setting set value = '90' where key = 'psych.cancelled-booking-retention-days';
                update settings.setting set value = '5' where key = 'psych.stats.min-group';
                """);
        }
    }

    [Fact]
    public async Task Stale_bookings_become_no_show_processed_messages_are_purged_and_held_on_is_bounded()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        var stale = await _psych.BookOk(e, await _psych.Slot(p, 80));
        var recent = await _psych.BookOk(e, await _psych.Slot(p, 81));
        await fx.Exec($"update psych.booking set starts_at = now() - interval '10 days' where id = '{stale}'");
        await fx.Exec($"update psych.booking set starts_at = now() - interval '2 days' where id = '{recent}'");
        await _psych.DispatchPsych();
        var oldMessage = Guid.NewGuid();
        await fx.Exec($"insert into psych.outbox_message (id, type, payload, status, attempts, created_at, next_attempt_at, processed_at) values ('{oldMessage}', 'psych.booking-created', '{{}}', 'processed', 1, now() - interval '40 days', now() - interval '40 days', now() - interval '40 days')");
        await fx.Exec($"insert into psych.inbox_message (message_id, handler, processed_at) values ('{oldMessage}', 'test', now() - interval '40 days')");

        var result = await _psych.Jobs(j => j.RunRetention(CancellationToken.None));

        result.NoShows.ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<string>($"select status as \"Value\" from psych.booking where id = '{stale}'")).ShouldBe("no_show");
        (await fx.Sql<string>($"select status as \"Value\" from psych.booking where id = '{recent}'")).ShouldBe("booked");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where id = '{oldMessage}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.inbox_message where message_id = '{oldMessage}'")).ShouldBe(0);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.outbox_message where status = 'processed' and processed_at > now() - interval '1 day'")).ShouldBeGreaterThan(0);

        // Дата консультації: не в майбутньому й не далі ±1 дня від запису (від неї рахується ретенція).
        var card = await _psych.ManualConsultation(p, "Вигаданий Датований", null, finalize: false);
        var version = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{card}")))["consultation"]!["version"]!.GetValue<uint>();
        var future = await p.Client.Put($"{B}/consultations/{card}", new { startsAt = DateTimeOffset.UtcNow.AddYears(5), version });
        future.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await future.Code()).ShouldBe("held_on_in_future");
        (await (await p.Client.Post($"{B}/consultations", new { manualClient = new { fullName = "Вигаданий Майбутній" }, startsAt = DateTimeOffset.UtcNow.AddDays(10) })).Code())
            .ShouldBe("held_on_in_future");

        var booked = await _psych.OpenConsultation(p, recent);
        var bookedVersion = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{booked}")))["consultation"]!["version"]!.GetValue<uint>();
        (await (await p.Client.Put($"{B}/consultations/{booked}", new { startsAt = DateTimeOffset.UtcNow.AddDays(-30), version = bookedVersion })).Code())
            .ShouldBe("held_on_far_from_booking");
        (await p.Client.Put($"{B}/consultations/{booked}", new { startsAt = DateTimeOffset.UtcNow.AddDays(-2).AddHours(1), version = bookedVersion })).StatusCode
            .ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Missing_psych_connection_or_bad_key_answer_503_on_every_endpoint_and_jobs_skip_quietly()
    {
        await _psych.LeadUser();
        var (employee, _) = await _psych.NewEmployee();
        foreach (var (key, value) in new[] { ("ConnectionStrings:HrmPsych", ""), ("Psychology:Encryption:FieldKey", "not-a-key") })
        {
            await using var broken = fx.Factory.WithWebHostBuilder(b => b.UseSetting(key, value));
            HttpClient Client(string sub, string name)
            {
                var http = broken.CreateClient();
                http.DefaultRequestHeaders.Add("X-Test-Sub", sub);
                http.DefaultRequestHeaders.Add("X-Test-Name", name);
                http.DefaultRequestHeaders.Add("X-Test-Email", $"{name}@example.test");
                return http;
            }
            var lead = Client(HrmFixture.BootstrapLeadSub, "lead");
            var self = Client(employee.Subject, employee.Name);
            foreach (var (http, path) in new[]
                     {
                         (lead, $"{B}/consultations"), (lead, $"{B}/schedule?from=2027-01-01T00:00:00Z&to=2027-01-02T00:00:00Z"),
                         (lead, $"{B}/staff"), (lead, $"{B}/dashboard"), (self, $"{B}/my/bookings"), (self, $"{B}/my/staff")
                     })
            {
                var response = await http.GetAsync(path);
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, $"{key}: {path}");
                (await response.Code()).ShouldBe(PsychAvailability.Unavailable);
            }

            await using var scope = broken.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            sp.GetRequiredService<PsychAvailability>().Invalidate();
            var toggles = sp.GetRequiredService<IFeatureToggles>();
            await new PsychRemindersJob(toggles, sp.GetRequiredService<PsychAvailability>(), sp, NullLogger<PsychRemindersJob>.Instance).Run(CancellationToken.None);
            await new PsychOutboxJob(toggles, sp.GetRequiredService<PsychAvailability>(), sp, NullLogger<PsychOutboxJob>.Instance).Run(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Notifications_skip_bookings_cancelled_before_delivery_except_cancel_notices()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 90));
        (await e.Post($"{B}/my/bookings/{booking}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();

        (await _psych.Inbox(user.Id, booking, "created")).ShouldBe(0);
        (await _psych.Inbox(p.User.Id, booking, "created", PsychNotifier.StaffRecipient)).ShouldBe(0);
        (await _psych.Inbox(p.User.Id, booking, "cancelled", PsychNotifier.StaffRecipient)).ShouldBe(1);
    }

    [Fact]
    public async Task Two_leads_deactivating_each_other_at_once_leave_one_lead()
    {
        var first = await _psych.LeadUser();
        var lead = await _psych.Lead();
        // Лише двоє активних головних: перший (bootstrap) і другий; інших (з попередніх тестів) деактивуємо.
        var others = await fx.Sql<string>($"select coalesce(string_agg(id::text, ','), '') as \"Value\" from psych.staff where active and kind = 'lead' and user_id <> '{first.Id}'");
        foreach (var id in others.Split(',', StringSplitOptions.RemoveEmptyEntries))
            (await lead.Delete($"{B}/staff/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.staff where active and kind = 'lead'")).ShouldBe(1);
        var secondUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Другий-Головний-Гонка");
        var added = await lead.Read<JsonNode>(await lead.Post($"{B}/staff", new { userId = secondUser.Id, kind = "lead", displayName = "Другий-Головний-Гонка" }));
        var secondStaff = added["id"]!.GetValue<Guid>();
        var firstStaff = await fx.Sql<Guid>($"select id as \"Value\" from psych.staff where user_id = '{first.Id}'");
        var second = fx.ClientFor(secondUser);

        var results = await Task.WhenAll(lead.Delete($"{B}/staff/{secondStaff}"), second.Delete($"{B}/staff/{firstStaff}"));

        // Другий запит або впирається в замок і бачить «останній головний» (409), або вже не проходить ворота (404/403).
        results.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.staff where active and kind = 'lead'")).ShouldBe(1);

        // Повертаємо головного з bootstrap (інші тести користуються ним).
        if (await fx.Sql<bool>($"select not active as \"Value\" from psych.staff where id = '{firstStaff}'"))
        {
            (await second.Post($"{B}/staff", new { userId = first.Id, kind = "lead", displayName = "Головний психолог" })).StatusCode.ShouldBe(HttpStatusCode.Created);
            (await second.Delete($"{B}/staff/{secondStaff}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Bootstrap_acts_only_when_the_service_has_no_active_lead_and_logs_a_subject_hash()
    {
        var lead = await _psych.LeadUser();
        // Активний головний є: конфігурація не додає й не відновлює нікого.
        (await fx.Factory.Services.GetRequiredService<PsychBootstrap>().Run(CancellationToken.None)).ShouldBe(0);

        var extra = Path.Combine(Path.GetDirectoryName(fx.BootstrapJsonPath)!, "appsettings.psych-extra.json");
        const string extraSub = "00000000-0000-4000-8000-00000000b0ff";
        await File.WriteAllTextAsync(extra, $$$"""{"Psychology":{"BootstrapLeads":["{{{HrmFixture.BootstrapLeadSub}}}", "{{{extraSub}}}"]}}""");
        await using (var withExtra = fx.Factory.WithWebHostBuilder(b =>
                     {
                         b.ConfigureAppConfiguration((_, c) => c.AddJsonFile(extra));
                         // Як секрет Key Vault чи змінна середовища: ігнорується.
                         b.UseSetting("Psychology:BootstrapLeads:5", "00000000-0000-4000-8000-00000000beef");
                     }))
        {
            (await withExtra.Services.GetRequiredService<PsychBootstrap>().Run(CancellationToken.None)).ShouldBe(0);
        }
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from access.\"user\" where keycloak_id in ('{extraSub}', '00000000-0000-4000-8000-00000000beef')")).ShouldBe(0);

        // Службу «загублено» (усіх головних деактивовано поза застосунком): bootstrap відновлює головного з JSON.
        var leads = await fx.Sql<string>("select coalesce(string_agg(id::text, ','), '') as \"Value\" from psych.staff where active and kind = 'lead'");
        await fx.Exec("update psych.staff set active = false where kind = 'lead'");
        var before = await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where reason = 'bootstrap'");
        try
        {
            (await fx.Factory.Services.GetRequiredService<PsychBootstrap>().Run(CancellationToken.None)).ShouldBe(1);
            (await fx.Sql<bool>($"select active as \"Value\" from psych.staff where user_id = '{lead.Id}' and kind = 'lead'")).ShouldBeTrue();
            (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where reason = 'bootstrap'")).ShouldBe(before + 1);
            (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where reason = 'bootstrap' and (user_id is not null or subject_hash is null)")).ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where reason = 'bootstrap' and (subject_hash ilike '%{HrmFixture.BootstrapLeadSub}%' or user_id = '00000000-0000-0000-0000-000000000000')")).ShouldBe(0);
        }
        finally
        {
            if (leads.Length > 0) await fx.Exec($"update psych.staff set active = true where id in ({string.Join(",", leads.Split(',').Select(id => $"'{id}'"))})");
        }
    }

    [Fact]
    public async Task Psych_grants_revoke_any_foreign_acl_and_the_matrix_rejects_memberships_and_powerful_roles()
    {
        await fx.Exec("""
            do $$ begin
              if not exists (select 1 from pg_roles where rolname = 'zz_extra') then create role zz_extra nologin; end if;
            end $$;
            grant usage on schema psych to zz_extra;
            grant select on psych.client to zz_extra;
            grant select (id) on psych.booking to zz_extra;
            """);
        try
        {
            await using (var connection = new NpgsqlConnection(fx.AdminConnectionString))
            {
                await connection.OpenAsync();
                (await RoleMatrix.ForeignAclHolders(connection, PsychologyModule.Isolation, CancellationToken.None)).ShouldContain(p => p.Contains("zz_extra"));
            }
            await MigrationRunner.Run(fx.BuildMigrator());
            (await fx.Sql<bool>("select has_schema_privilege('zz_extra', 'psych', 'usage') or has_table_privilege('zz_extra', 'psych.client', 'select') or has_any_column_privilege('zz_extra', 'psych.booking', 'select')")).ShouldBeFalse();
        }
        finally { await fx.Exec("drop role if exists zz_extra"); }

        foreach (var (grant, revoke) in new[]
                 {
                     ("grant hrm_psych to hrm_public", "revoke hrm_psych from hrm_public"),
                     ("alter role hrm_app createrole", "alter role hrm_app nocreaterole"),
                     ("grant pg_read_all_data to hrm_app", "revoke pg_read_all_data from hrm_app"),
                     ("grant pg_write_all_data to hrm_psych", "revoke pg_write_all_data from hrm_psych"),
                     ("grant current_user to hrm_app", "revoke current_user from hrm_app")
                 })
        {
            var owner = await fx.Sql<string>("select current_user::text as \"Value\"");
            await fx.Exec(grant.Replace("current_user", $"\"{owner}\""));
            try
            {
                await using var connection = new NpgsqlConnection(fx.AdminConnectionString);
                await connection.OpenAsync();
                (await RoleMatrix.VerifyAll(connection, [PsychologyModule.Isolation], CancellationToken.None)).ShouldNotBeEmpty(grant);
            }
            finally { await fx.Exec(revoke.Replace("current_user", $"\"{owner}\"")); }
        }
    }

    [Fact]
    public async Task App_grants_follow_the_registered_schemas_and_skip_unregistered_or_foreign_owned_ones()
    {
        try
        {
            await fx.Exec("""
                create schema zz_registered; create table zz_registered.thing (id int primary key); create sequence zz_registered.seq;
                create schema zz_rogue; create table zz_rogue.thing (id int primary key);
                do $$ begin if not exists (select 1 from pg_roles where rolname = 'zz_other_owner') then create role zz_other_owner nologin; end if; end $$;
                create schema zz_foreign authorization zz_other_owner; create table zz_foreign.thing (id int primary key); alter table zz_foreign.thing owner to zz_other_owner;
                """);
            // Модуль, зареєстрований у каталозі, отримує гранти зі списку схем (без правок скрипта); незареєстрована схема — ні.
            var grants = AppRoleGrants.Create(Hrm.Platform.Web.ModuleCatalog.All.Select(m => m.Schema).Concat(MigrationRunner.ExtraSchemas).Append("zz_registered").Append("zz_foreign"),
                [PsychologyModule.Isolation]);
            await fx.Exec(grants.Sql);
            await MigrationRunner.Run(fx.BuildMigrator());

            await fx.ExecAs(fx.AppConnectionString, "insert into zz_registered.thing (id) values (1); select nextval('zz_registered.seq'); delete from zz_registered.thing");
            (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'zz_rogue', 'usage')")).ShouldBeFalse();
            (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'zz_foreign', 'usage')")).ShouldBeFalse();
            (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'psych', 'usage')")).ShouldBeFalse();
            (await fx.Sql<bool>("select has_schema_privilege('hrm_app', 'onboard', 'usage') and has_schema_privilege('hrm_app', 'hangfire', 'usage') and has_schema_privilege('hrm_app', 'platform', 'usage')")).ShouldBeTrue();
        }
        finally
        {
            await fx.Exec("drop schema if exists zz_registered cascade; drop schema if exists zz_rogue cascade; drop schema if exists zz_foreign cascade; drop role if exists zz_other_owner;");
        }
    }

    [Theory]
    [InlineData("hrm--Psychology--Encryption--FieldKey", false)]
    [InlineData("hrm--Psychology--BootstrapLeads--0", false)]
    [InlineData("hrm--ConnectionStrings--HrmPsych", false)]
    [InlineData("hrm--ConnectionStrings--HrmMigrator", true)]
    [InlineData("hrm--Encryption--FieldKey", true)]
    public void The_migrator_does_not_load_psychology_secrets(string secret, bool loaded)
    {
        var properties = Azure.Security.KeyVault.Secrets.SecretModelFactory.SecretProperties(name: secret);
        new HrmKeyVaultSecretManager(HrmKeyVaultSecretManager.StaffPrefixes, HrmKeyVaultSecretManager.MigratorExcluded).Load(properties).ShouldBe(loaded);
        // Web і Worker отримують усі hrm--.
        new HrmKeyVaultSecretManager().Load(properties).ShouldBeTrue();
    }

    [Fact]
    public async Task Lead_finds_users_to_add_by_name_with_id_and_name_only()
    {
        var lead = await _psych.Lead();
        var target = await fx.CreateUser("employee", ScopeKind.Own, null, "Кандидат-Пошуку-Вигаданий");
        (await (await lead.Get($"{B}/staff/candidates?q=К")).Code()).ShouldBe("query_too_short");
        var hits = (await lead.Read<JsonNode>(await lead.Get($"{B}/staff/candidates?q=Кандидат-Пошуку"))).AsArray();
        var hit = hits.Single(h => h!["userId"]!.GetValue<Guid>() == target.Id)!.AsObject();
        hit.Select(p => p.Key).Order().ShouldBe(["name", "userId"]);
        var psychologist = await _psych.NewPsychologist();
        (await psychologist.Client.Get($"{B}/staff/candidates?q=Кандидат")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Dashboard_lists_todays_slots_without_names()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        // Початок поточного дня за Києвом + 1 хвилина: слот завжди «сьогодні».
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv);
        var start = new DateTimeOffset(local.Year, local.Month, local.Day, 0, 1, 0, local.Offset).ToUniversalTime();
        var slot = Guid.CreateVersion7();
        await fx.Exec($"insert into psych.slot (id, staff_id, starts_at, ends_at, formats, status, created_at) values ('{slot}', '{p.StaffId}', '{start:O}', '{start.AddMinutes(50):O}', array['online'], 'open', now())");
        var dashboard = await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/dashboard"));
        var today = dashboard["today"]!.AsArray();
        today.Any(t => t!["slotId"]!.GetValue<Guid>() == slot && t["state"]!.GetValue<string>() == "free").ShouldBeTrue();
        dashboard.ToJsonString().ShouldNotContain(user.Name);
        _ = e;
    }
}
