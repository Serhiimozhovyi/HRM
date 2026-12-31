using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Переведення від запиту до доступів (БВ-2): крок C&amp;B перед погодженням, коли змінюється оклад, і задача ІТ «змінити доступи» після наказу. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrTransferFlowTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private const string Events = "/api/v1/hr-events";

    private object Form(World w, decimal? salary = 42000.5m, int inDays = 10) =>
        new { targetDepartmentId = w.Other.Id, targetPositionId = w.Pos.Id, effectiveDate = Today().AddDays(inDays), newSalary = salary, justification = "Вигадане обґрунтування" };

    private async Task<Guid> SentRaw(World w, object form, string type = "transfer")
    {
        var draft = await Create(w.Manager, type, form, (await NewEmployee(w)).Employment.Id);
        return IdOf(await Submit(w.Manager, IdOf(draft)));
    }

    private static Task<HttpResponseMessage> Review(ApiClient client, Guid id, bool confirm, string? comment = null) =>
        client.Post($"{Api}/{id}/pay-review", new { confirm, comment });

    private static async Task Problem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, text);
        text.ShouldContain(code);
    }

    [Fact]
    public async Task Transfer_with_new_salary_is_approved_only_after_cnb_confirms_it()
    {
        await using var w = await NewWorld();
        var id = await SentRaw(w, Form(w));
        (await Card(w.Manager, id))["payReview"]!["state"]!.GetValue<string>().ShouldBe("pending");
        (await InboxKeys(w.Cnb)).ShouldContain($"hr-requests.pay-review:{id}");
        await Problem(await Decide(w.Hr, id, true), HttpStatusCode.Conflict, "pay_review_required");

        // Кадровик, HRBP і керівник кроку C&B не мають; C&B чужого підрозділу запиту не бачить.
        (await Review(w.Hr, id, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Review(w.Manager, id, true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var foreign = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, w.Other.Id));
        await Problem(await Review(foreign, id, true), HttpStatusCode.NotFound, "request_not_found");

        // Незгода потребує пояснення, блокує погодження; пояснення бачить HR, а керівник — лише стан.
        await Problem(await Review(w.Cnb, id, false), HttpStatusCode.UnprocessableEntity, "comment_required");
        (await Review(w.Cnb, id, false, "Вигадане пояснення C&B")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Problem(await Decide(w.Hr, id, true), HttpStatusCode.Conflict, "pay_review_declined");
        (await Card(w.Hr, id))["payReview"]!["comment"]!.GetValue<string>().ShouldBe("Вигадане пояснення C&B");
        var mine = await Card(w.Manager, id);
        mine["payReview"]!["state"]!.GetValue<string>().ShouldBe("declined");
        mine.ToJsonString().ShouldNotContain("Вигадане пояснення C");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request where id = '{id}' and pay_review_comment like '%Вигадане%'")).ShouldBe(0);
        (await InboxKeys(w.Cnb)).ShouldNotContain($"hr-requests.pay-review:{id}");

        // Передумав і підтвердив: погоджує інша людина, не він сам.
        (await Review(w.Cnb, id, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Problem(await Decide(w.Cnb, id, true), HttpStatusCode.Conflict, "pay_review_same_person");
        (await Decide(w.Hr, id, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await Problem(await Review(w.Cnb, id, false, "Пізно"), HttpStatusCode.Conflict, "invalid_status");
        (await Card(w.Hr, id))["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>()).ShouldContain("pay_confirmed");
    }

    [Fact]
    public async Task Pay_review_is_needed_only_for_transfer_with_salary_and_never_blocks_rejection()
    {
        await using var w = await NewWorld();
        var noSalary = await SentRaw(w, Form(w, null));
        (await Card(w.Hr, noSalary))["payReview"].ShouldBeNull();
        await Problem(await Review(w.Cnb, noSalary, true), HttpStatusCode.Conflict, "pay_review_not_needed");
        (await Decide(w.Hr, noSalary, true)).StatusCode.ShouldBe(HttpStatusCode.OK);

        var salaryChange = await SentRaw(w, SalaryForm(), "salary_change");
        (await Card(w.Cnb, salaryChange))["payReview"].ShouldBeNull();

        var rejected = await SentRaw(w, Form(w));
        (await Decide(w.Hr, rejected, false, "Вигадана відмова")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var off = await SentRaw(w, Form(w));
        await WithToggleOff("hr-requests.pay-review", async () =>
        {
            (await Review(w.Cnb, off, true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Decide(w.Hr, off, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        });
    }

    [Fact]
    public async Task Approver_sees_before_the_decision_that_the_target_position_has_no_free_rate()
    {
        await using var w = await NewWorld();
        var id = await SentRaw(w, Form(w, null));
        async Task<List<string>> Warnings(ApiClient client) => (await Card(client, id))["warnings"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        // Посади немає в штатному розкладі цільового підрозділу.
        (await Warnings(w.Hr)).ShouldBe(["position_not_in_department"]);
        // Є посада з вільною ставкою — попереджень немає.
        var unit = await w.Org.Unit(w.Other, w.Pos, 1m);
        (await Warnings(w.Hr)).ShouldBeEmpty();
        // Ставку зайняли: HR бачить до рішення, керівник — ні; погодити це не заважає.
        await w.Org.Employ((await NewEmployee(w)).Person, unit, Today().AddDays(-5));
        (await Warnings(w.Hr)).ShouldBe(["staffing_unit_occupied"]);
        (await Warnings(w.Manager)).ShouldBeEmpty();
        (await Decide(w.Hr, id, true)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Warnings(w.Hr)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Registered_transfer_order_gives_it_a_task_to_change_access()
    {
        var was = await fx.Sql<bool>("select enabled as \"Value\" from settings.feature_toggle where key = 'hr-events'");
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-events'");
        try { await AccessTask(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {was.ToString().ToLowerInvariant()} where key = 'hr-events'"); }
    }

    private async Task AccessTask()
    {
        await using var w = await NewWorld();
        var itUser = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var it = fx.ClientFor(itUser);
        var foreignIt = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, (await w.Org.Dept("Третій Запитів")).Id));
        var e = await NewEmployee(w);
        await w.Hr.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Events)
        {
            Content = JsonContent.Create(new
            {
                kind = "transfer", personId = e.Person.Id, employmentId = e.Employment.Id, effectiveDate = Today(), targetDepartmentId = w.Other.Id, targetPositionId = w.Pos.Id
            }, options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var response = await w.Hr.Http.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var card = await w.Hr.Read<JsonNode>(response);
        var id = card["event"]!["id"]!.GetValue<Guid>();
        async Task<JsonNode> Step(string code, object body)
        {
            var r = await w.Hr.Post($"{Events}/{id}/steps/{code}", body);
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            return card = await w.Hr.Read<JsonNode>(r);
        }
        uint V() => card["version"]!.GetValue<uint>();
        object Order() => new { version = V(), reference = "П-77", referenceDate = Today() };

        (await Step("prepare/complete", new { version = V() }))["accessChange"].ShouldBeNull();
        (await Open(it)).ShouldNotContain(id);
        (await Step("onec/complete", Order()))["accessChange"]!["status"]!.GetValue<string>().ShouldBe("open");
        // Помилковий наказ повернули — задачі немає; внесли знову — вона знову є, одна.
        (await Step("onec/reopen", new { version = V() }))["accessChange"].ShouldBeNull();
        (await Open(it)).ShouldNotContain(id);
        await Step("onec/complete", Order());

        var item = (await it.GetJson("/api/v1/access-changes"))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;
        item["personName"]!.GetValue<string>().ShouldContain("Підлеглий");
        item["targetDepartmentName"]!.GetValue<string>().ShouldBe(w.Other.Name);
        item.ToJsonString().ShouldNotContain("П-77");
        (await InboxKeys(it)).ShouldContain($"hr-events.access-change:{id}");
        await fx.Drain();
        // Помилковий наказ повертали: строк той самий, тож повідомлення одне.
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where user_id = '{itUser.Id}' and dedupe_key like 'hr-events.access-change:{id}:%' and link = '/hr-events/access'")).ShouldBe(1);
        // Кадровик веде подію: стан бачить у картці, зайвої вхідної не має. Чужий ІТ не бачить нічого, керівник не має дозволу.
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-events.access-change:{id}");
        (await Open(foreignIt)).ShouldNotContain(id);
        var version = item["version"]!.GetValue<uint>();
        await Problem(await foreignIt.Post($"/api/v1/access-changes/{id}/done", new { version }), HttpStatusCode.NotFound, "access_change_not_found");
        (await w.Manager.Get("/api/v1/access-changes")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await it.Get($"{Events}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await it.Post($"/api/v1/access-changes/{id}/done", new { version })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await it.Post($"/api/v1/access-changes/{id}/done", new { version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Open(it)).ShouldNotContain(id);
        card = await w.Hr.GetJson($"{Events}/{id}");
        card["accessChange"]!["status"]!.GetValue<string>().ShouldBe("done");
        card["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>()).ShouldContain("access_changed");

        await WithToggleOff("hr-events.access-changes", async () =>
            (await it.Get("/api/v1/access-changes")).StatusCode.ShouldBe(HttpStatusCode.NotFound));
    }

    private static async Task<List<Guid>> Open(ApiClient client) =>
        (await client.GetJson("/api/v1/access-changes?limit=100"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();
}
