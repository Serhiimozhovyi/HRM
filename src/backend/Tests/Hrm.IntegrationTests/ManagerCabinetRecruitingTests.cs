using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Кабінет керівника, частина Recruiting: вакансії, їхні метрики й вхідні дії підбору. Дані вигадані.</summary>
[Collection("hrm")]
public class ManagerCabinetRecruitingTests(HrmFixture fx)
{
    private const string Api = "/api/v1/manager";

    private static decimal Dec(JsonNode? n) => n!.GetValue<decimal>();

    /// <summary>Дата відкриття — опівдні за Києвом N днів тому (вік вакансії — різниця київських дат).</summary>
    private Task SetOpened(Guid vacancy, int daysAgo) => fx.Exec(
        $"update recruit.vacancy set opened_at = ((now() at time zone 'Europe/Kyiv')::date - {daysAgo} + time '12:00') at time zone 'Europe/Kyiv' where id = '{vacancy}'");

    private Task Close(Guid vacancy, int openedAgo, int closedAgo) => fx.Exec(
        $"update recruit.vacancy set status = 'closed', opened_at = ((now() at time zone 'Europe/Kyiv')::date - {openedAgo} + time '12:00') at time zone 'Europe/Kyiv', " +
        $"closed_at = ((now() at time zone 'Europe/Kyiv')::date - {closedAgo} + time '12:00') at time zone 'Europe/Kyiv' where id = '{vacancy}'");

