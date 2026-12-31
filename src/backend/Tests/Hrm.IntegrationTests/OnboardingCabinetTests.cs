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

        // Задачі беремо не «першу за id» (UUIDv7 однієї мілісекунди не впорядковані): категорія «обліковий запис» потребує робочого email
        // при завершенні, тож її виключаємо; решта задач шаблону закривається без додаткових даних.
        var approvalTask = await fx.Sql<Guid>($"select id as \"Value\" from onboard.case_task where case_id = '{h.Case}' and status = 'open' and category <> 'account' and not requires_approval order by sort_order, title limit 1");
        var ownTask = await fx.Sql<Guid>($"select id as \"Value\" from onboard.case_task where case_id = '{h.Case}' and status = 'open' and category <> 'account' and not requires_approval and id <> '{approvalTask}' order by sort_order desc, title limit 1");
        await fx.Exec($"update onboard.case_task set status = 'pending_approval' where id = '{approvalTask}'");
        await fx.Exec($"update onboard.case_task set assignee_user_id = '{managerId}' where id = '{ownTask}'");
        var approvalKey = $"onboarding.task-approval:{approvalTask}";
        var taskKey = $"onboarding.task:{ownTask}";

        var keys = await InboxKeys(h.S.Manager);
        keys.ShouldContain(approvalKey);
        keys.ShouldContain(taskKey);
        // Чужий керівник, рекрутер і кадровик h.S.Hr (у справи є керівник) цих дій не бачать.
        foreach (var client in new[] { fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, other.S.Org.Sales)), h.S.RecruiterEast, h.S.Hr })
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

    [Fact]
    public async Task Inbox_task_link_goes_to_my_tasks_for_role_assignees_and_to_the_case_for_manager_and_mentor()
    {
        var h = await Started(5);
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.Sales);
        var open = await fx.Sql<string>($"select string_agg(id::text, ',' order by id) as \"Value\" from (select id from onboard.case_task where case_id = '{h.Case}' and status = 'open' order by id limit 2) t");
        var ids = open.Split(',').Select(Guid.Parse).ToList();
        await fx.Exec($"update onboard.case_task set assignee_user_id = '{it.Id}' where id = '{ids[0]}'");
        await fx.Exec($"update onboard.case_task set assignee_user_id = '{h.S.ManagerUser.Id}' where id = '{ids[1]}'");

        var itItem = (await fx.ClientFor(it).GetJson($"{Cabinet}/inbox"))["items"]!.AsArray()
            .Single(i => i!["key"]!.GetValue<string>() == $"onboarding.task:{ids[0]}")!;
        itItem["link"]!.GetValue<string>().ShouldBe("/onboarding/tasks");

        var managerItem = (await h.S.Manager.GetJson($"{Cabinet}/inbox"))["items"]!.AsArray()
            .Single(i => i!["key"]!.GetValue<string>() == $"onboarding.task:{ids[1]}")!;
        managerItem["link"]!.GetValue<string>().ShouldBe($"/onboarding/{h.Case}");
        managerItem["personName"]!.GetValue<string>().ShouldBe(await fx.Sql<string>($"select newcomer_name as \"Value\" from onboard.onboarding_case where id = '{h.Case}'"));

        // Наставник без права на картки справ потрапляє на «Мої підопічні», а не на закриту сторінку.
        var mentor = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update onboard.onboarding_case set mentor_user_id = '{mentor.Id}' where id = '{h.Case}'");
        await fx.Exec($"update onboard.case_task set assignee_user_id = '{mentor.Id}' where id = '{ids[0]}'");
        var mentorItem = (await fx.ClientFor(mentor).GetJson($"{Cabinet}/inbox"))["items"]!.AsArray()
            .Single(i => i!["key"]!.GetValue<string>() == $"onboarding.task:{ids[0]}")!;
        mentorItem["link"]!.GetValue<string>().ShouldBe("/my/mentees");
    }

    [Fact]
    public async Task Inbox_limit_applies_per_source_after_merging_kinds_and_totals_are_real_counts()
    {
        var h = await Started(5);
        var open = await fx.Sql<string>($"select string_agg(id::text, ',' order by id) as \"Value\" from (select id from onboard.case_task where case_id = '{h.Case}' and status = 'open' order by id limit 6) t");
        var ids = open.Split(',').Select(Guid.Parse).ToList();
        ids.Count.ShouldBe(6);
        foreach (var id in ids.Take(3)) await fx.Exec($"update onboard.case_task set status = 'pending_approval' where id = '{id}'");
        foreach (var id in ids.Skip(3)) await fx.Exec($"update onboard.case_task set assignee_user_id = '{h.S.ManagerUser.Id}' where id = '{id}'");

        await fx.Exec("update settings.setting set value = '2' where key = 'manager-cabinet.inbox-max-per-source'");
        try
        {
            var inbox = await h.S.Manager.GetJson($"{Cabinet}/inbox");
            // Два види дій по 3: ліміт 2 діє на джерело (2 дії), а не на кожен вид (4); лічильник і модуль — справжні 6.
            inbox["items"]!.AsArray().Count(i => i!["module"]!.GetValue<string>() == "Onboarding").ShouldBe(2);
            inbox["truncated"]!.GetValue<bool>().ShouldBeTrue();
            inbox["total"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(6);
            inbox["modules"]!.AsArray().Single(m => m!["module"]!.GetValue<string>() == "Onboarding")!["count"]!.GetValue<int>()
                .ShouldBeGreaterThanOrEqualTo(6);
        }
        finally { await fx.Exec("update settings.setting set value = '100' where key = 'manager-cabinet.inbox-max-per-source'"); }

        var full = await h.S.Manager.GetJson($"{Cabinet}/inbox");
        full["truncated"]!.GetValue<bool>().ShouldBeFalse();
        full["items"]!.AsArray().Count(i => i!["module"]!.GetValue<string>() == "Onboarding").ShouldBeGreaterThanOrEqualTo(6);
    }

    [Fact]
    public async Task Decision_due_flag_in_newcomers_and_the_probation_decision_inbox_item_always_agree()
    {
        var h = await Started(10);
        var key = $"onboarding.probation-decision:{h.Case}";

        async Task<(bool Flag, bool InInbox)> State()
        {
            var flag = (await h.S.Manager.GetJson($"{Cabinet}/newcomers"))["items"]!.AsArray().Single()!["decisionDue"]!.GetValue<bool>();
            return (flag, (await InboxKeys(h.S.Manager)).Contains(key));
        }
        foreach (var offset in new[] { 100, 20, 14, 10, 0, -3 })
        {
            await fx.Exec($"update onboard.onboarding_case set probation_end_date = (now() at time zone 'Europe/Kyiv')::date + {offset} where id = '{h.Case}'");
            var (flag, inInbox) = await State();
            flag.ShouldBe(inInbox, $"кінець ВТ через {offset} днів");
            if (offset <= 3) flag.ShouldBeTrue($"кінець ВТ через {offset} днів");
        }
        await fx.Exec($"update onboard.onboarding_case set probation_end_date = (now() at time zone 'Europe/Kyiv')::date + 100 where id = '{h.Case}'");
        (await State()).ShouldBe((false, false));

        // Продовження ВТ не закриває рішення: поки немає остаточного, обидва показують «час рішення».
        await fx.Exec($"update onboard.onboarding_case set probation_end_date = (now() at time zone 'Europe/Kyiv')::date + 2 where id = '{h.Case}'");
        var extend = await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision",
            new { decision = "extended", newEndDate = CabinetExtensions.Today().AddDays(5).ToString("yyyy-MM-dd"), readiness = 3, comment = "Вигадано" });
        extend.IsSuccessStatusCode.ShouldBeTrue(await extend.Content.ReadAsStringAsync());
        var (flagAfter, inboxAfter) = await State();
        flagAfter.ShouldBe(inboxAfter);
        flagAfter.ShouldBeTrue();
    }

    [Fact]
    public async Task Sibling_department_people_vacancies_and_cases_never_reach_a_user_whose_source_permissions_cover_one_child()
    {
        var s = await Slice1Scenario.Create(fx);
        await Hire(s);                         // справа у «Схід»
        await Hire(s, west: true);             // справа у «Захід»: сусідній підрозділ
        await s.OpenVacancy();                 // найм закрив вакансії: відкриті вакансії в обох підрозділах
        await s.OpenVacancy(west: true);
        await using var org = await OrgData.Create(fx);
        await org.Employ(await org.Person("Східненко", "Сергій"), s.Org.EastUnit, CabinetExtensions.Ago(200));
        await org.Employ(await org.Person("Західненко", "Захар"), s.Org.WestUnit, CabinetExtensions.Ago(200));

        // Кабінет — на корені «Комерційний департамент», а команда, вакансії й справи — лише на «Схід».
        var cabinetRole = await fx.CreateRole("manager.cabinet.read");
        var sourceRole = await fx.CreateRole("manager.team.read", "recruiting.vacancy.read", "onboarding.case.read");
        var user = await fx.UserWithRole(cabinetRole, ScopeKind.Subtree, s.Org.Sales);
        await fx.Grant(user, sourceRole, ScopeKind.Subtree, s.Org.East);
        var client = fx.ClientFor(user);

        var team = await client.GetJson($"{Cabinet}/team");
        var names = team["people"]!.AsArray().Select(p => p!["fullName"]!.GetValue<string>()).ToList();
        names.ShouldContain(n => n.StartsWith("Східненко"));
        names.ShouldNotContain(n => n.StartsWith("Західненко"));
        team["people"]!.AsArray().All(p => p!["departmentId"]!.GetValue<Guid>() == s.Org.East).ShouldBeTrue();
        team["departments"]!.AsArray().Select(d => d!["id"]!.GetValue<Guid>()).ShouldNotContain(s.Org.West);
        team["vacantSlots"]!.AsArray().All(v => v!["departmentId"]!.GetValue<Guid>() == s.Org.East).ShouldBeTrue();

        var vacancies = (await client.GetJson($"{Cabinet}/vacancies"))["items"]!.AsArray();
        vacancies.ShouldNotBeEmpty();
        vacancies.All(v => v!["departmentId"]!.GetValue<Guid>() == s.Org.East).ShouldBeTrue();

        var newcomers = (await client.GetJson($"{Cabinet}/newcomers"))["items"]!.AsArray();
        newcomers.ShouldNotBeEmpty();
        newcomers.All(n => n!["departmentId"]!.GetValue<Guid>() == s.Org.East).ShouldBeTrue();

        // Те саме без departmentId у плитках: вакансії лише зі «Схід», а «непокриті ставки» невідомі (область штату ширша за область вакансій).
        var tile = (await client.GetJson($"{Cabinet}/summary"))["vacancies"]!;
        tile["open"]!.GetValue<int>().ShouldBe(vacancies.Count);
        tile["uncoveredVacantRates"].ShouldBeNull();
        (await s.Manager.GetJson($"{Cabinet}/summary"))["vacancies"]!["uncoveredVacantRates"].ShouldNotBeNull();
    }
}
