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
    private string _started = "";

    public async ValueTask InitializeAsync() => _started = await fx.Sql<string>("select now()::text");

    public async ValueTask DisposeAsync()
    {
        // Підказки, створені тестом (і, після скидання курсора, — для записів інших тестів за вікно lookback), прибираємо; інші тести від них не залежать.
        await fx.Exec($"delete from veterans.military_suggestion where created_at >= '{_started}'::timestamptz");
        await fx.Exec("update settings.feature_toggle set enabled = true where key in ('hr-military', 'veterans.military-link')");
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'veterans:%' or dedupe_key like 'hr-military.%' or (status = 'pending' and created_at >= '{_started}'::timestamptz)");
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

        // Ретенція: оброблені старші за 90 днів після рішення стираються, свіжі й відкриті лишаються.
        await fx.Exec($"update veterans.military_suggestion set handled_at = now() - interval '91 days' where id in ('{s1}', '{s2}')");
        await RunJob(j => j.RunRetention());
        (await Count($"veterans.military_suggestion where id in ('{s1}', '{s2}')")).ShouldBe(0);
        (await Count($"veterans.military_suggestion where id = '{s2New}'")).ShouldBe(1);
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
            // Стрічка теж не віддає даних без журналу: джоба падає, курсор і підказки не змінюються.
            await ResetCursor();
            var failed = false;
            try { await RunJob(); }
            catch (Exception) { failed = true; }
            failed.ShouldBeTrue("стрічка без журналу доступу не віддає даних");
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

    private sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Hrm.Tests";
        public string ContentRootPath { get; set; } = "/";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
