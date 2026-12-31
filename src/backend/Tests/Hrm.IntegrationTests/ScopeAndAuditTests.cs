using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class ScopeAndAuditTests(HrmFixture fx)
{
    [Fact]
    public async Task Staffing_units_and_departments_of_other_departments_are_not_returned()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var east = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.East));

        var units = (await east.Read<JsonNode>(await east.Get("/api/v1/org/staffing-units"))).AsArray();
        var mine = units.Select(u => u!["departmentId"]!.GetValue<Guid>()).Distinct().ToList();
        mine.ShouldBe([org.East]);
        units.Count.ShouldBe(2);

        var foreign = (await east.Read<JsonNode>(await east.Get($"/api/v1/org/staffing-units?departmentId={org.West}"))).AsArray();
        foreign.ShouldBeEmpty();

        var departments = (await east.Read<JsonNode>(await east.Get("/api/v1/org/departments"))).AsArray();
        departments.Select(d => d!["id"]!.GetValue<Guid>()).ShouldBe([org.East]);

        var all = (await hr.Read<JsonNode>(await hr.Get("/api/v1/org/staffing-units"))).AsArray();
        all.Select(u => u!["departmentId"]!.GetValue<Guid>()).Distinct().Count().ShouldBeGreaterThan(1);
    }

    [Fact]
    public async Task Salary_is_visible_only_with_the_salary_permission()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var recruiter = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, org.Sales));
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var url = $"/api/v1/org/staffing-units?departmentId={org.East}";

        var seen = (await recruiter.Read<JsonNode>(await recruiter.Get(url))).AsArray();
        seen.ShouldNotBeEmpty();
        seen.ShouldAllBe(u => u!["salary"] == null);
        (await manager.Read<JsonNode>(await manager.Get(url))).AsArray().ShouldAllBe(u => u!["salary"] != null);
        (await hr.Read<JsonNode>(await hr.Get(url))).AsArray().ShouldAllBe(u => u!["salary"] != null);

        // Знімок окладу в заявці — за тим самим правом org.salary.read на підрозділ (RecruitingSalaryVisibilityTests): рекрутер окладу не бачить.
        var id = (await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await recruiter.Read<JsonNode>(await recruiter.Get($"/api/v1/recruiting/requisitions/{id}")))["salary"].ShouldBeNull();
    }

    [Fact]
    public async Task Audit_is_restricted_and_masks_personal_data_and_salaries()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var recruiter = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.All, null));
        var itAdmin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));

        (await recruiter.Get("/api/v1/audit")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await itAdmin.Get("/api/v1/audit")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var unitAudit = (await hr.Read<JsonNode>(await hr.Get($"/api/v1/audit?entity=StaffingUnit&id={org.EastUnit}"))).AsArray();
        var changes = unitAudit.Single()!["changes"]!;
        changes["Salary"]!["masked"]!.GetValue<bool>().ShouldBeTrue();
        changes["Salary"]!["new"].ShouldBeNull();

        var people = (await hr.Read<JsonNode>(await hr.Get("/api/v1/audit?entity=Person"))).AsArray();
        people.ShouldNotBeEmpty();
        var text = people.ToJsonString();
        text.ShouldNotContain("Шевченко");
        text.ShouldNotContain("example.test");
        people[0]!["changes"]!["LastName"]!["masked"]!.GetValue<bool>().ShouldBeTrue();
        var employments = (await hr.Read<JsonNode>(await hr.Get("/api/v1/audit?entity=Employment"))).AsArray();
        employments.ShouldNotBeEmpty();
        employments[0]!["changes"]!["Salary"]!["masked"]!.GetValue<bool>().ShouldBeTrue();

        // Фільтри екрана «Журнал змін»: модуль, хто змінив, «показати ще».
        var module = unitAudit.Single()!["module"]!.GetValue<string>();
        var userId = unitAudit.Single()!["userId"]!.GetValue<Guid>();
        async Task<JsonArray> Audit(string query) => (await hr.Read<JsonNode>(await hr.Get($"/api/v1/audit?{query}"))).AsArray();
        (await Audit($"module={module}&userId={userId}")).ShouldAllBe(e => e!["module"]!.GetValue<string>() == module && e["userId"]!.GetValue<Guid>() == userId);
        (await Audit($"module={module}&userId={userId}")).ShouldNotBeEmpty();
        (await Audit($"userId={Guid.NewGuid()}")).ShouldBeEmpty();
        (await Audit("peopleOnly=true")).ShouldAllBe(e => e!["userId"]!.GetValue<string>() != "system");
        (await Audit($"peopleOnly=true&entity=StaffingUnit&id={org.EastUnit}")).ShouldNotBeEmpty();
        var at = unitAudit.Single()!["occurredAt"]!.GetValue<DateTimeOffset>();
        (await Audit($"entity=StaffingUnit&id={org.EastUnit}&before={Uri.EscapeDataString(at.ToString("O"))}")).ShouldBeEmpty();

        // Рядки одного збереження мають однаковий час: наступна сторінка продовжує з id, нічого не губить і не повторює.
        var persons = await Audit($"entity=Person&userId={userId}");
        persons.Count.ShouldBeGreaterThan(1);
        var next = await Audit($"entity=Person&userId={userId}&before={Uri.EscapeDataString(persons[0]!["occurredAt"]!.GetValue<string>())}&beforeId={persons[0]!["id"]}");
        next.Select(e => e!["id"]!.GetValue<Guid>()).ShouldBe(persons.Skip(1).Select(e => e!["id"]!.GetValue<Guid>()));

        // Імена авторів змін: лише ім'я і лише тим, хто читає журнал.
        var names = (await hr.Read<JsonNode>(await hr.Post("/api/v1/access/users/names", new { ids = new[] { userId } }))).AsArray();
        names.Single()!.AsObject().Select(p => p.Key).ShouldBe(["id", "name"]);
        (await recruiter.Post("/api/v1/access/users/names", new { ids = new[] { userId } })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Approving_or_rejecting_an_own_requisition_is_a_conflict()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(admin, tag);
        var author = await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.East);
        var client = fx.ClientFor(author);

        var id = (await client.Read<JsonNode>(await client.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await client.Post($"/api/v1/recruiting/requisitions/{id}/submit")).EnsureSuccessStatusCode();

        var approve = await client.Post($"/api/v1/recruiting/requisitions/{id}/approve");
        approve.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await approve.Code()).ShouldBe("self_approval");
        var reject = await client.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { comment = "Ні" });
        reject.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await reject.Code()).ShouldBe("self_approval");

        (await admin.Post($"/api/v1/recruiting/requisitions/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Own_scope_does_not_satisfy_the_approve_permission()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(admin, tag);
        var author = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.East);
        await fx.Grant(author, "hr_admin", ScopeKind.Own, null);
        var client = fx.ClientFor(author);

        var id = (await client.Read<JsonNode>(await client.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await client.Post($"/api/v1/recruiting/requisitions/{id}/submit")).EnsureSuccessStatusCode();

        (await client.Post($"/api/v1/recruiting/requisitions/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { comment = "Ні" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.Get($"/api/v1/recruiting/requisitions/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Decision_comment_longer_than_2000_chars_is_rejected()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(admin, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.East));
        var id = (await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        await manager.Post($"/api/v1/recruiting/requisitions/{id}/submit");
        var tooLong = new string('а', 2001);

        (await admin.Post($"/api/v1/recruiting/requisitions/{id}/approve", new { comment = tooLong })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { comment = tooLong })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Post($"/api/v1/recruiting/requisitions/{id}/approve", new { comment = new string('а', 2000) })).StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