    private static async Task<List<string>> Keys(ApiClient client) =>
        (await client.GetJson($"{Api}/inbox"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();

    private async Task<Guid> ApplicationAt(Slice1Scenario s, Guid vacancy, params string[] stages)
    {
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Кандидат {Guid.NewGuid():N}"[..20], Slice1Scenario.UniqueEmail());
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
        foreach (var stage in stages) await s.MoveOk(s.RecruiterEast, application, stage, sendLetter: false);
        return application;
    }

    [Fact]
    public async Task Vacancy_metrics_use_kyiv_dates_age_buckets_and_closing_time_on_crafted_data()
    {
        var s = await Slice1Scenario.Create(fx);
        var v1 = await s.OpenVacancy(1);
        var v2 = await s.OpenVacancy(2);
        var c1 = await s.OpenVacancy(1);
        var c2 = await s.OpenVacancy(1);
        await SetOpened(v1, 100);
        await SetOpened(v2, 70);
        await Close(c1, 200, 160);   // 40 днів
        await Close(c2, 100, 50);    // 50 днів

        var summary = await s.Manager.GetJson($"{Api}/summary");
        var tile = summary["vacancies"]!;
        tile["open"]!.GetValue<int>().ShouldBe(2);
        Dec(tile["ratesToClose"]).ShouldBe(3m);
        Dec(tile["averageAgeDays"]).ShouldBe(85.0m);
        var buckets = tile["olderThan"]!.AsArray().ToDictionary(b => b!["days"]!.GetValue<int>(), b => b!["count"]!.GetValue<int>());
        buckets[60].ShouldBe(2);
        buckets[90].ShouldBe(1);
        tile["closedInPeriod"]!.GetValue<int>().ShouldBe(2);
        Dec(tile["averageClosingDays"]).ShouldBe(45.0m);

        var list = await s.Manager.GetJson($"{Api}/vacancies");
        var items = list["items"]!.AsArray();
        items.Select(i => i!["vacancyId"]!.GetValue<Guid>()).ShouldBe([v1, v2]);   // найстаріша перша
        items[0]!["ageDays"]!.GetValue<int>().ShouldBe(100);
        items[1]!["ageDays"]!.GetValue<int>().ShouldBe(70);
        items.All(i => i!["mine"]!.GetValue<bool>()).ShouldBeTrue();
        list["ageThresholds"]!.AsArray().Select(t => t!.GetValue<int>()).ShouldBe([60, 90]);
    }

    [Fact]
    public async Task Vacancy_funnel_finalists_sla_and_mine_filter()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(1);
        var screening = await ApplicationAt(s, vacancy);
        var interview = await ApplicationAt(s, vacancy, "screening", "hr_interview", "manager_interview");
        var security = await ApplicationAt(s, vacancy, "screening", "hr_interview", "manager_interview", "security_check");
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '2 days' where id = '{screening}'");

        var row = (await s.Manager.GetJson($"{Api}/vacancies"))["items"]!.AsArray().Single()!;
        row["applications"]!.GetValue<int>().ShouldBe(3);
        row["finalists"]!.GetValue<int>().ShouldBe(2);
        row["slaOverdue"]!.GetValue<int>().ShouldBe(1);
        var stages = row["stages"]!.AsArray().ToDictionary(x => x!["code"]!.GetValue<string>(), x => x!["count"]!.GetValue<int>());
        stages["received"].ShouldBe(1);
        stages["manager_interview"].ShouldBe(1);
        stages["security_check"].ShouldBe(1);

        // Інший керівник тієї ж області: «мої» порожні, усі — з прапорцем mine = false.
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales));
        (await other.GetJson($"{Api}/vacancies?mine=true"))["items"]!.AsArray().ShouldBeEmpty();
        var all = (await other.GetJson($"{Api}/vacancies"))["items"]!.AsArray();
        all.Single()!["mine"]!.GetValue<bool>().ShouldBeFalse();
        // Кандидатів і оцінок у відповіді немає.
        (await (await s.Manager.Get($"{Api}/vacancies")).Content.ReadAsStringAsync()).ShouldNotContain("Кандидат");
        interview.ShouldNotBe(security);
    }

    [Fact]
    public async Task Vacancy_list_shows_pipeline_counts_only_to_those_who_see_candidates()
    {
        const string api = "/api/v1/recruiting";
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(1);
        var received = await ApplicationAt(s, vacancy);
        await ApplicationAt(s, vacancy, "screening");
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '2 days' where id = '{received}'");

        async Task<JsonNode> Row(ApiClient client) => (await client.Read<JsonNode>(await client.Get($"{api}/vacancies"))).AsArray().Single(v => v!["id"]!.GetValue<Guid>() == vacancy)!;
        var pipeline = (await Row(s.RecruiterEast))["pipeline"]!;
        pipeline["active"]!.GetValue<int>().ShouldBe(2);
        pipeline["new"]!.GetValue<int>().ShouldBe(1);
        pipeline["overdue"]!.GetValue<int>().ShouldBe(1);
        pipeline["hired"]!.GetValue<int>().ShouldBe(0);

        var onlyVacancies = fx.ClientFor(await fx.UserWithRole(await fx.CreateRole("recruiting.vacancy.read"), ScopeKind.Subtree, s.Org.Sales));
        (await Row(onlyVacancies))["pipeline"].ShouldBeNull();
    }

    [Fact]
    public async Task Manager_decision_in_inbox_names_the_candidate()
    {
        var s = await Slice1Scenario.Create(fx);
        var application = await ApplicationAt(s, await s.OpenVacancy(1), "screening", "hr_interview", "manager_interview");
        var item = (await s.Manager.GetJson($"{Api}/inbox"))["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == $"recruiting.manager-decision:{application}")!;
        item["personName"]!.GetValue<string>().ShouldStartWith("Кандидат");
    }

    [Fact]
    public async Task Candidate_name_in_inbox_needs_candidate_scope_of_that_department_not_just_the_permission()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(1);
        var application = await ApplicationAt(s, vacancy, "screening", "hr_interview", "manager_interview");
        // Рішення — у «Сході», а право на кандидатів — лише в «Заході»: дія є, імені немає.
        var user = await fx.UserWithRole(await fx.CreateRole("manager.cabinet.read", "recruiting.decision.write"), ScopeKind.Subtree, s.Org.Sales);
        var reader = await fx.CreateRole("recruiting.candidate.read");
        await using (var services = fx.Factory.Services.CreateAsyncScope())
        {
            var db = services.ServiceProvider.GetRequiredService<AccessDbContext>();
            var role = await db.Roles.AsNoTracking().FirstAsync(r => r.Code == reader);
            db.RoleAssignments.Add(new RoleAssignment(user.Id, role.Id, ScopeKind.Subtree, s.Org.West));
            await db.SaveChangesAsync();
        }
        await fx.Exec($"update recruit.requisition set created_by = '{user.Id}' where id = (select requisition_id from recruit.vacancy where id = '{vacancy}')");

        var item = (await fx.ClientFor(user).GetJson($"{Api}/inbox"))["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == $"recruiting.manager-decision:{application}")!;
        item["personName"].ShouldBeNull();
    }

    [Fact]
    public async Task Vacancy_section_is_hidden_when_recruiting_toggle_is_off()
    {
        var s = await Slice1Scenario.Create(fx);
        await s.OpenVacancy();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.requisitions'");
        try
        {
            (await s.Manager.GetJson($"{Api}/summary"))["vacancies"].ShouldBeNull();
            (await s.Manager.GetJson($"{Api}/scope"))["sections"]!["vacancies"]!.GetValue<bool>().ShouldBeFalse();
            (await s.Manager.Get($"{Api}/vacancies")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.requisitions'"); }
    }

    [Fact]
    public async Task Inbox_shows_manager_decision_only_to_the_requisition_author_and_clears_after_the_decision()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var application = await ApplicationAt(s, vacancy, "screening", "hr_interview", "manager_interview");
        var key = $"recruiting.manager-decision:{application}";

        var inbox = await s.Manager.GetJson($"{Api}/inbox");
        var item = inbox["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == key)!;
        item["module"]!.GetValue<string>().ShouldBe("Recruiting");
        item["link"]!.GetValue<string>().ShouldBe($"/recruiting/applications/{application}");
        inbox.ToJsonString().ShouldNotContain("Кандидат");

        var otherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Org.Sales));
        (await Keys(otherManager)).ShouldNotContain(key);
        (await Keys(s.RecruiterEast)).ShouldNotContain(key);
        (await Keys(s.Hr)).ShouldNotContain(key);

        (await s.Manager.Post($"/api/v1/recruiting/applications/{application}/decision", new { decision = "approve" })).EnsureSuccessStatusCode();
        (await Keys(s.Manager)).ShouldNotContain(key);
    }

    [Fact]
    public async Task Inbox_shows_requisition_approval_to_approvers_but_not_to_the_author_and_clears_after_approval()
    {
        var s = await Slice1Scenario.Create(fx);
        var created = await s.Manager.Read<JsonNode>(await s.Manager.Post("/api/v1/recruiting/requisitions",
            new { staffingUnitId = s.Org.EastUnit, headcount = 1, fields = new { reason = "Розширення команди" } }));
        var id = created["id"]!.GetValue<Guid>();
        var key = $"recruiting.requisition-approval:{id}";
        (await Keys(s.Hr)).ShouldNotContain(key);   // чернетка ще не подана

        (await s.Manager.Post($"/api/v1/recruiting/requisitions/{id}/submit")).EnsureSuccessStatusCode();
        (await Keys(s.Hr)).ShouldContain(key);
        (await Keys(s.Manager)).ShouldNotContain(key);
        (await Keys(s.RecruiterEast)).ShouldNotContain(key);

        var hrInbox = await s.Hr.GetJson($"{Api}/inbox");
        var item = hrInbox["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == key)!;
        item["dueOn"].ShouldNotBeNull();
        hrInbox["total"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        var filtered = await s.Hr.GetJson($"{Api}/inbox?module=Recruiting");
        filtered["items"]!.AsArray().All(i => i!["module"]!.GetValue<string>() == "Recruiting").ShouldBeTrue();

        (await s.Hr.Post($"/api/v1/recruiting/requisitions/{id}/approve")).EnsureSuccessStatusCode();
        (await Keys(s.Hr)).ShouldNotContain(key);
    }

    [Fact]
    public async Task Cabinet_responses_never_contain_salary_email_or_tax_id_even_for_a_user_who_may_read_salary()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Приватність");
        var position = await org.Position("Касир");
        var unit = await org.Unit(root, position, 1m, 98765.43m);
        var person = await org.Person("Таємниця", "Оксана", "secret.person@example.test", "1234567890");
        await org.Employ(person, unit, CabinetExtensions.Ago(300), null, 1m, 87654.32m);

        var user = await fx.CreateUser("hr_admin", ScopeKind.Subtree, root.Id);
        var client = fx.ClientFor(user);
        foreach (var path in new[] { "scope", "summary", "staffing", "team", "vacancies", "newcomers", "inbox" })
        {
            var response = await client.Get($"{Api}/{path}");
            response.StatusCode.ShouldBe(HttpStatusCode.OK, path);   // без 200 перевірка «немає окладів» порожня
            var text = await response.Content.ReadAsStringAsync();
            text.ShouldNotContain("98765", Case.Insensitive, path);
            text.ShouldNotContain("87654", Case.Insensitive, path);
            text.ShouldNotContain("secret.person", Case.Insensitive, path);
            text.ShouldNotContain("1234567890", Case.Insensitive, path);
            text.ShouldNotContain("salary", Case.Insensitive, path);
        }
        (await client.GetJson($"{Api}/team"))["people"]!.AsArray().Single()!["fullName"]!.GetValue<string>().ShouldContain("Таємниця");
    }

    [Fact]
    public async Task Org_import_records_a_run_and_scope_reports_data_freshness()
    {
        var s = await Slice1Scenario.Create(fx);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from org.import_run where source = '{s.Org.Source}'")).ShouldBeGreaterThanOrEqualTo(1);
        var freshness = (await s.Manager.GetJson($"{Api}/scope"))["dataFreshness"]!["structure"]!;
        freshness["importedAt"].ShouldNotBeNull();
        freshness.AsObject().ContainsKey("source").ShouldBeFalse();   // назву джерела (файл, база 1С) кабінет не віддає
    }

    [Fact]
    public async Task Closing_time_counts_kyiv_calendar_days_like_vacancy_age()
    {
        var s = await Slice1Scenario.Create(fx);
        var late = await s.OpenVacancy();
        var sameDay = await s.OpenVacancy();
        var kyivDay = "(now() at time zone 'Europe/Kyiv')::date";
        // 23:30 за Києвом одного дня → 00:30 наступного: година за годинником, але один календарний день.
        await fx.Exec($"update recruit.vacancy set status = 'closed', opened_at = ({kyivDay} - 10 + time '23:30') at time zone 'Europe/Kyiv', " +
                      $"closed_at = ({kyivDay} - 9 + time '00:30') at time zone 'Europe/Kyiv' where id = '{late}'");
        await fx.Exec($"update recruit.vacancy set status = 'closed', opened_at = ({kyivDay} - 20 + time '10:00') at time zone 'Europe/Kyiv', " +
                      $"closed_at = ({kyivDay} - 20 + time '15:00') at time zone 'Europe/Kyiv' where id = '{sameDay}'");

        var tile = (await s.Manager.GetJson($"{Api}/summary"))["vacancies"]!;
        tile["closedInPeriod"]!.GetValue<int>().ShouldBe(2);
        Dec(tile["averageClosingDays"]).ShouldBe(0.5m);   // (1 + 0) / 2; за TotalDays було б 0,1
    }
}
