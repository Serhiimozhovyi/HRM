using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Security;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 2, PR 1: тригери зі звірки знімка (ADR-0023), правила, запобіжник проходу, застосування й повторна перевірка. Детектор бачить
/// усі дані Org (інші класи створюють свої): перевірки — лише за власними особами, поріг проходу задається явно. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentRulesTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Threshold = "development.rules.confirm-above";

    private sealed record Moves(Position Pos2, StaffingUnit Unit2, Position Pos3, StaffingUnit Unit3);

    private async Task<Moves> NewMoves(World w)
    {
        var pos2 = await w.Org.Position("Агроном-технолог Навчання");
        var pos3 = await w.Org.Position("Головний агроном Навчання");
        return new Moves(pos2, await w.Org.Unit(w.Dept, pos2, 5m), pos3, await w.Org.Unit(w.Dept, pos3, 5m));
    }

    private Task MoveTo(Employee e, StaffingUnit unit) => fx.Exec($"update org.employment set staffing_unit_id = '{unit.Id}' where id = '{e.Employment.Id}'");

    private async Task<Guid> RunTriggers()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunTriggers();
        return await LatestRun();
    }

    private Task<Guid> LatestRun() => fx.Sql<Guid>("select id from develop.trigger_run order by id desc limit 1");

    private async Task Sync()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunSync();
    }

    private Task<string> RunStatus(Guid run) => fx.Sql<string>($"select status from develop.trigger_run where id = '{run}'");

    private Task<int> Events(Guid person, string trigger) => Count($"develop.trigger_event where person_id = '{person}' and trigger = '{trigger}'");

    private Task<int> RuleAssignments(Guid person, Guid rule) =>
        Count($"develop.assignment where person_id = '{person}' and source = 'rule' and source_ref = '{rule}' and status <> 'cancelled'");

    /// <summary>Значення налаштувань на час дії й відновлення (і відсутнього рядка): міграційним значенням не довіряємо.</summary>
    private async Task WithSettings(IReadOnlyDictionary<string, string> values, Func<Task> action)
    {
        var old = new Dictionary<string, (bool Exists, string? Value)>();
        foreach (var (key, value) in values)
        {
            var exists = await fx.Sql<int>($"select count(*)::int from settings.setting where key = '{key}'") > 0;
            old[key] = (exists, exists ? await fx.Sql<string>($"select value from settings.setting where key = '{key}'") : null);
            await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");
        }
        try { await action(); }
        finally
        {
            foreach (var (key, (exists, value)) in old)
                await fx.Exec(exists ? $"update settings.setting set value = '{value}' where key = '{key}'" : $"delete from settings.setting where key = '{key}'");
        }
    }

    private Task WithThreshold(int value, Func<Task> action) => WithSettings(new Dictionary<string, string> { [Threshold] = value.ToString() }, action);

    /// <summary>Тогл на час дії; відновлюється попередній стан.</summary>
    private async Task WithToggle(string key, bool enabled, Func<Task> action)
    {
        var was = await fx.Sql<bool>($"select enabled from settings.feature_toggle where key = '{key}'");
        await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = '{key}'");
        try { await action(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {was} where key = '{key}'"); }
    }

    private readonly List<Guid> _rules = [];

    /// <summary>Правило через API; одразу активне (за замовчуванням). Наприкінці тесту архівується (на запобіжник інших тестів не впливає).</summary>
    private async Task<Guid> NewRule(ApiClient admin, string trigger, Guid course, Guid[] departments, Guid[]? positions = null, bool activate = true)
    {
        var response = await admin.Post($"{Api}/rules", new
        {
            title = $"Вигадане правило {trigger}", trigger, target = "course", courseId = course, kind = "mandatory", dueDays = 20, departmentIds = departments,
            positionIds = positions ?? []
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var id = (await admin.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
        _rules.Add(id);
        if (activate) (await admin.Post($"{Api}/rules/{id}/activate")).StatusCode.ShouldBe(HttpStatusCode.OK);
        return id;
    }

    private async Task Cleanup()
    {
        foreach (var id in _rules)
            await fx.Exec($"update develop.assignment_rule set status = 'archived' where id = '{id}'");
        // Утриманий прохід, який тест міг лишити після збою, не повинен висіти у вхідних інших тестів.
        await fx.Exec("update develop.trigger_event set processed_at = now() where processed_at is null and trigger in ('transfer','manager') and run_id in (select id from develop.trigger_run where status = 'held')");
        await fx.Exec("update develop.trigger_run set status = 'discarded', decided_at = now() where status = 'held'");
    }

    [Fact]
    public async Task First_run_only_fills_the_snapshot_and_the_next_run_detects_a_transfer()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var e = await NewEmployee(w);
        try
        {
            await WithThreshold(5000, async () =>
            {
                // Перший прохід: знімок порожній. Таблиця належить Development і заповнюється з Org наступним проходом.
                await fx.Exec("delete from develop.placement_seen");
                await fx.Exec($"update org.department set head_person_id = '{e.Person.Id}' where id = '{w.Dept.Id}'");
                var first = await RunTriggers();
                (await RunStatus(first)).ShouldBe("finished");
                (await Count($"develop.trigger_event where run_id = '{first}' and trigger in ('transfer','manager')")).ShouldBe(0);
                (await fx.Sql<int>($"select (select transfers + managers from develop.trigger_run where id = '{first}')::int")).ShouldBe(0);
                (await fx.Sql<Guid>($"select position_id from develop.placement_seen where person_id = '{e.Person.Id}'")).ShouldBe(w.Pos.Id);
                (await fx.Sql<bool>($"select is_manager from develop.placement_seen where person_id = '{e.Person.Id}'")).ShouldBeTrue();

                await MoveTo(e, m.Unit2);
                var second = await RunTriggers();
                (await Count($"develop.trigger_event where run_id = '{second}' and person_id = '{e.Person.Id}' and trigger = 'transfer' and prev_position_id = '{w.Pos.Id}' and position_id = '{m.Pos2.Id}'"))
                    .ShouldBe(1);
            });
        }
        finally
        {
            await fx.Exec($"update org.department set head_person_id = null where id = '{w.Dept.Id}'");
            await Cleanup();
        }
    }

    [Fact]
    public async Task Transfer_creates_one_event_and_one_assignment_and_reruns_do_not_duplicate()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var moving = await NewEmployee(w);
        var leaving = await NewEmployee(w);
        var head = await NewEmployee(w);
        var course = await NewCourse(w.Admin, "Вигаданий курс після переведення");
        try
        {
            await WithThreshold(5000, async () =>
            {
                var rule = await NewRule(w.Admin, "transfer", course, [w.Dept.Id], [m.Pos2.Id]);
                await RunTriggers(); // базовий прохід: нові особи потрапляють у знімок без подій

                await MoveTo(moving, m.Unit2);
                await MoveTo(leaving, m.Unit2);
                await fx.Exec($"update org.department set head_person_id = '{head.Person.Id}' where id = '{w.Dept.Id}'");
                var run = await RunTriggers();
                (await RunStatus(run)).ShouldBe("finished");
                await RunTriggers();
                (await Events(moving.Person.Id, "transfer")).ShouldBe(1);
                (await Events(head.Person.Id, "manager")).ShouldBe(1, "керівник підрозділу — подія manager");
                (await fx.Sql<string>($"select occurred_on::text from develop.trigger_event where person_id = '{moving.Person.Id}' and trigger = 'transfer'")).ShouldBe(Today().ToString("yyyy-MM-dd"));

                // Звільнився між виявленням і застосуванням — skipped_inactive.
                await fx.Exec($"update org.employment set end_date = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{leaving.Employment.Id}'");
                await Sync();
                await Sync();
                (await RuleAssignments(moving.Person.Id, rule)).ShouldBe(1);
                (await fx.Sql<string>($"select outcome from develop.rule_application a join develop.trigger_event e on e.id = a.trigger_event_id where e.person_id = '{moving.Person.Id}'"))
                    .ShouldBe("assigned");
                (await fx.Sql<string>($"select outcome from develop.rule_application a join develop.trigger_event e on e.id = a.trigger_event_id where e.person_id = '{leaving.Person.Id}'"))
                    .ShouldBe("skipped_inactive");
                (await RuleAssignments(leaving.Person.Id, rule)).ShouldBe(0);
                (await Count($"develop.trigger_event where person_id in ('{moving.Person.Id}', '{leaving.Person.Id}', '{head.Person.Id}') and processed_at is null")).ShouldBe(0);

                // Неактивна особа зникає зі знімка під keyset; повторний прохід і синхронізація нічого не дублюють.
                await RunTriggers();
                (await Count($"develop.placement_seen where person_id = '{leaving.Person.Id}'")).ShouldBe(0);
                await Sync();
                (await RuleAssignments(moving.Person.Id, rule)).ShouldBe(1);
                (await Events(moving.Person.Id, "transfer")).ShouldBe(1);

                var apps = await w.Admin.GetJson($"{Api}/rules/{rule}/applications");
                apps["items"]!.AsArray().Count(i => i!["person"]!["id"]!.GetValue<Guid>() == moving.Person.Id).ShouldBe(1);
            });
        }
        finally
        {
            await fx.Exec($"update org.department set head_person_id = null where id = '{w.Dept.Id}'");
            await Cleanup();
        }
    }

    [Fact]
    public async Task A_run_above_the_threshold_is_held_with_one_inbox_item_hires_still_apply_and_discard_drops_the_transfers()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var a = await NewEmployee(w);
        var b = await NewEmployee(w);
        var transferCourse = await NewCourse(w.Admin, "Вигаданий курс переведення");
        var hireCourse = await NewCourse(w.Admin, "Вигаданий курс прийому");
        try
        {
            await WithThreshold(1, async () =>
            {
                var transferRule = await NewRule(w.Admin, "transfer", transferCourse, [w.Dept.Id]);
                var hireRule = await NewRule(w.Admin, "hire", hireCourse, [w.Dept.Id]);
                await RunTriggers();

                await MoveTo(a, m.Unit2);
                await MoveTo(b, m.Unit2);
                var newcomer = await w.Org.Person("Новоприйнятий", "Вигаданий");
                await w.Org.Employ(newcomer, w.Unit, Today().AddDays(-2));
                var run = await RunTriggers();
                (await RunStatus(run)).ShouldBe("held");
                (await Count($"develop.trigger_event where run_id = '{run}' and person_id in ('{a.Person.Id}', '{b.Person.Id}') and trigger = 'transfer'")).ShouldBe(2);
                (await InboxKeys(w.Admin)).Count(k => k == $"development.rules-run-held:{run}").ShouldBe(1);

                await Sync();
                (await RuleAssignments(a.Person.Id, transferRule)).ShouldBe(0, "переведення утриманого проходу чекають рішення");
                (await RuleAssignments(newcomer.Id, hireRule)).ShouldBe(1, "прийоми не утримуються");

                var runs = await w.Admin.GetJson($"{Api}/trigger-runs?status=held");
                var dto = runs["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == run)!;
                dto["activeRules"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
                var events = await w.Admin.GetJson($"{Api}/trigger-runs/{run}/events?trigger=transfer");
                events["items"]!.AsArray().ShouldNotBeEmpty();

                var discard = await w.Admin.Post($"{Api}/trigger-runs/{run}/discard", new { version = dto["version"]!.GetValue<uint>() });
                discard.StatusCode.ShouldBe(HttpStatusCode.OK, await discard.Content.ReadAsStringAsync());
                (await RunStatus(run)).ShouldBe("discarded");
                (await Count($"develop.trigger_event where run_id = '{run}' and trigger = 'transfer' and processed_at is null")).ShouldBe(0);
                (await Count($"develop.rule_application where rule_id = '{transferRule}'")).ShouldBe(0);
                var again = await w.Admin.Post($"{Api}/trigger-runs/{run}/confirm", new { });
                again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
                (await again.Content.ReadAsStringAsync()).ShouldContain("trigger_run_decided");
                (await InboxKeys(w.Admin)).ShouldNotContain($"development.rules-run-held:{run}");

                await RunTriggers();
                await Sync();
                (await Events(a.Person.Id, "transfer")).ShouldBe(1, "знімок уже актуальний: подія не повторюється");
                (await RuleAssignments(a.Person.Id, transferRule)).ShouldBe(0);
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task A_confirmed_run_applies_after_recheck_and_a_person_moved_again_is_skipped_as_stale()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var a = await NewEmployee(w);
        var b = await NewEmployee(w);
        var course = await NewCourse(w.Admin, "Вигаданий курс підтвердження");
        try
        {
            Guid rule = default, held = default;
            await WithThreshold(1, async () =>
            {
                rule = await NewRule(w.Admin, "transfer", course, [w.Dept.Id], [m.Pos2.Id]);
                await RunTriggers();
                await MoveTo(a, m.Unit2);
                await MoveTo(b, m.Unit2);
                held = await RunTriggers();
                (await RunStatus(held)).ShouldBe("held");
            });
            await WithThreshold(5000, async () =>
            {
                // Між проходом і підтвердженням b знову переведено (на посаду поза фільтром правила).
                await MoveTo(b, m.Unit3);
                await RunTriggers();
                var version = (await w.Admin.GetJson($"{Api}/trigger-runs?status=held"))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == held)!["version"]!.GetValue<uint>();
                (await w.Admin.Post($"{Api}/trigger-runs/{held}/confirm", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
                await Sync();
                (await RuleAssignments(a.Person.Id, rule)).ShouldBe(1);
                (await RuleAssignments(b.Person.Id, rule)).ShouldBe(0);
                (await fx.Sql<string>($"select outcome from develop.rule_application a join develop.trigger_event e on e.id = a.trigger_event_id where e.run_id = '{held}' and e.person_id = '{b.Person.Id}'"))
                    .ShouldBe("skipped_stale");
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task With_rules_off_the_snapshot_is_refreshed_without_events_and_after_enabling_only_hires_catch_up()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var mover = await NewEmployee(w);
        var transferCourse = await NewCourse(w.Admin, "Вигаданий курс тогла");
        var hireCourse = await NewCourse(w.Admin, "Вигаданий курс прийому тогла");
        try
        {
            await WithThreshold(5000, async () =>
            {
                var transferRule = await NewRule(w.Admin, "transfer", transferCourse, [w.Dept.Id]);
                var hireRule = await NewRule(w.Admin, "hire", hireCourse, [w.Dept.Id]);
                await RunTriggers();
                Person newcomer = null!;
                await WithToggle(DevelopmentFeatureKeys.Rules, false, async () =>
                {
                    await MoveTo(mover, m.Unit2);
                    newcomer = await w.Org.Person("Прийнятий", "Вигаданий");
                    await w.Org.Employ(newcomer, w.Unit, Today().AddDays(-5));
                    var run = await RunTriggers();
                    (await RunStatus(run)).ShouldBe("finished");
                    (await Count($"develop.trigger_event where person_id in ('{mover.Person.Id}', '{newcomer.Id}')")).ShouldBe(0);
                    (await fx.Sql<Guid>($"select position_id from develop.placement_seen where person_id = '{mover.Person.Id}'")).ShouldBe(m.Pos2.Id);
                    (await w.Admin.Get($"{Api}/rules")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                    (await w.Admin.Get($"{Api}/programs")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
                });
                await RunTriggers();
                await Sync();
                (await Events(mover.Person.Id, "transfer")).ShouldBe(0, "переведення за час вимкнення не спрацьовує");
                (await Events(newcomer.Id, "hire")).ShouldBe(1, "прийом у межах lookback наздоганяється");
                (await RuleAssignments(newcomer.Id, hireRule)).ShouldBe(1);
                (await RuleAssignments(mover.Person.Id, transferRule)).ShouldBe(0);
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Org_imported_starts_a_run_and_a_busy_lock_skips_it()
    {
        await using var w = await NewWorld();
        var m = await NewMoves(w);
        var e = await NewEmployee(w);
        try
        {
            await WithThreshold(5000, async () =>
            {
                await RunTriggers();
                await MoveTo(e, m.Unit2);
                await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
                await using (var scope = fx.Factory.Services.CreateAsyncScope())
                {
                    var org = scope.ServiceProvider.GetRequiredService<OrgDbContext>();
                    org.Publish(new OrgImported(Guid.NewGuid(), w.Org.Source, 1, 0), TimeProvider.System);
                    await org.SaveChangesAsync();
                }
                await fx.Drain();
                var run = await LatestRun();
                (await fx.Sql<string>($"select reason from develop.trigger_run where id = '{run}'")).ShouldBe("org_imported");
                (await Count($"develop.trigger_event where run_id = '{run}' and person_id = '{e.Person.Id}' and trigger = 'transfer'")).ShouldBe(1);

                // Замок зайнятий іншим проходом — пропуск: нового рядка проходу немає.
                await using var holder = new NpgsqlConnection(fx.AdminConnectionString);
                await holder.OpenAsync();
                await using (var cmd = new NpgsqlCommand("select pg_advisory_lock(hashtext('develop.triggers'))", holder)) await cmd.ExecuteScalarAsync();
                await using (var scope = fx.Factory.Services.CreateAsyncScope())
                    (await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunTriggers()).ShouldBe(0);
                (await LatestRun()).ShouldBe(run);
                await using (var cmd = new NpgsqlCommand("select pg_advisory_unlock(hashtext('develop.triggers'))", holder)) await cmd.ExecuteScalarAsync();
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Rule_api_checks_triggers_scope_lock_and_permissions()
    {
        await using var w = await NewWorld();
        var course = await NewCourse(w.Admin);
        var scoped = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Dept.Id));
        try
        {
            foreach (var trigger in new[] { "reserve", "mentor", "promotion" })
            {
                var r = await w.Admin.Post($"{Api}/rules", new { title = "Вигадане", trigger, target = "course", courseId = course, departmentIds = new[] { w.Dept.Id } });
                r.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await r.Content.ReadAsStringAsync()).ShouldContain("rule_trigger_invalid");
            }
            var empty = await scoped.Post($"{Api}/rules", new { title = "Вигадане", trigger = "hire", target = "course", courseId = course });
            (await empty.Content.ReadAsStringAsync()).ShouldContain("rule_filter_invalid");
            (await scoped.Post($"{Api}/rules", new { title = "Вигадане", trigger = "hire", target = "course", courseId = course, departmentIds = new[] { w.Other.Id } }))
                .StatusCode.ShouldBe(HttpStatusCode.NotFound);
            var bothTargets = await w.Admin.Post($"{Api}/rules", new { title = "Вигадане", trigger = "hire", target = "course", courseId = course, programId = Guid.NewGuid() });
            (await bothTargets.Content.ReadAsStringAsync()).ShouldContain("rule_target_invalid");

            var mine = await scoped.Read<JsonNode>(await scoped.Post($"{Api}/rules", new { title = "Вигадане моє", trigger = "hire", target = "course", courseId = course, departmentIds = new[] { w.Dept.Id } }));
            var id = mine["id"]!.GetValue<Guid>();
            _rules.Add(id);
            mine["status"]!.GetValue<string>().ShouldBe("draft");
            var global = await NewRule(w.Admin, "manager", course, [], activate: false);
            (await scoped.Get($"{Api}/rules/{global}")).StatusCode.ShouldBe(HttpStatusCode.NotFound, "правило «усі підрозділи» — поза областю підрозділу");
            (await scoped.GetJson($"{Api}/rules?status=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
            (await scoped.GetJson($"{Api}/rules?status=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(global);

            var activated = await scoped.Read<JsonNode>(await scoped.Post($"{Api}/rules/{id}/activate"));
            activated["firstActivatedAt"].ShouldNotBeNull();
            var locked = await scoped.Put($"{Api}/rules/{id}", new { title = "Вигадане моє", trigger = "transfer", target = "course", courseId = course, departmentIds = new[] { w.Dept.Id } });
            locked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await locked.Content.ReadAsStringAsync()).ShouldContain("rule_locked");
            var renamed = await scoped.Put($"{Api}/rules/{id}", new
            {
                title = "Вигадане перейменоване", trigger = "hire", target = "course", courseId = course, departmentIds = new[] { w.Dept.Id }, dueDays = 15,
                version = activated["version"]!.GetValue<uint>()
            });
            renamed.StatusCode.ShouldBe(HttpStatusCode.OK, await renamed.Content.ReadAsStringAsync());
            (await scoped.Post($"{Api}/rules/{id}/pause")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await scoped.Post($"{Api}/rules/{id}/pause")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

            // Проходи — лише область «все»; керівник правил не бачить.
            (await scoped.Get($"{Api}/trigger-runs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Admin.Get($"{Api}/trigger-runs")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await w.Manager.Get($"{Api}/rules")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Post($"{Api}/programs", new { title = "x", courses = new[] { new { courseId = course } } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.Manager.Get($"{Api}/programs")).StatusCode.ShouldBe(HttpStatusCode.OK, "каталог програм читається з development.catalog.read");
            (await w.Admin.Get($"{Api}/trigger-runs/{Guid.NewGuid()}/events")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await Cleanup(); }
    }

    private static async Task<JsonNode> NewProgram(ApiClient admin, params (Guid Course, string Kind, int? DueDays)[] courses)
    {
        var response = await admin.Post($"{Api}/programs", new
        {
            title = $"Вигадана програма {Guid.NewGuid():N}"[..26], description = "Вигадана", courses = courses.Select(c => new { courseId = c.Course, kind = c.Kind, dueDays = c.DueDays })
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await admin.Read<JsonNode>(response);
    }

    [Fact]
    public async Task Enrolment_assigns_each_course_once_sends_one_notification_and_completes_with_the_mandatory_courses()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (user, me) = await Account(e);
        var c1 = await NewCourse(w.Admin, "Вигаданий курс програми 1");
        var c2 = await NewCourse(w.Admin, "Вигаданий курс програми 2");
        var c3 = await NewCourse(w.Admin, "Вигаданий курс програми 3");
        var existing = (await Assign(w.Admin, c1, e.Person.Id))["id"]!.GetValue<Guid>();
        var program = await NewProgram(w.Admin, (c1, "mandatory", 10), (c2, "mandatory", 20), (c3, "recommended", null));
        var programId = program["id"]!.GetValue<Guid>();

        var result = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id } }));
        result["created"]!.GetValue<int>().ShouldBe(1);
        result["existingAssignments"]!.GetValue<int>().ShouldBe(1);
        var enrolment = result["enrolmentIds"]![0]!.GetValue<Guid>();
        (await Count($"develop.assignment where program_enrolment_id = '{enrolment}'")).ShouldBe(2);
        (await fx.Sql<string>($"select due_on::text from develop.assignment where program_enrolment_id = '{enrolment}' and course_id = '{c2}'")).ShouldBe(Today().AddDays(20).ToString("yyyy-MM-dd"));
        (await Count($"develop.reminder_step s join develop.assignment a on a.id = s.assignment_id where a.program_enrolment_id = '{enrolment}' and s.step = 'assigned' and s.status = 'program'"))
            .ShouldBe(2);

        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        (await Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key = 'development:program:{enrolment}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where dedupe_key = 'development:program:{enrolment}'")).ShouldBe(1);
        (await Count($"notify.inbox_item i join develop.assignment a on i.dedupe_key = 'development:' || a.id || ':assigned' where a.program_enrolment_id = '{enrolment}'")).ShouldBe(0);

        var mine = await me.GetJson($"{Api}/me");
        var p = mine["programs"]!.AsArray().Single(x => x!["enrolmentId"]!.GetValue<Guid>() == enrolment)!;
        p["mandatoryTotal"]!.GetValue<int>().ShouldBe(2);
        p["mandatoryDone"]!.GetValue<int>().ShouldBe(0);
        p["courses"]!.AsArray().Count.ShouldBe(3);

        var again = await w.Admin.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id } });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Content.ReadAsStringAsync()).ShouldContain(enrolment.ToString());

        // Проходження обох обов'язкових (одне — призначенням поза програмою) → development-daily ставить completed.
        var c2Assignment = await fx.Sql<Guid>($"select id from develop.assignment where program_enrolment_id = '{enrolment}' and course_id = '{c2}'");
        foreach (var id in new[] { existing, c2Assignment })
            (await w.Admin.Post($"{Api}/assignments/{id}/complete", new { completedOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IDevelopmentJobs>().RunDaily();
        (await fx.Sql<string>($"select status from develop.program_enrolment where id = '{enrolment}'")).ShouldBe("completed");
        (await me.GetJson($"{Api}/me"))["programs"]!.AsArray().Single(x => x!["enrolmentId"]!.GetValue<Guid>() == enrolment)!["mandatoryDone"]!.GetValue<int>().ShouldBe(2);
    }

    [Fact]
    public async Task Cancelling_an_enrolment_cancels_its_open_courses_and_foreign_departments_answer_404()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var foreign = await NewEmployee(w, w.Other);
        var c1 = await NewCourse(w.Admin);
        var c2 = await NewCourse(w.Admin);
        var programId = (await NewProgram(w.Admin, (c1, "mandatory", null), (c2, "recommended", null)))["id"]!.GetValue<Guid>();
        var scoped = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Dept.Id));

        (await scoped.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id, foreign.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await scoped.Post($"{Api}/programs/{programId}/enrolments", new { personIds = Array.Empty<Guid>() })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var enrolment = (await scoped.Read<JsonNode>(await scoped.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id } })))["enrolmentIds"]![0]!.GetValue<Guid>();
        var list = await scoped.GetJson($"{Api}/program-enrolments?programId={programId}");
        list["items"]!.AsArray().Single()!["mandatoryTotal"]!.GetValue<int>().ShouldBe(1);

        var foreignAdmin = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Other.Id));
        (await foreignAdmin.Post($"{Api}/program-enrolments/{enrolment}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await scoped.Post($"{Api}/program-enrolments/{enrolment}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Count($"develop.assignment where program_enrolment_id = '{enrolment}' and status = 'cancelled' and cancel_reason = 'program_cancelled'")).ShouldBe(2);

        (await w.Admin.Post($"{Api}/programs/{programId}/archive")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var archived = await scoped.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id } });
        archived.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await archived.Content.ReadAsStringAsync()).ShouldContain("program_archived");
    }

    [Fact]
    public async Task A_hire_rule_enrols_the_newcomer_into_a_program_once()
    {
        await using var w = await NewWorld();
        var c1 = await NewCourse(w.Admin);
        var programId = (await NewProgram(w.Admin, (c1, "mandatory", 7)))["id"]!.GetValue<Guid>();
        try
        {
            await WithThreshold(5000, async () =>
            {
                var created = await w.Admin.Read<JsonNode>(await w.Admin.Post($"{Api}/rules", new
                {
                    title = "Вигадана адаптація", trigger = "hire", target = "program", programId, departmentIds = new[] { w.Dept.Id }
                }));
                var rule = created["id"]!.GetValue<Guid>();
                _rules.Add(rule);
                (await w.Admin.Post($"{Api}/rules/{rule}/activate")).StatusCode.ShouldBe(HttpStatusCode.OK);
                var newcomer = await w.Org.Person("Адаптований", "Вигаданий");
                await w.Org.Employ(newcomer, w.Unit, Today().AddDays(-1));
                await RunTriggers();
                await Sync();
                await RunTriggers();
                await Sync();
                (await Count($"develop.program_enrolment where person_id = '{newcomer.Id}' and program_id = '{programId}' and source = 'rule' and source_ref = '{rule}'")).ShouldBe(1);
                (await Count($"develop.rule_application where rule_id = '{rule}' and outcome = 'enrolled'")).ShouldBe(1);
            });
        }
        finally { await Cleanup(); }
    }

    [Fact]
    public async Task Program_and_rule_creation_replays_with_the_same_idempotency_key()
    {
        await using var w = await NewWorld();
        var course = await NewCourse(w.Admin);
        await w.Admin.EnsureAntiforgery();
        var key = $"k{Guid.NewGuid():N}";
        async Task<HttpResponseMessage> Post()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/programs")
            {
                Content = JsonContent.Create(new { title = "Вигадана ідемпотентна програма", courses = new[] { new { courseId = course } } }, options: ApiClient.Json)
            };
            request.Headers.Add("Idempotency-Key", key);
            return await w.Admin.Http.SendAsync(request);
        }
        var first = await w.Admin.Read<JsonNode>(await Post());
        var second = await Post();
        second.Headers.Contains("Idempotency-Replayed").ShouldBeTrue();
        (await w.Admin.Read<JsonNode>(second))["id"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());
        (await Count("develop.program where title = 'Вигадана ідемпотентна програма'")).ShouldBe(1);
    }

    [Fact]
    public async Task With_rules_off_my_learning_has_no_programs_and_endpoints_answer_404()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var (_, me) = await Account(e);
        var c1 = await NewCourse(w.Admin);
        var programId = (await NewProgram(w.Admin, (c1, "mandatory", null)))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Api}/programs/{programId}/enrolments", new { personIds = new[] { e.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await me.GetJson($"{Api}/me"))["programs"]!.AsArray().Count.ShouldBe(1);
        await WithToggle(DevelopmentFeatureKeys.Rules, false, async () =>
        {
            (await me.GetJson($"{Api}/me"))["programs"]!.AsArray().Count.ShouldBe(0);
            (await w.Admin.Get($"{Api}/programs/{programId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Admin.Get($"{Api}/trigger-runs")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await InboxKeys(w.Admin)).ShouldNotContain(k => k.StartsWith("development.rules-run-held", StringComparison.Ordinal));
        });
    }
}
