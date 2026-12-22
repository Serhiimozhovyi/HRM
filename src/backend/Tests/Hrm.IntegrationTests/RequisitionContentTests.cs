using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Зміст заявки на підбір (БВ-1…БВ-3): правка чернетки з версіями, повернення на доопрацювання, шаблони. Усі дані вигадані.</summary>
[Collection("hrm")]
public class RequisitionContentTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static async Task<JsonNode> Draft(Slice1Scenario s, object? fields = null) =>
        await s.Manager.Read<JsonNode>(await s.Manager.Post($"{Api}/requisitions",
            new { staffingUnitId = s.Org.EastUnit, headcount = 1, fields = fields ?? new { description = "Перший опис" } }));

    [Fact]
    public async Task Returned_requisition_is_reworked_resubmitted_and_keeps_every_version()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = (await Draft(s))["id"]!.GetValue<Guid>();
        (await s.Manager.Post($"{Api}/requisitions/{id}/submit")).EnsureSuccessStatusCode();
        (await s.Manager.Put($"{Api}/requisitions/{id}", new { version = 1, headcount = 1, fields = new { description = "Пізно" } }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await s.Hr.Post($"{Api}/requisitions/{id}/return", new { comment = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterEast.Post($"{Api}/requisitions/{id}/return", new { comment = "Ні" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var returned = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Api}/requisitions/{id}/return", new { comment = "Додайте компетенції" }));
        returned["status"]!.GetValue<string>().ShouldBe("draft");
        returned["returnedAt"].ShouldNotBeNull();

        var key = $"recruiting.requisition-rework:{id}";
        (await s.Manager.GetJson("/api/v1/manager/inbox"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ShouldContain(key);

        var edited = await s.Manager.Read<JsonNode>(await s.Manager.Put($"{Api}/requisitions/{id}", new
        {
            version = 1, headcount = 2,
            fields = new { description = "Другий опис", jobInstruction = "Інструкція", competencies = new[] { "Планування" }, corporateCompetencies = new[] { "Відповідальність" } }
        }));
        edited["version"]!.GetValue<int>().ShouldBe(2);
        // Збереження без змін версії не додає, застаріла версія — конфлікт.
        (await s.Manager.Put($"{Api}/requisitions/{id}", new { version = 1, headcount = 1, fields = new { description = "Стара вкладка" } }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await s.Manager.Post($"{Api}/requisitions/{id}/submit")).EnsureSuccessStatusCode();
        var versions = (await s.Hr.GetJson($"{Api}/requisitions/{id}/versions")).AsArray();
        versions.Select(v => v!["number"]!.GetValue<int>()).ShouldBe([2, 1]);
        versions[1]!["fields"]!["description"]!.GetValue<string>().ShouldBe("Перший опис");
        versions[0]!["authorName"]!.GetValue<string>().ShouldNotBeNullOrWhiteSpace();

        (await s.Hr.Post($"{Api}/requisitions/{id}/approve")).EnsureSuccessStatusCode();
        var card = await s.Hr.GetJson($"{Api}/requisitions/{id}");
        card["departmentPath"]!.AsArray().Count.ShouldBeGreaterThan(1);
        card["departmentPath"]!.AsArray()[^1]!.GetValue<string>().ShouldBe(card["departmentName"]!.GetValue<string>());
        card["canEdit"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Other_manager_of_the_department_cannot_change_the_draft_and_foreign_ones_do_not_see_it()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = (await Draft(s))["id"]!.GetValue<Guid>();
        var body = new { version = 1, headcount = 1, fields = new { description = "Чужа правка" } };
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales));
        (await other.Put($"{Api}/requisitions/{id}", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var foreign = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.West));
        (await foreign.Put($"{Api}/requisitions/{id}", body)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Get($"{Api}/requisitions/{id}/versions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Required_custom_field_blocks_submit_until_filled()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = (await Draft(s, new { custom = new[] { new { label = "Графік роботи", value = "", required = true } } }))["id"]!.GetValue<Guid>();
        var blocked = await s.Manager.Post($"{Api}/requisitions/{id}/submit");
        blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await blocked.Content.ReadAsStringAsync()).ShouldContain("requisition_fields_missing");

        (await s.Manager.Put($"{Api}/requisitions/{id}", new
        {
            version = 1, headcount = 1, fields = new { custom = new[] { new { label = "Графік роботи", value = "5/2", required = true } } }
        })).EnsureSuccessStatusCode();
        (await s.Manager.Post($"{Api}/requisitions/{id}/submit")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Templates_are_shared_and_only_unrestricted_approver_changes_them()
    {
        var s = await Slice1Scenario.Create(fx);
        var name = $"Шаблон {s.Tag}";
        var body = new { name, fields = new { vacancyType = "temporary", custom = new[] { new { label = "Сезон", value = "", required = true } } }, isActive = true };
        (await s.Manager.Post($"{Api}/requisition-templates", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var localHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.Sales));
        (await localHr.Post($"{Api}/requisition-templates", body)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var created = await s.Hr.Post($"{Api}/requisition-templates", body);
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await s.Hr.Read<JsonNode>(created))["id"]!.GetValue<Guid>();
        (await s.Hr.Post($"{Api}/requisition-templates", body)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Names()).ShouldContain(name);

        (await s.Hr.Put($"{Api}/requisition-templates/{id}", new { name, fields = new { }, isActive = false })).EnsureSuccessStatusCode();
        (await Names()).ShouldNotContain(name);

        async Task<List<string>> Names() =>
            [.. (await s.Manager.GetJson($"{Api}/requisition-templates")).AsArray().Select(t => t!["name"]!.GetValue<string>())];
    }
}
