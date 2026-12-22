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
        var approver = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var foreignCnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.West));

        async Task<Guid> Submitted()
        {
            var id = (await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
            await hr.Post($"{Api}/requisitions/{id}/submit");
            return id;
        }
        var draft = (await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        var open = await Submitted();
        var second = await Submitted();
        var rejected = await Submitted();
        (await approver.Post($"{Api}/requisitions/{rejected}/reject", new { comment = "Немає бюджету" })).StatusCode.ShouldBe(HttpStatusCode.OK);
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
        ids.ShouldNotContain(rejected);
        // Порядок: найстаріші за датою подання першими.
        ids.IndexOf(open).ShouldBeLessThan(ids.IndexOf(second));
        var dates = rows.Select(r => r!["date"]!.GetValue<DateTimeOffset>()).ToList();
        dates.ShouldBe(dates.OrderBy(d => d).ToList());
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
    public async Task Hiring_manager_gets_only_own_requisitions_even_beyond_the_limit_of_foreign_ones()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        // Чужа заявка того самого підрозділу без вилки — створена раніше; плюс понад ліміт (200) її копій, старших за свою.
        var foreign = (await other.Read<JsonNode>(await other.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await other.Post($"{Api}/requisitions/{foreign}/submit")).StatusCode.ShouldBe(HttpStatusCode.OK);
        await fx.Exec($"""
            create temp table q_clone as select r.*, g from recruit.requisition r cross join generate_series(1, 205) g where r.id = '{foreign}';
            update q_clone set id = ('00' || substr(md5(id::text || g::text), 1, 30))::uuid;
            alter table q_clone drop column g;
            insert into recruit.requisition select * from q_clone;
            drop table q_clone;
            """);
        var id = (await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await manager.Post($"{Api}/requisitions/{id}/submit")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await manager.Read<JsonNode>(await manager.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldBe(new[] { id });
        // Автор чужих заявок бачить лише свої (понад ліміт — рівно 200 рядків), заявки першого керівника — ні.
        var othersQueue = (await other.Read<JsonNode>(await other.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray();
        othersQueue.Count.ShouldBe(200);
        (await other.Read<JsonNode>(await other.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldNotContain(id);
        // Прибираємо копії (спільна БД тестів); HR-адміністратор бачить заявку керівника.
        await fx.Exec($"delete from recruit.requisition where id::text like '00%' and staffing_unit_id = (select staffing_unit_id from recruit.requisition where id = '{foreign}')");
        var salesHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        (await salesHr.Read<JsonNode>(await salesHr.Get($"{Api}/requisitions/advert-salary-queue"))).AsArray()
            .Select(r => r!["id"]!.GetValue<Guid>()).ShouldContain(id);
    }
}
