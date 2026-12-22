using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Колишній працівник серед кандидатів (Q-72): точний email, вузький показ, журнал доступу. Усі дані вигадані.</summary>
[Collection("hrm")]
public class FormerEmployeeTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Toggle = "recruiting.former-employee";

    public async ValueTask InitializeAsync() => await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{Toggle}'");
    public async ValueTask DisposeAsync() => await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");

    private static string Url(Guid candidate) => $"/api/v1/recruiting/candidates/{candidate}/former-employee";

    private async Task<(Slice1Scenario S, Guid Candidate, Guid Employment)> Arrange(bool ended = true)
    {
        var s = await Slice1Scenario.Create(fx);
        var email = Slice1Scenario.UniqueEmail("former");
        var employment = await fx.Sql<Guid>($"select e.id as \"Value\" from org.employment e join org.staffing_unit u on u.id = e.staffing_unit_id where u.department_id = '{s.Org.East}' order by e.id limit 1");
        // В Org — інший регістр: порівнюємо нормалізований email.
        await fx.Exec($"update org.person p set email = '{email.ToUpperInvariant()}' from org.employment e where e.person_id = p.id and e.id = '{employment}'");
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Повернутий{s.Tag} Кандидат", email);
        await s.Apply(s.RecruiterEast, await s.OpenVacancy(), candidate, sendLetter: false);
        if (ended) await End(employment);
        return (s, candidate, employment);
    }

    private Task End(Guid employment) => fx.Exec($"update org.employment set start_date = '2020-01-01', end_date = '2024-01-31' where id = '{employment}'");

    private Task<int> Logged(Guid candidate) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_type = 'candidate_former_employee' and entity_id = '{candidate}'");

    [Fact]
    public async Task Recruiter_sees_only_the_fact_and_hrbp_gets_the_exit_case_link()
    {
        var (s, candidate, employment) = await Arrange(ended: false);
        (await s.RecruiterEast.GetJson(Url(candidate)))["isFormer"]!.GetValue<bool>().ShouldBeFalse("ще працює");
        (await Logged(candidate)).ShouldBe(0);

        var created = await s.Hr.Post("/api/v1/offboarding/cases", new { employmentId = employment, lastDay = DateTime.UtcNow.AddDays(20).ToString("yyyy-MM-dd"), managerUserId = s.ManagerUser.Id });
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var exitCase = JsonNode.Parse(await created.Content.ReadAsStringAsync())!["id"]!.GetValue<Guid>();
        await End(employment);

        var seen = (await s.RecruiterEast.GetJson(Url(candidate))).AsObject();
        seen.Select(p => p.Key).Order().ShouldBe(["exitCaseId", "isFormer"]);
        seen["isFormer"]!.GetValue<bool>().ShouldBeTrue();
        seen["exitCaseId"].ShouldBeNull();
        (await Logged(candidate)).ShouldBe(1);

        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Org.East));
        (await hrbp.GetJson(Url(candidate)))["exitCaseId"]!.GetValue<Guid>().ShouldBe(exitCase);
        (await Logged(candidate)).ShouldBe(2);
        // HRBP іншого підрозділу кандидата не бачить зовсім.
        (await fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Org.West)).Get(Url(candidate))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Manager_foreign_scope_and_disabled_toggle_get_nothing()
    {
        var (s, candidate, _) = await Arrange();
        (await s.RecruiterEast.GetJson(Url(candidate)))["isFormer"]!.GetValue<bool>().ShouldBeTrue();
        (await s.Manager.Get(Url(candidate))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.RecruiterWest.Get(Url(candidate))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Однаковий ПІБ без спільного email — не збіг.
        var namesake = await s.NewCandidate(s.RecruiterEast, $"Повернутий{s.Tag} Кандидат", Slice1Scenario.UniqueEmail());
        (await s.RecruiterEast.GetJson(Url(namesake)))["isFormer"]!.GetValue<bool>().ShouldBeFalse();

        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{Toggle}'");
        (await s.RecruiterEast.Get(Url(candidate))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
