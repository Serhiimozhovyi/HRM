using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Оклад у заявці на підбір і вакансії (аудит вимог 09 §3; рішення Сергія 2026-12-14, Q-281): лише з <c>org.salary.read</c> на підрозділ заявки, як у штатному розкладі Org.
/// Решта читачів (рекрутер, HRBP, СБ, право на інший підрозділ) отримує <c>salary = null</c> і <c>salaryVisible = false</c> у списку, картці й відповідях на дії.
/// Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class RecruitingSalaryVisibilityTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static void Hidden(JsonNode? dto, string who)
    {
        dto!["salary"].ShouldBeNull(who);
        dto["salaryVisible"]!.GetValue<bool>().ShouldBeFalse(who);
    }

    private static void Shown(JsonNode? dto, string who)
    {
        dto!["salary"]!.GetValue<decimal>().ShouldBe(32000m, who);
        dto["salaryVisible"]!.GetValue<bool>().ShouldBeTrue(who);
    }

    [Fact]
    public async Task Requisition_and_vacancy_salary_only_with_org_salary_read_on_the_department()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));

        // Читач заявок і вакансій з org.salary.read лише на інший підрозділ (West).
        var foreignUser = await fx.CreateUser(await fx.CreateRole("recruiting.requisition.read", "recruiting.vacancy.read"), ScopeKind.Subtree, org.Sales);
        await fx.AddRole(foreignUser, await fx.CreateRole("org.salary.read"), ScopeKind.Subtree, org.West);
        // Власник права на підрозділ заявки без жодної системної ролі з окладом.
        var ownerUser = await fx.CreateUser(await fx.CreateRole("recruiting.requisition.read", "recruiting.vacancy.read"), ScopeKind.Subtree, org.Sales);
        await fx.AddRole(ownerUser, await fx.CreateRole("org.salary.read"), ScopeKind.Subtree, org.East);

        // C&B (cnb) за матрицею не читає заявок (403); з доданим правом читання оклад бачить за своїм org.salary.read.
        var cnbUser = await fx.CreateUser("cnb", ScopeKind.Subtree, org.Sales);
        (await fx.ClientFor(cnbUser).Get($"{Api}/requisitions")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await fx.AddRole(cnbUser, await fx.CreateRole("recruiting.requisition.read", "recruiting.vacancy.read"), ScopeKind.Subtree, org.Sales);

        var withoutRight = new Dictionary<string, ApiClient>
        {
            ["recruiter"] = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, org.Sales)),
            ["hrbp"] = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, org.Sales)),
            ["security"] = fx.ClientFor(await fx.CreateUser("security", ScopeKind.Subtree, org.Sales)),
            ["foreign"] = fx.ClientFor(foreignUser),
        };
        var withRight = new Dictionary<string, ApiClient> { ["manager"] = manager, ["hr"] = hr, ["cnb"] = fx.ClientFor(cnbUser), ["owner"] = fx.ClientFor(ownerUser) };

        // Створення: автор з правом бачить оклад у відповіді.
        var created = await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 }));
        Shown(created, "create");
        var id = created["id"]!.GetValue<Guid>();
        Shown(await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions/{id}/submit")), "submit");

        foreach (var (who, client) in withoutRight)
        {
            var card = await client.Get($"{Api}/requisitions/{id}");
            card.StatusCode.ShouldBe(HttpStatusCode.OK, who);
            var cardJson = await card.Content.ReadAsStringAsync();
            Hidden(JsonNode.Parse(cardJson), who);
            cardJson.ShouldNotContain("32000", customMessage: who);
            var list = await client.Read<JsonNode>(await client.Get($"{Api}/requisitions"));
            var row = list["items"]!.AsArray().Single(r => r!["id"]!.GetValue<Guid>() == id);
            Hidden(row, who);
        }
        foreach (var (who, client) in withRight)
        {
            Shown(await client.Read<JsonNode>(await client.Get($"{Api}/requisitions/{id}")), who);
            Shown((await client.Read<JsonNode>(await client.Get($"{Api}/requisitions")))["items"]!.AsArray().Single(r => r!["id"]!.GetValue<Guid>() == id), who);
        }

        // Створення користувачем без права (власна роль: створювати можна, оклад — ні).
        var creatorUser = await fx.CreateUser(await fx.CreateRole("recruiting.requisition.create", "recruiting.requisition.read"), ScopeKind.Subtree, org.Sales);
        var creator = fx.ClientFor(creatorUser);
        var blindCreate = await creator.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 });
        blindCreate.StatusCode.ShouldBe(HttpStatusCode.Created, await blindCreate.Content.ReadAsStringAsync());
        Hidden(await creator.Read<JsonNode>(blindCreate), "creator");

        // Погодження HR відкриває вакансію: той самий поділ у списку вакансій.
        Shown(await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions/{id}/approve", new { comment = "Бюджет є" })), "approve");
        foreach (var (who, client) in withoutRight)
        {
            var body = await (await client.Get($"{Api}/vacancies")).Content.ReadAsStringAsync();
            Hidden(JsonNode.Parse(body)!.AsArray().Single(v => v!["requisitionId"]!.GetValue<Guid>() == id), who);
        }
        foreach (var (who, client) in withRight)
            Shown((await client.Read<JsonNode>(await client.Get($"{Api}/vacancies"))).AsArray().Single(v => v!["requisitionId"]!.GetValue<Guid>() == id), who);
    }
}
