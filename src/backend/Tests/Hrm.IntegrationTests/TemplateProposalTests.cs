using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Пропозиції керівника до планів адаптації (БВ-3, Q-370): права, рішення кадровика, тогл. Дані вигадані.</summary>
public partial class OnboardingTests
{
    private const string Proposals = "/api/v1/onboarding/template-proposals";

    private static object Proposal(Guid department, params string[] titles) => new
    {
        departmentId = department, comment = "Бракує вигаданого спецодягу",
        items = titles.Select(t => new { phase = "preboarding", category = "equipment", title = t, assigneeKind = "role", assigneeRole = "it_admin", offsetDays = (int?)-2, requiresApproval = false }).ToArray()
    };

    private static string? Stamp(JsonNode card) => card["currentStamp"]?.GetValue<string>();

    private static Guid ProposalId(JsonNode card) => card["proposal"]!["id"]!.GetValue<Guid>();

    [Fact]
    public async Task Manager_proposal_changes_only_the_template_of_that_department_after_hr_accepts()
    {
        var s = await Slice1Scenario.Create(fx);
        var defaults = await fx.Sql<int>("select count(*)::int from onboard.checklist_item i join onboard.checklist_template t on t.id = i.template_id where t.is_default and t.process = 'onboarding'");
        var before = await s.Manager.Read<JsonNode>(await s.Manager.Get($"{Proposals}/base?departmentId={s.Org.East}"));
        before["isDefault"]!.GetValue<bool>().ShouldBeTrue();

        var created = await s.Manager.Read<JsonNode>(await s.Manager.Post(Proposals, Proposal(s.Org.East, "Вигаданий спецодяг", "Вигаданий ноутбук")));
        var id = ProposalId(created);
        created["proposal"]!["canDecide"]!.GetValue<bool>().ShouldBeFalse();
        created["proposal"]!["canWithdraw"]!.GetValue<bool>().ShouldBeTrue();
        (await (await s.Manager.Post(Proposals, Proposal(s.Org.East, "Друга"))).Code()).ShouldBe("proposal_exists");
        // Керівник не затверджує, навіть власну.
        (await s.Manager.Post($"{Proposals}/{id}/accept", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await (await s.Hr.Get("/api/v1/manager/inbox?limit=200")).Content.ReadAsStringAsync()).ShouldContain($"/onboarding/template-proposals/{id}");
        (await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Proposals}/{id}")))["proposal"]!["canDecide"]!.GetValue<bool>().ShouldBeTrue();
        var accepted = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Proposals}/{id}/accept", new { currentStamp = Stamp(await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Proposals}/{id}"))) }));
        accepted["proposal"]!["status"]!.GetValue<string>().ShouldBe("accepted");
        var template = accepted["proposal"]!["templateId"]!.GetValue<Guid>();
        (await (await s.Hr.Post($"{Proposals}/{id}/reject", new { comment = "Пізно" })).Code()).ShouldBe("proposal_decided");

        var hired = await Hire(s);
        var card = await Card(s.Hr, hired.Case);
        card["templateId"]!.GetValue<Guid>().ShouldBe(template);
        card["tasks"]!.AsArray().Select(t => t!["title"]!.GetValue<string>()).ShouldBe(["Вигаданий спецодяг", "Вигаданий ноутбук"], ignoreOrder: true);
        (await fx.Sql<int>("select count(*)::int from onboard.checklist_item i join onboard.checklist_template t on t.id = i.template_id where t.is_default and t.process = 'onboarding'"))
            .ShouldBe(defaults, "шаблон за замовчуванням не змінюється");

        // Наступна пропозиція оновлює той самий шаблон.
        var next = ProposalId(await s.Manager.Read<JsonNode>(await s.Manager.Post(Proposals, Proposal(s.Org.East, "Лише один пункт"))));
        // Без позначки побаченого плану (чи зі старою) чужі зміни шаблону не перезаписуються.
        (await (await s.Hr.Post($"{Proposals}/{next}/accept", new { currentStamp = "0" })).Code()).ShouldBe("template_changed");
        var updated = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Proposals}/{next}/accept", new { currentStamp = Stamp(await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Proposals}/{next}"))) }));
        updated["proposal"]!["templateId"]!.GetValue<Guid>().ShouldBe(template);
        updated["current"]!["items"]!.AsArray().Count.ShouldBe(1);
        (await s.Hr.Post($"{Api}/templates/{template}/archive")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Proposals_are_seen_only_by_their_author_and_hr_of_the_scope()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = ProposalId(await s.Manager.Read<JsonNode>(await s.Manager.Post(Proposals, Proposal(s.Org.East, "Вигаданий пункт"))));
        var otherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales));
        var foreignHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.West));
        foreach (var client in new[] { otherManager, foreignHr })
        {
            (await client.Get($"{Proposals}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.Read<JsonNode>(await client.Get(Proposals)))["items"]!.AsArray().Select(p => p!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
        }
        (await foreignHr.Post($"{Proposals}/{id}/accept", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await otherManager.Post($"{Proposals}/{id}/withdraw")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterEast.Get(Proposals)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Чужий підрозділ — «не знайдено».
        var westOnly = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.West));
        (await westOnly.Post(Proposals, Proposal(s.Org.East, "Чужий"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await westOnly.Get($"{Proposals}/base?departmentId={s.Org.East}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await s.Hr.Post($"{Proposals}/{id}/reject", new { comment = " " })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var rejected = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Proposals}/{id}/reject", new { comment = "Є в іншому плані" }));
        rejected["proposal"]!["decisionComment"]!.GetValue<string>().ShouldBe("Є в іншому плані");

        // Після рішення можна запропонувати знову; автор відкликає сам.
        var again = ProposalId(await s.Manager.Read<JsonNode>(await s.Manager.Post(Proposals, Proposal(s.Org.East, "Ще раз"))));
        (await s.Manager.Read<JsonNode>(await s.Manager.Post($"{Proposals}/{again}/withdraw")))["proposal"]!["status"]!.GetValue<string>().ShouldBe("withdrawn");
        (await fx.Sql<int>($"select count(*)::int from onboard.checklist_template where department_id = '{s.Org.East}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Proposal_cannot_be_decided_by_its_author_and_the_toggle_hides_the_section()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = ProposalId(await s.Manager.Read<JsonNode>(await s.Manager.Post(Proposals, Proposal(s.Org.East, "Вигаданий пункт"))));
        // Та сама людина ще й кадровик: рішення про власну пропозицію однаково за іншою людиною.
        await fx.Exec($"""
            insert into access.role_assignment (id, user_id, role_id, scope, root_department_id, created_at)
            select gen_random_uuid(), '{s.ManagerUser.Id}', a.role_id, a.scope, null, now()
            from access.role_assignment a join access.role r on r.id = a.role_id where r.code = 'hr_admin' and a.root_department_id is null limit 1
            """);
        var both = fx.ClientFor(s.ManagerUser);
        (await both.Read<JsonNode>(await both.Get($"{Proposals}/{id}")))["proposal"]!["canDecide"]!.GetValue<bool>().ShouldBeFalse();
        (await (await both.Post($"{Proposals}/{id}/accept", new { currentStamp = Stamp(await both.Read<JsonNode>(await both.Get($"{Proposals}/{id}"))) })).Code()).ShouldBe("proposal_own");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding.template-proposals'");
        try { (await s.Manager.Get(Proposals)).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'onboarding.template-proposals'"); }
    }
}
