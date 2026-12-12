using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Новий оклад у формі запиту до HR (Q-210, проміжне рішення): бачить ініціатор або власник <c>hradmin.hr-event.pay</c> в області підрозділу запиту
/// (показ пишеться в журнал доступу); решті поля <c>newSalary</c> у формі немає; у списках і «Вхідних» окладу немає ніколи. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrRequestSalaryTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private Task<int> SalaryViews(Guid id) =>
        fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and details = 'salary'");

    private static bool HasSalary(JsonNode card) => card["form"]!.AsObject().ContainsKey("newSalary");

    private async Task<ApiClient> DeciderWithoutPay(World w)
    {
        var role = await fx.CreateRole(HrAdminPermissionCodes.RequestRead, HrAdminPermissionCodes.RequestHandle, HrAdminPermissionCodes.RequestDecide,
            HrAdminPermissionCodes.RequestDecidePay);
        return fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, w.Dept.Id));
    }

    /// <summary>Погоджувач області запиту з явним <c>hradmin.hr-event.pay</c> в області <paramref name="payDept"/>.</summary>
    private async Task<ApiClient> DeciderWithPay(World w, Guid payDept)
    {
        var role = await fx.CreateRole(HrAdminPermissionCodes.RequestRead, HrAdminPermissionCodes.RequestHandle, HrAdminPermissionCodes.RequestDecide,
            HrAdminPermissionCodes.RequestDecidePay);
        var user = await fx.CreateUser(role, ScopeKind.Subtree, w.Dept.Id);
        await fx.AddRole(user, await fx.CreateRole(HrEventPermissionCodes.Pay), ScopeKind.Subtree, payDept);
        return fx.ClientFor(user);
    }

    private static object TransferForm(World w) =>
        new { targetDepartmentId = w.Other.Id, targetPositionId = w.Pos.Id, effectiveDate = Today().AddDays(10), newSalary = 42000.5m, justification = "Вигадане обґрунтування" };

    [Fact]
    public async Task Salary_in_card_only_for_initiator_or_pay_scope_with_access_log()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var plain = await DeciderWithoutPay(w);
        var pay = await DeciderWithPay(w, w.Dept.Id);
        var draft = await Create(w.Manager, "salary_change", SalaryForm(), e.Employment.Id);
        HasSalary(draft).ShouldBeTrue();
        var id = IdOf(draft);
        // PUT чернетки ініціатором приймає й повертає оклад.
        var put = await w.Manager.Put($"{Api}/{id}", new { subjectEmploymentId = e.Employment.Id, form = new { newSalary = 32000m, effectiveDate = Today().AddDays(3), justification = "Вигадано" }, version = draft["version"]!.GetValue<uint>() });
        put.StatusCode.ShouldBe(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        (await w.Manager.Read<JsonNode>(put))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(32000m);
        await Submit(w.Manager, id);

        (await Card(w.Manager, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(32000m);
        (await SalaryViews(id)).ShouldBe(0);

        var hidden = await Card(plain, id);
        HasSalary(hidden).ShouldBeFalse();
        hidden["form"]!["justification"]!.GetValue<string>().ShouldBe("Вигадано");
        hidden.ToJsonString().ShouldNotContain("32000");

        // Явний hradmin.hr-event.pay в області підрозділу запиту: оклад є й рядок журналу доступу.
        (await Card(pay, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(32000m);
        (await SalaryViews(id)).ShouldBe(1);

        // Список і «Вхідні» окладу не містять.
        foreach (var client in new[] { w.Manager, w.Hr, plain, pay })
        {
            (await (await client.Get($"{Api}?view=all")).Content.ReadAsStringAsync()).ShouldNotContain("32000");
            (await (await client.Get("/api/v1/manager/inbox?limit=200")).Content.ReadAsStringAsync()).ShouldNotContain("32000");
        }

        // Закритий запит: так само.
        (await w.Manager.Post($"{Api}/{id}/cancel", new { })).EnsureSuccessStatusCode();
        var closed = await Card(plain, id);
        StatusOf(closed).ShouldBe("cancelled");
        HasSalary(closed).ShouldBeFalse();
        HasSalary(await Card(pay, id)).ShouldBeTrue();
        (await SalaryViews(id)).ShouldBe(2);
    }

    [Fact]
    public async Task Decider_without_pay_gets_no_salary_in_decision_response_and_done_card()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var plain = await DeciderWithoutPay(w);
        var id = IdOf(await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id));
        HasSalary(await Card(plain, id)).ShouldBeFalse();
        var decision = await Decide(plain, id, true);
        decision.StatusCode.ShouldBe(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
        var card = await plain.Read<JsonNode>(decision);
        HasSalary(card).ShouldBeFalse();
        card.ToJsonString().ShouldNotContain("31000");
        (await SalaryViews(id)).ShouldBe(0);
    }

    [Fact]
    public async Task Pay_in_another_department_does_not_reveal_salary()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var foreignPay = await DeciderWithPay(w, w.Other.Id);
        var id = IdOf(await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id));
        var card = await Card(foreignPay, id);
        HasSalary(card).ShouldBeFalse();
        card.ToJsonString().ShouldNotContain("31000");
        (await SalaryViews(id)).ShouldBe(0);
    }

    [Fact]
    public async Task Transfer_salary_follows_the_same_rule()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var plain = await DeciderWithoutPay(w);
        var pay = await DeciderWithPay(w, w.Dept.Id);
        var id = IdOf(await Sent(w.Manager, "transfer", TransferForm(w), e.Employment.Id));
        (await Card(w.Manager, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(42000.5m);
        var hidden = await Card(plain, id);
        HasSalary(hidden).ShouldBeFalse();
        hidden["form"]!["targetDepartmentId"]!.GetValue<Guid>().ShouldBe(w.Other.Id);
        (await SalaryViews(id)).ShouldBe(0);
        (await Card(pay, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(42000.5m);
        (await SalaryViews(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Subject_who_is_not_initiator_gets_no_salary()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        // Суб'єкт — кадровик області з pay: обліковий запис прив'язано до особи до першого запиту.
        var subjectUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{subjectUser.Id}'");
        var subject = fx.ClientFor(subjectUser);
        var id = IdOf(await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id));
        var response = await subject.Get($"{Api}/{id}");
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("31000");
        (await (await subject.Get($"{Api}?view=all")).Content.ReadAsStringAsync()).ShouldNotContain("31000");
        (await SalaryViews(id)).ShouldBe(0);
    }
}
