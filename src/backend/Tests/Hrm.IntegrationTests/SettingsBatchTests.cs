using Hrm.Platform.Security;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>
/// <c>POST /api/v1/settings/batch</c>: атомарне збереження тоглів і налаштувань з версіями. Тести ділять БД, тому кожен повертає змінені рядки
/// на місце. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class SettingsBatchTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/settings";
    private const string Toggle = "recruiting.bulk";
    private const string MinGroup = "platform.analytics-min-group";
    private const string Cooldown = "offboarding.remind-cooldown-hours";
    private const string ViewsMax = "recruiting.views-max-per-user";

    private bool _toggleWas;
    private string? _minGroupWas, _cooldownWas;

    public async ValueTask InitializeAsync()
    {
        _toggleWas = await fx.Sql<bool>($"select enabled as \"Value\" from settings.feature_toggle where key = '{Toggle}'");
        _minGroupWas = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{MinGroup}'");
        _cooldownWas = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{Cooldown}'");
        // Міграція засіває рядок зі значенням за замовчуванням; тести починають без нього незалежно від порядку.
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
    }

    public async ValueTask DisposeAsync()
    {
        await fx.Exec($"update settings.feature_toggle set enabled = {_toggleWas.ToString().ToLowerInvariant()} where key = '{Toggle}'");
        await fx.Exec($"update settings.setting set value = '{_minGroupWas}' where key = '{MinGroup}'");
        await fx.Exec($"update settings.setting set value = '{_cooldownWas}' where key = '{Cooldown}'");
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
    }

    /// <summary>Користувач із обома дозволами (ІТ і кадровик): може змінювати тогли й усі оголошені налаштування.</summary>
    private async Task<ApiClient> Admin()
    {
        var user = await fx.CreateUser("it_admin", ScopeKind.All, null);
        await fx.Grant(user, "hr_admin", ScopeKind.All, null);
        return fx.ClientFor(user);
    }

    private static async Task<JsonNode> Overview(ApiClient admin) => await admin.Read<JsonNode>(await admin.Get($"{Api}/values"));

    private static uint ToggleVersion(JsonNode overview, string key) =>
        overview["toggles"]!.AsArray().Single(t => t!["key"]!.GetValue<string>() == key)!["version"]!.GetValue<uint>();

    private static JsonNode Setting(JsonNode overview, string key) => overview["settings"]!.AsArray().Single(t => t!["key"]!.GetValue<string>() == key)!;

    private async Task<int> AuditRows(string entityType, string key, string action) =>
        await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = '{entityType}' and action = '{action}' and entity_id = " +
                          $"(select id from settings.{(entityType == "Setting" ? "setting" : "feature_toggle")} where key = '{key}')");

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int as \"Value\" from {sql}");

    private async Task<string?> ValueOf(string key) => await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");

    private async Task<bool> EnabledOf(string key) => await fx.Sql<bool>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");

    private static async Task<HttpResponseMessage> Batch(ApiClient client, object body, string? key = null)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/batch") { Content = JsonContent.Create(body, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static object Item(JsonNode overview, bool enabled, string minGroup, string cooldown, bool reversed = false)
    {
        var settings = new[]
        {
            new { key = MinGroup, value = minGroup, version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() },
            new { key = Cooldown, value = cooldown, version = Setting(overview, Cooldown)["version"]!.GetValue<uint>() }
        };
        return new
        {
            toggles = new[] { new { key = Toggle, enabled, version = ToggleVersion(overview, Toggle) } },
            settings = reversed ? settings.Reverse().ToArray() : settings
        };
    }

    private static string[] ErrorCodes(JsonNode problem, string key) =>
        problem["errors"]!.AsArray().Where(e => e!["key"]!.GetValue<string>() == key).Select(e => e!["code"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task The_overview_lists_toggles_and_editable_settings_with_bounds_and_versions_for_the_settings_admin_only()
    {
        var admin = await Admin();
        var overview = await Overview(admin);

        overview["toggles"]!.AsArray().ShouldAllBe(t => t!["version"] != null);
        var min = Setting(overview, MinGroup);
        min["min"]!.GetValue<decimal>().ShouldBe(5);
        min["type"]!.GetValue<string>().ShouldBe("int");
        min["module"]!.GetValue<string>().ShouldBe("Settings", "поріг малих груп — спільний ключ платформи (HR-метрики, PR 1)");
        min["version"]!.GetValue<uint>().ShouldBeGreaterThan(0u);
        // Налаштування без рядка в БД віддає значення за замовчуванням і версію 0.
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
        var views = Setting(await Overview(admin), ViewsMax);
        views["isDefault"]!.GetValue<bool>().ShouldBeTrue();
        views["version"]!.GetValue<uint>().ShouldBe(0u);
        // Налаштування без оголошення модуля через API не редагуються й не показуються.
        overview["settings"]!.AsArray().ShouldNotContain(s => s!["key"]!.GetValue<string>() == "ai.max-attempts");

        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.All, null));
        (await manager.Get($"{Api}/values")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Batch(manager, new { toggles = new[] { new { key = Toggle, enabled = true, version = 0 } } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_valid_batch_applies_every_item_in_one_go_bumps_versions_and_writes_one_audit_row_per_changed_item()
    {
        var admin = await Admin();
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        var overview = await Overview(admin);
        var body = new
        {
            toggles = new[] { new { key = Toggle, enabled = true, version = ToggleVersion(overview, Toggle) } },
            settings = new[]
            {
                new { key = MinGroup, value = " 7 ", version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() },
                // Те саме значення, що вже є: не зміна, у журнал не йде.
                new { key = Cooldown, value = Setting(overview, Cooldown)["value"]!.GetValue<string>(), version = Setting(overview, Cooldown)["version"]!.GetValue<uint>() },
                // Рядка не було: версія 0, створюється.
                new { key = ViewsMax, value = "12", version = 0u }
            }
        };
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
        var minAudit = await AuditRows("Setting", MinGroup, "update");
        var coolAudit = await AuditRows("Setting", Cooldown, "update");
        var toggleAudit = await AuditRows("FeatureToggle", Toggle, "update");

        var response = await Batch(admin, body);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await admin.Read<JsonNode>(response);
        result["changed"]!.GetValue<int>().ShouldBe(3);
        result["toggles"]![0]!["enabled"]!.GetValue<bool>().ShouldBeTrue();
        result["settings"]!.AsArray().Single(s => s!["key"]!.GetValue<string>() == MinGroup)!["value"]!.GetValue<string>().ShouldBe("7");
        (await EnabledOf(Toggle)).ShouldBeTrue();
        (await ValueOf(MinGroup)).ShouldBe("7");
        (await ValueOf(ViewsMax)).ShouldBe("12");
        var after = await Overview(admin);
        ToggleVersion(after, Toggle).ShouldNotBe(ToggleVersion(overview, Toggle));
        Setting(after, MinGroup)["version"]!.GetValue<uint>().ShouldNotBe(Setting(overview, MinGroup)["version"]!.GetValue<uint>());
        Setting(after, Cooldown)["version"]!.GetValue<uint>().ShouldBe(Setting(overview, Cooldown)["version"]!.GetValue<uint>());
        Setting(after, ViewsMax)["isDefault"]!.GetValue<bool>().ShouldBeFalse();

        (await AuditRows("Setting", MinGroup, "update")).ShouldBe(minAudit + 1);
        (await AuditRows("FeatureToggle", Toggle, "update")).ShouldBe(toggleAudit + 1);
        (await AuditRows("Setting", Cooldown, "update")).ShouldBe(coolAudit);
        (await AuditRows("Setting", ViewsMax, "create")).ShouldBe(1);
    }

    [Fact]
    public async Task A_stale_version_of_one_item_gives_409_with_the_conflict_and_changes_nothing()
    {
        var admin = await Admin();
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        var overview = await Overview(admin);
        // Хтось інший змінює поріг після завантаження форми.
        (await Batch(admin, new { settings = new[] { new { key = MinGroup, value = "9", version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() } } }))
            .EnsureSuccessStatusCode();

        var response = await Batch(admin, Item(overview, true, "6", "5"));

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("settings_version_conflict");
        var conflict = problem["conflicts"]!.AsArray().ShouldHaveSingleItem()!;
        conflict["kind"]!.GetValue<string>().ShouldBe("setting");
        conflict["key"]!.GetValue<string>().ShouldBe(MinGroup);
        conflict["expectedVersion"]!.GetValue<uint>().ShouldNotBe(conflict["currentVersion"]!.GetValue<uint>());
        (await EnabledOf(Toggle)).ShouldBeFalse("несуперечливі елементи теж не застосовуються");
        (await ValueOf(MinGroup)).ShouldBe("9");
        (await ValueOf(Cooldown)).ShouldBe(_cooldownWas);
    }

    [Fact]
    public async Task Two_parallel_saves_on_the_same_versions_let_exactly_one_win_and_leave_no_mixed_state()
    {
        var a = await Admin();
        var b = await Admin();
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        var overview = await Overview(a);
        var first = Item(overview, true, "6", "6");
        // Елементи в зворотному порядку: пакети обробляють рядки за ключами, тож взаємного блокування (500) немає.
        var second = Item(overview, false, "8", "8", reversed: true);

        var responses = await Task.WhenAll(Batch(a, first), Batch(b, second));

        responses.Select(r => r.StatusCode).Order().ToList().ShouldBe(new List<HttpStatusCode> { HttpStatusCode.OK, HttpStatusCode.Conflict }, customMessage: string.Join(" | ", await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()))));
        // Програвший отримує той самий код і за перевіркою версій, і за збоєм запису.
        var loser = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        (await loser.Code()).ShouldBe("settings_version_conflict");
        var winnerIsFirst = responses[0].StatusCode == HttpStatusCode.OK;
        (await EnabledOf(Toggle)).ShouldBe(winnerIsFirst);
        (await ValueOf(MinGroup)).ShouldBe(winnerIsFirst ? "6" : "8");
        (await ValueOf(Cooldown)).ShouldBe(winnerIsFirst ? "6" : "8");
    }

    [Fact]
    public async Task Validation_errors_come_per_key_and_nothing_is_changed_even_for_the_valid_items()
    {
        var admin = await Admin();
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        var overview = await Overview(admin);
        var body = new
        {
            toggles = new object[]
            {
                new { key = Toggle, enabled = true, version = ToggleVersion(overview, Toggle) },
                new { key = "no.such.toggle", enabled = true, version = 0 }
            },
            settings = new object[]
            {
                new { key = MinGroup, value = "4", version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() },
                new { key = Cooldown, value = "багато", version = Setting(overview, Cooldown)["version"]!.GetValue<uint>() },
                new { key = "ai.max-attempts", value = "9", version = 0 },
                new { key = ViewsMax, value = "1000", version = 0 },
                new { key = ViewsMax, value = "10", version = 0 }
            }
        };

        var response = await Batch(admin, body);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("settings_batch_invalid");
        string Code(string kind, string key) => problem["errors"]!.AsArray().First(e => e!["kind"]!.GetValue<string>() == kind && e["key"]!.GetValue<string>() == key)!["code"]!.GetValue<string>();
        Code("toggle", "no.such.toggle").ShouldBe("toggle_not_found");
        Code("setting", MinGroup).ShouldBe("setting_below_min");
        Code("setting", Cooldown).ShouldBe("setting_invalid_value");
        Code("setting", "ai.max-attempts").ShouldBe("setting_not_found");
        problem["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).ShouldContain("setting_above_max");
        problem["errors"]!.AsArray().Select(e => e!["code"]!.GetValue<string>()).ShouldContain("duplicate_key");
        (await EnabledOf(Toggle)).ShouldBeFalse();
        (await ValueOf(MinGroup)).ShouldBe(_minGroupWas);
        (await Batch(admin, new { })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task A_guard_that_refuses_one_toggle_rolls_back_the_whole_batch()
    {
        var admin = await fx.CreateUser("it_admin", ScopeKind.All, null);
        await fx.Grant(admin, "hr_admin", ScopeKind.All, null);
        await using var locked = fx.Factory.WithWebHostBuilder(b => b.UseSetting("AiTasks:CandidatePersonalData:Enforce", "true"));
        var client = HrmFixture.ClientOn(locked, admin);
        var overview = await Overview(client);
        const string Guarded = "recruiting.ai.shortlist";
        var guardedWas = await EnabledOf(Guarded);
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Guarded}'");
        overview = await Overview(client);
        try
        {
            var response = await Batch(client, new
            {
                toggles = new[]
                {
                    new { key = Toggle, enabled = !_toggleWas, version = ToggleVersion(overview, Toggle) },
                    new { key = Guarded, enabled = true, version = ToggleVersion(overview, Guarded) }
                },
                settings = new[] { new { key = MinGroup, value = "11", version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() } }
            });

            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
            var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            var error = problem["errors"]!.AsArray().ShouldHaveSingleItem()!;
            error["key"]!.GetValue<string>().ShouldBe(Guarded);
            error["code"]!.GetValue<string>().ShouldBe("ai_pd_not_approved");
            (await EnabledOf(Guarded)).ShouldBeFalse();
            (await EnabledOf(Toggle)).ShouldBe(_toggleWas);
            (await ValueOf(MinGroup)).ShouldBe(_minGroupWas);
        }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {guardedWas.ToString().ToLowerInvariant()} where key = '{Guarded}'"); }
    }

    [Fact]
    public async Task The_idempotency_key_replays_the_response_without_a_second_write_while_a_bare_repeat_is_a_version_conflict()
    {
        var admin = await Admin();
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        var overview = await Overview(admin);
        var body = Item(overview, true, "13", "5");
        var key = $"s{Guid.NewGuid():N}";
        var audit = await AuditRows("Setting", MinGroup, "update");

        var first = await Batch(admin, body, key);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await Batch(admin, body, key);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        (await AuditRows("Setting", MinGroup, "update")).ShouldBe(audit + 1);

        (await Batch(admin, Item(overview, false, "13", "5"), key)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var bare = await Batch(admin, body);
        bare.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await bare.Code()).ShouldBe("settings_version_conflict");
    }

    [Fact]
    public async Task The_batch_endpoint_hides_behind_its_toggle_while_the_single_toggle_endpoint_keeps_working()
    {
        var admin = await Admin();
        var overview = await Overview(admin);
        var body = new { settings = new[] { new { key = MinGroup, value = _minGroupWas ?? "5", version = Setting(overview, MinGroup)["version"]!.GetValue<uint>() } } };
        try
        {
            await fx.Exec("update settings.feature_toggle set enabled = false where key = 'settings.batch'");
            (await Batch(admin, body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await admin.Put($"{Api}/toggles/settings.batch", new { enabled = true })).EnsureSuccessStatusCode();
            (await Batch(admin, body)).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'settings.batch'"); }
    }

    [Fact]
    public async Task Two_parallel_batches_creating_the_same_missing_row_let_exactly_one_win_the_other_gets_409()
    {
        var a = await Admin();
        var b = await Admin();
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
        object Create(string value) => new { settings = new[] { new { key = ViewsMax, value, version = 0u } } };

        var responses = await Task.WhenAll(Batch(a, Create("11")), Batch(b, Create("22")));

        responses.Select(r => r.StatusCode).Order().ShouldBe([HttpStatusCode.OK, HttpStatusCode.Conflict]);
        var winner = responses[0].StatusCode == HttpStatusCode.OK ? "11" : "22";
        (await ValueOf(ViewsMax)).ShouldBe(winner);
        (await Count($"settings.setting where key = '{ViewsMax}'")).ShouldBe(1);
        (await AuditRows("Setting", ViewsMax, "create")).ShouldBe(1);
    }

    /// <summary>Другий запис конфлікту: версії збіглися на перевірці, а рядок змінили до самого запису, тож конфлікт дає не перевірка версій, а запис.</summary>
    [Fact]
    public async Task A_row_changed_between_the_version_check_and_the_write_still_gives_409_and_changes_nothing()
    {
        var admin = await Admin();
        var overview = await Overview(admin);
        var version = Setting(overview, MinGroup)["version"]!.GetValue<uint>();
        await using var conn = new NpgsqlConnection(fx.AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        // Чужа незакомічена зміна тримає блокування рядка: перевірка версій її ще не бачить, а UPDATE пакета чекає.
        await using (var lockRow = new NpgsqlCommand($"update settings.setting set value = '10' where key = '{MinGroup}'", conn, tx)) await lockRow.ExecuteNonQueryAsync();

        var pending = Batch(admin, new { settings = new[] { new { key = MinGroup, value = "8", version } } });
        for (var i = 0; i < 100 && await fx.Sql<int>("select count(*)::int as \"Value\" from pg_stat_activity where wait_event_type = 'Lock' and query ilike '%settings%setting%'") == 0; i++)
            await Task.Delay(100);
        pending.IsCompleted.ShouldBeFalse("запис має чекати блокування рядка");
        await tx.CommitAsync();

        var response = await pending;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("settings_version_conflict");
        problem["conflicts"].ShouldBeNull("конфлікт стався під час запису, а не на перевірці версій");
        (await ValueOf(MinGroup)).ShouldBe("10");
    }

    [Fact]
    public async Task A_missing_row_created_between_the_version_check_and_the_insert_still_gives_409()
    {
        var admin = await Admin();
        await fx.Exec($"delete from settings.setting where key = '{ViewsMax}'");
        await using var conn = new NpgsqlConnection(fx.AdminConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var insert = new NpgsqlCommand(
                         $"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{ViewsMax}', '30', now())", conn, tx))
            await insert.ExecuteNonQueryAsync();

        var pending = Batch(admin, new { settings = new[] { new { key = ViewsMax, value = "12", version = 0u } } });
        for (var i = 0; i < 100 && await fx.Sql<int>("select count(*)::int as \"Value\" from pg_stat_activity where wait_event_type = 'Lock' and query ilike '%settings%setting%'") == 0; i++)
            await Task.Delay(100);
        pending.IsCompleted.ShouldBeFalse("вставка має чекати унікального ключа");
        await tx.CommitAsync();

        var response = await pending;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        (await response.Code()).ShouldBe("settings_version_conflict");
        (await ValueOf(ViewsMax)).ShouldBe("30");
    }

    [Fact]
    public async Task Hr_policy_settings_need_the_hr_permission_so_the_it_admin_gets_a_per_key_422_and_hr_can_save_them()
    {
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var overview = await Overview(it);
        var min = Setting(overview, MinGroup)["version"]!.GetValue<uint>();
        var cooldown = Setting(overview, Cooldown)["version"]!.GetValue<uint>();

        // Що кожен бачить редагованим.
        Setting(overview, MinGroup)["editable"]!.GetValue<bool>().ShouldBeFalse();
        Setting(overview, ViewsMax)["editable"]!.GetValue<bool>().ShouldBeTrue();
        var hrOverview = await Overview(hr);
        Setting(hrOverview, MinGroup)["editable"]!.GetValue<bool>().ShouldBeTrue();
        Setting(hrOverview, ViewsMax)["editable"]!.GetValue<bool>().ShouldBeFalse();

        // ІТ: кадрова політика недоступна, нічого не зберігається, навіть технічне налаштування з того ж пакета.
        var refused = await Batch(it, new
        {
            settings = new[]
            {
                new { key = MinGroup, value = "7", version = min }, new { key = Cooldown, value = "6", version = cooldown },
                new { key = "offboarding.rehire-comment-required-on-no", value = "false", version = 0u },
                new { key = ViewsMax, value = "12", version = 0u }
            }
        });
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync());
        var problem = JsonNode.Parse(await refused.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("settings_batch_invalid");
        ErrorCodes(problem, MinGroup).ShouldBe(["setting_not_editable"]);
        ErrorCodes(problem, Cooldown).ShouldBe(["setting_not_editable"]);
        ErrorCodes(problem, "offboarding.rehire-comment-required-on-no").ShouldBe(["setting_not_editable"]);
        ErrorCodes(problem, ViewsMax).ShouldBeEmpty();
        (await ValueOf(MinGroup)).ShouldBe(_minGroupWas);
        (await ValueOf(Cooldown)).ShouldBe(_cooldownWas);
        (await ValueOf(ViewsMax)).ShouldBeNull();

        // Строки зберігання (необоротне стирання) не редагуються нікому: ключів немає в каталозі, лише міграція.
        foreach (var client in new[] { it, hr })
        {
            var retention = await Batch(client, new
            {
                settings = new[]
                {
                    new { key = "offboarding.interview-retention-days", value = "30", version = 0u },
                    new { key = "offboarding.cancelled-retention-days", value = "30", version = 0u }
                }
            });
            retention.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var p = JsonNode.Parse(await retention.Content.ReadAsStringAsync())!;
            ErrorCodes(p, "offboarding.interview-retention-days").ShouldBe(["setting_not_found"]);
            ErrorCodes(p, "offboarding.cancelled-retention-days").ShouldBe(["setting_not_found"]);
            (await Overview(client))["settings"]!.AsArray().ShouldNotContain(x => x!["key"]!.GetValue<string>().Contains("retention"));
        }

        // Кадровик зберігає кадрову політику, але не тогли й не технічні налаштування.
        var ok = await Batch(hr, new { settings = new[] { new { key = MinGroup, value = "7", version = min }, new { key = Cooldown, value = "6", version = cooldown } } });
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await ValueOf(MinGroup)).ShouldBe("7");
        (await ValueOf(Cooldown)).ShouldBe("6");
        var toggles = await Batch(hr, new { toggles = new[] { new { key = Toggle, enabled = !_toggleWas, version = ToggleVersion(overview, Toggle) } } });
        toggles.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ErrorCodes(JsonNode.Parse(await toggles.Content.ReadAsStringAsync())!, Toggle).ShouldBe(["toggle_not_editable"]);
        var technical = await Batch(hr, new { settings = new[] { new { key = ViewsMax, value = "12", version = 0u } } });
        technical.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ErrorCodes(JsonNode.Parse(await technical.Content.ReadAsStringAsync())!, ViewsMax).ShouldBe(["setting_not_editable"]);
        (await EnabledOf(Toggle)).ShouldBe(_toggleWas);

        // ІТ змінює технічне.
        (await Batch(it, new { settings = new[] { new { key = ViewsMax, value = "12", version = 0u } } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ValueOf(ViewsMax)).ShouldBe("12");
    }
}
