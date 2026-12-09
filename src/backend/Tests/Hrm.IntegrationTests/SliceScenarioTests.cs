using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class SliceScenarioTests(HrmFixture fx)
{
    [Fact]
    public async Task Staffing_unit_to_requisition_to_vacancy_end_to_end()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);

        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var recruiterUser = await fx.CreateUser("recruiter", ScopeKind.Subtree, org.East);
        var recruiterEast = fx.ClientFor(recruiterUser);
        var recruiterWest = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, org.West));

        // Створення: знімок посади, окладу, підрозділу й керівника.
        var created = await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions",
            new { staffingUnitId = org.EastUnit, headcount = 2, fields = new { reason = "Розширення команди" } }));
        var id = created["id"]!.GetValue<Guid>();
        created["status"]!.GetValue<string>().ShouldBe("draft");
        created["positionName"]!.GetValue<string>().ShouldBe("Менеджер з продажу");
        created["salary"]!.GetValue<decimal>().ShouldBe(32000m);
        created["departmentName"]!.GetValue<string>().ShouldStartWith("Відділ продажів Схід");
        created["managerName"]!.GetValue<string>().ShouldBe("Шевченко Андрій Іванович");
        created["fields"]!["reason"]!.GetValue<string>().ShouldBe("Розширення команди");

        // Подання → подія в outbox, ще без повідомлень.
        var submitted = await manager.Read<JsonNode>(await manager.Post($"/api/v1/recruiting/requisitions/{id}/submit"));
        submitted["status"]!.GetValue<string>().ShouldBe("submitted");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.outbox_message where payload->>'RequisitionId' = '{id}' and status = 'pending'"))
            .ShouldBe(1);
        (await recruiterEast.Read<JsonNode>(await recruiterEast.Get("/api/v1/notifications")))["items"]!.AsArray().ShouldBeEmpty();

        // Подвійна доставка не дублює повідомлення.
        await fx.Dispatch();
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now() where payload->>'RequisitionId' = '{id}'");
        await fx.Dispatch();

        var inbox = await recruiterEast.Read<JsonNode>(await recruiterEast.Get("/api/v1/notifications"));
        inbox["items"]!.AsArray().Count.ShouldBe(1);
        inbox["unread"]!.GetValue<int>().ShouldBe(1);
        inbox["items"]![0]!["title"]!.GetValue<string>().ShouldContain("Менеджер з продажу");
        (await recruiterWest.Read<JsonNode>(await recruiterWest.Get("/api/v1/notifications")))["items"]!.AsArray().ShouldBeEmpty();

        // Email: один лист у черзі, надсилається один раз.
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IEmailQueueProcessor>().SendPending()).ShouldBeGreaterThanOrEqualTo(1);
        fx.Email.Sent.Count(m => m.To == recruiterUser.Email).ShouldBe(1);
        fx.Email.Sent.Single(m => m.To == recruiterUser.Email).Subject.ShouldContain("Менеджер з продажу");

        // Рекрутер свого піддерева бачить заявку, рекрутер іншого підрозділу — 404.
        (await recruiterEast.Get($"/api/v1/recruiting/requisitions/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await recruiterWest.Get($"/api/v1/recruiting/requisitions/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await recruiterWest.Read<JsonNode>(await recruiterWest.Get("/api/v1/recruiting/requisitions")))["items"]!.AsArray().ShouldBeEmpty();
        (await recruiterEast.Post($"/api/v1/recruiting/requisitions/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Погодження HR Admin відкриває вакансію.
        var approved = await hr.Read<JsonNode>(await hr.Post($"/api/v1/recruiting/requisitions/{id}/approve", new { comment = "Бюджет є" }));
        approved["status"]!.GetValue<string>().ShouldBe("approved");
        var vacancies = (await recruiterEast.Read<JsonNode>(await recruiterEast.Get("/api/v1/recruiting/vacancies"))).AsArray();
        vacancies.Count.ShouldBe(1);
        vacancies[0]!["requisitionId"]!.GetValue<Guid>().ShouldBe(id);
        vacancies[0]!["openings"]!.GetValue<int>().ShouldBe(2);
        (await recruiterWest.Read<JsonNode>(await recruiterWest.Get("/api/v1/recruiting/vacancies"))).AsArray().ShouldBeEmpty();
        (await hr.Post($"/api/v1/recruiting/requisitions/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Аудит: створення й обидві зміни статусу, у тій самій БД-транзакції, що й зміна.
        var audit = (await hr.Read<JsonNode>(await hr.Get($"/api/v1/audit?entity=Requisition&id={id}"))).AsArray();
        audit.Count.ShouldBe(3);
        audit.Select(a => a!["action"]!.GetValue<string>()).Count(a => a == "create").ShouldBe(1);
        var approvalChange = audit.Single(a => a!["changes"]!["Status"]?["new"]?.GetValue<string>() == "Approved");
        approvalChange!["changes"]!["Status"]!["old"]!.GetValue<string>().ShouldBe("Submitted");
        audit.ShouldAllBe(a => a!["correlationId"] != null && a["userId"]!.GetValue<string>() != "system");
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where entity_type = 'Vacancy'")).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Reject_requires_a_reason_and_closes_the_requisition()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));

        var id = (await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions",
            new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        (await hr.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { comment = "Ні" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await manager.Post($"/api/v1/recruiting/requisitions/{id}/submit");

        (await hr.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var rejected = await hr.Read<JsonNode>(await hr.Post($"/api/v1/recruiting/requisitions/{id}/reject", new { comment = "Немає бюджету" }));
        rejected["status"]!.GetValue<string>().ShouldBe("rejected");
        (await hr.Read<JsonNode>(await hr.Get("/api/v1/recruiting/vacancies"))).AsArray()
            .Select(v => v!["requisitionId"]!.GetValue<Guid>()).ShouldNotContain(id);
    }

    [Fact]
    public async Task Requisition_list_uses_keyset_pagination_without_overlaps()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
            ids.Add((await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions",
                new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>());

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await manager.Read<JsonNode>(await manager.Get(
                $"/api/v1/recruiting/requisitions?limit=2{(cursor is null ? "" : $"&cursor={cursor}")}"));
            seen.AddRange(page["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()));
            cursor = page["nextCursor"]?.GetValue<string>();
            pages++;
        } while (cursor is not null);

        pages.ShouldBe(3);
        seen.ShouldBe(ids.AsEnumerable().Reverse().ToList());
    }

    [Fact]
    public async Task Creating_in_a_foreign_department_is_not_found()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var westManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.West));

        (await westManager.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
