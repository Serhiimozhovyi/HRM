using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Черга C&amp;B «Заявки без вилки в моїй області» (Q-282, рішення Сергія 2026-12-14): лише посада, підрозділ і дата,
/// область — org.salary.read; без права — 403. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class RecruitingAdvertQueueTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    [Fact]
    public async Task Cnb_sees_minimal_rows_of_own_scope_and_sets_range_from_queue()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.Sales));
        var foreignCnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.West));

        async Task<Guid> Submitted()
        {
            var id = (await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
            await hr.Post($"{Api}/requisitions/{id}/submit");
            return id;
        }
        var draft = (await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        var open = await Submitted();
        var withRange = await Submitted();
        (await hr.Put($"{Api}/requisitions/{withRange}/advert-salary", new { min = 1000m })).StatusCode.ShouldBe(HttpStatusCode.OK);

        async Task<JsonArray> Queue(ApiClient c)
        {
            var res = await c.Get($"{Api}/requisitions/advert-salary-queue");
            res.StatusCode.ShouldBe(HttpStatusCode.OK, await res.Content.ReadAsStringAsync());
            return (await c.Read<JsonNode>(res)).AsArray();
        }

        var rows = await Queue(cnb);
        var ids = rows.Select(r => r!["id"]!.GetValue<Guid>()).ToList();
        ids.ShouldContain(open);
        ids.ShouldNotContain(draft);
        ids.ShouldNotContain(withRange);
        var row = rows.Single(r => r!["id"]!.GetValue<Guid>() == open)!.AsObject();
        row.Select(p => p.Key).OrderBy(k => k).ShouldBe(new[] { "date", "departmentName", "id", "positionName" });

        (await Queue(foreignCnb)).Select(r => r!["id"]!.GetValue<Guid>()).ShouldNotContain(open);

        // Повної картки заявки C&B як і раніше не бачить.
        (await cnb.Get($"{Api}/requisitions/{open}")).StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);

        // Вилка з черги — існуючим PUT; рядок зникає.
        (await cnb.Put($"{Api}/requisitions/{open}/advert-salary", new { min = 20000m, max = 25000m, note = "брутто" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await Queue(cnb)).Select(r => r!["id"]!.GetValue<Guid>()).ShouldNotContain(open);
    }

    [Theory]
    [InlineData("recruiter")]
    [InlineData("hrbp")]
    [InlineData("employee")]
    [InlineData("security")]
    public async Task Roles_without_salary_read_get_403(string role)
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var client = fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, org.Sales));
        (await client.Get($"{Api}/requisitions/advert-salary-queue")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Hiring_manager_gets_only_own_requisitions_via_api()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var id = (await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        await manager.Post($"{Api}/requisitions/{id}/submit");

        (await manager.Read<JsonNode>(await manager.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await other.Read<JsonNode>(await other.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
        (await hr.Read<JsonNode>(await hr.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldContain(id);
    }
}
