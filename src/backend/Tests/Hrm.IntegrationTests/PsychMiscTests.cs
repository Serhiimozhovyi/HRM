using System.Net;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class PsychMiscTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);

    [Fact]
    public async Task Toggles_off_answer_404_and_the_migration_seeds_them_off_with_settings()
    {
        var (_, e) = await _psych.NewEmployee();
        (await e.Get($"{PsychHarness.Base}/my/consent")).StatusCode.ShouldBe(HttpStatusCode.OK);
        try
        {
            await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.self-booking'");
            var off = await e.Get($"{PsychHarness.Base}/my/consent");
            off.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await off.Code()).ShouldBe("feature_disabled");
            await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych'");
            (await (await _psych.Lead()).Get($"{PsychHarness.Base}/dashboard")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        finally { await fx.EnableAllToggles(); }

        (await fx.Sql<int>("select count(*)::int as \"Value\" from settings.feature_toggle where key like 'psych%'")).ShouldBe(16);
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.stats.min-group'")).ShouldBe("5");
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.retention.years'")).ShouldBe("3");
        // Зріз 2: налаштування карток кандидатів (тогл psych.assessments міграція сідить вимкненим; тести вмикають усі тогли).
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.candidate-consent-version'")).ShouldBe("1");
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.assessments.queue-max'")).ShouldBe("200");
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.assessments.draft-retention-days'")).ShouldBe("90");
        // Зріз 3: тогл psych.groups і налаштування заходів.
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.groups.max-capacity'")).ShouldBe("200");
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.groups.cancel-min-hours'")).ShouldBe("2");
        (await fx.Sql<int>("select count(*)::int as \"Value\" from settings.setting where key like 'psych.groups.%'")).ShouldBe(9);
        (await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'psych.reports.export-per-hour'")).ShouldBe("20");
    }

    [Fact]
    public async Task Psychologist_reads_own_profile_and_a_plain_employee_gets_404()
    {
        var psychologist = await _psych.NewPsychologist("Профіль-Тест");
        var response = await psychologist.Client.Get($"{PsychHarness.Base}/staff/me");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await psychologist.Client.Read<System.Text.Json.Nodes.JsonNode>(response))["id"]!.GetValue<Guid>().ShouldBe(psychologist.StaffId);

        var (_, employee) = await _psych.NewEmployee();
        (await employee.Get($"{PsychHarness.Base}/staff/me")).StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Care_templates_accept_only_date_time_and_format_and_are_deduplicated_per_user()
    {
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var notifications = scope.ServiceProvider.GetRequiredService<IUserNotifications>();
        var key = $"test:{Guid.NewGuid():N}";
        var model = new Dictionary<string, string> { ["date"] = "01.03.2027", ["time"] = "10:00", ["format"] = "онлайн" };

        await Should.ThrowAsync<ArgumentException>(() =>
            notifications.Send([user.Id], CareTemplateCodes.Reminder, new Dictionary<string, string> { ["date"] = "x", ["name"] = "Ім'я" }, key));
        (await notifications.Send([user.Id], CareTemplateCodes.Reminder, model, key)).ShouldBeGreaterThan(0);
        (await notifications.Send([user.Id], CareTemplateCodes.Reminder, model, key)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key = '{key}'")).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from notify.template where code like 'care.%'")).ShouldBeGreaterThanOrEqualTo(6);
    }
}
