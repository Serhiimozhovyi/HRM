using System.Net;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Кадрові події, PR 3 (TDD hr-events-orders, тести 17–25): пакети наказу з журналом доступу й окладом лише з pay, пакетне вивантаження й позначка,
/// адаптери manual/stub і замки, повтори адаптера, звірка з копією 1С (org.imported і нічна джоба). Тогли й налаштування тест ставить сам і повертає
/// (зокрема відсутній рядок); події, відкриті за час тесту, після нього видаляються. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrEventExchangeTests(HrmFixture fixture) : HrRequestHarness(fixture), IAsyncLifetime
{
    private const string Events = "/api/v1/hr-events";
    private static readonly string[] Toggles = ["hr-events", "hr-events.reconcile"];
    private readonly Dictionary<string, bool?> _toggles = [];
    private readonly Dictionary<string, string?> _settings = [];
    private string _since = "";

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        await InitializeAsync();
        _since = await fx.Sql<string>("select now()::text");
        foreach (var key in Toggles)
        {
            _toggles[key] = await fx.Sql<bool?>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
            await SetToggle(key, true);
        }
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        try
        {
            var events = $"select id from hradmin.hr_event where created_at >= '{_since}'::timestamptz";
            await fx.Exec($"update hradmin.hr_request set handover = null, handover_at = null where id in (select request_id from hradmin.hr_event where id in ({events})) and status = 'approved'");
            await fx.Exec($"delete from hradmin.hr_request_event where kind = 'handed_to_hr_event' and at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from notify.inbox_item where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'hr-events.%' and created_at >= '{_since}'::timestamptz");
            await fx.Exec($"delete from hradmin.hr_event_exchange where at >= '{_since}'::timestamptz or event_ids && array({events})");
            await fx.Exec($"delete from hradmin.hr_event_log where event_id in ({events}); delete from hradmin.hr_event_step where event_id in ({events}); delete from hradmin.hr_event where id in ({events});");
            await fx.Exec($"delete from hradmin.check_run where job in ('hr-events-sync', 'hr-events-nightly') and started_at >= '{_since}'::timestamptz");
        }
        finally
        {
            foreach (var (key, value) in _settings)
                await fx.Exec(value is null ? $"delete from settings.setting where key = '{key}'" : $"update settings.setting set value = '{value}' where key = '{key}'");
            foreach (var (key, was) in _toggles)
                if (was is { } on) await SetToggle(key, on);
                else await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            await DisposeAsync();
        }
    }

    private async Task SetToggle(string key, bool on)
    {
        if (!_toggles.ContainsKey(key)) _toggles[key] = await fx.Sql<bool?>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
        var value = on.ToString().ToLowerInvariant();
        if (await fx.Sql<int>($"select count(*)::int from settings.feature_toggle where key = '{key}'") == 0)
            await fx.Exec($"insert into settings.feature_toggle (id, key, ticket, title, purpose, enabled, created_at) values (gen_random_uuid(), '{key}', '—', 'Тест', 'Тест', {value}, now())");
        else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    private async Task SetSetting(string key, string value)
    {
        if (!_settings.ContainsKey(key)) _settings[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        if (await fx.Sql<int>($"select count(*)::int from settings.setting where key = '{key}'") == 0)
            await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now())");
        else await fx.Exec($"update settings.setting set value = '{value}' where key = '{key}'");
    }

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");
    private static Guid Id(JsonNode card) => card["event"]!["id"]!.GetValue<Guid>();
    private static uint Version(JsonNode card) => card["version"]!.GetValue<uint>();
    private static string Status(JsonNode card) => card["event"]!["status"]!.GetValue<string>();
    private static JsonNode Step(JsonNode card, string code) => card["steps"]!.AsArray().Single(s => s!["code"]!.GetValue<string>() == code)!;

    private static async Task<JsonNode> Create(ApiClient client, object body)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Events) { Content = System.Net.Http.Json.JsonContent.Create(body, options: ApiClient.Json) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var response = await client.Http.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    private static async Task<JsonNode> Act(ApiClient client, Guid id, string path, object body)
    {
        var response = await client.Post($"{Events}/{id}/{path}", body);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await client.Read<JsonNode>(response);
    }

    /// <summary>Ручна подія, доведена до кроку <paramref name="until"/> (prepare → onec → docnet → confirm).</summary>
    private static async Task<JsonNode> At(ApiClient hr, object body, string until)
    {
        var card = await Create(hr, body);
        var id = Id(card);
        foreach (var (code, payload) in new (string, Func<uint, object>)[]
                 {
                     ("prepare", v => new { version = v }), ("onec", v => new { version = v, reference = "15-ос", referenceDate = Today() }),
                     ("docnet", v => new { version = v, reference = "DN-15" })
                 })
        {
            if (card["event"]!["currentStep"]?.GetValue<string>() == until) break;
            card = await Act(hr, id, $"steps/{code}/complete", payload(Version(card)));
        }
        card["event"]!["currentStep"]?.GetValue<string>().ShouldBe(until);
        return card;
    }

    private static object Dismissal(Employee e, DateOnly date) => new { kind = "dismissal", personId = e.Person.Id, employmentId = e.Employment.Id, effectiveDate = Iso(date) };

    private static object SalaryChange(Employee e, DateOnly date) => new { kind = "salary_change", personId = e.Person.Id, employmentId = e.Employment.Id, effectiveDate = Iso(date) };

    private async Task<HttpResponseMessage> Package(ApiClient client, Guid id, string system = "onec", string format = "json") =>
        await client.Get($"{Events}/{id}/package?system={system}&format={format}");

    private async Task<int> EventSync(WebApplicationFactory<Program> factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().Sync();
    }

    private async Task<int> Nightly()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IHrEventJobs>().RunNightly();
    }

    /// <summary>Лише обробник HR Admin для <c>org.imported</c> (інші модулі на імпорт перебудовують знімки й тригери — тут не потрібні).</summary>
    private async Task Imported(string source)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetServices<Hrm.Platform.Messaging.IIntegrationEventHandler<OrgImported>>().Single(h => h.GetType().Name == "OrgImportedHrEventsHandler");
        await handler.Handle(new OrgImported(Guid.NewGuid(), source, 1, 0), CancellationToken.None);
    }

    private WebApplicationFactory<Program> WithStub() =>
        fx.Factory.WithWebHostBuilder(b => b.UseSetting("HrAdmin:HrEvents:OneCAdapter", "stub").UseSetting("HrAdmin:HrEvents:DocNetAdapter", "stub"));

    private Task<int> Exchanges(Guid id, string operation, string status = "ok") =>
        fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where '{id}' = any(event_ids) and operation = '{operation}' and status = '{status}'");

    private Task<int> AccessLog(Guid id) =>
        fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_event' and entity_id = '{id}' and action = 'export' and details like 'package;%'");

    // 17
    [Fact]
    public async Task Package_export_writes_access_log_before_data_and_hides_salary_without_pay_permission()
    {
        await SetToggle("hr-events.requests", true);
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var form = new { targetDepartmentId = w.Other.Id, targetPositionId = w.Pos.Id, effectiveDate = Today(), newSalary = 42000.5m, justification = "Вигадане обґрунтування" };
        var request = await Approved(w, "transfer", form, e.Employment.Id, w.Manager, w.Hr);
        var eventId = request["hrEvent"]!["id"]!.GetValue<Guid>();
        // Пакет — лише для події на кроці системи: на prepare — 409; після підготовки — onec.
        (await (await Package(w.Hr, eventId)).Code()).ShouldBe("hr_event_package_not_applicable");
        await Act(w.Hr, eventId, "steps/prepare/complete", new { version = Version(await w.Hr.GetJson($"{Events}/{eventId}")) });
        (await (await Package(w.Hr, eventId, system: "docnet")).Code()).ShouldBe("hr_event_package_not_applicable");

        // hr_admin має pay: оклад у пакеті, рядок журналу доступу й журналу обмінів.
        var response = await Package(w.Hr, eventId);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        response.Content.Headers.ContentDisposition!.DispositionType.ShouldBe("attachment");
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["salary_hidden"]!.GetValue<bool>().ShouldBeFalse();
        var item = json["items"]![0]!;
        item["new_salary"]!.GetValue<decimal>().ShouldBe(42000.5m);
        item["kind"]!.GetValue<string>().ShouldBe("transfer");
        item["person"]!["full_name"]!.GetValue<string>().ShouldContain(e.Person.LastName);
        item["target"]!["department_id"]!.GetValue<Guid>().ShouldBe(w.Other.Id);
        (await AccessLog(eventId)).ShouldBe(1);
        (await fx.Sql<string>($"select details as \"Value\" from audit.access_log where entity_type = 'hr_event' and entity_id = '{eventId}'"))
            .ShouldBe("package;system=onec;format=json;salary=1;count=1");
        (await Exchanges(eventId, "export")).ShouldBe(1);

        // Кадровик без pay (роль лише з read і handle): колонки окладу немає, salary_hidden = true; журнал доступу — так само.
        var role = await fx.CreateRole(HrEventPermissionCodes.Read, HrEventPermissionCodes.Handle);
        var plain = fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, w.Dept.Id));
        var hidden = await Package(plain, eventId);
        var text = await hidden.Content.ReadAsStringAsync();
        hidden.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        text.ShouldNotContain("42000");
        text.ShouldNotContain("new_salary");
        JsonNode.Parse(text)!["salary_hidden"]!.GetValue<bool>().ShouldBeTrue();
        var xlsx = await Package(plain, eventId, format: "xlsx");
        xlsx.Content.Headers.ContentType!.MediaType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        using (var book = new XLWorkbook(await xlsx.Content.ReadAsStreamAsync()))
        {
            var sheet = book.Worksheets.First();
            sheet.Row(1).CellsUsed().Select(c => c.GetString()).ShouldNotContain("Новий оклад");
            sheet.Row(2).CellsUsed().Select(c => c.GetString()).ShouldContain(request["hrEvent"]!["number"]!.GetValue<string>());
        }
        (await AccessLog(eventId)).ShouldBe(3);
        // Картка події суми не показує; журнал обмінів — лише коди.
        (await w.Hr.GetJson($"{Events}/{eventId}")).ToJsonString().ShouldNotContain("42000");
        var exchanges = await w.Hr.GetJson($"{Events}/{eventId}/exchanges");
        exchanges.AsArray().Count.ShouldBe(3);
        exchanges.AsArray().ShouldAllBe(x => x!["eventCount"]!.GetValue<int>() == 1);
        exchanges.ToJsonString().ShouldNotContain(e.Person.LastName);
        // Поза областю — 404; HRBP (лише read) — 403; невідома система — 422.
        // Ціль переведення — w.Other, тож кадровик того підрозділу подію бачить; «чужий» — з третього підрозділу.
        var third = await w.Org.Dept("Третій Пакетів");
        var stranger = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, third.Id));
        (await Package(stranger, eventId)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Package(w.Hrbp, eventId)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await (await Package(w.Hr, eventId, system: "sap")).Code()).ShouldBe("validation");
    }

    private sealed class FailingAccessLog : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        private static Hrm.Platform.Domain.AppException Down() =>
            new("access_log_unavailable", "Журнал доступу недоступний, тому дані не показано. Спробуйте пізніше.", 503);

        public Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => throw Down();
        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) => throw Down();
    }

    // 18
    [Fact]
    public async Task Package_export_fails_with_503_when_access_log_unavailable()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var card = await At(w.Hr, Dismissal(e, Today()), "onec");
        var id = Id(card);
        await using var failing = With(services =>
        {
            services.RemoveAll<Hrm.Modules.Audit.Contracts.IAccessLog>();
            services.AddScoped<Hrm.Modules.Audit.Contracts.IAccessLog, FailingAccessLog>();
        });
        var hr = HrmFixture.ClientOn(failing, w.HrUser);
        foreach (var url in new[] { $"{Events}/{id}/package?system=onec&format=json", $"{Events}/packages?system=onec&format=json&departmentId={w.Dept.Id}" })
        {
            var down = await hr.Get(url);
            down.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, url);
            var text = await down.Content.ReadAsStringAsync();
            text.ShouldContain("access_log_unavailable");
            text.ShouldNotContain(e.Person.LastName);
        }
        (await Exchanges(id, "export")).ShouldBe(0);
        (await AccessLog(id)).ShouldBe(0);
    }

    // 19
    [Fact]
    public async Task Batch_package_exports_only_events_with_active_step_in_scope_and_respects_batch_max()
    {
        await SetSetting("hr-events.batch-max", "2");
        await using var w = await NewWorld();
        var a = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var b = await At(w.Hr, SalaryChange(await NewEmployee(w), Today().AddDays(-1)), "onec");
        var c = await At(w.Hr, Dismissal(await NewEmployee(w), Today().AddDays(-2)), "onec");
        var atPrepare = await Create(w.Hr, Dismissal(await NewEmployee(w), Today().AddDays(-3)));
        var atDocNet = await At(w.Hr, Dismissal(await NewEmployee(w), Today().AddDays(-4)), "docnet");
        var otherHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Other.Id));
        var foreign = await At(otherHr, Dismissal(await NewEmployee(w, w.Other), Today()), "onec");

        var response = await w.Hr.Get($"{Events}/packages?system=onec&format=json&departmentId={w.Dept.Id}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Headers.GetValues("X-Total-Count").Single().ShouldBe("3");
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var ids = json["items"]!.AsArray().Select(i => i!["event_id"]!.GetValue<Guid>()).ToList();
        // До batch-max (2) за датою події: c (−2), b (−1).
        ids.ShouldBe([Id(c), Id(b)]);
        json["salary_hidden"]!.GetValue<bool>().ShouldBeFalse();
        var batch = await fx.Sql<string>($"select details as \"Value\" from audit.access_log where entity_type = 'hr_event' and entity_id = '{Id(c)}' order by occurred_at desc limit 1");
        batch.ShouldBe("package;system=onec;format=json;salary=1;count=2");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where event_id is null and operation = 'export' and event_ids @> array['{Id(c)}', '{Id(b)}']::uuid[] and cardinality(event_ids) = 2"))
            .ShouldBe(1);
        (await AccessLog(Id(a))).ShouldBe(0);

        // Вид — фільтр; зміна окладу в пакеті без окладу (подія ручна, запиту немає).
        var salary = JsonNode.Parse(await (await w.Hr.Get($"{Events}/packages?system=onec&format=json&kind=salary_change&departmentId={w.Dept.Id}")).Content.ReadAsStringAsync())!;
        salary["items"]!.AsArray().Select(i => i!["event_id"]!.GetValue<Guid>()).ShouldBe([Id(b)]);
        // DocNet: лише подія з активним кроком docnet; чужа область і крок prepare не потрапляють нікуди.
        var docnet = JsonNode.Parse(await (await w.Hr.Get($"{Events}/packages?system=docnet&format=json&departmentId={w.Dept.Id}")).Content.ReadAsStringAsync())!;
        docnet["items"]!.AsArray().Select(i => i!["event_id"]!.GetValue<Guid>()).ShouldBe([Id(atDocNet)]);
        docnet["items"]![0]!["order"]!["number"]!.GetValue<string>().ShouldBe("15-ос");
        var all = JsonNode.Parse(await (await w.Hr.Get($"{Events}/packages?system=onec&format=json")).Content.ReadAsStringAsync())!;
        all["items"]!.AsArray().Select(i => i!["event_id"]!.GetValue<Guid>()).ShouldNotContain(Id(foreign));
        all["items"]!.AsArray().Select(i => i!["event_id"]!.GetValue<Guid>()).ShouldNotContain(Id(atPrepare));
        var empty = await w.Hr.Get($"{Events}/packages?system=onec&kind=hire&departmentId={w.Dept.Id}");
        empty.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await empty.Code()).ShouldBe("hr_event_package_empty");
        (await (await w.Hr.Get($"{Events}/packages?system=onec&format=pdf")).Code()).ShouldBe("validation");
    }

    [Fact]
    public async Task List_version_equals_card_version_changes_after_a_step_and_drives_the_batch_with_a_stale_row_reported_by_version_conflict()
    {
        await using var w = await NewWorld();
        var fresh = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var stale = await At(w.Hr, SalaryChange(await NewEmployee(w), Today()), "onec");

        async Task<JsonNode> Row(Guid id) =>
            (await w.Hr.GetJson($"{Events}?step=onec&status=live&limit=100"))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;

        var listed = (await Row(Id(fresh)))["version"]!.GetValue<uint>();
        listed.ShouldBe(Version(fresh));
        listed.ShouldBe(Version(await w.Hr.GetJson($"{Events}/{Id(fresh)}")));

        var staleListed = (await Row(Id(stale)))["version"]!.GetValue<uint>();
        await Act(w.Hr, Id(stale), "claim", new { version = staleListed });
        (await Row(Id(stale)))["version"]!.GetValue<uint>().ShouldNotBe(staleListed);

        var response = await w.Hr.Post($"{Events}/steps/complete-batch", new
        {
            code = "onec",
            items = new object[]
            {
                new { id = Id(fresh), version = listed, reference = "31-ос", referenceDate = Today() },
                new { id = Id(stale), version = staleListed, reference = "32-ос", referenceDate = Today() }
            }
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var items = (await w.Hr.Read<JsonNode>(response))["items"]!.AsArray();
        items[0]!["status"]!.GetValue<string>().ShouldBe("ok");
        items[1]!["code"]!.GetValue<string>().ShouldBe("version_conflict");
    }

    [Fact]
    public async Task Batch_with_idempotency_key_replays_for_the_same_body_and_is_422_idempotency_key_reused_for_another()
    {
        await using var w = await NewWorld();
        var a = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var b = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var key = Guid.NewGuid().ToString("N");

        async Task<HttpResponseMessage> Send(object body)
        {
            await w.Hr.EnsureAntiforgery();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{Events}/steps/complete-batch") { Content = System.Net.Http.Json.JsonContent.Create(body, options: ApiClient.Json) };
            request.Headers.Add("Idempotency-Key", key);
            return await w.Hr.Http.SendAsync(request);
        }

        var body1 = new { code = "onec", items = new[] { new { id = Id(a), version = Version(a), reference = "41-ос", referenceDate = Today() } } };
        var first = await Send(body1);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var firstText = await first.Content.ReadAsStringAsync();

        var replay = await Send(body1);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        replay.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await replay.Content.ReadAsStringAsync()).ShouldBe(firstText);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where operation = 'mark' and system = 'onec' and event_ids = array['{Id(a)}']::uuid[]")).ShouldBe(1);

        var other = await Send(new { code = "onec", items = new[] { new { id = Id(b), version = Version(b), reference = "42-ос", referenceDate = Today() } } });
        other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await other.Code()).ShouldBe("idempotency_key_reused");
        (await w.Hr.GetJson($"{Events}/{Id(b)}"))["event"]!["currentStep"]!.GetValue<string>().ShouldBe("onec");
    }

    // 20
    [Fact]
    public async Task Batch_onec_marking_completes_valid_items_and_reports_errors_per_item()
    {
        await using var w = await NewWorld();
        var ok = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var noReference = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var stale = await At(w.Hr, SalaryChange(await NewEmployee(w), Today()), "onec");
        var atPrepare = await Create(w.Hr, SalaryChange(await NewEmployee(w), Today()));
        var otherHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Other.Id));
        var foreign = await At(otherHr, Dismissal(await NewEmployee(w, w.Other), Today()), "onec");
        var staleVersion = Version(stale);
        await Act(w.Hr, Id(stale), "claim", new { version = staleVersion });

        var response = await w.Hr.Post($"{Events}/steps/complete-batch", new
        {
            code = "onec",
            items = new object[]
            {
                new { id = Id(ok), version = Version(ok), reference = "21-ос", referenceDate = Today() },
                new { id = Id(noReference), version = Version(noReference), referenceDate = Today() },
                new { id = Id(stale), version = staleVersion, reference = "22-ос", referenceDate = Today() },
                new { id = Id(atPrepare), version = Version(atPrepare), reference = "23-ос", referenceDate = Today() },
                new { id = Id(foreign), version = Version(foreign), reference = "24-ос", referenceDate = Today() }
            }
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await w.Hr.Read<JsonNode>(response);
        result["completed"]!.GetValue<int>().ShouldBe(1);
        result["failed"]!.GetValue<int>().ShouldBe(4);
        var items = result["items"]!.AsArray();
        string? CodeOf(int i) => items[i]!["code"]?.GetValue<string>();
        items[0]!["status"]!.GetValue<string>().ShouldBe("ok");
        items[0]!["version"]!.GetValue<uint>().ShouldNotBe(Version(ok));
        CodeOf(1).ShouldBe("reference_required");
        CodeOf(2).ShouldBe("version_conflict");
        CodeOf(3).ShouldBe("invalid_step");
        CodeOf(4).ShouldBe("hr_event_not_found");

        var card = await w.Hr.GetJson($"{Events}/{Id(ok)}");
        Step(card, "onec")["reference"]!.GetValue<string>().ShouldBe("21-ос");
        card["event"]!["currentStep"]!.GetValue<string>().ShouldBe("docnet");
        (await w.Hr.GetJson($"{Events}/{Id(noReference)}"))["event"]!["currentStep"]!.GetValue<string>().ShouldBe("onec");
        (await otherHr.GetJson($"{Events}/{Id(foreign)}"))["event"]!["currentStep"]!.GetValue<string>().ShouldBe("onec");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where operation = 'mark' and system = 'onec' and event_ids = array['{Id(ok)}']::uuid[]")).ShouldBe(1);

        // DocNet пакетом: номер документа обов'язковий.
        var docnet = await w.Hr.Post($"{Events}/steps/complete-batch", new { code = "docnet", items = new[] { new { id = Id(ok), version = items[0]!["version"]!.GetValue<uint>(), reference = "DN-21" } } });
        (await w.Hr.Read<JsonNode>(docnet))["completed"]!.GetValue<int>().ShouldBe(1);

        // Пакет понад batch-max, порожній, невідомий крок чи повтор події — 422.
        await SetSetting("hr-events.batch-max", "1");
        (await (await w.Hr.Post($"{Events}/steps/complete-batch", new { code = "onec", items = new[] { new { id = Id(noReference) }, new { id = Id(stale) } } })).Code())
            .ShouldBe("validation");
        (await (await w.Hr.Post($"{Events}/steps/complete-batch", new { code = "onec", items = Array.Empty<object>() })).Code()).ShouldBe("validation");
        (await (await w.Hr.Post($"{Events}/steps/complete-batch", new { code = "confirm", items = new[] { new { id = Id(noReference) } } })).Code()).ShouldBe("validation");
        (await w.Hrbp.Post($"{Events}/steps/complete-batch", new { code = "onec", items = new[] { new { id = Id(noReference) } } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // 21
    [Fact]
    public async Task Stub_adapter_registers_order_and_logs_exchange()
    {
        await using var w = await NewWorld();
        var card = await At(w.Hr, SalaryChange(await NewEmployee(w), Today()), "onec");
        var id = Id(card);
        // manual (тестовий хост): фаза adapters нічого не робить і нічого не пише.
        await EventSync(fx.Factory);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = 'onec'")).ShouldBe("active");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where '{id}' = any(event_ids)")).ShouldBe(0);

        await using var stub = WithStub();
        for (var i = 0; i < 4; i++) await EventSync(stub);
        card = await w.Hr.GetJson($"{Events}/{id}");
        Status(card).ShouldBe("done");
        var number = card["event"]!["number"]!.GetValue<string>().Replace("HE-", "").TrimStart('0');
        Step(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("adapter");
        Step(card, "onec")["reference"]!.GetValue<string>().ShouldBe($"{number}-к");
        Step(card, "onec")["referenceDate"]!.GetValue<string>().ShouldBe(Iso(Today()));
        Step(card, "onec")["externalRef"]!.GetValue<string>().ShouldBe($"STUB-{number}");
        Step(card, "docnet")["reference"]!.GetValue<string>().ShouldBe($"DN-{number}");
        card["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "adapter_submitted").ShouldBe(2);
        (await Exchanges(id, "submit")).ShouldBe(2);
        (await Exchanges(id, "poll")).ShouldBe(2);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_exchange where '{id}' = any(event_ids) and adapter = 'stub' and event_id = '{id}'")).ShouldBe(4);
        (await fx.Sql<int>($"select count(*)::int from hradmin.check_run where job = 'hr-events-sync' and started_at >= '{_since}'::timestamptz")).ShouldBeGreaterThan(0);
    }

    private static IEnumerable<Exception> Flatten(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException) yield return e;
    }

    // 21
    [Fact]
    public async Task Stub_adapter_is_rejected_outside_local_ci_testing()
    {
        // Без AllowStub (так налаштовано поза Local і тестовим хостом) хост не стартує з stub; зарезервовані onec/docnet — теж.
        await using var noFlag = fx.Factory.WithWebHostBuilder(b => b.UseSetting("HrAdmin:HrEvents:OneCAdapter", "stub").UseSetting("HrAdmin:HrEvents:AllowStub", "false"));
        Flatten(Should.Throw<Exception>(() => _ = noFlag.Server)).Any(x => x.Message.Contains("AllowStub")).ShouldBeTrue();
        await using var onec = fx.Factory.WithWebHostBuilder(b => b.UseSetting("HrAdmin:HrEvents:OneCAdapter", "onec"));
        Flatten(Should.Throw<Exception>(() => _ = onec.Server)).Any(x => x.Message.Contains("ще не реалізовано")).ShouldBeTrue();
        await using var docnet = fx.Factory.WithWebHostBuilder(b => b.UseSetting("HrAdmin:HrEvents:DocNetAdapter", "docnet"));
        Flatten(Should.Throw<Exception>(() => _ = docnet.Server)).Any(x => x.Message.Contains("ще не реалізовано")).ShouldBeTrue();
    }

    // 22
    [Fact]
    public async Task Feature_guard_refuses_hr_events_when_configured_adapter_is_unavailable()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var guardType = scope.ServiceProvider.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "HrEventFeatureGuard").GetType();
        IFeatureGuard Guard(Dictionary<string, string?> settings)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var args = guardType.GetConstructors().Single().GetParameters()
                .Select(p => p.ParameterType == typeof(IConfiguration) ? configuration : scope.ServiceProvider.GetRequiredService(p.ParameterType)).ToArray();
            return (IFeatureGuard)Activator.CreateInstance(guardType, args)!;
        }

        // Зареєстровані manual і stub (тестовий хост з AllowStub): вмикати можна.
        await Guard([]).EnsureCanEnable(HrEventFeatureKeys.Module);
        await Guard(new() { ["HrAdmin:HrEvents:OneCAdapter"] = "stub", ["HrAdmin:HrEvents:DocNetAdapter"] = "stub" }).EnsureCanEnable(HrEventFeatureKeys.Module);
        // onec / docnet не реалізовано — адаптера в процесі немає: 409. Інші тогли замок не чіпає.
        var onec = Guard(new() { ["HrAdmin:HrEvents:OneCAdapter"] = "onec" });
        (await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => onec.EnsureCanEnable(HrEventFeatureKeys.Module))).Code.ShouldBe("hr_event_adapter_unavailable");
        await onec.EnsureCanEnable(HrEventFeatureKeys.Requests);
        var docnet = Guard(new() { ["HrAdmin:HrEvents:DocNetAdapter"] = "docnet" });
        (await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => docnet.EnsureCanEnable(HrEventFeatureKeys.Module))).Code.ShouldBe("hr_event_adapter_unavailable");
    }

    // 23
    [Fact]
    public async Task Adapter_failures_after_max_attempts_mark_step_failed_and_manual_completion_still_works()
    {
        await SetSetting("hr-events.adapter-max-attempts", "2");
        await using var w = await NewWorld();
        var card = await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec");
        var id = Id(card);
        await using var stub = WithStub();
        await EventSync(stub);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = 'onec'")).ShouldBe("waiting_adapter");
        // Вигаданий «недоступний» 1С: id з префіксом STUB-FAIL дає тимчасовий збій.
        await fx.Exec($"update hradmin.hr_event_step set external_ref = 'STUB-FAIL-1' where event_id = '{id}' and code = 'onec'");
        await EventSync(stub);
        (await fx.Sql<string>($"select status as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = 'onec'")).ShouldBe("waiting_adapter");
        await EventSync(stub);
        card = await w.Hr.GetJson($"{Events}/{id}");
        Step(card, "onec")["status"]!.GetValue<string>().ShouldBe("failed");
        card["actions"]!["canRetry"]!.GetValue<bool>().ShouldBeTrue();
        card["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "adapter_failed").ShouldBe(1);
        (await Exchanges(id, "poll", "failed")).ShouldBe(2);
        (await fx.Sql<string>($"select error_code as \"Value\" from hradmin.hr_event_exchange where event_id = '{id}' and status = 'failed' limit 1")).ShouldBe("stub_unavailable");
        // Крок failed не опитується далі; вхідна дія «адаптер не впорався».
        await EventSync(stub);
        (await Exchanges(id, "poll", "failed")).ShouldBe(2);
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.adapter-failed:{id}");

        // Повтор — крок знову активний і передається адаптеру; ручне закриття працює й без адаптера.
        card = await Act(w.Hr, id, "steps/onec/retry", new { version = Version(card) });
        Step(card, "onec")["status"]!.GetValue<string>().ShouldBe("active");
        (await (await w.Hr.Post($"{Events}/{id}/steps/onec/retry", new { version = Version(card) })).Code()).ShouldBe("invalid_step");
        await EventSync(stub);
        await fx.Exec($"update hradmin.hr_event_step set external_ref = 'STUB-FAIL-2' where event_id = '{id}' and code = 'onec'");
        await EventSync(stub);
        await EventSync(stub);
        card = await w.Hr.GetJson($"{Events}/{id}");
        Step(card, "onec")["status"]!.GetValue<string>().ShouldBe("failed");
        card = await Act(w.Hr, id, "steps/onec/complete", new { version = Version(card), reference = "31-ос", referenceDate = Today() });
        Step(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("manual");
        card["event"]!["currentStep"]!.GetValue<string>().ShouldBe("docnet");
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-events.adapter-failed:{id}");
    }

    // 24
    [Fact]
    public async Task Reconcile_closes_confirm_for_hire_transfer_dismissal_after_org_import_and_nightly()
    {
        await using var w = await NewWorld();
        var date = Today().AddDays(-5);
        // Прийом: особа з Org без відносин у підрозділі; переведення в Other; звільнення.
        var newcomer = await w.Org.Person($"Новаченко{Guid.NewGuid():N}"[..16], "Вигаданий");
        var hire = await At(w.Hr, new { kind = "hire", personId = newcomer.Id, effectiveDate = Iso(date), targetDepartmentId = w.Dept.Id }, "confirm");
        var mover = await NewEmployee(w);
        var transfer = await At(w.Hr, new
        {
            kind = "transfer", personId = mover.Person.Id, employmentId = mover.Employment.Id, effectiveDate = Iso(date), targetDepartmentId = w.Other.Id,
            targetPositionId = w.Pos.Id
        }, "confirm");
        var leaver = await NewEmployee(w);
        var dismissal = await At(w.Hr, Dismissal(leaver, date), "confirm");
        Status(hire).ShouldBe("awaiting_confirmation");

        // Копії ще немає: звірка нічого не закриває й розбіжностей не ставить.
        await Nightly();
        (await w.Hr.GetJson($"{Events}/{Id(hire)}"))["event"]!["mismatchCode"].ShouldBeNull();

        // «Імпорт Org»: нові відносини й місце з датою події → org.imported закриває прийом і переведення.
        await w.Org.Employ(newcomer, w.Unit, date);
        var otherUnit = await w.Org.Unit(w.Other, w.Pos, 1m);
        await w.Org.Employ(mover.Person, otherUnit, date);
        await Imported(w.Org.Source);
        var closedHire = await w.Hr.GetJson($"{Events}/{Id(hire)}");
        Status(closedHire).ShouldBe("done");
        Step(closedHire, "confirm")["doneOrigin"]!.GetValue<string>().ShouldBe("reconcile");
        Status(await w.Hr.GetJson($"{Events}/{Id(transfer)}")).ShouldBe("done");
        Status(await w.Hr.GetJson($"{Events}/{Id(dismissal)}")).ShouldBe("awaiting_confirmation");

        // Дата закінчення з'явилась у копії — нічна джоба закриває звільнення (результат джоби не перевіряємо: у БД можуть бути події інших тестів).
        await fx.Exec($"update org.employment set end_date = '{Iso(date)}' where id = '{leaver.Employment.Id}'");
        await Nightly();
        Status(await w.Hr.GetJson($"{Events}/{Id(dismissal)}")).ShouldBe("done");
        (await fx.Sql<int>($"select count(*)::int from hradmin.check_run where job = 'hr-events-nightly' and started_at >= '{_since}'::timestamptz")).ShouldBeGreaterThanOrEqualTo(2);

        // Тогл звірки вимкнено — нічого не закривається.
        var late = await NewEmployee(w);
        var lateCard = await At(w.Hr, Dismissal(late, date), "confirm");
        await fx.Exec($"update org.employment set end_date = '{Iso(date)}' where id = '{late.Employment.Id}'");
        await SetToggle("hr-events.reconcile", false);
        (await Nightly()).ShouldBe(0); // тогл вимкнено — джоба не працює взагалі, тож 0 не залежить від інших подій
        await Imported(w.Org.Source);
        Status(await w.Hr.GetJson($"{Events}/{Id(lateCard)}")).ShouldBe("awaiting_confirmation");
    }

    // 25
    [Fact]
    public async Task Reconcile_flags_date_mismatch_and_does_not_close()
    {
        await using var w = await NewWorld();
        var date = Today().AddDays(-5);
        var leaver = await NewEmployee(w);
        var card = await At(w.Hr, Dismissal(leaver, date), "confirm");
        var id = Id(card);
        await fx.Exec($"update org.employment set end_date = '{Iso(date.AddDays(-2))}' where id = '{leaver.Employment.Id}'");
        await Nightly();
        await Nightly();
        card = await w.Hr.GetJson($"{Events}/{id}");
        Status(card).ShouldBe("awaiting_confirmation");
        card["event"]!["mismatchCode"]!.GetValue<string>().ShouldBe("date_differs");
        card["actions"]!["noteRequired"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.mismatch' and payload->>'EventId' = '{id}'")).ShouldBe(1);
        (await w.Hr.GetJson($"{Events}?mismatch=true&limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await w.Hr.GetJson($"{Events}/summary"))["mismatches"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.mismatch:{id}");

        // Повідомлення: лист і в застосунку без ПІБ; повторна звірка — без другого.
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where processed_at is null and status = 'pending'");
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key like 'hr-events.mismatch:{id}:date_differs%'")).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-events.mismatch:{id}:%' and (body like '%{leaver.Person.LastName}%' or title like '%{leaver.Person.LastName}%')")).ShouldBe(0);

        // Ручне закриття — лише з приміткою; копію виправили — наступна звірка закриває.
        (await (await w.Hr.Post($"{Events}/{id}/steps/confirm/complete", new { version = Version(card) })).Code()).ShouldBe("note_required");
        await fx.Exec($"update org.employment set end_date = '{Iso(date)}' where id = '{leaver.Employment.Id}'");
        await Nightly();
        card = await w.Hr.GetJson($"{Events}/{id}");
        Status(card).ShouldBe("done");
        card["event"]!["mismatchCode"].ShouldBeNull();
    }

    // ---- Рев'ю PR 3 ----

    private Task<string?> StepStatus(Guid id, string code = "onec") =>
        fx.Sql<string?>($"select status as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = '{code}'");

    private Task<string?> StepRef(Guid id, string code = "onec") =>
        fx.Sql<string?>($"select external_ref as \"Value\" from hradmin.hr_event_step where event_id = '{id}' and code = '{code}'");

    /// <summary>Тимчасовий тригер БД лише для однієї події (знімається у finally): імітує паралельну зміну чи збій збереження в момент обробки.</summary>
    private async Task WithTrigger(string name, string table, string when, string body, Func<Task> action)
    {
        await fx.Exec($"create function hradmin.{name}() returns trigger language plpgsql as $f$ begin {body} end $f$; " +
                      $"create trigger {name} after insert or update on hradmin.{table} for each row when ({when}) execute function hradmin.{name}();");
        try { await action(); }
        finally { await fx.Exec($"drop trigger if exists {name} on hradmin.{table}; drop function if exists hradmin.{name}();"); }
    }

    [Fact]
    public async Task Adapter_submit_is_idempotent_and_survives_failed_or_concurrent_save()
    {
        await using var w = await NewWorld();
        await using var stub = WithStub();
        var ledger = stub.Services.GetRequiredService<Hrm.Modules.HrAdmin.Application.HrEventStubLedger>();

        // 1. Передача пройшла, а зберегти подію не вдалося: рядок обміну лишився, крок — активний; наступний запуск передає з тим самим ключем,
        //    і заглушка (як має справжній адаптер) повертає першу передачу, а не створює другий наказ.
        var failing = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        var name = $"t_hr_event_fail_{failing:N}"[..40];
        var created = ledger.Created;
        await WithTrigger(name, "hr_event", $"new.id = '{failing}'", "raise exception 'test: збій збереження події';", () => EventSync(stub));
        (await StepStatus(failing)).ShouldBe("active");
        (await Exchanges(failing, "submit")).ShouldBe(1);
        ledger.Created.ShouldBe(created + 1);
        await EventSync(stub);
        (await StepStatus(failing)).ShouldBe("waiting_adapter");
        (await Exchanges(failing, "submit")).ShouldBe(2);
        ledger.Created.ShouldBe(created + 1);

        // 2. Подію змінили паралельно (xmin інший) між передачею й збереженням: подія перечитується, відповідь застосовується до свіжого стану.
        var racing = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        var bump = $"t_hr_event_bump_{racing:N}"[..40];
        await WithTrigger(bump, "hr_event_exchange", $"new.event_id = '{racing}' and new.operation = 'submit'",
            $"update hradmin.hr_event set updated_at = now() where id = '{racing}'; return new;", () => EventSync(stub));
        (await StepStatus(racing)).ShouldBe("waiting_adapter");
        (await StepRef(racing)).ShouldStartWith("STUB-");
        (await Exchanges(racing, "submit")).ShouldBe(1);
        var card = await w.Hr.GetJson($"{Events}/{racing}");
        card["history"]!.AsArray().Count(h => h!["kind"]!.GetValue<string>() == "adapter_submitted").ShouldBe(1);
    }

    [Fact]
    public async Task Adapter_step_without_external_ref_or_waiting_too_long_becomes_failed()
    {
        await SetSetting("hr-events.adapter-wait-days", "2");
        await using var w = await NewWorld();
        await using var stub = WithStub();

        // Крок чекає без id у зовнішній системі (прийнято без id): опитувати нічого — failed з adapter_no_ref і вхідна дія.
        var noRef = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        await fx.Exec($"update hradmin.hr_event_step set status = 'waiting_adapter', external_ref = null where event_id = '{noRef}' and code = 'onec'");
        await EventSync(stub);
        (await StepStatus(noRef)).ShouldBe("failed");
        (await fx.Sql<string>($"select error_code as \"Value\" from hradmin.hr_event_exchange where event_id = '{noRef}' and status = 'failed'")).ShouldBe("adapter_no_ref");
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.adapter-failed:{noRef}");

        // Система довго відповідає «ще обробляється» (STUB-WAIT): до межі крок чекає, після — failed з adapter_wait_timeout.
        var slow = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        await EventSync(stub);
        await fx.Exec($"update hradmin.hr_event_step set external_ref = 'STUB-WAIT-1' where event_id = '{slow}' and code = 'onec'");
        await EventSync(stub);
        (await StepStatus(slow)).ShouldBe("waiting_adapter");
        (await Exchanges(slow, "poll")).ShouldBe(1);
        // Передача й активація кроку — «три дні тому» (межа — 2 дні).
        await fx.Exec($"update hradmin.hr_event_log set at = at - interval '3 days' where event_id = '{slow}' and kind = 'adapter_submitted'; " +
                      $"update hradmin.hr_event_step set activated_at = activated_at - interval '3 days' where event_id = '{slow}' and code = 'onec'");
        await EventSync(stub);
        (await StepStatus(slow)).ShouldBe("failed");
        (await Exchanges(slow, "poll", "failed")).ShouldBe(1);
        (await fx.Sql<string>($"select error_code as \"Value\" from hradmin.hr_event_exchange where event_id = '{slow}' and status = 'failed'")).ShouldBe("adapter_wait_timeout");
        (await InboxKeys(w.Hr)).ShouldContain($"hr-events.adapter-failed:{slow}");
    }

    [Fact]
    public async Task Manual_completion_of_step_waiting_for_adapter_requires_note()
    {
        await using var w = await NewWorld();
        var id = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        await using (var stub = WithStub()) await EventSync(stub);
        (await StepStatus(id)).ShouldBe("waiting_adapter");
        var card = await w.Hr.GetJson($"{Events}/{id}");
        var noNote = await w.Hr.Post($"{Events}/{id}/steps/onec/complete", new { version = Version(card), reference = "41-ос", referenceDate = Today() });
        noNote.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await noNote.Code()).ShouldBe("note_required");
        // Пакетна позначка — те саме правило.
        var batch = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Events}/steps/complete-batch",
            new { code = "onec", items = new[] { new { id, version = Version(card), reference = "41-ос", referenceDate = Today() } } }));
        batch["items"]![0]!["code"]!.GetValue<string>().ShouldBe("note_required");
        card = await Act(w.Hr, id, "steps/onec/complete", new { version = Version(card), reference = "41-ос", referenceDate = Today(), note = "Внесено вручну, у 1С перевірено" });
        Step(card, "onec")["doneOrigin"]!.GetValue<string>().ShouldBe("manual");
    }

    [Fact]
    public async Task Exchange_log_shows_batch_event_count_only_to_batch_author()
    {
        await using var w = await NewWorld();
        var a = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today()), "onec"));
        var b = Id(await At(w.Hr, Dismissal(await NewEmployee(w), Today().AddDays(-1)), "onec"));
        (await w.Hr.Get($"{Events}/packages?system=onec&format=json&departmentId={w.Dept.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Hr.Get($"{Events}/{a}/package?system=onec&format=json")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var mine = await w.Hr.GetJson($"{Events}/{a}/exchanges");
        mine.AsArray().Count.ShouldBe(2);
        mine.AsArray().Select(r => r!["eventCount"]!.GetValue<int>()).Order().ShouldBe([1, 2]);
        mine.AsArray().Single(r => r!["eventCount"]!.GetValue<int>() == 2)!["byUserId"]!.GetValue<Guid>().ShouldBe(w.HrUser.Id);

        // Інший кадровик з доступом до події: рядок пакета видно, кількість подій — ні; рядок однієї події — 1.
        var colleague = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id));
        var theirs = await colleague.GetJson($"{Events}/{b}/exchanges");
        theirs.AsArray().Count.ShouldBe(1);
        theirs[0]!["eventCount"].ShouldBeNull();
    }

    [Fact]
    public async Task Reconcile_skips_salary_change_flags_position_and_repeated_org_import_is_idempotent()
    {
        await using var w = await NewWorld();
        var date = Today().AddDays(-5);
        // Зміна окладу (додана в confirm-kinds) копією 1С не звіряється: лише ручне confirm.
        await SetSetting("hr-events.confirm-kinds", """["hire","transfer","salary_change","dismissal"]""");
        var salary = Id(await At(w.Hr, SalaryChange(await NewEmployee(w), date), "confirm"));
        // Переведення в межах свого підрозділу на іншу посаду: старе місце не дає розбіжностей; нове місце з датою події на третій посаді — position_differs.
        var mover = await NewEmployee(w);
        var target = await w.Org.Position($"Ціль{Guid.NewGuid():N}"[..12]);
        var transfer = Id(await At(w.Hr, new
        {
            kind = "transfer", personId = mover.Person.Id, employmentId = mover.Employment.Id, effectiveDate = Iso(date), targetDepartmentId = w.Dept.Id,
            targetPositionId = target.Id
        }, "confirm"));
        await fx.Exec($"update org.employment set start_date = '{Iso(date.AddDays(-20))}' where id = '{mover.Employment.Id}'");
        await Imported(w.Org.Source);
        (await w.Hr.GetJson($"{Events}/{transfer}"))["event"]!["mismatchCode"].ShouldBeNull();

        var third = await w.Org.Position($"Третя{Guid.NewGuid():N}"[..12]);
        await w.Org.Employ(mover.Person, await w.Org.Unit(w.Dept, third, 1m), date);
        await Imported(w.Org.Source);
        await Imported(w.Org.Source);
        var card = await w.Hr.GetJson($"{Events}/{transfer}");
        Status(card).ShouldBe("awaiting_confirmation");
        card["event"]!["mismatchCode"]!.GetValue<string>().ShouldBe("position_differs");
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-events.mismatch' and payload->>'EventId' = '{transfer}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_event_log where event_id = '{transfer}' and kind = 'mismatch'")).ShouldBeLessThanOrEqualTo(1);

        // Нове місце на цільовій посаді з датою події: збіг; повторний імпорт нічого не змінює (подія вже закрита).
        await w.Org.Employ(mover.Person, await w.Org.Unit(w.Dept, target, 1m), date);
        await Imported(w.Org.Source);
        var closed = await w.Hr.GetJson($"{Events}/{transfer}");
        Status(closed).ShouldBe("done");
        var version = Version(closed);
        var history = closed["history"]!.AsArray().Count;
        await Imported(w.Org.Source);
        var again = await w.Hr.GetJson($"{Events}/{transfer}");
        Version(again).ShouldBe(version);
        again["history"]!.AsArray().Count.ShouldBe(history);

        var salaryCard = await w.Hr.GetJson($"{Events}/{salary}");
        Status(salaryCard).ShouldBe("awaiting_confirmation");
        salaryCard["event"]!["mismatchCode"].ShouldBeNull();
    }
}
