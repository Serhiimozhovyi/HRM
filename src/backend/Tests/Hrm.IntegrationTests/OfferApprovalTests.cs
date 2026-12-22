using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Погодження оферу (TDD offer-approval, PR 2): паралельні кроки керівника вакансії, C&amp;B і HRBP (за правилом підрозділу), повернення, скасування,
/// вхідні й сповіщення без суми. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public partial class OfferApprovalTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/recruiting";

    // Тогл за замовчуванням вимкнено в прогоні (Infrastructure.EnableAllToggles): він забороняє «Прийнятий» без оферу в чужих сценаріях.
    public async ValueTask InitializeAsync() => await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.offer'");
    public async ValueTask DisposeAsync() => await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'");
    private const decimal Salary = 46239m;

    private sealed record Setup(Slice1Scenario S, Guid Vacancy, Guid Application, ApiClient Cnb, TestUser CnbUser)
    {
        public string Offer => $"{Api}/applications/{Application}/offer";
    }

    private async Task<Setup> Arrange(bool toOfferStage = true)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Погоджувальний{s.Tag} Кандидат");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        if (toOfferStage) await s.MoveOk(s.RecruiterEast, application, "offer", sendLetter: false);
        var cnb = await fx.CreateUser("cnb", ScopeKind.Subtree, s.Org.Sales);
        var setup = new Setup(s, vacancy, application, fx.ClientFor(cnb), cnb);
        await Fill(setup);
        return setup;
    }

    private static async Task Fill(Setup a, int probation = 3) => (await a.S.Hr.Put(a.Offer,
        new { startDate = "2030-02-04", salaryAmount = Salary, probationMonths = probation, conditions = "Графік 5/2", respondBy = "2030-01-28" })).EnsureSuccessStatusCode();

    private static async Task<JsonNode> View(ApiClient client, Setup a) => await client.Read<JsonNode>(await client.Get(a.Offer));

    private static JsonNode Step(JsonNode view, string kind) => view["steps"]!.AsArray()
        .Single(x => x!["kind"]!.GetValue<string>() == kind && x["offerId"]!.GetValue<Guid>() == view["current"]!["id"]!.GetValue<Guid>())!;

    private static async Task<HttpResponseMessage> Decide(ApiClient client, Setup a, string kind, bool approve, string? comment = null)
    {
        var step = Step(await View(a.S.Hr, a), kind)["id"]!.GetValue<Guid>();
        return await client.Post($"{a.Offer}/decision", new { stepId = step, approve, comment });
    }

    private static async Task Fails(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        body.ShouldContain(code);
    }

    private static async Task Submit(Setup a) => (await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { })).EnsureSuccessStatusCode();

    private static async Task<bool> InInbox(ApiClient client, Setup a) =>
        (await client.Read<JsonNode>(await client.Get("/api/v1/manager/inbox"))).ToJsonString().Contains($"/recruiting/offers/{a.Application}");

    [Fact]
    public async Task Manager_and_cnb_approve_in_parallel_and_nobody_else_can()
    {
        var started = DateTimeOffset.UtcNow;
        var a = await Arrange();
        await Submit(a);
        await fx.Drain();

        // Крок видно у вхідних лише тому, хто може його вирішити: інший керівник того самого підрозділу й HRBP його не мають.
        var otherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, a.S.Org.Sales));
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, a.S.Org.Sales));
        (await InInbox(a.S.Manager, a)).ShouldBeTrue();
        (await InInbox(a.Cnb, a)).ShouldBeTrue();
        (await InInbox(otherManager, a)).ShouldBeFalse();
        (await InInbox(hrbp, a)).ShouldBeFalse();

        (await Decide(otherManager, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Decide(hrbp, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Decide(a.S.Manager, a, "salary", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Decide(a.Cnb, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Decide(a.S.RecruiterEast, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Поки триває погодження, умови не змінюються.
        await Fails(await a.S.Hr.Put(a.Offer, new { probationMonths = 1 }), HttpStatusCode.Conflict, "offer_not_draft");

        (await a.Cnb.Read<JsonNode>(await Decide(a.Cnb, a, "salary", true)))["status"]!.GetValue<string>().ShouldBe("on_approval");
        await Fails(await Decide(a.Cnb, a, "salary", true), HttpStatusCode.Conflict, "offer_step_closed");
        (await a.S.Manager.Read<JsonNode>(await Decide(a.S.Manager, a, "manager", true, "Згоден")))["status"]!.GetValue<string>().ShouldBe("approved");
        await fx.Drain();

        var view = await View(a.S.RecruiterEast, a);
        view["current"]!["status"]!.GetValue<string>().ShouldBe("approved");
        view["current"]!["salaryAmount"].ShouldBeNull();
        view["canEdit"]!.GetValue<bool>().ShouldBeFalse();
        Step(view, "manager")["comment"]!.GetValue<string>().ShouldBe("Згоден");
        Step(view, "manager")["decidedByName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        (await InInbox(a.Cnb, a)).ShouldBeFalse();

        // Сповіщення: погоджувачам — запит, рекрутеру й керівнику — «погоджено»; суми немає ніде, навіть у запусках процесів.
        async Task<string> Codes(Guid user) => await fx.Sql<string>(
            $"select coalesce(string_agg(dedupe_key, ' '), '') as \"Value\" from notify.inbox_item where user_id = '{user}' and dedupe_key like 'recruiting.offer%'");
        (await Codes(a.CnbUser.Id)).ShouldContain("approval-requested");
        (await Codes(a.S.ManagerUser.Id)).ShouldContain("approval-requested");
        (await Codes(a.S.ManagerUser.Id)).ShouldContain("recruiting.offer.approved");
        (await Codes(a.S.RecruiterEastUser.Id)).ShouldContain("recruiting.offer.approved");
        foreach (var source in new[]
                 {
                     $"select coalesce(string_agg(payload::text, '|'), '') as \"Value\" from platform.outbox_message where created_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(changes::text, '|'), '') as \"Value\" from audit.change_log where occurred_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(r::text, '|'), '') as \"Value\" from proc.process_run r where created_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(e::text, '|'), '') as \"Value\" from notify.email_outbox e where created_at >= '{started:O}'::timestamptz",
                     $"select coalesce(string_agg(i::text, '|'), '') as \"Value\" from notify.inbox_item i where created_at >= '{started:O}'::timestamptz"
                 })
            (await fx.Sql<string>(source)).ShouldNotContain("46239", customMessage: source);
    }

    [Fact]
    public async Task Return_closes_the_other_steps_and_a_new_version_starts_over()
    {
        var a = await Arrange();
        await Submit(a);
        await fx.Drain();
        (await Decide(a.S.Manager, a, "manager", true)).EnsureSuccessStatusCode();
        await Fails(await Decide(a.Cnb, a, "salary", false), HttpStatusCode.BadRequest, "comment");
        (await a.Cnb.Read<JsonNode>(await Decide(a.Cnb, a, "salary", false, "Оклад вищий за вилку")))["status"]!.GetValue<string>().ShouldBe("returned");
        await fx.Drain();

        await Fill(a, probation: 2);
        var draft = await View(a.S.RecruiterEast, a);
        draft["current"]!["version"]!.GetValue<int>().ShouldBe(2);
        draft["current"]!["status"]!.GetValue<string>().ShouldBe("draft");
        draft["steps"]!.AsArray().Single(x => x!["status"]!.GetValue<string>() == "rejected")!["comment"]!.GetValue<string>().ShouldBe("Оклад вищий за вилку");

        // Погодження версії 1 на версію 2 не переноситься (БВ-ОФ-3).
        await Submit(a);
        Step(await View(a.S.Hr, a), "manager")["status"]!.GetValue<string>().ShouldBe("pending");

        // Повернення першим закриває ще не вирішений крок і його запуск.
        (await Decide(a.S.Manager, a, "manager", false, "Інша дата виходу")).EnsureSuccessStatusCode();
        await fx.Drain();
        var returned = await View(a.S.Hr, a);
        Step(returned, "salary")["status"]!.GetValue<string>().ShouldBe("cancelled");
        await Fails(await Decide(a.Cnb, a, "salary", true), HttpStatusCode.Conflict, "offer_step_closed");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from proc.process_run r join recruit.offer_approval_step s on s.id = r.correlation_id join recruit.offer o on o.id = s.offer_id where o.application_id = '{a.Application}' and r.status in ('starting', 'running')"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task Hrbp_step_follows_the_nearest_department_rule()
    {
        var a = await Arrange();
        var hrbpUser = await fx.CreateUser("hrbp", ScopeKind.Subtree, a.S.Org.Sales);
        var hrbp = fx.ClientFor(hrbpUser);
        // Правило вищого підрозділу діє на підлеглий; змінює лише той, хто погоджує заявки на підбір.
        await fx.Exec($"insert into recruit.offer_department_rule (id, department_id, hrbp_approval, created_at) values (gen_random_uuid(), '{a.S.Org.Sales}', true, now())");
        var rules = $"{Api}/vacancies/{a.Vacancy}/offer-rules";
        var inherited = await a.S.Hr.Read<JsonNode>(await a.S.Hr.Get(rules));
        inherited["hrbpApproval"]!.GetValue<bool>().ShouldBeTrue();
        inherited["inherited"]!.GetValue<bool>().ShouldBeTrue();
        (await a.S.RecruiterEast.Put(rules, new { hrbpApproval = false })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await Submit(a);
        (await InInbox(hrbp, a)).ShouldBeTrue();
        (await Decide(a.S.Manager, a, "hrbp", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Рішення працює й до доставки подій (запуск створюється на вимогу).
        (await Decide(a.S.Manager, a, "manager", true)).EnsureSuccessStatusCode();
        (await Decide(a.Cnb, a, "salary", true)).EnsureSuccessStatusCode();
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("on_approval");
        (await hrbp.Read<JsonNode>(await Decide(hrbp, a, "hrbp", true)))["status"]!.GetValue<string>().ShouldBe("approved");
        await fx.Drain();
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("approved");

        // Власне правило підрозділу сильніше за успадковане.
        var own = await a.S.Hr.Read<JsonNode>(await a.S.Hr.Put(rules, new { hrbpApproval = false }));
        own["inherited"]!.GetValue<bool>().ShouldBeFalse();
        (await a.S.Hr.Read<JsonNode>(await a.S.Hr.Get(rules)))["hrbpApproval"]!.GetValue<bool>().ShouldBeFalse();
        // Повернення до значення вищого підрозділу прибирає власне правило.
        (await a.S.Hr.Read<JsonNode>(await a.S.Hr.Put(rules, new { hrbpApproval = true })))["inherited"]!.GetValue<bool>().ShouldBeTrue();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.offer_department_rule d join recruit.vacancy v on v.department_id = d.department_id where v.id = '{a.Vacancy}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Submit_needs_the_offer_stage_full_terms_and_an_approver()
    {
        var a = await Arrange(toOfferStage: false);
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { }), HttpStatusCode.Conflict, "offer_stage_required");
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "offer", sendLetter: false);

        await a.S.Hr.Put(a.Offer, new { startDate = "2030-02-04", respondBy = "2030-01-28", clearSalary = true });
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { }), HttpStatusCode.UnprocessableEntity, "offer_incomplete");
        await a.S.Hr.Put(a.Offer, new { startDate = "2030-02-04", respondBy = "2020-01-28", salaryAmount = Salary });
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { }), HttpStatusCode.UnprocessableEntity, "offer_respond_by_passed");
        await Fill(a);
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { rowVersion = 1 }), HttpStatusCode.Conflict, "concurrent_update");
        (await a.S.Manager.Post($"{a.Offer}/submit", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await fx.Exec($"update access.\"user\" set is_active = false where id = '{a.S.ManagerUser.Id}'");
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { }), HttpStatusCode.Conflict, "offer_no_approver");
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("draft");
    }

    [Fact]
    public async Task Submitter_cannot_approve_and_lost_result_is_applied_by_the_event()
    {
        var a = await Arrange();
        // Той самий користувач веде добір і має роль C&B: власний офер не погоджує, у вхідних його немає.
        await fx.AddRole(a.S.RecruiterEastUser, "cnb", ScopeKind.Subtree, a.S.Org.Sales);
        await Submit(a);
        (await InInbox(a.S.RecruiterEast, a)).ShouldBeFalse();
        await Fails(await Decide(a.S.RecruiterEast, a, "salary", true), HttpStatusCode.Conflict, "self_approval");
        await fx.Drain();

        // Збій між Processes і Recruiting: запуск завершено, крок — ні. Подія довершує рішення.
        (await Decide(a.S.Manager, a, "manager", true)).EnsureSuccessStatusCode();
        await fx.Exec($"update recruit.offer_approval_step s set status = 'pending', decided_by = null, decided_at = null from recruit.offer o where o.id = s.offer_id and o.application_id = '{a.Application}' and s.kind = 'manager'");
        await fx.Drain();
        Step(await View(a.S.Hr, a), "manager")["status"]!.GetValue<string>().ShouldBe("approved");
    }

    [Fact]
    public async Task Rejecting_the_candidate_or_cancelling_closes_the_approval()
    {
        var a = await Arrange();
        await Submit(a);
        await fx.Drain();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "rejected", sendLetter: false, rejectReason: "Відмовився");
        await fx.Drain();
        var closed = await View(a.S.Hr, a);
        closed["current"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        closed["steps"]!.AsArray().ShouldAllBe(x => x!["status"]!.GetValue<string>() == "cancelled");
        (await InInbox(a.Cnb, a)).ShouldBeFalse();

        var b = await Arrange();
        await Submit(b);
        (await b.S.RecruiterEast.Post($"{b.Offer}/cancel")).EnsureSuccessStatusCode();
        // Подія про подання доставлена вже після скасування: запусків не з'являється.
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.offer_approval_step s join recruit.offer o on o.id = s.offer_id where o.application_id = '{b.Application}' and s.process_run_id is not null")).ShouldBe(0);
        await Fails(await Decide(b.Cnb, b, "salary", true), HttpStatusCode.Conflict, "offer_step_closed");
    }

    [Fact]
    public async Task Hrbp_who_authored_the_requisition_does_not_close_the_manager_step()
    {
        var a = await Arrange();
        var hrbpUser = await fx.CreateUser("hrbp", ScopeKind.Subtree, a.S.Org.Sales);
        var hrbp = fx.ClientFor(hrbpUser);
        await Submit(a);
        await fx.Exec($"update recruit.requisition r set created_by = '{hrbpUser.Id}' from recruit.vacancy v where v.requisition_id = r.id and v.id = '{a.Vacancy}'");
        (await InInbox(hrbp, a)).ShouldBeFalse();
        (await Decide(hrbp, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Approver_who_is_also_a_hiring_manager_opens_and_decides_the_offer()
    {
        var a = await Arrange();
        await fx.AddRole(a.CnbUser, "hiring_manager", ScopeKind.Subtree, a.S.Org.Sales);
        var both = fx.ClientFor(a.CnbUser);
        await Submit(a);
        (await InInbox(both, a)).ShouldBeTrue();
        (await both.Get(a.Offer)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Decide(both, a, "salary", true)).EnsureSuccessStatusCode();
        (await Decide(both, a, "manager", true)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Leaving_the_offer_stage_pauses_the_approval_and_hiring_closes_it()
    {
        var a = await Arrange();
        await Submit(a);
        await fx.Drain();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "manager_interview", sendLetter: false);
        (await InInbox(a.Cnb, a)).ShouldBeFalse();
        await Fails(await Decide(a.Cnb, a, "salary", true), HttpStatusCode.Conflict, "offer_stage_required");
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "offer", sendLetter: false);
        (await InInbox(a.Cnb, a)).ShouldBeTrue();

        // Для вакансії з усним офером блок «Прийнятий» вимкнено (Q-303): незавершений раунд закривається разом із прийомом.
        (await a.S.Hr.Put($"{Api}/vacancies/{a.Vacancy}/offer-rules", new { hrbpApproval = false, offerRequired = false })).EnsureSuccessStatusCode();
        await a.S.MoveOk(a.S.RecruiterEast, a.Application, "hired", sendLetter: false);
        await fx.Drain();
        (await View(a.S.Hr, a))["current"]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from proc.process_run r join recruit.offer_approval_step s on s.id = r.correlation_id join recruit.offer o on o.id = s.offer_id where o.application_id = '{a.Application}' and r.status in ('starting', 'running')"))
            .ShouldBe(0);
    }
}
