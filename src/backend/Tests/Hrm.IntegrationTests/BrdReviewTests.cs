using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Знахідки рев'ю відповідності BRD 2026-12-22: керівник вакансії, злиття дублікатів, область імпорту. Усі дані вигадані.</summary>
[Collection("hrm")]
public class BrdReviewTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    [Fact]
    public async Task Unit_manager_gets_the_decision_and_the_vacancy_when_someone_else_created_the_requisition()
    {
        var s = await Slice1Scenario.Create(fx);
        var bossUser = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales);
        var person = await fx.Sql<Guid>($"select e.person_id from org.employment e join org.staffing_unit u on u.id = e.staffing_unit_id where u.id = '{s.Org.EastUnit}' limit 1");
        await fx.Exec($"update access.\"user\" set employee_id = '{person}' where id = '{bossUser.Id}'");
        var vacancy = await s.OpenVacancy();   // автор — s.Manager
        await fx.Exec($"update recruit.requisition set manager_person_id = '{person}' where id = (select requisition_id from recruit.vacancy where id = '{vacancy}')");
        var boss = fx.ClientFor(bossUser);

        var candidate = await s.NewCandidate(s.RecruiterEast, "Рішенко Вигаданий");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        foreach (var stage in new[] { "screening", "hr_interview", "manager_interview" }) await s.MoveOk(s.RecruiterEast, application, stage, sendLetter: false);

        (await boss.GetJson("/api/v1/manager/inbox"))["items"]!.AsArray().Select(i => i!["link"]!.GetValue<string>()).ShouldContain($"/recruiting/applications/{application}");
        var mine = (await boss.GetJson("/api/v1/manager/vacancies?mine=true"))["items"]!.AsArray();
        mine.Select(v => v!["vacancyId"]!.GetValue<Guid>()).ShouldBe([vacancy]);
        mine[0]!["mine"]!.GetValue<bool>().ShouldBeTrue();
        // Подія переходу адресована керівнику одиниці, а не автору заявки.
        (await fx.Sql<string>($"select payload->>'ManagerUserId' from platform.outbox_message where payload->>'ApplicationId' = '{application}' and payload->>'ToStage' = 'manager_interview' limit 1"))
            .ShouldBe(bossUser.Id.ToString());
    }

    [Fact]
    public async Task Merge_keeps_the_reserve_of_the_duplicate()
    {
        var s = await Slice1Scenario.Create(fx);
        var target = await s.NewCandidate(s.Hr, "Резервенко Вигаданий");
        var source = await s.NewCandidate(s.Hr, "Запасенко Вигаданий");
        await fx.Exec($"update recruit.candidate set reserve_since = now() - interval '10 days' where id = '{source}'");
        await fx.Exec($"insert into recruit.reserve_entry (id, candidate_id, action, closed_applications, created_at) values ('{Guid.NewGuid()}', '{source}', 'added', 0, now())");
        (await s.Hr.Post($"{Api}/candidates/{target}/merge", new { sourceId = source })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<long>($"select count(*) from recruit.candidate where id = '{target}' and reserve_since < now() - interval '9 days'")).ShouldBe(1);
        (await fx.Sql<long>($"select count(*) from recruit.candidate where id = '{source}' and reserve_since is not null")).ShouldBe(0);
        (await fx.Sql<long>($"select count(*) from recruit.reserve_entry where candidate_id = '{target}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Org_import_needs_the_whole_company_scope()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var scoped = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, org.Sales));
        var response = await scoped.PostFile($"/api/v1/org/import?source={org.Source}", OrgWorkbook.Sample(tag + "-"), "org.xlsx");
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
