using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class PsychCardTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base;

    private async Task<(PsychUser Psych, TestUser Employee, Guid Booking, Guid Consultation)> CardWithNotes()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, await _psych.Slot(p, 200));
        var card = await _psych.OpenConsultation(p, booking);
        (await p.Client.Put($"{B}/consultations/{card}/notes", new { notes = PsychHarness.NotesText })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        return (p, user, booking, card);
    }

    [Fact]
    public async Task Sensitive_fields_are_ciphertext_in_the_database_and_change_log_has_field_names_only()
    {
        var (p, employee, booking, card) = await CardWithNotes();
        var clientId = await fx.Sql<Guid>($"select client_id as \"Value\" from psych.booking where id = '{booking}'");

        foreach (var (table, column, id, plain) in new[]
                 {
                     ("consultation", "notes_protected", card, PsychHarness.NotesText),
                     ("booking", "request_protected", booking, PsychHarness.RequestText),
                     ("client", "name_protected", clientId, employee.Name),
                     ("client", "identity_protected", clientId, employee.Id.ToString()),
                     ("client", "org_snapshot_protected", clientId, "manual")
                 })
        {
            var raw = await fx.Sql<string>($"select {column} as \"Value\" from psych.{table} where id = '{id}'");
            raw.ShouldNotBeNullOrEmpty();
            raw.ShouldNotContain(plain);
            raw.ShouldStartWith("v");
        }
        // Зв'язок з людиною лише через HMAC, не через user id.
        (await fx.Sql<string>($"select user_hash as \"Value\" from psych.client where id = '{clientId}'")).ShouldNotContain(employee.Id.ToString());

        var log = await fx.Sql<string>($"select string_agg(changes::text, ' ') as \"Value\" from psych.change_log where entity_id in ('{card}', '{booking}', '{clientId}')");
        log.ShouldContain("changed");
        log.ShouldNotContain(PsychHarness.NotesText);
        log.ShouldNotContain(PsychHarness.RequestText);
        log.ShouldNotContain(employee.Name);
        log.ShouldNotContain("v1:");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_id in ('{card}', '{booking}', '{clientId}')")).ShouldBe(0);
        _ = p;
    }

    [Fact]
    public async Task Notes_are_for_the_author_and_for_the_lead_only_with_a_logged_reason()
    {
        var (p, _, _, card) = await CardWithNotes();
        var colleague = await _psych.NewPsychologist();
        var lead = await _psych.Lead();

        // Автор бачить без причини; колега — 404 (картка й нотатки чужі); метадані колеги видно.
        (await p.Client.Read<JsonNode>(await p.Client.Post($"{B}/consultations/{card}/notes/read", new { })))["notes"]!.GetValue<string>().ShouldBe(PsychHarness.NotesText);
        (await colleague.Client.Post($"{B}/consultations/{card}/notes/read", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await colleague.Client.Put($"{B}/consultations/{card}/notes", new { notes = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await colleague.Client.Get($"{B}/consultations/{card}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var none = await lead.Post($"{B}/consultations/{card}/notes/read", new { });
        none.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await none.Code()).ShouldBe("reason_required");
        (await lead.Post($"{B}/consultations/{card}/notes/read", new { reason = "коротко" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        const string reason = "Скарга на якість, перевірка керівником";
        var seen = await lead.Read<JsonNode>(await lead.Post($"{B}/consultations/{card}/notes/read", new { reason }));
        seen["notes"]!.GetValue<string>().ShouldBe(PsychHarness.NotesText);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where action = 'view_notes' and reason = '{reason}' and '{card}' = any(entity_ids) and staff_kind = 'lead'")).ShouldBe(1);

        // Лише автор пише нотатки, навіть головний.
        (await lead.Put($"{B}/consultations/{card}/notes", new { notes = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Every_view_list_search_and_create_is_in_the_access_log_and_final_cards_are_frozen()
    {
        var p = await _psych.NewPsychologist();
        var card = await _psych.ManualConsultation(p, "Тест Вигаданий", null, finalize: false);
        var since = DateTimeOffset.UtcNow.AddSeconds(-1);

        (await p.Client.Get($"{B}/consultations/{card}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Get($"{B}/consultations?status=draft")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Get($"{B}/org/employees?q=Іван")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Get($"{B}/org/employees?q=Ів")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        async Task<int> Rows(string action) => await fx.Sql<int>(
            $"select count(*)::int as \"Value\" from psych.access_log where user_id = '{p.User.Id}' and action = '{action}' and occurred_at >= '{since:O}'");
        (await Rows("view")).ShouldBe(1);
        (await Rows("list")).ShouldBe(1);
        (await Rows("search_org")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where action = 'create' and '{card}' = any(entity_ids)")).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where reason like '%Іван%'")).ShouldBe(0);

        var version = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{card}")))["consultation"]!["version"]!.GetValue<uint>();
        var updated = await p.Client.Read<JsonNode>(await p.Client.Put($"{B}/consultations/{card}",
            new { topicCode = "stress", category = "veteran", veteranStage = "adaptation", durationMin = 50, version }));
        updated["topicCode"]!.GetValue<string>().ShouldBe("stress");
        // Застаріла версія — 409 (оптимістична перевірка).
        (await p.Client.Put($"{B}/consultations/{card}", new { durationMin = 40, version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await p.Client.Post($"{B}/consultations/{card}/finalize")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var frozen = await p.Client.Put($"{B}/consultations/{card}/notes", new { notes = "ще" });
        frozen.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await frozen.Code()).ShouldBe("consultation_final");

        // Журнал: психолог бачить записи про свої картки, чужий — нічого.
        var mine = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/access-log?entityId={card}"))).AsArray();
        mine.Count.ShouldBeGreaterThan(0);
        var other = await _psych.NewPsychologist();
        (await other.Client.Read<JsonNode>(await other.Client.Get($"{B}/access-log?entityId={card}"))).AsArray().ShouldBeEmpty();
        (await (await _psych.Lead()).Read<JsonNode>(await (await _psych.Lead()).Get($"{B}/access-log?entityId={card}"))).AsArray().Count.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Visit_type_becomes_repeat_after_a_final_consultation_and_client_history_is_logged()
    {
        var p = await _psych.NewPsychologist();
        var (_, e) = await _psych.NewEmployee();
        var first = await _psych.BookOk(e, await _psych.Slot(p, 210));
        var firstCard = await _psych.OpenConsultation(p, first);
        (await p.Client.Post($"{B}/consultations/{firstCard}/finalize")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await _psych.BookOk(e, await _psych.Slot(p, 211));
        var secondCard = await _psych.OpenConsultation(p, second);

        var card = await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{secondCard}"));
        card["consultation"]!["visitType"]!.GetValue<string>().ShouldBe("repeat");
        // Дубль картки за тим самим записом — 409.
        (await p.Client.Post($"{B}/consultations", new { bookingId = second })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var clientId = card["consultation"]!["client"]!["id"]!.GetValue<Guid>();
        (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/clients/{clientId}/history")))["consultations"]!.AsArray().Count.ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where entity_type = 'client' and '{clientId}' = any(entity_ids)")).ShouldBe(1);
    }

    [Fact]
    public async Task Permissions_and_the_two_gates_per_role()
    {
        var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        var recruiter = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.All, null));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var p = await _psych.NewPsychologist();
        var lead = await _psych.Lead();

        (await employee.Get($"{B}/my/consent")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await employee.Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await employee.Get($"{B}/stats")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await employee.Get($"{B}/staff")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await recruiter.Get($"{B}/my/consent")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hr.Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hr.Get($"{B}/consultations")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hr.Get($"{B}/stats")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Anonymous().Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        (await p.Client.Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await p.Client.Get($"{B}/staff")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await p.Client.Get($"{B}/stats")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await p.Client.Get($"{B}/staff/team")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await lead.Get($"{B}/staff")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await lead.Get($"{B}/stats")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Другий замок: роль без активного рядка psych.staff — 404, не 403.
        var noRow = fx.ClientFor(await fx.CreateUser("psychologist", ScopeKind.All, null));
        var gate = await noRow.Get($"{B}/consultations");
        gate.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await noRow.Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Деактивація знімає роль: далі 403 (дозвіл зник), рядок лишається в історії.
        (await lead.Delete($"{B}/staff/{p.StaffId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await p.Client.Get($"{B}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await fx.Sql<bool>($"select not active as \"Value\" from psych.staff where id = '{p.StaffId}'")).ShouldBeTrue();
    }

    [Fact]
    public async Task Psych_roles_cannot_be_assigned_through_access_and_isolated_permissions_cannot_be_added_to_roles()
    {
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var target = await fx.CreateUser("employee", ScopeKind.Own, null);

        var assign = await itAdmin.Post("/api/v1/access/assignments", new { userId = target.Id, roleCode = "psychologist", scope = "all" });
        assign.IsSuccessStatusCode.ShouldBeFalse();
        (await assign.Code()).ShouldBeOneOf("role_managed_by_module", "role_exceeds_permissions");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from access.role_assignment where user_id = '{target.Id}' and role_id = md5('access.role:psychologist')::uuid")).ShouldBe(0);

        await fx.Exec("""
            insert into access.role_permission (role_id, permission_code) values (md5('access.role:it_admin')::uuid, 'access.role.write') on conflict do nothing;
            insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:test_iso')::uuid, 'test_iso', 'Тест ізоляції', false, now()) on conflict (code) do nothing;
            """);
        try
        {
            var add = await itAdmin.Post("/api/v1/access/roles/test_iso/permissions", new { permission = "psych.workspace" });
            add.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await add.Code()).ShouldBe("permission_isolated");
            (await itAdmin.Post("/api/v1/access/roles/psychologist/permissions", new { permission = "org.department.read" })).StatusCode
                .ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        finally
        {
            await fx.Exec("delete from access.role_permission where role_id = md5('access.role:it_admin')::uuid and permission_code = 'access.role.write'");
        }
    }

    [Fact]
    public async Task Aggregates_hide_groups_below_five_clients_and_show_numbers_without_names()
    {
        var enterprise = Guid.NewGuid();
        await fx.Exec($"insert into org.enterprise (id, name, source, ext_ref, created_at) values ('{enterprise}', 'Тест-підприємство {enterprise:N}', 'test:psych', '{enterprise:N}', now())");
        var p = await _psych.NewPsychologist();
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        for (var i = 0; i < 4; i++) await _psych.ManualConsultation(p, $"Вигаданий Клієнт {i}", enterprise, finalize: true);

        async Task<JsonNode> Mine() => (await hr.Read<JsonNode>(await hr.Get($"{B}/stats?period=year")))["enterprises"]!.AsArray()
            .Single(e => e!["enterpriseId"]!.GetValue<Guid>() == enterprise)!;

        var four = await Mine();
        four["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        four["display"]!.GetValue<string>().ShouldContain("<");
        four["consultations"].ShouldBeNull();

        await _psych.ManualConsultation(p, "Вигаданий Клієнт 5", enterprise, finalize: true);
        var five = await Mine();
        five["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        five["uniqueClients"]!.GetValue<int>().ShouldBe(5);
        five["consultations"]!.GetValue<int>().ShouldBe(5);
        five.ToJsonString().ShouldNotContain("Вигаданий");

        // Чернетки в агрегат не йдуть; HR з частковою областю підприємства не бачить.
        await _psych.ManualConsultation(p, "Вигаданий Клієнт 6", enterprise, finalize: false);
        (await Mine())["consultations"]!.GetValue<int>().ShouldBe(5);
        var partial = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, Guid.NewGuid()));
        var scoped = (await partial.Read<JsonNode>(await partial.Get($"{B}/stats")))["enterprises"]!.AsArray();
        scoped.Any(e => e!["enterpriseId"]!.GetValue<Guid>() == enterprise).ShouldBeFalse();
    }

    [Fact]
    public async Task Retention_purges_old_cards_logs_and_care_messages_and_warns_the_lead_in_advance()
    {
        var p = await _psych.NewPsychologist();
        var lead = await _psych.Lead();
        var old = await _psych.ManualConsultation(p, "Вигаданий Давній", null, finalize: true);
        var warning = await _psych.ManualConsultation(p, "Вигаданий Попередження", null, finalize: true);
        var fresh = await _psych.ManualConsultation(p, "Вигаданий Свіжий", null, finalize: true);
        await fx.Exec($"update psych.consultation set held_on = current_date - interval '3 years 5 days' where id = '{old}'");
        await fx.Exec($"update psych.consultation set held_on = current_date - interval '3 years' + interval '10 days' where id = '{warning}'");

        var pending = (await lead.Read<JsonNode>(await lead.Get($"{B}/retention/pending"))).AsArray();
        var ids = pending.Select(x => x!["id"]!.GetValue<Guid>()).ToList();
        ids.ShouldContain(warning);
        ids.ShouldNotContain(fresh);
        (await p.Client.Get($"{B}/retention/pending")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var userId = p.User.Id;
        await fx.Exec($"""
            insert into notify.inbox_item (id, user_id, title, body, dedupe_key, template_code, created_at)
              values (gen_random_uuid(), '{userId}', 'x', 'y', 'ret:old:{old}', 'care.reminder', now() - interval '40 days'),
                     (gen_random_uuid(), '{userId}', 'x', 'y', 'ret:new:{old}', 'care.reminder', now() - interval '2 days'),
                     (gen_random_uuid(), '{userId}', 'x', 'y', 'ret:other:{old}', 'requisition.submitted', now() - interval '400 days');
            """);
        var oldLogId = Guid.NewGuid();
        await fx.Exec($"insert into psych.access_log (id, user_id, staff_kind, action, entity_type, entity_ids, occurred_at) values ('{oldLogId}', '{userId}', 'psychologist', 'view', 'consultation', '{{}}', now() - interval '4 years')");

        var result = await _psych.Jobs(j => j.RunRetention(CancellationToken.None));

        result.Consultations.ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.consultation where id = '{old}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.consultation where id in ('{warning}', '{fresh}')")).ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where id = '{oldLogId}'")).ShouldBe(0);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where action = 'purge'")).ShouldBeGreaterThanOrEqualTo(1);

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<INotificationJobs>().PurgeCareMessages()).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where dedupe_key = 'ret:old:{old}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where dedupe_key in ('ret:new:{old}', 'ret:other:{old}')")).ShouldBe(2);
    }

    [Fact]
    public async Task Bootstrap_is_idempotent_and_the_last_lead_cannot_be_removed()
    {
        var lead = await _psych.LeadUser();
        var client = await _psych.Lead();
        (await fx.Factory.Services.GetRequiredService<PsychBootstrap>().Run(CancellationToken.None)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.staff where user_id = '{lead.Id}' and kind = 'lead' and active")).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log where reason = 'bootstrap'")).ShouldBeGreaterThanOrEqualTo(1);

        var staffId = await fx.Sql<Guid>($"select id as \"Value\" from psych.staff where user_id = '{lead.Id}'");
        var second = await _psych.NewPsychologist();
        var blocked = await client.Delete($"{B}/staff/{staffId}");
        // Другий головний ще не доданий: останнього головного деактивувати не можна.
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var promote = await client.Post($"{B}/staff", new { userId = (await fx.CreateUser("employee", ScopeKind.Own, null)).Id, kind = "lead", displayName = "Другий Головний" });
        promote.StatusCode.ShouldBe(HttpStatusCode.Created);
        _ = second;
    }
}
