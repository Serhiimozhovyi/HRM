using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts.VeteransFeed;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Veterans.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Ветеранський напрям, PR 2 (ADR-0020, TDD veterans-support «Підказки з військового обліку»): стрічка статусу служби HR Admin з журналом доступу, джоба
/// <c>veterans-military-link</c> (три види підказок, без дублів, курсор), ендпоінти підказок (область, однаковий 404, згода, версія), вхідні, ретенція, тогли й юридичний
/// замок. Усі дані вигадані; кожен тест створює власні підрозділи, користувачів, осіб і записи військового обліку й прибирає створені підказки.
/// </summary>
[Collection("hrm")]
public class VeteransMilitaryLinkTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/veterans";
    private const string TccText = "Вигаданий ТЦК Підказок № 9";
    private const string RefText = "БР-ПІДК-0009";
    private static readonly string[] Toggles = ["hr-military", "veterans.military-link"];
    private DateTimeOffset _started;
    private string _suggestionsBefore = "";
    private string _togglesBefore = "";

    public async ValueTask InitializeAsync()
    {
        // Час застосунку (той самий процес, що й WebApplicationFactory), а не now() БД: created_at пише застосунок.
        _started = DateTimeOffset.UtcNow;
        _suggestionsBefore = await fx.Sql<string>("select coalesce(string_agg(id::text, ','), '') as \"Value\" from veterans.military_suggestion");
        _togglesBefore = await fx.Sql<string>(
            $"select coalesce(string_agg(key || '=' || enabled::text, ','), '') as \"Value\" from settings.feature_toggle where key in ({string.Join(", ", Toggles.Select(t => $"'{t}'"))})");
    }

    public async ValueTask DisposeAsync()
    {
        // Підказки, створені тестом (і, після скидання курсора, — для записів інших тестів за вікно lookback), прибираємо за id: лишаються ті, що були до тесту.
        await fx.Exec($"delete from veterans.military_suggestion where not (id::text = any(string_to_array('{_suggestionsBefore}', ',')))");
        // Тогли повертаємо в стан до тесту, а не примусово вмикаємо.
        foreach (var pair in _togglesBefore.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var (key, enabled) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
            await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = '{key}'");
        }
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'veterans:%' or dedupe_key like 'hr-military.%' or (status = 'pending' and created_at >= '{_started:O}'::timestamptz)");
    }

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private sealed class World : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required StaffingUnit Unit { get; init; }
        public required TestUser CoordinatorUser { get; init; }
        public required ApiClient Coordinator { get; init; }
        public required ApiClient Foreign { get; init; }
        public required ApiClient HrAdmin { get; init; }
        public required ApiClient Hrbp { get; init; }
        public required ApiClient Clerk { get; init; }
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<World> NewWorld()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var org = await OrgData.Create(fx, fileSource: true);
        var dept = await org.Dept($"Підрозділ Підказок {tag}");
        var other = await org.Dept($"Чужий Підказок {tag}");
        var pos = await org.Position($"Оператор Підказок {tag}");
        var unit = await org.Unit(dept, pos, 10m);
        var coordinator = await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, dept.Id);
        return new World
        {
            Org = org, Dept = dept, Unit = unit, CoordinatorUser = coordinator, Coordinator = fx.ClientFor(coordinator),
            Foreign = fx.ClientFor(await fx.CreateUser("veteran_coordinator", ScopeKind.Subtree, other.Id)),
            HrAdmin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null)),
            Hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, dept.Id)),
            Clerk = fx.ClientFor(await fx.CreateUser("military_clerk", ScopeKind.All, null))
        };
    }

    private static async Task<Person> NewPerson(World w)
    {
        var person = await w.Org.Person($"Підказковий{Guid.NewGuid():N}"[..18], "Тест");
        await w.Org.Employ(person, w.Unit, Today().AddDays(-400));
        return person;
    }

    private async Task Import(World w, params MilitaryWorkbook.Row[] rows)
    {
        var response = await w.Clerk.PostFile($"/api/v1/military/import?source={Uri.EscapeDataString(w.Org.Source)}&dryRun=false&confirmDeletes=true",
            MilitaryWorkbook.Build(rows), "m.xlsx");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static MilitaryWorkbook.Row Row(string ext, Person p, string service, string? mobilizedOn = null, string? demobilizedOn = null) =>
        new(ext, p.ExtRef, "liable", service, MobilizedOn: mobilizedOn, DemobilizedOn: demobilizedOn, Tcc: TccText, ReservationRef: RefText);

    private async Task<int> RunJob(Func<IVeteransJobs, Task<int>>? job = null)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await (job ?? (j => j.RunMilitaryLink()))(scope.ServiceProvider.GetRequiredService<IVeteransJobs>());
    }

    /// <summary>Курсор з початку вікна lookback: тест не залежить від того, докуди дочитали попередні запуски.</summary>
    private Task ResetCursor() => fx.Exec("delete from veterans.feed_state where key = 'military'");

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int from {sql}");

    private static async Task<HttpResponseMessage> Send(ApiClient client, string url, object body, string? key = null)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private async Task<Guid> SuggestionOf(Person p) =>
        await fx.Sql<Guid>($"select id as \"Value\" from veterans.military_suggestion where person_id = '{p.Id}' and status = 'open'");

    // ---- Стрічка й джоба ----

    [Fact]
    public async Task Feed_changes_become_three_kinds_of_suggestions_once_with_a_feed_read_row_per_page_and_nothing_without_hr_military()
    {
        await using var w = await NewWorld();
        var demob = await NewPerson(w);
        var mob = await NewPerson(w);
        var withCase = await NewPerson(w);
        var caseId = (await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/cases",
            new { personId = withCase.Id, consentGivenOn = Today().AddDays(-5), category = "veteran", preferredContact = "in_person" })))["id"]!.GetValue<Guid>();

        // Перший знімок: записи створено (вид created у стрічку не йде); другий — мобілізація й демобілізація.
        await Import(w, Row("S1", demob, "mobilized", Iso(Today().AddDays(-200))), Row("S2", mob, "none"), Row("S3", withCase, "mobilized", Iso(Today().AddDays(-300))));
        await Import(w, Row("S1", demob, "demobilized", Iso(Today().AddDays(-200)), Iso(Today().AddDays(-2))), Row("S2", mob, "mobilized", Iso(Today().AddDays(-1))),
            Row("S3", withCase, "demobilized", Iso(Today().AddDays(-300)), Iso(Today().AddDays(-3))));
        var records = new List<Guid>();
        foreach (var p in new[] { demob, mob, withCase })
            records.Add(await fx.Sql<Guid>($"select id as \"Value\" from hradmin.military_record where person_id = '{p.Id}'"));
        string Mine(Person p) => $"veterans.military_suggestion where person_id = '{p.Id}'";

        // Без hr-military стрічка порожня: підказок немає, курсор лишається на початку вікна, журнал не пишеться.
        await ResetCursor();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-military'");
        try
        {
            await RunJob();
            (await Count(Mine(demob))).ShouldBe(0);
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMilitaryServiceFeed>().ListServiceChanges(null, 200);
            page.Items.ShouldBeEmpty();
            page.NextCursor.ShouldBeNull();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-military'"); }
        foreach (var record in records)
            (await Count($"audit.access_log where entity_type = 'military_record' and action = 'feed_read' and entity_id = '{record}'")).ShouldBe(0);

        (await RunJob()).ShouldBeGreaterThanOrEqualTo(3);
        (await fx.Sql<string>($"select kind || '/' || change || '/' || changed_on::text as \"Value\" from {Mine(demob)}")).ShouldBe($"offer_support/demobilized/{Iso(Today().AddDays(-2))}");
        (await fx.Sql<string>($"select kind || '/' || change || '/' || changed_on::text as \"Value\" from {Mine(mob)}")).ShouldBe($"serving/mobilized/{Iso(Today().AddDays(-1))}");
        (await fx.Sql<string>($"select kind || '/' || coalesce(case_id::text, '-') as \"Value\" from {Mine(withCase)}")).ShouldBe($"update_category/{caseId}");
        (await fx.Sql<Guid>($"select department_id as \"Value\" from {Mine(demob)}")).ShouldBe(w.Dept.Id);

        // Кожну сторінку записано в журнал доступу (система, feed_read, id записів військового обліку).
        foreach (var record in records)
            (await Count($"audit.access_log where entity_type = 'military_record' and action = 'feed_read' and entity_id = '{record}' and user_id = 'system'")).ShouldBe(1);

        // Повторний запуск і навіть скинутий курсор не дублюють підказки (унікальний feed_change_id).
        await RunJob();
        await ResetCursor();
        await RunJob();
        foreach (var p in new[] { demob, mob, withCase }) (await Count(Mine(p))).ShouldBe(1);

        // Критерій 11: у підказці й відповіді немає ТЦК, бронювання й реквізитів.
        var columns = await fx.Sql<string>("select string_agg(column_name, ',' order by column_name) as \"Value\" from information_schema.columns where table_schema = 'veterans' and table_name = 'military_suggestion'");
        columns.ShouldNotContain("tcc");
        columns.ShouldNotContain("reserv");
        var list = await w.Coordinator.Get($"{Api}/suggestions");
        list.StatusCode.ShouldBe(HttpStatusCode.OK);
        list.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var text = await list.Content.ReadAsStringAsync();
        text.ShouldNotContain(TccText);
        text.ShouldNotContain(RefText);
        text.ShouldNotContain("reserv", Case.Insensitive);
        text.ShouldNotContain(demob.LastName);
        var items = JsonNode.Parse(text)!["items"]!.AsArray().Where(i => new[] { "offer_support", "serving", "update_category" }.Contains(i!["kind"]!.GetValue<string>())).ToList();
        var mine = items.Where(i => i!["departmentName"]?.GetValue<string>() == w.Dept.Name).ToList();
        mine.Count.ShouldBe(3);
        mine.Single(i => i!["kind"]!.GetValue<string>() == "update_category")!["caseCode"]!.GetValue<long>().ShouldBeGreaterThan(0);
        ((JsonObject)mine[0]!).Select(kv => kv.Key).Order().ToList()
            .ShouldBe(["caseCode", "caseId", "change", "changedOn", "createdAt", "departmentName", "dismissReason", "handledAt", "id", "kind", "status"]);
        var demobId = await SuggestionOf(demob);
        (await Count($"audit.access_log where entity_type = 'veteran_suggestion' and action = 'list' and entity_id = '{demobId}' and user_id = '{w.CoordinatorUser.Id}'")).ShouldBe(1);
    }

    // ---- Ендпоінти ----

    [Fact]
    public async Task Accepting_needs_consent_creates_a_card_from_the_suggestion_updates_the_category_with_a_version_and_a_handled_suggestion_is_409()
    {
        await using var w = await NewWorld();
        var demob = await NewPerson(w);
        var mob = await NewPerson(w);
        var withCase = await NewPerson(w);
        var card = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/cases",
            new { personId = withCase.Id, consentGivenOn = Today().AddDays(-5), category = "veteran", preferredContact = "in_person" }));
        await Import(w, Row("A1", demob, "mobilized", Iso(Today().AddDays(-90))), Row("A2", mob, "none"), Row("A3", withCase, "none"));
        await Import(w, Row("A1", demob, "demobilized", Iso(Today().AddDays(-90)), Iso(Today().AddDays(-1))), Row("A2", mob, "mobilized", Iso(Today())),
            Row("A3", withCase, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var offer = await SuggestionOf(demob);
        var serving = await SuggestionOf(mob);
        var update = await SuggestionOf(withCase);

        // Чужа область і неіснуюча підказка — той самий 404; інші ролі — 403.
        var foreign = await w.Foreign.Post($"{Api}/suggestions/{offer}/dismiss", new { reason = "other" });
        var random = await w.Coordinator.Post($"{Api}/suggestions/{Guid.NewGuid()}/dismiss", new { reason = "other" });
        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Code()).ShouldBe("veteran_suggestion_not_found");
        (await random.Code()).ShouldBe("veteran_suggestion_not_found");
        (await w.Foreign.Post($"{Api}/suggestions/{offer}/person/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        foreach (var client in new[] { w.HrAdmin, w.Hrbp, w.Clerk })
        {
            (await client.Get($"{Api}/suggestions")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Post($"{Api}/suggestions/{offer}/accept", new { consentGivenOn = Today() })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Ім'я — окремою дією, рядок view_person у журналі.
        var person = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/suggestions/{offer}/person/read"));
        person["fullName"]!.GetValue<string>().ShouldContain(demob.LastName);
        (await Count($"audit.access_log where entity_type = 'veteran_suggestion' and entity_id = '{offer}' and action = 'view_person'")).ShouldBe(1);

        // Без дати згоди — 400, картки немає.
        var noConsent = await w.Coordinator.Post($"{Api}/suggestions/{offer}/accept", new { preferredContact = "phone" });
        noConsent.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await noConsent.Content.ReadAsStringAsync());
        (await Count($"veterans.veteran_case where person_id = '{demob.Id}'")).ShouldBe(0);

        var key = $"k{Guid.NewGuid():N}";
        var accepted = await Send(w.Coordinator, $"{Api}/suggestions/{offer}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key);
        accepted.StatusCode.ShouldBe(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        var result = await w.Coordinator.Read<JsonNode>(accepted);
        result["suggestion"]!["status"]!.GetValue<string>().ShouldBe("accepted");
        result["case"]!["source"]!.GetValue<string>().ShouldBe("military_suggestion");
        result["case"]!["category"]!.GetValue<string>().ShouldBe("demobilized");
        var newCase = result["case"]!["id"]!.GetValue<Guid>();
        result["suggestion"]!["caseId"]!.GetValue<Guid>().ShouldBe(newCase);
        // Повтор з тим самим ключем — та сама відповідь; без ключа — 409.
        var replay = await Send(w.Coordinator, $"{Api}/suggestions/{offer}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key);
        replay.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Coordinator.Read<JsonNode>(replay))["case"]!["id"]!.GetValue<Guid>().ShouldBe(newCase);
        var again = await w.Coordinator.Post($"{Api}/suggestions/{offer}/accept", new { consentGivenOn = Today(), preferredContact = "phone" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("veteran_suggestion_handled");
        (await Count($"veterans.veteran_case where person_id = '{demob.Id}'")).ShouldBe(1);

        // serving: категорія за замовчуванням — serving.
        var servingCase = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/suggestions/{serving}/accept",
            new { consentGivenOn = Today(), preferredContact = "in_person", subscribePosts = true }));
        servingCase["case"]!["category"]!.GetValue<string>().ShouldBe("serving");

        // update_category: без версії — 400; застаріла — 409; поточна — категорія змінюється, версія росте.
        (await w.Coordinator.Post($"{Api}/suggestions/{update}/accept", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var stale = await w.Coordinator.Post($"{Api}/suggestions/{update}/accept", new { version = 99 });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Code()).ShouldBe("veteran_case_version_conflict");
        var updated = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/suggestions/{update}/accept", new { version = card["version"]!.GetValue<int>() }));
        updated["case"]!["category"]!.GetValue<string>().ShouldBe("serving");
        updated["case"]!["version"]!.GetValue<int>().ShouldBe(card["version"]!.GetValue<int>() + 1);
        updated["suggestion"]!["status"]!.GetValue<string>().ShouldBe("accepted");

        // Прийняті підказки зникли з відкритих.
        var open = await w.Coordinator.GetJson($"{Api}/suggestions");
        open["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(offer);
        var acceptedList = await w.Coordinator.GetJson($"{Api}/suggestions?status=accepted");
        acceptedList["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(offer);
        (await w.Coordinator.Get($"{Api}/suggestions?status=weird")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Dismissing_needs_a_reason_shows_in_the_inbox_only_for_handlers_and_handled_suggestions_are_purged_after_retention()
    {
        await using var w = await NewWorld();
        var p1 = await NewPerson(w);
        var p2 = await NewPerson(w);
        await Import(w, Row("D1", p1, "none"), Row("D2", p2, "none"));
        await Import(w, Row("D1", p1, "mobilized", Iso(Today())), Row("D2", p2, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var s1 = await SuggestionOf(p1);
        var s2 = await SuggestionOf(p2);

        // Вхідні: лише в того, хто обробляє підказки в області; заголовок без ПІБ і виду.
        var inbox = await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200");
        var keys = inbox["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();
        keys.ShouldContain($"veterans.suggestion:{s1}");
        inbox["items"]!.AsArray().Where(i => i!["key"]!.GetValue<string>().StartsWith("veterans.suggestion:")).Select(i => i!["title"]!.GetValue<string>())
            .ShouldAllBe(t => !t.Contains(p1.LastName) && !t.Contains("мобіл"));
        foreach (var client in new[] { w.Hrbp, w.HrAdmin, w.Clerk, w.Foreign })
            (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>())
                .ShouldNotContain($"veterans.suggestion:{s1}");

        var noReason = await w.Coordinator.Post($"{Api}/suggestions/{s1}/dismiss", new { });
        noReason.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var dismissed = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/suggestions/{s1}/dismiss", new { reason = "not_needed" }));
        dismissed["status"]!.GetValue<string>().ShouldBe("dismissed");
        dismissed["dismissReason"]!.GetValue<string>().ShouldBe("not_needed");
        var twice = await w.Coordinator.Post($"{Api}/suggestions/{s1}/dismiss", new { reason = "other" });
        twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await twice.Code()).ShouldBe("veteran_suggestion_handled");
        (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>())
            .ShouldNotContain($"veterans.suggestion:{s1}");

        // Нова зміна тієї самої особи закриває попередню відкриту підказку як duplicate.
        await Import(w, Row("D1", p1, "demobilized", Iso(Today()), Iso(Today())), Row("D2", p2, "demobilized", Iso(Today()), Iso(Today())));
        await RunJob();
        (await fx.Sql<string>($"select status || '/' || coalesce(dismiss_reason, '-') as \"Value\" from veterans.military_suggestion where id = '{s2}'")).ShouldBe("dismissed/duplicate");
        var s2New = await SuggestionOf(p2);
        s2New.ShouldNotBe(s2);

        // Ретенція (налаштування задано явно, 30 днів): оброблені старші за строк після рішення стираються, свіжі й відкриті лишаються.
        await WithSetting("veterans.suggestion-retention-days", "30", async () =>
        {
            await fx.Exec($"update veterans.military_suggestion set handled_at = now() - interval '31 days' where id in ('{s1}', '{s2}')");
            await RunJob(j => j.RunRetention());
            (await Count($"veterans.military_suggestion where id in ('{s1}', '{s2}')")).ShouldBe(0);
            (await Count($"veterans.military_suggestion where id = '{s2New}'")).ShouldBe(1);
        });
        (await Count($"audit.access_log where entity_type = 'veteran_suggestion' and entity_id = '{s1}'")).ShouldBeGreaterThan(0, "журнал доступу лише на вставку й лишається");
    }

    [Fact]
    public async Task Suggestion_reads_fail_closed_without_the_access_log()
    {
        await using var w = await NewWorld();
        var p = await NewPerson(w);
        await Import(w, Row("F1", p, "none"));
        await Import(w, Row("F1", p, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var id = await SuggestionOf(p);
        await fx.Exec("revoke insert on audit.access_log from hrm_app");
        try
        {
            foreach (var (name, call) in new (string, Func<Task<HttpResponseMessage>>)[]
                     {
                         ("list", () => w.Coordinator.Get($"{Api}/suggestions")),
                         ("person", () => w.Coordinator.Post($"{Api}/suggestions/{id}/person/read")),
                         ("accept", () => w.Coordinator.Post($"{Api}/suggestions/{id}/accept", new { consentGivenOn = Today(), preferredContact = "phone" })),
                         ("dismiss", () => w.Coordinator.Post($"{Api}/suggestions/{id}/dismiss", new { reason = "other" }))
                     })
            {
                var response = await call();
                response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, name);
                var text = await response.Content.ReadAsStringAsync();
                JsonNode.Parse(text)!["code"]!.GetValue<string>().ShouldBe("access_log_unavailable", name);
                text.ShouldNotContain(p.LastName);
            }
            // Стрічка теж не віддає даних без журналу: джоба падає, курсор і підказки не змінюються (нова зміна підказки не отримує).
            var other = await NewPerson(w);
            await fx.Exec("grant select, insert on audit.access_log to hrm_app");
            await Import(w, Row("F2", other, "none"));
            await Import(w, Row("F2", other, "mobilized", Iso(Today())));
            await fx.Exec("revoke insert on audit.access_log from hrm_app");
            var cursorBefore = await fx.Sql<string>("select cursor || '|' || xmin::text as \"Value\" from veterans.feed_state where key = 'military'");
            var suggestionsBefore = await fx.Sql<string>("select coalesce(string_agg(id::text || status, ',' order by id), '') as \"Value\" from veterans.military_suggestion");
            var failed = false;
            try { await RunJob(); }
            catch (Exception) { failed = true; }
            failed.ShouldBeTrue("стрічка без журналу доступу не віддає даних");
            (await fx.Sql<string>("select cursor || '|' || xmin::text as \"Value\" from veterans.feed_state where key = 'military'")).ShouldBe(cursorBefore);
            (await fx.Sql<string>("select coalesce(string_agg(id::text || status, ',' order by id), '') as \"Value\" from veterans.military_suggestion")).ShouldBe(suggestionsBefore);
            (await Count($"veterans.military_suggestion where person_id = '{other.Id}'")).ShouldBe(0);
        }
        finally { await fx.Exec("grant select, insert on audit.access_log to hrm_app"); }
        (await fx.Sql<string>($"select status as \"Value\" from veterans.military_suggestion where id = '{id}'")).ShouldBe("open");
        (await Count($"veterans.veteran_case where person_id = '{p.Id}'")).ShouldBe(0);
    }

    // ---- Тогли й юридичний замок ----

    [Fact]
    public async Task Production_without_the_military_link_approval_refuses_the_toggle_with_409_an_environment_variable_does_not_count_and_the_slice_behaves_as_disabled()
    {
        await using var w = await NewWorld();
        var approvalType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "VeteransFeatureGuard").GetType().Assembly
            .GetType("Hrm.Modules.Veterans.Application.VeteransApproval", throwOnError: true)!;
        bool Linked(object approval) => (bool)approvalType.GetProperty("MilitaryLinkApproved")!.GetValue(approval)!;
        bool Support(object approval) => (bool)approvalType.GetProperty("Approved")!.GetValue(approval)!;

        var empty = new ConfigurationBuilder().Build();
        var denied = Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Production"))!;
        Linked(denied).ShouldBeFalse();
        Linked(Activator.CreateInstance(approvalType, empty, new FakeEnvironment("Testing"))!).ShouldBeTrue();
        var fromEnv = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Veterans:MilitaryLink:Approval"] = "лише змінна" }).Build();
        Linked(Activator.CreateInstance(approvalType, fromEnv, new FakeEnvironment("Production"))!).ShouldBeFalse("лише змінна середовища: висновок має бути у файлі конфігурації");

        // Висновок щодо супроводу не дає права на підказки: потрібен окремий.
        var dir = Directory.CreateTempSubdirectory("hrm-vet-approval-");
        try
        {
            var supportOnly = Path.Combine(dir.FullName, "support.json");
            await File.WriteAllTextAsync(supportOnly, "{\"Veterans\":{\"PersonalSupport\":{\"Approval\":\"Вигаданий висновок 1\"}}}");
            var support = Activator.CreateInstance(approvalType, new ConfigurationBuilder().AddJsonFile(supportOnly).Build(), new FakeEnvironment("Production"))!;
            Support(support).ShouldBeTrue();
            Linked(support).ShouldBeFalse();
            var both = Path.Combine(dir.FullName, "both.json");
            await File.WriteAllTextAsync(both, "{\"Veterans\":{\"PersonalSupport\":{\"Approval\":\"Вигаданий висновок 1\"},\"MilitaryLink\":{\"Approval\":\"Вигаданий висновок 2\"}}}");
            Linked(Activator.CreateInstance(approvalType, new ConfigurationBuilder().AddJsonFile(both).Build(), new FakeEnvironment("Production"))!).ShouldBeTrue();

            var guardType = fx.Factory.Services.GetServices<IFeatureGuard>().Single(g => g.GetType().Name == "VeteransFeatureGuard").GetType();
            var guard = (IFeatureGuard)Activator.CreateInstance(guardType, support)!;
            var refused = await Should.ThrowAsync<Hrm.Platform.Domain.AppException>(() => guard.EnsureCanEnable(VeteransFeatureKeys.MilitaryLink));
            refused.Code.ShouldBe("veterans_military_link_not_approved");
            refused.Status.ShouldBe(409);
            await guard.EnsureCanEnable(VeteransFeatureKeys.Support);

            // Тогл міг бути ввімкнений раніше: без висновку ендпоінти 404, джоба нічого не робить, супровід працює.
            await using var locked = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            {
                services.RemoveAll(approvalType);
                services.AddSingleton(approvalType, support);
            }));
            var client = HrmFixture.ClientOn(locked, w.CoordinatorUser);
            (await client.Get($"{Api}/suggestions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.OK);
            await using (var scope = locked.Services.CreateAsyncScope())
                (await scope.ServiceProvider.GetRequiredService<IVeteransJobs>().RunMilitaryLink()).ShouldBe(0);
        }
        finally { dir.Delete(true); }

        // Тогл вимкнено — ендпоінти 404, джоба нічого не робить.
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'veterans.military-link'");
        try
        {
            (await w.Coordinator.Get($"{Api}/suggestions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await RunJob()).ShouldBe(0);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'veterans.military-link'"); }
    }

    /// <summary>Налаштування на час дії; після — попереднє значення (чи відсутність рядка).</summary>
    private async Task WithSetting(string key, string value, Func<Task> action)
    {
        var before = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        await fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");
        try { await action(); }
        finally
        {
            await fx.Exec(before is null ? $"delete from settings.setting where key = '{key}'" : $"update settings.setting set value = '{before}' where key = '{key}'");
        }
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, T> wrap) where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.RemoveAll<T>();
        services.Add(new ServiceDescriptor(typeof(T), sp => wrap((T)(original.ImplementationFactory?.Invoke(sp)
            ?? original.ImplementationInstance ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))), original.Lifetime));
    }

    /// <summary>Журнал доступу, що перед записом виконує «гонку» (паралельне відхилення підказки між читанням і збереженням).</summary>
    private sealed class RacingLog(Hrm.Modules.Audit.Contracts.IAccessLog inner, Func<string, Guid, string, Task> race) : Hrm.Modules.Audit.Contracts.IAccessLog
    {
        public async Task Record(string entityType, Guid entityId, string action, CancellationToken ct = default)
        {
            await race(entityType, entityId, action);
            await inner.Record(entityType, entityId, action, ct);
        }

        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, CancellationToken ct = default) => inner.RecordMany(entityType, entityIds, action, ct);

        public Task RecordMany(string entityType, IReadOnlyCollection<Guid> entityIds, string action, string? details, CancellationToken ct = default) =>
            inner.RecordMany(entityType, entityIds, action, details, ct);
    }

    private Task Dismissed(Guid suggestion) =>
        fx.Exec($"update veterans.military_suggestion set status = 'dismissed', dismiss_reason = 'other', handled_at = now() where id = '{suggestion}' and status = 'open'");

    private async Task<JsonNode> NewCase(World w, Person p, string category) =>
        await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/cases",
            new { personId = p.Id, consentGivenOn = Today().AddDays(-5), category, preferredContact = "in_person" }));

    // ---- Виправлення після рев'ю ----

    [Fact]
    public async Task A_change_matching_the_case_category_closes_the_older_open_suggestion_without_creating_a_new_one_and_update_category_takes_the_case_department()
    {
        await using var w = await NewWorld();
        var p = await NewPerson(w);
        var card = await NewCase(w, p, "serving");
        var caseId = card["id"]!.GetValue<Guid>();
        // Підрозділ картки відстає від Org (veterans-sync ще не звірив): область update_category — підрозділ картки.
        var cardDept = await w.Org.Dept($"Підрозділ Картки {Guid.NewGuid():N}"[..30]);
        await fx.Exec($"update veterans.veteran_case set department_id = '{cardDept.Id}' where id = '{caseId}'");

        await Import(w, Row("C1", p, "mobilized", Iso(Today().AddDays(-100))));
        await Import(w, Row("C1", p, "demobilized", Iso(Today().AddDays(-100)), Iso(Today().AddDays(-2))));
        await ResetCursor();
        await RunJob();
        var update = await SuggestionOf(p);
        (await fx.Sql<string>($"select kind || '/' || change || '/' || department_id::text as \"Value\" from veterans.military_suggestion where id = '{update}'"))
            .ShouldBe($"update_category/demobilized/{cardDept.Id}");

        // Знову мобілізація: категорія картки (serving) уже відповідає — нової підказки немає, а стара demobilized закрита як duplicate.
        await Import(w, Row("C1", p, "mobilized", Iso(Today().AddDays(-1))));
        await RunJob();
        (await fx.Sql<string>($"select status || '/' || coalesce(dismiss_reason, '-') as \"Value\" from veterans.military_suggestion where id = '{update}'")).ShouldBe("dismissed/duplicate");
        (await Count($"veterans.military_suggestion where person_id = '{p.Id}' and status = 'open'")).ShouldBe(0);
        (await Count($"veterans.military_suggestion where person_id = '{p.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task A_change_committed_behind_the_cursor_is_picked_up_by_the_overlap_re_read_and_known_changes_are_skipped_without_side_effects()
    {
        await using var w = await NewWorld();
        var early = await NewPerson(w);
        var late = await NewPerson(w);
        await Import(w, Row("O1", early, "none"), Row("O2", late, "none"));
        await Import(w, Row("O1", early, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var first = await SuggestionOf(early);
        var cursorAt = await fx.Sql<DateTime>("select max(at) as \"Value\" from hradmin.military_change where kind in ('mobilized', 'demobilized')");

        // Імпорт іншого джерела почався раніше (at — початок транзакції), а закомітився вже після того, як курсор пройшов далі.
        await Import(w, Row("O2", late, "mobilized", Iso(Today())));
        var record = await fx.Sql<Guid>($"select id as \"Value\" from hradmin.military_record where person_id = '{late.Id}'");
        await fx.Exec($"update hradmin.military_change set at = '{cursorAt:O}'::timestamptz - interval '1 hour' where record_id = '{record}' and kind = 'mobilized'");

        // Без перекриття (0 годин) курсор цю зміну минає.
        await WithSetting("veterans.military-link.overlap-hours", "0", async () => await RunJob());
        (await Count($"veterans.military_suggestion where person_id = '{late.Id}'")).ShouldBe(0);

        // З перекриттям (налаштування задано явно) — підхоплює; уже відомі зміни вікна (early) нічого не змінюють: стара підказка відкрита, дубля немає.
        // (Кількість нових не перевіряємо: у вікні є й зміни інших тестів, чиї підказки вони прибрали.)
        await WithSetting("veterans.military-link.overlap-hours", "24", async () => await RunJob());
        (await fx.Sql<string>($"select kind || '/' || status as \"Value\" from veterans.military_suggestion where person_id = '{late.Id}'")).ShouldBe("serving/open");
        (await fx.Sql<string>($"select status as \"Value\" from veterans.military_suggestion where id = '{first}'")).ShouldBe("open");
        (await Count($"veterans.military_suggestion where person_id = '{early.Id}'")).ShouldBe(1);

        // Курсор назад не рухається: стоїть не раніше за останню зміну.
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var feed = scope.ServiceProvider.GetRequiredService<IMilitaryServiceFeed>();
        var saved = feed.CursorTime(await fx.Sql<string>("select cursor as \"Value\" from veterans.feed_state where key = 'military'"));
        saved.ShouldNotBeNull();
        saved.Value.ShouldBeGreaterThanOrEqualTo(new DateTimeOffset(DateTime.SpecifyKind(cursorAt, DateTimeKind.Utc)).AddTicks(-10));
    }

    [Fact]
    public async Task The_feed_pages_by_at_and_id_when_one_import_writes_many_changes_with_the_same_at()
    {
        await using var w = await NewWorld();
        var people = new List<Person>();
        for (var i = 0; i < 5; i++) people.Add(await NewPerson(w));
        await Import(w, people.Select((p, i) => Row($"P{i}", p, "none")).ToArray());
        await Import(w, people.Select((p, i) => Row($"P{i}", p, "mobilized", Iso(Today()))).ToArray());
        var records = string.Join(",", people.Select(p => $"'{p.Id}'"));
        var ours = (await fx.Sql<string>($"select string_agg(c.id::text, ',') as \"Value\" from hradmin.military_change c join hradmin.military_record r on r.id = c.record_id where r.person_id in ({records}) and c.kind = 'mobilized'"))
            .Split(',').Select(Guid.Parse).ToHashSet();
        ours.Count.ShouldBe(5);
        (await fx.Sql<int>($"select count(distinct c.at)::int from hradmin.military_change c join hradmin.military_record r on r.id = c.record_id where r.person_id in ({records}) and c.kind = 'mobilized'"))
            .ShouldBe(1, "один імпорт — один at");
        var at = await fx.Sql<DateTime>($"select min(c.at) as \"Value\" from hradmin.military_change c join hradmin.military_record r on r.id = c.record_id where r.person_id in ({records}) and c.kind = 'mobilized'");

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var feed = scope.ServiceProvider.GetRequiredService<IMilitaryServiceFeed>();
        var cursor = feed.CursorAt(new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).AddTicks(-10));
        var seen = new List<Guid>();
        for (var i = 0; i < 50; i++)
        {
            var page = await feed.ListServiceChanges(cursor, 2);
            page.Items.Count.ShouldBeLessThanOrEqualTo(2);
            seen.AddRange(page.Items.Select(x => x.ChangeId));
            if (page.Items.Count < 2) break;
            cursor = page.NextCursor;
        }
        seen.Where(ours.Contains).Order().ToList().ShouldBe(ours.Order().ToList(), "кожна зміна рівно один раз, межа сторінки всередині одного at");
        seen.Distinct().Count().ShouldBe(seen.Count);
        // ToString контракту не друкує ні особи, ні зміни.
        var sample = (await feed.ListServiceChanges(feed.CursorAt(new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).AddTicks(-10)), 1)).Items.Single();
        sample.ToString().ShouldNotContain(sample.PersonId.ToString());
        sample.ToString().ShouldNotContain(sample.ChangeId.ToString());
        sample.ToString().ShouldNotContain("mobilized");
    }

    [Fact]
    public async Task A_first_run_with_the_feed_off_creates_no_feed_state_and_a_corrupt_cursor_restarts_from_the_lookback_window()
    {
        await using var w = await NewWorld();
        var p = await NewPerson(w);
        await Import(w, Row("K1", p, "none"));
        await Import(w, Row("K1", p, "mobilized", Iso(Today())));

        await ResetCursor();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-military'");
        try
        {
            (await RunJob()).ShouldBe(0);
            (await Count("veterans.feed_state where key = 'military'")).ShouldBe(0, "з вимкненої стрічки новий курсор не зберігається");
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-military'"); }

        // Пошкоджений курсор: джоба не падає щоразу, а починає з вікна lookback.
        await fx.Exec("insert into veterans.feed_state (id, key, cursor, created_at) values (gen_random_uuid(), 'military', 'не-курсор!!', now())");
        await RunJob();
        var cursor = await fx.Sql<string>("select cursor as \"Value\" from veterans.feed_state where key = 'military'");
        cursor.ShouldNotBe("не-курсор!!");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            scope.ServiceProvider.GetRequiredService<IMilitaryServiceFeed>().CursorTime(cursor).ShouldNotBeNull();
        (await Count($"veterans.military_suggestion where person_id = '{p.Id}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Turning_hr_military_off_hides_stored_suggestions_everywhere()
    {
        await using var w = await NewWorld();
        var p = await NewPerson(w);
        await Import(w, Row("H1", p, "none"));
        await Import(w, Row("H1", p, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var id = await SuggestionOf(p);
        (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain($"veterans.suggestion:{id}");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-military'");
        try
        {
            (await w.Coordinator.Get($"{Api}/suggestions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Coordinator.Post($"{Api}/suggestions/{id}/person/read")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Coordinator.Post($"{Api}/suggestions/{id}/accept", new { consentGivenOn = Today(), preferredContact = "phone" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Coordinator.Post($"{Api}/suggestions/{id}/dismiss", new { reason = "other" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Coordinator.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>())
                .ShouldNotContain($"veterans.suggestion:{id}");
            (await RunJob()).ShouldBe(0);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-military'"); }
        (await fx.Sql<string>($"select status as \"Value\" from veterans.military_suggestion where id = '{id}'")).ShouldBe("open");
        (await Count($"veterans.veteran_case where person_id = '{p.Id}'")).ShouldBe(0);
    }

    [Fact]
    public async Task A_suggestion_dismissed_between_load_and_save_answers_409_handled_on_both_accept_paths_and_confirming_the_same_category_writes_history()
    {
        await using var w = await NewWorld();
        var withCase = await NewPerson(w);
        var noCase = await NewPerson(w);
        var same = await NewPerson(w);
        var card = await NewCase(w, withCase, "veteran");
        var caseId = card["id"]!.GetValue<Guid>();
        var sameCard = await NewCase(w, same, "veteran");
        var sameId = sameCard["id"]!.GetValue<Guid>();
        await Import(w, Row("R1", withCase, "none"), Row("R2", noCase, "none"), Row("R3", same, "none"));
        await Import(w, Row("R1", withCase, "mobilized", Iso(Today())), Row("R2", noCase, "mobilized", Iso(Today())), Row("R3", same, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var update = await SuggestionOf(withCase);
        var serving = await SuggestionOf(noCase);
        var confirm = await SuggestionOf(same);

        // Паралельне відхилення між читанням підказки й збереженням: перед рядком view картки (його пишуть і Update, і Create) — хтось відхиляє підказку.
        Guid? target = null;
        await using var racing = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            Decorate<Hrm.Modules.Audit.Contracts.IAccessLog>(services, inner => new RacingLog(inner, async (entity, _, action) =>
            {
                if (entity == "veteran_case" && action == "view" && target is { } t)
                {
                    target = null;
                    await Dismissed(t);
                }
            }))));
        var client = HrmFixture.ClientOn(racing, w.CoordinatorUser);

        target = update;
        var conflict = await client.Post($"{Api}/suggestions/{update}/accept", new { version = card["version"]!.GetValue<int>() });
        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict, await conflict.Content.ReadAsStringAsync());
        (await conflict.Code()).ShouldBe("veteran_suggestion_handled");
        (await fx.Sql<string>($"select category || '/' || version::text as \"Value\" from veterans.veteran_case where id = '{caseId}'"))
            .ShouldBe($"veteran/{card["version"]!.GetValue<int>()}");

        target = serving;
        var created = await client.Post($"{Api}/suggestions/{serving}/accept", new { consentGivenOn = Today(), preferredContact = "phone" });
        created.StatusCode.ShouldBe(HttpStatusCode.Conflict, await created.Content.ReadAsStringAsync());
        (await created.Code()).ShouldBe("veteran_suggestion_handled");
        (await Count($"veterans.veteran_case where person_id = '{noCase.Id}'")).ShouldBe(0, "картка й підказка — одна транзакція");

        // Категорію вже змінили вручну: прийняття не змінює картку (версія та сама), але пише подію category_confirmed.
        var edited = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Put($"{Api}/cases/{sameId}", new { version = sameCard["version"]!.GetValue<int>(), category = "serving" }));
        var version = edited["version"]!.GetValue<int>();
        var accepted = await w.Coordinator.Read<JsonNode>(await w.Coordinator.Post($"{Api}/suggestions/{confirm}/accept", new { version }));
        accepted["suggestion"]!["status"]!.GetValue<string>().ShouldBe("accepted");
        accepted["case"]!["version"]!.GetValue<int>().ShouldBe(version);
        (await Count($"veterans.case_event where case_id = '{sameId}' and kind = 'category_confirmed'")).ShouldBe(1);
    }

    [Fact]
    public async Task Two_simultaneous_accepts_of_one_suggestion_give_one_200_and_one_409_without_a_second_card()
    {
        await using var w = await NewWorld();
        var noCase = await NewPerson(w);
        var withCase = await NewPerson(w);
        var card = await NewCase(w, withCase, "veteran");
        await Import(w, Row("T1", noCase, "none"), Row("T2", withCase, "none"));
        await Import(w, Row("T1", noCase, "mobilized", Iso(Today())), Row("T2", withCase, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var serving = await SuggestionOf(noCase);
        var update = await SuggestionOf(withCase);
        await w.Coordinator.EnsureAntiforgery();

        var both = await Task.WhenAll(
            w.Coordinator.Post($"{Api}/suggestions/{serving}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }),
            w.Coordinator.Post($"{Api}/suggestions/{serving}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }));
        both.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        var loser = both.Single(r => r.StatusCode != HttpStatusCode.OK);
        loser.StatusCode.ShouldBe(HttpStatusCode.Conflict, await loser.Content.ReadAsStringAsync());
        (await loser.Code()).ShouldBe("veteran_suggestion_handled");
        (await Count($"veterans.veteran_case where person_id = '{noCase.Id}'")).ShouldBe(1);

        var version = card["version"]!.GetValue<int>();
        var updates = await Task.WhenAll(
            w.Coordinator.Post($"{Api}/suggestions/{update}/accept", new { version }),
            w.Coordinator.Post($"{Api}/suggestions/{update}/accept", new { version }));
        updates.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        var second = updates.Single(r => r.StatusCode != HttpStatusCode.OK);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await second.Code()).ShouldBeOneOf("veteran_suggestion_handled", "veteran_case_version_conflict");
        (await fx.Sql<string>($"select category || '/' || version::text as \"Value\" from veterans.veteran_case where id = '{card["id"]!.GetValue<Guid>()}'"))
            .ShouldBe($"serving/{version + 1}");

        // Прийняття проти відхилення: рівно одне рішення.
        var p3 = await NewPerson(w);
        await Import(w, Row("T3", p3, "none"));
        await Import(w, Row("T3", p3, "mobilized", Iso(Today())));
        await RunJob();
        var third = await SuggestionOf(p3);
        var race = await Task.WhenAll(
            w.Coordinator.Post($"{Api}/suggestions/{third}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }),
            w.Coordinator.Post($"{Api}/suggestions/{third}/dismiss", new { reason = "other" }));
        race.Count(r => r.StatusCode == HttpStatusCode.OK).ShouldBe(1);
        (await race.Single(r => r.StatusCode != HttpStatusCode.OK).Code()).ShouldBe("veteran_suggestion_handled");
        var status = await fx.Sql<string>($"select status as \"Value\" from veterans.military_suggestion where id = '{third}'");
        (await Count($"veterans.veteran_case where person_id = '{p3.Id}'")).ShouldBe(status == "accepted" ? 1 : 0);
    }

    [Fact]
    public async Task A_keyed_accept_logs_views_before_replay_only_when_a_stored_response_exists_including_a_stored_409_with_the_existing_case()
    {
        await using var w = await NewWorld();
        var p = await NewPerson(w);
        var q = await NewPerson(w);
        await Import(w, Row("L1", p, "none"), Row("L2", q, "none"));
        await Import(w, Row("L1", p, "mobilized", Iso(Today())), Row("L2", q, "mobilized", Iso(Today())));
        await ResetCursor();
        await RunJob();
        var id = await SuggestionOf(p);
        var other = await SuggestionOf(q);
        string Views(string entity, Guid entityId) => $"audit.access_log where entity_type = '{entity}' and entity_id = '{entityId}' and action = 'view' and user_id = '{w.CoordinatorUser.Id}'";

        // Новий ключ, відповіді ще немає: рядок view підказки пише лише обробник (один), фільтр — нічого.
        var key = $"k{Guid.NewGuid():N}";
        (await Send(w.Coordinator, $"{Api}/suggestions/{id}/accept", new { preferredContact = "phone" }, key)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Count(Views("veteran_suggestion", id))).ShouldBe(1);

        var ok = await Send(w.Coordinator, $"{Api}/suggestions/{id}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key);
        ok.StatusCode.ShouldBe(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var caseId = (await w.Coordinator.Read<JsonNode>(ok))["case"]!["id"]!.GetValue<Guid>();
        var suggestionViews = await Count(Views("veteran_suggestion", id));
        var caseViews = await Count(Views("veteran_case", caseId));

        // Повтор збереженої 200: рядки view підказки й картки — до відповіді.
        var replay = await Send(w.Coordinator, $"{Api}/suggestions/{id}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key);
        replay.Headers.GetValues("Idempotency-Replayed").ShouldContain("true");
        (await Count(Views("veteran_suggestion", id))).ShouldBe(suggestionViews + 1);
        (await Count(Views("veteran_case", caseId))).ShouldBe(caseViews + 1);

        // Збережена 409 veteran_case_exists з existingCaseId: повтор пише view тієї картки (координатор її бачить).
        var manual = (await NewCase(w, q, "veteran"))["id"]!.GetValue<Guid>();
        var key2 = $"k{Guid.NewGuid():N}";
        var exists = await Send(w.Coordinator, $"{Api}/suggestions/{other}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key2);
        exists.StatusCode.ShouldBe(HttpStatusCode.Conflict, await exists.Content.ReadAsStringAsync());
        JsonNode.Parse(await exists.Content.ReadAsStringAsync())!["existingCaseId"]!.GetValue<Guid>().ShouldBe(manual);
        var manualViews = await Count(Views("veteran_case", manual));
        var again = await Send(w.Coordinator, $"{Api}/suggestions/{other}/accept", new { consentGivenOn = Today(), preferredContact = "phone" }, key2);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        again.Headers.GetValues("Idempotency-Replayed").ShouldContain("true");
        (await Count(Views("veteran_case", manual))).ShouldBe(manualViews + 1);
    }

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Hrm.Tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
