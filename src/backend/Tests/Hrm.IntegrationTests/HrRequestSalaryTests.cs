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

    /// <summary>Сума в усіх поширених записах: цілі, з пробілом, з U+00A0 і U+202F, з комою й крапкою.</summary>
    private static readonly string[] SalaryForms = ["48271", "48 271", "48\u00A0271", "48\u202F271", "48271,37", "48271.37", "48 271,37", "48\u00A0271,37"];

    private static bool LeaksSalary(string? text) => text is not null && SalaryForms.Any(text.Contains);

    /// <summary>
    /// Проміжна поведінка за Q-210 (підпитання «а»), а не вимога: погоджувач з decide-pay без hradmin.hr-event.pay погоджує наосліп.
    /// Тест фіксує поточний стан; якщо бізнес вирішить інакше, його треба переписати разом із Q-210.
    /// </summary>
    [Fact]
    public async Task Pay_approver_without_pay_sees_the_item_and_approves_but_salary_is_nowhere_in_inbox_notice_or_mail()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var roleCode = await fx.CreateRole(HrAdminPermissionCodes.RequestRead, HrAdminPermissionCodes.RequestDecidePay);
        var approverUser = await fx.CreateUser(roleCode, ScopeKind.Subtree, w.Dept.Id);
        var approver = fx.ClientFor(approverUser);
        var sent = await Sent(w.Manager, "salary_change",
            new { newSalary = 48271.37m, effectiveDate = Today().AddDays(3), justification = "Вигадане обґрунтування" }, e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        await fx.Drain();

        // Крок погодження в «Вхідних» і сповіщення є, суми в них немає.
        (await InboxKeys(approver)).ShouldContain($"processes.approval:{runId}");
        (await Notices(approverUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(1);
        LeaksSalary(await (await approver.Get("/api/v1/manager/inbox?limit=200")).Content.ReadAsStringAsync()).ShouldBeFalse();

        var card = await Card(approver, id);
        HasSalary(card).ShouldBeFalse();
        LeaksSalary(card.ToJsonString()).ShouldBeFalse();
        // Усі подання списку: «все», «черга» (на погодженні в мене), «мої».
        foreach (var view in new[] { "all", "queue", "mine" })
            LeaksSalary(await (await approver.Get($"{Api}?view={view}&limit=100")).Content.ReadAsStringAsync()).ShouldBeFalse(view);
        (await (await approver.Get($"{Api}?view=queue&limit=100")).Content.ReadAsStringAsync()).ShouldContain(id.ToString());

        // Погодити може.
        var decision = await Decide(approver, id, true);
        decision.StatusCode.ShouldBe(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
        LeaksSalary(await decision.Content.ReadAsStringAsync()).ShouldBeFalse();
        await fx.Drain();
        StatusOf(await Card(approver, id)).ShouldBe("approved");

        // Сповіщення й листи погоджувача, а також усі повідомлення outbox (без умови на id запиту) суми не містять.
        var notices = await fx.Sql<string>($"select coalesce(string_agg(coalesce(title,'') || ' ' || coalesce(body,''), ' | '), '') from notify.inbox_item where user_id = '{approverUser.Id}'");
        LeaksSalary(notices).ShouldBeFalse();
        var mails = await fx.Sql<string>($"select coalesce(string_agg(coalesce(subject,'') || ' ' || coalesce(body,''), ' | '), '') from notify.email_outbox where lower(to_email) = lower('{approverUser.Email}')");
        LeaksSalary(mails).ShouldBeFalse();
        var outbox = await fx.Sql<string>($"select coalesce(string_agg(payload::text, ' | '), '') from platform.outbox_message where created_at >= '{_started}'::timestamptz");
        LeaksSalary(outbox).ShouldBeFalse();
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
        var before = await SalaryViews(id); // перегляд C&B на його кроці теж у журналі
        (await Card(w.Manager, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(42000.5m);
        var hidden = await Card(plain, id);
        HasSalary(hidden).ShouldBeFalse();
        hidden["form"]!["targetDepartmentId"]!.GetValue<Guid>().ShouldBe(w.Other.Id);
        (await SalaryViews(id)).ShouldBe(before);
        (await Card(pay, id))["form"]!["newSalary"]!.GetValue<decimal>().ShouldBe(42000.5m);
        (await SalaryViews(id)).ShouldBe(before + 1);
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

    /// <summary>Сума й відсоток доплати (аудит вимог 09 §3): те саме правило, що й для нового окладу; затримки Q-210 для погоджувача без pay не змінює.</summary>
    [Fact]
    public async Task Allowance_amount_and_percent_follow_the_same_rule()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var plain = await DeciderWithoutPay(w);
        var pay = await DeciderWithPay(w, w.Dept.Id);
        var foreignPay = await DeciderWithPay(w, w.Other.Id);
        var byAmount = IdOf(await Sent(w.Manager, "allowance",
            new { kind = "combination", amount = 7351.25m, periodFrom = Today().AddDays(3), periodTo = Today().AddDays(30), justification = "Вигадане обґрунтування" }, e.Employment.Id));
        var byPercent = IdOf(await Sent(w.Manager, "allowance",
            new { kind = "acting", percent = 87.5m, periodFrom = Today().AddDays(3), periodTo = Today().AddDays(30), justification = "Вигадане обґрунтування" }, e.Employment.Id));

        (await Card(w.Manager, byAmount))["form"]!["amount"]!.GetValue<decimal>().ShouldBe(7351.25m);
        (await Card(w.Manager, byPercent))["form"]!["percent"]!.GetValue<decimal>().ShouldBe(87.5m);

        foreach (var reader in new[] { plain, foreignPay })
        {
            var a = await Card(reader, byAmount);
            a["form"]!.AsObject().ContainsKey("amount").ShouldBeFalse();
            a["form"]!["kind"]!.GetValue<string>().ShouldBe("combination");
            a.ToJsonString().ShouldNotContain("7351");
            var p = await Card(reader, byPercent);
            p["form"]!.AsObject().ContainsKey("percent").ShouldBeFalse();
            // Відсоток понад 59: рядок не збігається із секундами в мітках часу картки («…:37.5…»).
            p.ToJsonString().ShouldNotContain("87.5");
        }
        (await SalaryViews(byAmount)).ShouldBe(0);

        (await Card(pay, byAmount))["form"]!["amount"]!.GetValue<decimal>().ShouldBe(7351.25m);
        (await Card(pay, byPercent))["form"]!["percent"]!.GetValue<decimal>().ShouldBe(87.5m);
        (await SalaryViews(byAmount)).ShouldBe(1);

        foreach (var client in new[] { w.Hr, plain, pay })
            (await (await client.Get($"{Api}?view=all")).Content.ReadAsStringAsync()).ShouldNotContain("7351");
    }
}
