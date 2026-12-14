using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Вилка окладу для оголошення (Q-282, рішення Сергія 2026-12-14): змінюють власники <c>org.salary.read</c> на підрозділ заявки
/// (C&amp;B, керівник найму, HR-адміністратор); рекрутер, HRBP і СБ — 403, але вилку бачать у заявці, вакансії й тексті публікації.
/// Точний оклад їм і далі не віддається (Q-281). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class RecruitingAdvertSalaryTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    [Fact]
    public async Task Cnb_and_hiring_manager_set_the_advert_range_others_only_see_it()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.Sales));
        var readers = new Dictionary<string, ApiClient>
        {
            ["recruiter"] = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, org.Sales)),
            ["hrbp"] = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, org.Sales)),
            ["security"] = fx.ClientFor(await fx.CreateUser("security", ScopeKind.Subtree, org.Sales)),
        };

        var created = await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 }));
        var id = created["id"]!.GetValue<Guid>();
        created["canEditAdvertSalary"]!.GetValue<bool>().ShouldBeTrue();
        created["advertSalaryMin"].ShouldBeNull();

        // Керівник найму задає вилку.
        var set = await manager.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 28000m, max = 35000m, note = "до оподаткування" });
        set.StatusCode.ShouldBe(HttpStatusCode.OK, await set.Content.ReadAsStringAsync());
        var dto = await manager.Read<JsonNode>(set);
        dto["advertSalaryMin"]!.GetValue<decimal>().ShouldBe(28000m);
        dto["advertSalaryMax"]!.GetValue<decimal>().ShouldBe(35000m);
        dto["advertSalaryNote"]!.GetValue<string>().ShouldBe("до оподаткування");

        // Валідація: мінімум не більший за максимум, суми невід'ємні.
        (await manager.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 40000m, max = 30000m })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await cnb.Put($"{Api}/requisitions/{id}/advert-salary", new { min = -1m })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // C&B змінює вилку, хоча заявок не читає.
        var byCnb = await cnb.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 30000m, max = 36000m, note = (string?)null });
        byCnb.StatusCode.ShouldBe(HttpStatusCode.OK, await byCnb.Content.ReadAsStringAsync());
        (await cnb.Read<JsonNode>(byCnb))["advertSalaryNote"].ShouldBeNull();

        // Рекрутер, HRBP, СБ: змінити не можуть (403), вилку бачать, точний оклад — ні.
        foreach (var (who, client) in readers)
        {
            (await client.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 1m, max = 2m })).StatusCode.ShouldBe(HttpStatusCode.Forbidden, who);
            var card = await client.Read<JsonNode>(await client.Get($"{Api}/requisitions/{id}"));
            card["salary"].ShouldBeNull(who);
            card["salaryVisible"]!.GetValue<bool>().ShouldBeFalse(who);
            card["canEditAdvertSalary"]!.GetValue<bool>().ShouldBeFalse(who);
            card["advertSalaryMin"]!.GetValue<decimal>().ShouldBe(30000m, who);
            card["advertSalaryMax"]!.GetValue<decimal>().ShouldBe(36000m, who);
        }

        // Вакансія успадковує вилку із заявки; текст публікації її містить, точного окладу — ні.
        await manager.Post($"{Api}/requisitions/{id}/submit");
        (await hr.Post($"{Api}/requisitions/{id}/approve", new { comment = "Бюджет є" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var (who, client) in readers)
        {
            var vacancy = (await client.Read<JsonNode>(await client.Get($"{Api}/vacancies"))).AsArray()
                .Single(v => v!["requisitionId"]!.GetValue<Guid>() == id)!;
            vacancy["salary"].ShouldBeNull(who);
            vacancy["advertSalaryMin"]!.GetValue<decimal>().ShouldBe(30000m, who);
            vacancy["advertSalaryMax"]!.GetValue<decimal>().ShouldBe(36000m, who);
            if (who == "security") continue;
            var text = (await client.Read<JsonNode>(await client.Get($"{Api}/vacancies/{vacancy["id"]}/publication-text")))["text"]!.GetValue<string>();
            text.ShouldContain("Заробітна плата: 30 000–36 000 грн", customMessage: who);
            text.ShouldNotContain("32000", customMessage: who);
            text.ShouldNotContain("32 000", customMessage: who);
        }

        // Після погодження керівник ще може уточнити вилку; вакансія бачить нове значення.
        (await manager.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 31000m })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var recruiter = readers["recruiter"];
        var updated = (await recruiter.Read<JsonNode>(await recruiter.Get($"{Api}/vacancies"))).AsArray().Single(v => v!["requisitionId"]!.GetValue<Guid>() == id)!;
        updated["advertSalaryMin"]!.GetValue<decimal>().ShouldBe(31000m);
        updated["advertSalaryMax"].ShouldBeNull();

        // Аудит фіксує зміну вилки; подій в outbox ця дія не створює.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'Requisition' and entity_id = '{id}' and action = 'update' and changes ? 'AdvertSalaryMin'")).ShouldBeGreaterThanOrEqualTo(3);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_type = 'Requisition' and entity_id = '{id}' and changes ? 'Salary' and action = 'update'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where payload::text like '%AdvertSalary%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Advert_range_on_a_foreign_department_is_not_found()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var created = await hr.Read<JsonNode>(await hr.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 }));
        var id = created["id"]!.GetValue<Guid>();

        // C&B лише на інший підрозділ: заявка для нього не існує.
        var foreignCnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.West));
        (await foreignCnb.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 1m })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await hr.Put($"{Api}/requisitions/{Guid.NewGuid()}/advert-salary", new { min = 1m })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Another_hiring_manager_of_the_department_cannot_edit_and_rejected_requisition_is_locked()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));

        var id = (await manager.Read<JsonNode>(await manager.Post($"{Api}/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();

        // Інший керівник того самого підрозділу: оклад бачить, але вилку чужої заявки не змінює.
        var denied = await other.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 1m, max = 2m });
        denied.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await denied.Content.ReadAsStringAsync()).ShouldContain("not_vacancy_manager");
        var card = await other.Read<JsonNode>(await other.Get($"{Api}/requisitions/{id}"));
        card["canEditAdvertSalary"]!.GetValue<bool>().ShouldBeFalse();
        (await hr.Read<JsonNode>(await hr.Get($"{Api}/requisitions/{id}")))["canEditAdvertSalary"]!.GetValue<bool>().ShouldBeTrue();

        // Відхилена заявка: 409 і canEdit = false навіть для автора.
        await manager.Post($"{Api}/requisitions/{id}/submit");
        (await hr.Post($"{Api}/requisitions/{id}/reject", new { comment = "Немає бюджету" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.Put($"{Api}/requisitions/{id}/advert-salary", new { min = 1m })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await manager.Read<JsonNode>(await manager.Get($"{Api}/requisitions/{id}")))["canEditAdvertSalary"]!.GetValue<bool>().ShouldBeFalse();
    }
}
