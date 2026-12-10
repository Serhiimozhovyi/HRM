using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Кабінет керівника, частина Onboarding: новачки й вхідні дії адаптації (використовує допоміжні методи <see cref="OnboardingTests"/>).</summary>
public partial class OnboardingTests
{
    private const string Cabinet = "/api/v1/manager";

    private static async Task<List<string>> InboxKeys(ApiClient client) =>
        (await client.GetJson($"{Cabinet}/inbox"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();

    [Fact]
    public async Task Cabinet_newcomers_show_progress_overdue_and_never_foreign_cases()
    {
        var h = await Started(10);
        var foreign = await Started(10);
        var tasks = (await Card(h.S.Hr, h.Case))["tasks"]!.AsArray();
        var total = tasks.Count;

        var before = (await h.S.Manager.GetJson($"{Cabinet}/newcomers"))["items"]!.AsArray();
        var row = before.Single()!;
        row["caseId"]!.GetValue<Guid>().ShouldBe(h.Case);
        row["status"]!.GetValue<string>().ShouldBe("probation");
        row["tasksTotal"]!.GetValue<int>().ShouldBe(total);
        var overdueBefore = row["tasksOverdue"]!.GetValue<int>();
        row["nextCheckpointDay"].ShouldNotBeNull();
        before.Select(r => r!["caseId"]!.GetValue<Guid>()).ShouldNotContain(foreign.Case);

        // Прострочена незавершена задача підсвічує новачка в плитці й таблиці.
        var open = await fx.Sql<Guid>($"select id as \"Value\" from onboard.case_task where case_id = '{h.Case}' and status = 'open' and (due_date is null or due_date >= (now() at time zone 'Europe/Kyiv')::date) limit 1");
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date - 3 where id = '{open}'");
        var after = (await h.S.Manager.GetJson($"{Cabinet}/newcomers"))["items"]!.AsArray().Single()!;
        after["tasksOverdue"]!.GetValue<int>().ShouldBe(overdueBefore + 1);
        after["overdue"]!.GetValue<bool>().ShouldBeTrue();
        var tile = (await h.S.Manager.GetJson($"{Cabinet}/summary"))["newcomers"]!;
        tile["count"]!.GetValue<int>().ShouldBe(1);
        tile["overdue"]!.GetValue<int>().ShouldBe(1);

        // Дані новачка в таблиці мінімальні: ні пошти, ні телефону.
        var text = await (await h.S.Manager.Get($"{Cabinet}/newcomers")).Content.ReadAsStringAsync();
        text.ShouldNotContain(h.Email);
    }

    [Fact]
    public async Task Cabinet_newcomers_are_hidden_without_the_case_permission_or_when_onboarding_is_off()
    {
        var h = await Started(5);
        var role = await fx.CreateRole("manager.cabinet.read");
        var user = await fx.UserWithRole(role, ScopeKind.Subtree, h.S.Org.Sales);
        var client = fx.ClientFor(user);
        (await client.Get($"{Cabinet}/newcomers")).StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
        (await client.GetJson($"{Cabinet}/summary"))["newcomers"].ShouldBeNull();

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding'");
        try
        {
            (await h.S.Manager.GetJson($"{Cabinet}/summary"))["newcomers"].ShouldBeNull();
            (await h.S.Manager.GetJson($"{Cabinet}/scope"))["sections"]!["newcomers"]!.GetValue<bool>().ShouldBeFalse();
            (await InboxKeys(h.S.Manager)).ShouldNotContain(k => k.StartsWith("onboarding."));
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'onboarding'"); }
    }

    [Fact]
    public async Task Inbox_task_approval_and_task_kinds_appear_for_the_right_user_and_clear_after_the_action()
    {
        var h = await Started(5);
        var other = await Started(5);
        var managerId = (await Card(h.S.Hr, h.Case))["managerUserId"]!.GetValue<Guid>();
        managerId.ShouldBe(h.S.ManagerUser.Id);

        var approvalTask = await fx.Sql<Guid>($"select id as \"Value\" from onboard.case_task where case_id = '{h.Case}' and status = 'open' order by id limit 1");
        var ownTask = await fx.Sql<Guid>($"select id as \"Value\" from onboard.case_task where case_id = '{h.Case}' and status = 'open' and id <> '{approvalTask}' order by id limit 1");
        await fx.Exec($"update onboard.case_task set status = 'pending_approval' where id = '{approvalTask}'");
        await fx.Exec($"update onboard.case_task set assignee_user_id = '{managerId}' where id = '{ownTask}'");
        var approvalKey = $"onboarding.task-approval:{approvalTask}";
        var taskKey = $"onboarding.task:{ownTask}";

        var keys = await InboxKeys(h.S.Manager);
        keys.ShouldContain(approvalKey);
        keys.ShouldContain(taskKey);
        // Чужий керівник, рекрутер і кадровик (у справи є керівник) цих дій не бачать.
        foreach (var client in new[] { fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, other.S.Org.Sales)), h.S.RecruiterEast })
        {
            var foreignKeys = await InboxKeys(client);
            foreignKeys.ShouldNotContain(approvalKey);
            foreignKeys.ShouldNotContain(taskKey);
        }
        (await InboxKeys(h.S.Manager)).ShouldNotContain(k => k.Contains(other.Case.ToString()));
        var link = (await h.S.Manager.GetJson($"{Cabinet}/inbox"))["items"]!.AsArray()
            .Single(i => i!["key"]!.GetValue<string>() == approvalKey)!["link"]!.GetValue<string>();
        link.ShouldBe($"/onboarding/{h.Case}");

        (await h.S.Manager.Post($"{Api}/tasks/{approvalTask}/approve")).EnsureSuccessStatusCode();
        (await h.S.Manager.Post($"{Api}/tasks/{ownTask}/complete", new { comment = "Вигадано" })).EnsureSuccessStatusCode();
        var cleared = await InboxKeys(h.S.Manager);
        cleared.ShouldNotContain(approvalKey);
        cleared.ShouldNotContain(taskKey);
    }

    [Fact]
    public async Task Inbox_checkpoint_form_appears_for_the_manager_and_clears_after_the_answer()
    {
        var h = await Started(32);
        await Daily();   // перший запуск лише планує точки; статуси оновлює наступний
        var checkpoints = (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/checkpoints"))).AsArray();
        var day30 = checkpoints.First(c => c!["day"]!.GetValue<int>() == 30)!;
        var id = day30["id"]!.GetValue<Guid>();
        day30["status"]!.GetValue<string>().ShouldBe("due");
        var key = $"onboarding.checkpoint-form:{id}";
        (await InboxKeys(h.S.Manager)).ShouldContain(key);
        (await InboxKeys(h.S.RecruiterEast)).ShouldNotContain(key);

        var answers = new { duties = 4, quality = 4, pace = 4, teamwork = 4, comment = "Вигадано" };
        (await h.S.Manager.Post($"{Api}/checkpoints/{id}/responses", new { formCode = "manager-30", answers })).EnsureSuccessStatusCode();
        (await InboxKeys(h.S.Manager)).ShouldNotContain(key);
    }

    [Fact]
    public async Task Inbox_probation_decision_appears_near_the_end_and_clears_after_the_decision()
    {
        var h = await Started(10);
        var key = $"onboarding.probation-decision:{h.Case}";
        (await InboxKeys(h.S.Manager)).ShouldNotContain(key);   // до кінця ВТ ще далеко

        await fx.Exec($"update onboard.onboarding_case set probation_end_date = (now() at time zone 'Europe/Kyiv')::date + 10 where id = '{h.Case}'");
        (await InboxKeys(h.S.Manager)).ShouldContain(key);
        var row = (await h.S.Manager.GetJson($"{Cabinet}/newcomers"))["items"]!.AsArray().Single()!;
        row["decisionDue"]!.GetValue<bool>().ShouldBeTrue();
        (await InboxKeys(h.S.Hr)).ShouldNotContain(key);

        // Прострочений строк: дія прострочена й стоїть першою.
        await fx.Exec($"update onboard.onboarding_case set probation_end_date = (now() at time zone 'Europe/Kyiv')::date - 2 where id = '{h.Case}'");
        var inbox = await h.S.Manager.GetJson($"{Cabinet}/inbox");
        var item = inbox["items"]!.AsArray().Single(i => i!["key"]!.GetValue<string>() == key)!;
        item["overdue"]!.GetValue<bool>().ShouldBeTrue();
        inbox["overdueTotal"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(1);
        inbox["items"]!.AsArray()[0]!["overdue"]!.GetValue<bool>().ShouldBeTrue();

        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 4, comment = "Вигадано" })).EnsureSuccessStatusCode();
        (await InboxKeys(h.S.Manager)).ShouldNotContain(key);
    }
}
