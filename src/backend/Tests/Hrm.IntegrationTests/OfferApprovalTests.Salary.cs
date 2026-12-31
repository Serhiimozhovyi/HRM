using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>C&amp;B вносить у чернетку лише оклад (Q-340) і звіт «Офери» (Q-342).</summary>
public partial class OfferApprovalTests
{
    /// <summary>Чернетка рекрутера без окладу.</summary>
    private async Task<Setup> Draft()
    {
        var a = await Arrange();
        (await a.S.Hr.Put(a.Offer, new { startDate = "2030-02-04", probationMonths = 3, conditions = "Графік 5/2", respondBy = "2030-01-28", clearSalary = true })).EnsureSuccessStatusCode();
        return a;
    }

    private static Task<HttpResponseMessage> SetSalary(ApiClient client, Setup a, decimal amount = Salary, uint? rowVersion = null) =>
        client.Put($"{a.Offer}/salary", new { salaryAmount = amount, rowVersion });

    [Fact]
    public async Task Cnb_fills_only_the_salary_from_the_inbox()
    {
        var a = await Draft();
        var view = await View(a.S.RecruiterEast, a);
        (view["awaitsSalary"]!.GetValue<bool>(), view["canSetSalary"]!.GetValue<bool>()).ShouldBe((true, false));
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/submit", new { }), HttpStatusCode.UnprocessableEntity, "offer_incomplete");
        (await a.Cnb.Read<JsonNode>(await a.Cnb.Get("/api/v1/manager/inbox"))).ToJsonString().ShouldContain("recruiting.offer-salary");
        (await InInbox(a.Cnb, a)).ShouldBeTrue();
        (await InInbox(a.S.Manager, a)).ShouldBeFalse();

        var mine = await View(a.Cnb, a);
        (mine["canSetSalary"]!.GetValue<bool>(), mine["canEdit"]!.GetValue<bool>()).ShouldBe((true, false));
        (await a.Cnb.Put(a.Offer, new { conditions = "Інші умови", salaryAmount = Salary })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await Fails(await SetSalary(a.Cnb, a, 0), HttpStatusCode.BadRequest, "Оклад має бути додатним");
        await Fails(await SetSalary(a.Cnb, a, rowVersion: 1), HttpStatusCode.Conflict, "concurrent_update");
        (await a.Cnb.Read<JsonNode>(await SetSalary(a.Cnb, a)))["salaryAmount"]!.GetValue<decimal>().ShouldBe(Salary);

        (await InInbox(a.Cnb, a)).ShouldBeFalse();
        var after = await View(a.S.RecruiterEast, a);
        after["awaitsSalary"]!.GetValue<bool>().ShouldBeFalse();
        after["salaryAuthor"]!["name"]!.GetValue<string>().ShouldBe(a.CnbUser.Name);
        after.ToJsonString().ShouldNotContain("46239");
        after["current"]!["conditions"]!.GetValue<string>().ShouldBe("Графік 5/2");
        await Submit(a);
        await Fails(await SetSalary(a.Cnb, a, 50000), HttpStatusCode.Conflict, "offer_not_draft");
    }

    [Fact]
    public async Task Salary_right_is_narrow_and_scoped()
    {
        var a = await Draft();
        (await SetSalary(a.S.RecruiterEast, a)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await SetSalary(a.S.Manager, a)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var west = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, a.S.Org.West));
        (await SetSalary(west, a)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await InInbox(west, a)).ShouldBeFalse();
        // HR-адміністратор, як і раніше, вносить оклад разом з умовами.
        await Fill(a);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.offer'");
        try
        {
            (await SetSalary(a.Cnb, a)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await a.S.Hr.Get($"{Api}/analytics/offers")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.offer'"); }
    }

    [Fact]
    public async Task Salary_author_does_not_approve_it_while_there_is_another_cnb()
    {
        var a = await Draft();
        (await SetSalary(a.Cnb, a)).EnsureSuccessStatusCode();
        var secondUser = await fx.CreateUser("cnb", ScopeKind.Subtree, a.S.Org.East);
        var second = fx.ClientFor(secondUser);
        await Submit(a);
        (await InInbox(a.Cnb, a)).ShouldBeFalse();
        (await InInbox(second, a)).ShouldBeTrue();
        Step(await View(a.Cnb, a), "salary")["canDecide"]!.GetValue<bool>().ShouldBeFalse();
        await Fails(await Decide(a.Cnb, a, "salary", true), HttpStatusCode.Conflict, "offer_salary_author");
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{a.CnbUser.Id}' and dedupe_key like 'recruiting.offer.approval-requested%'")).ShouldBe(0);
        (await Decide(second, a, "salary", true)).EnsureSuccessStatusCode();
        Step(await View(a.S.Hr, a), "salary")["bySalaryAuthor"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task The_only_cnb_approves_own_salary_and_history_says_so()
    {
        var a = await Draft();
        (await SetSalary(a.Cnb, a)).EnsureSuccessStatusCode();
        await Submit(a);
        (await InInbox(a.Cnb, a)).ShouldBeTrue();
        (await Decide(a.Cnb, a, "salary", true)).EnsureSuccessStatusCode();
        Step(await View(a.S.RecruiterEast, a), "salary")["bySalaryAuthor"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public async Task Offers_report_counts_answers_in_scope_without_sums_or_texts()
    {
        var a = await Approved();
        (await Send(a, sendLetter: false)).EnsureSuccessStatusCode();
        await Fails(await a.S.RecruiterEast.Post($"{a.Offer}/response", new { accepted = false, reason = "Вигадана причина-7392", reasonKind = "mood" }), HttpStatusCode.BadRequest, "вид причини");
        (await a.S.RecruiterEast.Post($"{a.Offer}/response", new { accepted = false, reason = "Вигадана причина-7392", reasonKind = "salary" })).EnsureSuccessStatusCode();

        var url = $"{Api}/analytics/offers";
        var response = await a.S.RecruiterEast.Get(url);
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        text.ShouldNotContain("7392");
        text.ShouldNotContain("46239");
        var report = JsonNode.Parse(text)!;
        var total = report["total"]!;
        (total["submitted"]!.GetValue<int>(), total["declined"]!.GetValue<int>(), total["accepted"]!.GetValue<int>()).ShouldBe((1, 1, 0));
        // Одна відмова — мала група: ні частки, ні причин.
        total["acceptedShare"].ShouldBeNull();
        report["reasonsHidden"]!.GetValue<bool>().ShouldBeTrue();
        report["reasons"]!.AsArray().ShouldBeEmpty();
        report["byDepartment"]!.AsArray().ShouldHaveSingleItem()!["id"]!.GetValue<Guid>().ShouldBe(a.S.Org.East);

        async Task<int> Submitted(ApiClient client) => (await client.Read<JsonNode>(await client.Get(url)))["total"]!["submitted"]!.GetValue<int>();
        (await Submitted(a.S.RecruiterWest)).ShouldBe(0);
        (await Submitted(a.S.Manager)).ShouldBe(1);
        (await Submitted(fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, a.S.Org.Sales)))).ShouldBe(0, "чужа вакансія керівника");
        (await a.Cnb.Get(url)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await a.S.Hr.Get($"{url}?from=2026-12-02&to=2026-12-01")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Cnb_learns_about_a_new_offer_and_the_manager_about_its_return()
    {
        var a = await Arrange();
        await fx.Drain();
        // Новий офер рекрутера без окладу (у першому оклад уже є: повідомляти нема про що).
        var second = await a.S.Apply(a.S.RecruiterEast, a.Vacancy, await a.S.NewCandidate(a.S.RecruiterEast, $"Безокладний{a.S.Tag} Кандидат"), sendLetter: false);
        await a.S.MoveOk(a.S.RecruiterEast, second, "offer", sendLetter: false);
        (await Codes(a.CnbUser.Id)).ShouldNotContain("salary-needed");
        (await a.S.RecruiterEast.Put($"{Api}/applications/{second}/offer", new { startDate = "2030-02-04" })).EnsureSuccessStatusCode();
        await fx.Drain();
        async Task<string> Codes(Guid user) => await fx.Sql<string>(
            $"select coalesce(string_agg(dedupe_key, ' '), '') as \"Value\" from notify.inbox_item where user_id = '{user}' and dedupe_key like 'recruiting.offer%'");
        (await Codes(a.CnbUser.Id)).ShouldContain("recruiting.offer.salary-needed");
        (await Codes(a.S.ManagerUser.Id)).ShouldNotContain("salary-needed");

        await Submit(a);
        (await Decide(a.Cnb, a, "salary", false, "Вигадане пояснення")).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Codes(a.S.ManagerUser.Id)).ShouldContain("recruiting.offer.returned");
        (await Codes(a.S.RecruiterEastUser.Id)).ShouldContain("recruiting.offer.returned");
    }
}
