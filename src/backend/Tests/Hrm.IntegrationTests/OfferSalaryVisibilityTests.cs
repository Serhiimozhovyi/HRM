using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Офер кандидату, PR 1 (TDD offer-approval): чернетка з версіями, права за ролями, оклад лише з <c>org.salary.read</c> на підрозділ
/// вакансії (як PR #100), рекрутер бачить «прихований» (Q-302): <c>salaryAmount = null</c>, <c>salaryVisible = false</c>, <c>salaryFilled = true</c>.
/// Сума не потрапляє в audit.change_log і outbox. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class OfferSalaryVisibilityTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/recruiting";

    // Тогл за замовчуванням вимкнено в прогоні (Infrastructure.EnableAllToggles): він забороняє «Прийнятий» без оферу в чужих сценаріях.
    public async ValueTask InitializeAsync() => await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.offer'");
    public async ValueTask DisposeAsync() => await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'");
    private const decimal Salary = 45137m;

    private static string Offer(Guid application) => $"{Api}/applications/{application}/offer";

    private async Task<(Slice1Scenario S, Guid Application)> Arrange()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Оферний{s.Tag} Кандидат");
        return (s, await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false));
    }

    [Fact]
    public async Task Roles_see_the_offer_and_its_salary_by_their_rights()
    {
        var started = DateTimeOffset.UtcNow;
        var (s, application) = await Arrange();

        // Рекрутер створює чернетку; оклад задати не може (403 salary_forbidden), бачить його як «прихований».
        var forbidden = await s.RecruiterEast.Put(Offer(application), new { salaryAmount = Salary, probationMonths = 3 });
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await forbidden.Content.ReadAsStringAsync()).ShouldContain("salary_forbidden");
        var draft = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Put(Offer(application),
            new { startDate = "2027-01-11", probationMonths = 3, conditions = "Графік 5/2", respondBy = "2027-01-04" }));
        draft["version"]!.GetValue<int>().ShouldBe(1);
        draft["status"]!.GetValue<string>().ShouldBe("draft");
        draft["positionName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        draft["salaryAmount"].ShouldBeNull();

        // Кадровик (org.salary.read, область «все») задає оклад.
        var withSalary = await s.Hr.Read<JsonNode>(await s.Hr.Put(Offer(application),
            new { startDate = "2027-01-11", salaryAmount = Salary, probationMonths = 3, conditions = "Графік 5/2", respondBy = "2027-01-04" }));
        withSalary["salaryAmount"]!.GetValue<decimal>().ShouldBe(Salary);
        withSalary["version"]!.GetValue<int>().ShouldBe(1);

        // Рекрутер редагує умови без окладу: оклад не губиться, але йому не показується (Q-302).
        var edited = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Put(Offer(application),
            new { startDate = "2027-01-18", probationMonths = 2, conditions = "Графік 5/2, віддалено в п'ятницю", respondBy = "2027-01-04" }));
        edited["salaryAmount"].ShouldBeNull();
        edited["salaryVisible"]!.GetValue<bool>().ShouldBeFalse();
        edited["salaryFilled"]!.GetValue<bool>().ShouldBeTrue();

        var org = s.Org;
        var otherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var readers = new Dictionary<string, (ApiClient Client, bool Salary)>
        {
            ["recruiter"] = (s.RecruiterEast, false),
            ["hrbp"] = (fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, org.Sales)), false),
            ["hr"] = (s.Hr, true),
            ["manager"] = (s.Manager, true),
            ["cnb"] = (fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, org.Sales)), true),
        };
        foreach (var (who, (client, salary)) in readers)
        {
            var response = await client.Get(Offer(application));
            response.StatusCode.ShouldBe(HttpStatusCode.OK, who);
            var body = await response.Content.ReadAsStringAsync();
            var current = JsonNode.Parse(body)!["current"]!;
            current["salaryVisible"]!.GetValue<bool>().ShouldBe(salary, who);
            current["salaryFilled"]!.GetValue<bool>().ShouldBeTrue(who);
            current["probationMonths"]!.GetValue<int>().ShouldBe(2, who);
            if (salary) current["salaryAmount"]!.GetValue<decimal>().ShouldBe(Salary, who);
            else
            {
                current["salaryAmount"].ShouldBeNull(who);
                body.ShouldNotContain("45137", customMessage: who);
            }
        }

        // Керівник найму, hrbp і C&B не пишуть чернетку (403); керівник чужої вакансії й рекрутер іншого підрозділу — 404; СБ без права — 403.
        foreach (var (who, client) in new[] { ("manager", s.Manager), ("hrbp", readers["hrbp"].Client), ("cnb", readers["cnb"].Client) })
            (await client.Put(Offer(application), new { probationMonths = 1 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden, who);
        (await otherManager.Get(Offer(application))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Get(Offer(application))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.RecruiterWest.Put(Offer(application), new { probationMonths = 1 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var security = fx.ClientFor(await fx.CreateUser("security", ScopeKind.Subtree, org.Sales));
        (await security.Get(Offer(application))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Hr.Get(Offer(Guid.NewGuid()))).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Сума не потрапляє ні в журнал змін, ні в outbox.
        var offerId = edited["id"]!.GetValue<Guid>();
        var audit = await fx.Sql<string>($"select coalesce(string_agg(changes::text, ' | '), '') as \"Value\" from audit.change_log where entity_id = '{offerId}'");
        audit.ShouldNotBeEmpty();
        audit.ShouldNotContain("45137");
        audit.ShouldNotContain("віддалено");
        (await fx.Sql<string>($"select coalesce(string_agg(changes::text, ' | '), '') as \"Value\" from audit.change_log where occurred_at >= '{started:O}'::timestamptz"))
            .ShouldNotContain("45137");
        (await fx.Sql<string>($"select coalesce(string_agg(payload::text, ' | '), '') as \"Value\" from platform.outbox_message where created_at >= '{started:O}'::timestamptz"))
            .ShouldNotContain("45137");
    }

    [Fact]
    public async Task Draft_is_edited_in_place_and_a_closed_version_gives_a_new_one()
    {
        var (s, application) = await Arrange();
        var empty = await s.Hr.Read<JsonNode>(await s.Hr.Get(Offer(application)));
        empty["current"].ShouldBeNull();
        empty["canEdit"]!.GetValue<bool>().ShouldBeTrue();

        var v1 = await s.Hr.Read<JsonNode>(await s.Hr.Put(Offer(application), new { salaryAmount = Salary, probationMonths = 3 }));
        var stale = v1["rowVersion"]!.GetValue<uint>();
        var v1b = await s.Hr.Read<JsonNode>(await s.Hr.Put(Offer(application), new { salaryAmount = Salary, probationMonths = 4, rowVersion = stale }));
        v1b["version"]!.GetValue<int>().ShouldBe(1);
        v1b["id"]!.GetValue<Guid>().ShouldBe(v1["id"]!.GetValue<Guid>());
        // Без salaryAmount оклад не стирається навіть у власника права; очищення — лише clearSalary.
        (await s.Hr.Read<JsonNode>(await s.Hr.Put(Offer(application), new { probationMonths = 4 })))["salaryAmount"]!.GetValue<decimal>().ShouldBe(Salary);
        (await s.RecruiterEast.Put(Offer(application), new { clearSalary = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var cleared = await s.Hr.Read<JsonNode>(await s.Hr.Put(Offer(application), new { probationMonths = 4, clearSalary = true }));
        cleared["salaryAmount"].ShouldBeNull();
        cleared["salaryFilled"]!.GetValue<bool>().ShouldBeFalse();
        await s.Hr.Put(Offer(application), new { salaryAmount = Salary, probationMonths = 4 });
        // Застаріла версія рядка — 409.
        (await s.Hr.Put(Offer(application), new { probationMonths = 5, rowVersion = stale })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // Випробувальний строк поза 0–6 (Q-301) — помилка валідації.
        (await s.Hr.Put(Offer(application), new { probationMonths = 7 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Offer(application)}/cancel")))["status"]!.GetValue<string>().ShouldBe("cancelled");
        (await s.RecruiterEast.Put(Offer(application), new { probationMonths = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var view = await s.Hr.Read<JsonNode>(await s.Hr.Get(Offer(application)));
        var versions = view["versions"]!.AsArray();
        versions.Count.ShouldBe(2);
        view["current"]!["version"]!.GetValue<int>().ShouldBe(2);
        view["current"]!["status"]!.GetValue<string>().ShouldBe("draft");
        // Нова версія успадкувала оклад попередньої; стара лишилася скасованою з власними умовами.
        view["current"]!["salaryAmount"]!.GetValue<decimal>().ShouldBe(Salary);
        view["current"]!["probationMonths"]!.GetValue<int>().ShouldBe(2);
        versions[1]!["status"]!.GetValue<string>().ShouldBe("cancelled");
        versions[1]!["probationMonths"]!.GetValue<int>().ShouldBe(4);
    }

    [Fact]
    public async Task Closed_application_blocks_save_and_cancel()
    {
        var (s, application) = await Arrange();
        (await s.RecruiterEast.Put(Offer(application), new { probationMonths = 2 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        await s.MoveOk(s.RecruiterEast, application, "rejected", sendLetter: false, rejectReason: "Інша пропозиція");
        var save = await s.RecruiterEast.Put(Offer(application), new { probationMonths = 3 });
        save.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var cancel = await s.RecruiterEast.Post($"{Offer(application)}/cancel");
        cancel.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await cancel.Content.ReadAsStringAsync()).ShouldContain("application_not_active");
    }

    [Fact]
    public async Task Disabled_feature_answers_404()
    {
        var (s, application) = await Arrange();
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'");
        try
        {
            (await s.Hr.Get(Offer(application))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.Hr.Put(Offer(application), new { probationMonths = 1 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await s.Hr.Post($"{Offer(application)}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.offer'"); }
    }
}
