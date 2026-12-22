using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Налаштування етапів воронки (БВ-10). Етапи спільні для всього набору тестів, тож кожен тест повертає їх до початкового стану.</summary>
[Collection("hrm")]
public class StageSettingsTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static async Task<JsonArray> Stages(ApiClient client) => (await client.GetJson($"{Api}/stages/settings")).AsArray();
    private static JsonNode Of(JsonArray stages, string code) => stages.Single(s => s!["code"]!.GetValue<string>() == code)!;
    private static List<string> Working(JsonArray stages) =>
        stages.Where(s => !s!["isTerminal"]!.GetValue<bool>()).Select(s => s!["code"]!.GetValue<string>()).ToList();

    private static object Body(JsonNode s, string? name = null, int? sla = null, bool? letter = null) => new
    {
        name = name ?? s["name"]!.GetValue<string>(), slaDays = sla ?? s["slaDays"]?.GetValue<int>(),
        hasLetter = letter ?? s["hasLetter"]!.GetValue<bool>(), notifyManager = s["notifyManager"]!.GetValue<bool>(), version = s["version"]!.GetValue<uint>()
    };

    private Task Restore() => fx.Exec("""
        delete from recruit.pipeline_stage where code like 'custom_%';
        update recruit.pipeline_stage s set name = v.name, sort_order = v.n, sla_days = v.sla, candidate_template = s.letter_template, is_active = true
        from (values ('received','Резюме отримано',10,2),('screening','Скринінг',20,3),('hr_interview','Співбесіда з HR',30,5),('manager_interview','Співбесіда з керівником',40,5),
          ('security_check','Перевірка СБ',50,5),('psych_check','Перевірка психолога',60,5),('offer','Офер',70,3),('hired','Найм',80,null),('rejected','Відмова',90,null)) v(code,name,n,sla)
        where s.code = v.code;
        update recruit.pipeline_stage set letter_template = null, candidate_template = null where code in ('screening', 'psych_check', 'hired');
        """);

    [Fact]
    public async Task Renamed_stage_and_a_custom_one_reach_the_board_the_history_and_the_deadline()
    {
        var s = await Slice1Scenario.Create(fx);
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        try
        {
            var stages = await Stages(hr);
            (await hr.Put($"{Api}/stages/screening", Body(Of(stages, "screening"), "Перший дзвінок", 7))).StatusCode.ShouldBe(HttpStatusCode.OK);
            // Стара версія рядка: зміну колеги не перезаписуємо.
            (await hr.Put($"{Api}/stages/screening", Body(Of(stages, "screening"), "Інша назва"))).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await hr.Post($"{Api}/stages", new { name = "перший дзвінок", hasLetter = false, notifyManager = false })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

            var created = await hr.Post($"{Api}/stages", new { name = "Тестове завдання", slaDays = 4, hasLetter = true, notifyManager = false });
            created.StatusCode.ShouldBe(HttpStatusCode.OK);
            stages = await Stages(hr);
            var custom = stages.Single(x => x!["name"]!.GetValue<string>() == "Тестове завдання")!["code"]!.GetValue<string>();
            var order = Working(stages);
            order[^2].ShouldBe(custom);
            order.Remove(custom);
            order.Insert(2, custom);
            (await hr.Put($"{Api}/stages/order", new { codes = order })).StatusCode.ShouldBe(HttpStatusCode.OK);

            var vacancy = await s.OpenVacancy();
            var application = await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, "Етапенко Вигаданий"), sendLetter: false);
            await s.MoveOk(s.RecruiterEast, application, "screening", sendLetter: false);
            (await fx.Sql<int>($"select extract(day from sla_due_at - stage_entered_at)::int as \"Value\" from recruit.application where id = '{application}'")).ShouldBe(7);
            await s.MoveOk(s.RecruiterEast, application, custom);
            (await fx.Sql<string>($"select payload->>'CandidateTemplate' as \"Value\" from platform.outbox_message where payload->>'ApplicationId' = '{application}' and payload->>'ToStage' = '{custom}'"))
                .ShouldBe("candidate.next-stage");

            var columns = (await s.RecruiterEast.GetJson($"{Api}/vacancies/{vacancy}/board"))["columns"]!.AsArray().Select(c => c!["stage"]!["name"]!.GetValue<string>()).ToList();
            columns.Take(3).ShouldBe(["Резюме отримано", "Перший дзвінок", "Тестове завдання"]);
            var funnel = (await s.RecruiterEast.GetJson($"{Api}/analytics?vacancyId={vacancy}"))["stages"]!.AsArray();
            funnel.Select(f => f!["name"]!.GetValue<string>()).Take(3).ShouldBe(["Резюме отримано", "Перший дзвінок", "Тестове завдання"]);

            // Поки на етапі є кандидат, вимкнути його не можна; потім кандидат лишається у воронці за попереднім етапом.
            (await (await hr.Put($"{Api}/stages/{custom}/active", new { isActive = false })).Code()).ShouldBe("stage_in_use");
            await s.MoveOk(s.RecruiterEast, application, "hr_interview", sendLetter: false);
            (await hr.Put($"{Api}/stages/{custom}/active", new { isActive = false })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await s.RecruiterEast.GetJson($"{Api}/stages")).AsArray().ShouldNotContain(x => x!["code"]!.GetValue<string>() == custom);
            (await s.Move(s.RecruiterEast, application, custom)).IsSuccessStatusCode.ShouldBeFalse();
        }
        finally
        {
            await fx.Exec("update recruit.application set stage_code = 'screening' where stage_code like 'custom_%'");
            await Restore();
        }
    }

    [Fact]
    public async Task Stages_the_system_relies_on_keep_their_place_and_cannot_be_switched_off()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        try
        {
            foreach (var code in new[] { "received", "manager_interview", "security_check", "psych_check", "offer", "hired", "rejected" })
                (await (await hr.Put($"{Api}/stages/{code}/active", new { isActive = false })).Code()).ShouldBe("stage_required", code);
            (await (await hr.Put($"{Api}/stages/order", new { codes = new[] { "received", "screening", "hr_interview", "psych_check", "manager_interview", "security_check", "offer" } })).Code())
                .ShouldBe("stage_order_invalid");
            (await (await hr.Put($"{Api}/stages/order", new { codes = new[] { "received", "offer" } })).Code()).ShouldBe("stage_list_changed");
            // Лист вимикають і вмикають знову: повертається власний текст етапу, а не загальний.
            await hr.Put($"{Api}/stages/received", Body(Of(await Stages(hr), "received"), letter: false));
            Of(await Stages(hr), "received")["hasLetter"]!.GetValue<bool>().ShouldBeFalse();
            await hr.Put($"{Api}/stages/received", Body(Of(await Stages(hr), "received"), letter: true));
            (await fx.Sql<string>("select candidate_template as \"Value\" from recruit.pipeline_stage where code = 'received'")).ShouldBe("candidate.received");
        }
        finally { await Restore(); }
    }

    [Fact]
    public async Task Only_hr_admin_of_the_whole_company_configures_stages()
    {
        var s = await Slice1Scenario.Create(fx);
        (await s.RecruiterEast.Get($"{Api}/stages/settings")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var scoped = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.Sales));
        (await scoped.Get($"{Api}/stages/settings")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
