using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>БВ-7: виключення новачка з автоматизації (причина, історія, повернення). Усі дані вигадані.</summary>
public partial class OnboardingTests
{
    private const string PausedReason = "Навчання проводить бригадир на місці";

    private static async Task<HttpStatusCode> Status(Task<HttpResponseMessage> call) => (await call).StatusCode;

    [Fact]
    public async Task Newcomer_is_excluded_from_automation_with_a_reason_and_can_be_returned()
    {
        var h = await Hire();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East);
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var url = $"{Api}/cases/{h.Case}/automation";
        var before = await Card(h.S.Hr, h.Case);
        before["canExcludeFromAutomation"]!.GetValue<bool>().ShouldBeTrue();
        before["automationExclusion"].ShouldBeNull();

        (await Status(h.S.Hr.Post($"{url}/exclude", new { reason = " " }))).ShouldBe(HttpStatusCode.BadRequest);
        (await Status(h.S.Manager.Post($"{url}/exclude", new { reason = "x" }))).ShouldBe(HttpStatusCode.Forbidden);
        (await Status(h.S.Hr.Post($"{url}/resume"))).ShouldBe(HttpStatusCode.Conflict);
        var paused = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{url}/exclude", new { reason = PausedReason }));
        paused["automationExclusion"]!["reason"]!.GetValue<string>().ShouldBe(PausedReason);
        paused["tasks"]!.AsArray().Count.ShouldBe(before["tasks"]!.AsArray().Count, "пункти плану лишаються");
        (await Status(h.S.Hr.Post($"{url}/exclude", new { reason = "ще раз" }))).ShouldBe(HttpStatusCode.Conflict);

        // Пункт новачка мовчить, пункт ІТ нагадується як завжди.
        var own = TaskOf(paused, "account")["id"]!.GetValue<Guid>();
        var equipment = TaskOf(paused, "equipment")["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.case_task set assignee_kind = 'newcomer', assignee_role = null, status = 'open', due_date = (now() at time zone 'Europe/Kyiv')::date - 10 where id = '{own}'");
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date + 1 where id = '{equipment}'");
        await Reminders();
        await fx.Drain();
        (await Count($"platform.outbox_message where type like 'onboarding.task-%' and type <> 'onboarding.task-assigned' and payload->>'TaskId' = '{own}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where user_id = '{it.Id}' and dedupe_key like 'onboarding.task-due-soon:{equipment}:%'")).ShouldBe(1);

        // Причина не потрапляє в аудит змін; у історії її бачить кадровик.
        (await Count($"audit.change_log where changes::text like '%{PausedReason}%'")).ShouldBe(0);
        var history = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/history"));
        history.AsArray().Single(e => e!["kind"]!.GetValue<string>() == "automation_excluded")!["data"]!["reason"]!.GetValue<string>().ShouldBe(PausedReason);

        var resumed = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{url}/resume"));
        resumed["automationExclusion"].ShouldBeNull();
        await Reminders();
        (await Count($"platform.outbox_message where type = 'onboarding.task-overdue' and payload->>'TaskId' = '{own}'")).ShouldBeGreaterThan(0);
        // Попередній період лишається в історії, і людину можна виключити знову.
        await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{url}/exclude", new { reason = "Друга вигадана причина" }));
        (await Count($"onboard.automation_exclusion where case_id = '{h.Case}'")).ShouldBe(2);
    }

    [Fact]
    public async Task Excluded_newcomer_gets_no_checkpoint_notice_but_the_manager_does()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today());
        await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/automation/exclude", new { reason = PausedReason }));
        await Daily();
        await fx.Drain();
        var day1 = await fx.Sql<Guid>($"select id as \"Value\" from onboard.checkpoint where case_id = '{h.Case}' and day = 1");
        (await Count($"notify.inbox_item where user_id = '{h.S.ManagerUser.Id}' and dedupe_key = 'onboarding.checkpoint-due:{day1}'")).ShouldBe(1);
        (await Count($"notify.email_outbox where to_email = '{h.Email}' and dedupe_key = 'onboarding.checkpoint-due:{day1}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Exclusion_toggle_off_hides_the_action_and_stops_the_effect()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/automation/exclude", new { reason = PausedReason }));
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding.automation-exclusion'");
        try
        {
            (await Status(h.S.Hr.Post($"{Api}/cases/{h.Case}/automation/resume"))).ShouldBe(HttpStatusCode.NotFound);
            var card = await Card(h.S.Hr, h.Case);
            card["canExcludeFromAutomation"]!.GetValue<bool>().ShouldBeFalse();
            card["automationExclusion"].ShouldBeNull();
        }
        finally { await fx.EnableAllToggles(); }
    }

    [Fact]
    public async Task Manager_is_reminded_once_to_prepare_the_workplace_and_again_after_the_start_date_moves()
    {
        var h = await Hire();
        Task<int> Notices(Guid user) => Count($"notify.inbox_item where user_id = '{user}' and dedupe_key like 'onboarding.workplace-due:{h.Case}:%'");
        async Task Remind() { await Reminders(); await fx.Drain(); }

        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        await Remind();
        (await Notices(h.S.ManagerUser.Id)).ShouldBe(0, "до виходу ще далеко");

        await Update(h.S.Hr, h.Case, Today().AddDays(3));
        await Remind();
        await Remind();
        (await Notices(h.S.ManagerUser.Id)).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{h.S.ManagerUser.Id}' and dedupe_key like 'onboarding.workplace-due:{h.Case}:%' and link = '/onboarding/{h.Case}'")).ShouldBe(1);

        await Update(h.S.Hr, h.Case, Today().AddDays(2));
        await Remind();
        (await Notices(h.S.ManagerUser.Id)).ShouldBe(2, "дату виходу перенесено");

        // Усі пункти «Робоче місце» закрито: нагадувати нема про що.
        await Update(h.S.Hr, h.Case, Today().AddDays(1));
        await fx.Exec($"update onboard.case_task set category = 'workplace', status = 'done' where case_id = '{h.Case}' and category = 'equipment'");
        await fx.Exec($"update onboard.case_task set status = 'done' where case_id = '{h.Case}' and category = 'workplace'");
        await Remind();
        (await Notices(h.S.ManagerUser.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task Workplace_reminder_goes_to_hr_without_a_manager_and_is_off_with_its_toggle()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(2));
        var hr = await fx.CreateUser("hr_admin", ScopeKind.Subtree, h.S.Org.East);
        await fx.Exec($"update onboard.onboarding_case set manager_user_id = null where id = '{h.Case}'");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding.workplace-reminder'");
        try
        {
            await Reminders();
            (await Count($"platform.outbox_message where type = 'onboarding.workplace-due' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(0);
        }
        finally { await fx.EnableAllToggles(); }
        await Reminders();
        await fx.Drain();
        (await Count($"notify.inbox_item where user_id = '{hr.Id}' and dedupe_key like 'onboarding.workplace-due:{h.Case}:%'")).ShouldBe(1);
    }
}
