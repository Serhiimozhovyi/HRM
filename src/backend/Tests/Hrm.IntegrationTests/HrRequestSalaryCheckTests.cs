using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Перевірка нового окладу в запиті (БВ-3, ADR-0033): коди діапазону й бюджету для HR і C&amp;B, без чисел; ініціатор не бачить нічого. Дані вигадані.</summary>
[Collection("hrm")]
public class HrRequestSalaryCheckTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private static readonly string[] Toggles = ["comp", "comp.salary", "comp.payroll", "hr-requests.salary-check"];

    private static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);

    private Task Toggle(string key, bool on) => fx.Exec($"update settings.feature_toggle set enabled = {on.ToString().ToLowerInvariant()} where key = '{key}'");

    /// <summary>Тогли на час тесту; потім — як були, а власні рядки comp прибрано.</summary>
    private async Task WithComp(World w, Func<Task> body)
    {
        var was = new Dictionary<string, bool>();
        foreach (var key in Toggles) was[key] = await fx.Sql<bool>($"select enabled as \"Value\" from settings.feature_toggle where key = '{key}'");
        try
        {
            foreach (var key in Toggles) await Toggle(key, true);
            await body();
        }
        finally
        {
            foreach (var (key, on) in was) await Toggle(key, on);
            await fx.Exec($"delete from comp.payroll_line where enterprise_id = '{w.Org.EnterpriseId}'; delete from comp.payroll_import where source = '{w.Org.Source}'; " +
                          $"delete from comp.salary_month where enterprise_id = '{w.Org.EnterpriseId}'; delete from comp.salary_range where source = '{w.Org.Source}'; delete from comp.import_run where source = '{w.Org.Source}'");
        }
    }

    private static async Task Ok(Task<HttpResponseMessage> call)
    {
        var response = await call;
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        JsonNode.Parse(text)!["errors"]!.AsArray().Count.ShouldBe(0, text);
    }

    private static Task<HttpResponseMessage> Ranges(ApiClient cnb, World w, params object[] rows) =>
        cnb.PostUpload($"/api/v1/compensation/salary-ranges/imports?source={Uri.EscapeDataString(w.Org.Source)}", Json(rows), "ranges.json", "application/json");

    private async Task<Guid> Request(World w, Employee e, decimal salary) =>
        IdOf(await Sent(w.Manager, "salary_change", new { newSalary = salary, effectiveDate = Today().AddDays(3), justification = "Вигадане обґрунтування" }, e.Employment.Id));

    private async Task<(string Range, string Budget)> Check(ApiClient client, Guid id)
    {
        var node = await client.GetJson($"{Api}/{id}/salary-check");
        return (node["range"]!.GetValue<string>(), node["budget"]!.GetValue<string>());
    }

    [Fact]
    public async Task Hr_and_cnb_see_range_and_budget_codes_without_numbers()
    {
        await using var w = await NewWorld();
        await WithComp(w, async () =>
        {
            var e = await NewEmployee(w);
            var cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.All, null));

            // Нічого не завантажено — «невідомо», а не «вміщується».
            var id = await Request(w, e, 31_000m);
            (await Check(w.Hr, id)).ShouldBe(("unknown", "unknown"));

            // Діапазону посади немає — діє діапазон її грейду (Q-173).
            await fx.Exec($"update org.position set grade = 'G7' where id = '{w.Pos.Id}'");
            await Ok(Ranges(cnb, w, new { grade = "g7", validFrom = "2016-01-01", min = 32_000m, max = 40_000m }));
            (await Check(w.Hr, id)).Range.ShouldBe("below");

            await Ok(Ranges(cnb, w, new { positionExtRef = w.Pos.ExtRef, validFrom = "2016-01-01", min = 25_017m, max = 31_000m },
                new { positionExtRef = w.Pos.ExtRef, validFrom = "2099-01-01", min = 90_000m, max = 95_000m },
                new { grade = "g7", validFrom = "2016-01-01", min = 32_000m, max = 40_000m }));
            (await Check(w.Hr, id)).ShouldBe(("within", "unknown"), "межа включно, майбутній діапазон ще не діє");

            // Бюджет 200 000, нараховано 195 000: +5 000 вміщується, +5 000,01 — ні.
            var month = new DateOnly(Today().Year, Today().Month, 1).AddMonths(-1);
            var key = $"{month:yyyy-MM}";
            await Ok(cnb.PostUpload($"/api/v1/compensation/payroll/imports?source={Uri.EscapeDataString(w.Org.Source)}", Json(new
            {
                budget = new[] { new { month = key, departmentExtRef = w.Dept.ExtRef, positionExtRef = w.Pos.ExtRef, article = "salary", amount = 200_000m, rate = 10m } },
                accruals = new[] { new { month = key, departmentExtRef = w.Dept.ExtRef, positionExtRef = w.Pos.ExtRef, article = "salary", amount = 195_000m, people = 10 } }
            }), "payroll.json", "application/json"));
            (await Check(w.Hr, id)).Budget.ShouldBe("unknown", "поточний оклад невідомий");
            await fx.Exec("insert into comp.salary_month (month, employment_id, person_id, department_id, enterprise_id, position_id, fte, salary_full_rate, below_range, long_absent, closed, built_at) " +
                          $"values ('{month:yyyy-MM-dd}', '{e.Employment.Id}', '{e.Person.Id}', '{w.Dept.Id}', '{w.Org.EnterpriseId}', '{w.Pos.Id}', 1, 26000, false, false, false, now())");
            (await Check(w.Hr, id)).ShouldBe(("within", "within"));
            (await Check(w.Cnb, id)).ShouldBe(("within", "within"));

            var raw = await (await w.Hr.Get($"{Api}/{id}/salary-check")).Content.ReadAsStringAsync();
            JsonNode.Parse(raw)!.AsObject().Select(p => p.Key).Order().ShouldBe(["budget", "budgetMonth", "budgetTestData", "range"]);
            foreach (var number in new[] { "25017", "31000", "200000", "195000", "26000" }) raw.ShouldNotContain(number);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and details = 'salary_check'")).ShouldBeGreaterThan(0);

            // Попередження не блокує: погодити можна й те, що вище діапазону й понад бюджет.
            (await w.Manager.Post($"{Api}/{id}/cancel", new { })).EnsureSuccessStatusCode();
            var above = await Request(w, e, 31_000.01m);
            (await Check(w.Hr, above)).ShouldBe(("above", "over"));
            var decision = await Decide(w.Hr, above, true);
            decision.StatusCode.ShouldBe(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
            (await w.Hr.Get($"{Api}/{above}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.NotFound, "рішення вже є");

            var other = await NewEmployee(w);
            (await Check(w.Hr, await Request(w, other, 25_000m))).Range.ShouldBe("below");
        });
    }

    [Fact]
    public async Task Initiator_and_those_without_pay_right_get_no_check()
    {
        await using var w = await NewWorld();
        await WithComp(w, async () =>
        {
            var e = await NewEmployee(w);
            var id = await Request(w, e, 31_000m);
            foreach (var client in new[] { w.Manager, w.Hrbp })
                (await client.Get($"{Api}/{id}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await w.ForeignHr.Get($"{Api}/{id}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            // Ініціатор з дозволом на оклад: перевірки свого запиту все одно не бачить (інакше вгадав би межі діапазону).
            var both = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, w.Dept.Id);
            await fx.AddRole(both, await fx.CreateRole(HrEventPermissionCodes.Pay, HrAdminPermissionCodes.RequestHandle), ScopeKind.Subtree, w.Dept.Id);
            var own = fx.ClientFor(both);
            var second = await NewEmployee(w);
            var mine = IdOf(await Sent(own, "salary_change", SalaryForm(), second.Employment.Id));
            (await own.Get($"{Api}/{mine}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

            // Інший тип запиту — перевіряти нічого; тогл вимкнено — 404.
            var question = IdOf(await Sent(w.Manager, "hr_question", QuestionForm(), null, w.Dept.Id));
            (await w.Hr.Get($"{Api}/{question}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            await Toggle("hr-requests.salary-check", false);
            (await w.Hr.Get($"{Api}/{id}/salary-check")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        });
    }
}
