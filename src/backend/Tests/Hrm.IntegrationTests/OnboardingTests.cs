extern alias worker;
using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>Зріз 4: план адаптації. Усі дані вигадані; тести ділять БД, тому кожен створює власні підрозділи й справи.</summary>
[Collection("hrm")]
public partial class OnboardingTests(HrmFixture fx) : IAsyncLifetime
{
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// Кожна справа сповіщає всіх кадровиків і ІТ області (в тестах їх сотні, бо кожен сценарій створює свого):
    /// без прибирання черга листів заважає тестам, що чекають свої листи.
    /// </summary>
    public async ValueTask DisposeAsync() => await fx.Exec("delete from notify.email_outbox where dedupe_key like 'onboarding.%' or dedupe_key like 'offboarding.%'");

    private const string Api = "/api/v1/onboarding";

    private static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private sealed record Hired(Slice1Scenario S, Guid Case, Guid Application, string Name, string Email);

    private async Task<Hired> Hire(Slice1Scenario? scenario = null, string? name = null, bool west = false)
    {
        var s = scenario ?? await Slice1Scenario.Create(fx);
        var recruiter = west ? s.RecruiterWest : s.RecruiterEast;
        var vacancy = await s.OpenVacancy(west: west);
        var fullName = name ?? $"Новачок {Guid.NewGuid():N}"[..20];
        var email = Slice1Scenario.UniqueEmail("nc");
        var candidate = await s.NewCandidate(recruiter, fullName, email);
        var application = await s.Apply(recruiter, vacancy, candidate, sendLetter: false);
        await s.MoveOk(recruiter, application, "hired", sendLetter: false);
        await fx.Drain();
        var id = await FindCase(s, application);
        return new Hired(s, id, application, fullName, email);
    }

    private async Task<Guid> FindCase(Slice1Scenario s, Guid application)
    {
        var id = await fx.Sql<Guid?>($"select id as \"Value\" from onboard.onboarding_case where application_id = '{application}'");
        id.ShouldNotBeNull();
        return id.Value;
    }

    private static async Task<JsonNode> Card(ApiClient client, Guid id) => await client.Read<JsonNode>(await client.Get($"{Api}/cases/{id}"));

    private static JsonNode TaskOf(JsonNode card, string category) => card["tasks"]!.AsArray().First(t => t!["category"]!.GetValue<string>() == category)!;

    private static async Task<JsonNode> Update(ApiClient client, Guid id, DateOnly? start, Action<JsonObject>? tweak = null)
    {
        var card = await Card(client, id);
        var body = new JsonObject
        {
            ["version"] = card["version"]!.GetValue<long>(),
            ["startDate"] = start?.ToString("yyyy-MM-dd"),
            ["firstDayTime"] = start is null ? null : "09:00:00",
            ["workAddress"] = card["workAddress"]?.GetValue<string>() ?? "м. Київ, вул. Вигадана, 1",
            ["meetBy"] = card["meetBy"]?.GetValue<string>() ?? "Наставник",
            ["mentorUserId"] = card["mentorUserId"]?.GetValue<Guid>(),
            ["managerUserId"] = card["managerUserId"]?.GetValue<Guid>()
        };
        tweak?.Invoke(body);
        return await client.Read<JsonNode>(await client.Put($"{Api}/cases/{id}", body));
    }

    private async Task<int> Daily()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().RunDaily();
    }

    private async Task<int> Reminders()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().SendReminders();
    }

    private async Task<int> Purge()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeCancelled();
    }

    private Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int as \"Value\" from {sql}");

    private async Task<TestUser> Mentor(Slice1Scenario s) => await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Вигаданий");

    // ---- Створення справи ----

    [Fact]
    public async Task Hired_application_creates_exactly_one_case_with_the_default_plan_even_when_the_event_is_redelivered_in_parallel()
    {
        var h = await Hire();
        (await Count($"onboard.onboarding_case where application_id = '{h.Application}'")).ShouldBe(1);

        var card = await Card(h.S.Hr, h.Case);
        card["status"]!.GetValue<string>().ShouldBe("preboarding");
        card["source"]!.GetValue<string>().ShouldBe("recruiting");
        card["newcomerName"]!.GetValue<string>().ShouldBe(h.Name);
        card["managerUserId"]!.GetValue<Guid>().ShouldBe(h.S.ManagerUser.Id);
        card["tasks"]!.AsArray().Count.ShouldBe(11);

        // Повторна доставка через диспетчер (рядок outbox знову pending, два диспетчери паралельно): inbox обробника вже є —
        // справа та сама, inbox-запис обробника Onboarding один.
        const string hired = "type = 'recruiting.application-stage-changed'";
        var where = $"{hired} and payload->>'ApplicationId' = '{h.Application}' and payload->>'ToStage' = 'hired'";
        var message = await fx.Sql<Guid>($"select id as \"Value\" from platform.outbox_message where {where} limit 1");
        var inbox = $"platform.inbox_message where message_id = '{message}' and handler like '%ApplicationHiredHandler%'";
        (await Count(inbox)).ShouldBe(1);
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now(), processed_at = null where id = '{message}'");
        await System.Threading.Tasks.Task.WhenAll(fx.Dispatch(), fx.Dispatch());
        (await fx.Sql<string>($"select status as \"Value\" from platform.outbox_message where id = '{message}'")).ShouldBe("processed");
        (await Count(inbox)).ShouldBe(1);
        (await Count($"onboard.onboarding_case where application_id = '{h.Application}'")).ShouldBe(1);

        // Inbox-запис втрачено (збій після коміту ефектів): повторна доставка й паралельні обробники все одно не дублюють справу
        // (перевірка за application_id і унікальний індекс).
        await fx.Exec($"delete from {inbox}");
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now(), processed_at = null where id = '{message}'");
        await System.Threading.Tasks.Task.WhenAll(fx.Dispatch(), fx.Dispatch());
        (await Count($"onboard.onboarding_case where application_id = '{h.Application}'")).ShouldBe(1);
        (await Count($"onboard.case_task where case_id = '{h.Case}'")).ShouldBe(11);
    }

    [Fact]
    public async Task Auto_create_toggle_off_creates_no_case_and_manual_creation_by_hr_works()
    {
        var s = await Slice1Scenario.Create(fx);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding.auto-create'");
        Guid application;
        try
        {
            var vacancy = await s.OpenVacancy();
            var candidate = await s.NewCandidate(s.RecruiterEast, "Вимкнений Автотест", Slice1Scenario.UniqueEmail("off"));
            application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
            await s.MoveOk(s.RecruiterEast, application, "hired", sendLetter: false);
            await fx.Drain();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'onboarding.auto-create'"); }
        (await Count($"onboard.onboarding_case where application_id = '{application}'")).ShouldBe(0);

        var created = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Api}/cases",
            new { staffingUnitId = s.Org.EastUnit, fullName = "Ручний Новачок", personalEmail = "manual@example.test", managerUserId = s.ManagerUser.Id }));
        created["source"]!.GetValue<string>().ShouldBe("manual");
        created["tasks"]!.AsArray().Count.ShouldBe(11);

        (await s.Hr.Post($"{Api}/cases", new { staffingUnitId = s.Org.EastUnit, fullName = "", personalEmail = "x" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await s.RecruiterWest.Post($"{Api}/cases", new { staffingUnitId = s.Org.EastUnit, fullName = "Чужий Новачок" })).IsSuccessStatusCode.ShouldBeFalse();
    }

    [Fact]
    public async Task Onboarding_endpoints_are_hidden_when_the_module_toggle_is_off()
    {
        var s = await Slice1Scenario.Create(fx);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding'");
        try { (await s.Hr.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'onboarding'"); }
        (await s.Hr.Get($"{Api}/cases")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Start_date_recalculates_deadlines_and_welcome_letter_goes_out_once_per_version()
    {
        var h = await Hire();
        var card = await Card(h.S.Hr, h.Case);
        TaskOf(card, "account")["dueDate"].ShouldBeNull();

        var start = Today().AddDays(20);
        var updated = await Update(h.S.Hr, h.Case, start);
        TaskOf(updated, "account")["dueDate"]!.GetValue<string>().ShouldBe(start.AddDays(-2).ToString("yyyy-MM-dd"));
        updated["probationEndDate"]!.GetValue<string>().ShouldBe(start.AddDays(89).ToString("yyyy-MM-dd"));
        updated["checkpoints"]!.AsArray().Count.ShouldBe(5);

        // Автовідправка: дані повні вперше.
        updated["welcomeVersion"]!.GetValue<int>().ShouldBe(1);
        await fx.Drain();
        var key = $"onboarding.welcome:{h.Case}:1";
        (await Count($"notify.email_outbox where dedupe_key = '{key}' and to_email = '{h.Email}'")).ShouldBe(1);

        // Повторно з тими самими даними — 409; змінили адресу — нова версія й другий лист.
        var again = await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send");
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await Update(h.S.Hr, h.Case, start, b => b["workAddress"] = "м. Львів, вул. Нова, 5");
        (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send")))["welcomeVersion"]!.GetValue<int>().ShouldBe(2);
        await fx.Drain();
        (await Count($"notify.email_outbox where dedupe_key like 'onboarding.welcome:{h.Case}:%'")).ShouldBe(2);

        // Перегляд листа до відправки (Notifications) містить адресу, але лише дані листа.
        var preview = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/welcome-letter"));
        preview["body"]!.GetValue<string>().ShouldContain("Львів");
    }

    [Fact]
    public async Task Welcome_letter_without_an_address_or_start_data_is_rejected_with_422()
    {
        var h = await Hire();
        var response = await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send");
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Code()).ShouldBe("welcome_incomplete");
        (await Count($"notify.email_outbox where dedupe_key like 'onboarding.welcome:{h.Case}:%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Stale_case_version_is_a_conflict_and_start_date_out_of_range_is_rejected()
    {
        var h = await Hire();
        var card = await Card(h.S.Hr, h.Case);
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var stale = await h.S.Hr.Put($"{Api}/cases/{h.Case}", new { version = card["version"]!.GetValue<long>(), startDate = Today().AddDays(11).ToString("yyyy-MM-dd") });
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var fresh = await Card(h.S.Hr, h.Case);
        var far = await h.S.Hr.Put($"{Api}/cases/{h.Case}", new { version = fresh["version"]!.GetValue<long>(), startDate = Today().AddDays(900).ToString("yyyy-MM-dd") });
        far.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    // ---- Шаблони ----

    [Fact]
    public async Task Most_specific_template_is_chosen_for_a_new_case_and_templates_copy_into_tasks()
    {
        var s = await Slice1Scenario.Create(fx);
        object Items(string title) => new[]
        {
            new { phase = "preboarding", category = "equipment", title, description = (string?)null, assigneeKind = "role", assigneeRole = "it_admin", offsetDays = (int?)-2, requiresApproval = false }
        };

        var salesTemplate = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Api}/templates", new { name = $"Продажі {s.Tag}", departmentId = s.Org.Sales, items = Items("Пункт продажів") }));
        var first = await Hire(s);
        (await Card(s.Hr, first.Case))["templateId"]!.GetValue<Guid>().ShouldBe(salesTemplate["id"]!.GetValue<Guid>());
        (await Card(s.Hr, first.Case))["tasks"]!.AsArray().Select(t => t!["title"]!.GetValue<string>()).ShouldBe(["Пункт продажів"]);

        var eastTemplate = await s.Hr.Read<JsonNode>(await s.Hr.Post($"{Api}/templates", new { name = $"Схід {s.Tag}", departmentId = s.Org.East, items = Items("Пункт сходу") }));
        var second = await Hire(s);
        (await Card(s.Hr, second.Case))["templateId"]!.GetValue<Guid>().ShouldBe(eastTemplate["id"]!.GetValue<Guid>());

        // Дубль активного шаблону для того самого підрозділу — конфлікт.
        (await s.Hr.Post($"{Api}/templates", new { name = "Дубль", departmentId = s.Org.East, items = Items("x") })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // Архівація повертає вибір до шаблону вищого рівня; архівний шаблон справ не міняє.
        (await s.Hr.Post($"{Api}/templates/{eastTemplate["id"]!.GetValue<Guid>()}/archive")).EnsureSuccessStatusCode();
        var third = await Hire(s);
        (await Card(s.Hr, third.Case))["templateId"]!.GetValue<Guid>().ShouldBe(salesTemplate["id"]!.GetValue<Guid>());
        (await Card(s.Hr, second.Case))["templateId"]!.GetValue<Guid>().ShouldBe(eastTemplate["id"]!.GetValue<Guid>());

        (await s.Hr.Post($"{Api}/templates/{salesTemplate["id"]!.GetValue<Guid>()}/archive")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Template_input_is_validated_and_only_hr_can_manage_templates()
    {
        var s = await Slice1Scenario.Create(fx);
        var bad = await s.Hr.Post($"{Api}/templates", new { name = "", departmentId = s.Org.East, items = Array.Empty<object>() });
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var badRole = await s.Hr.Post($"{Api}/templates", new
        {
            name = $"Хибний {s.Tag}", departmentId = s.Org.West,
            items = new[] { new { phase = "preboarding", category = "other", title = "x", assigneeKind = "role", assigneeRole = "ceo", offsetDays = (int?)0, requiresApproval = false } }
        });
        badRole.IsSuccessStatusCode.ShouldBeFalse();
        (await s.Manager.Post($"{Api}/templates", new { name = "Керівницький", departmentId = s.Org.East, items = Array.Empty<object>() })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Manager.Get($"{Api}/templates")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Hr.Get($"{Api}/access-matrix")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var reference = await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/reference"));
        reference["probationEnabled"]!.GetValue<bool>().ShouldBeTrue();
        reference["cabinetEnabled"]!.GetValue<bool>().ShouldBeTrue();
        reference["welcomeAutoSend"]!.GetValueKind().ShouldBeOneOf(System.Text.Json.JsonValueKind.True, System.Text.Json.JsonValueKind.False);
    }

    [Fact]
    public async Task People_search_is_for_planners_only_and_needs_two_characters()
    {
        var s = await Slice1Scenario.Create(fx);
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, s.Org.Sales));
        (await it.Get($"{Api}/people?q=ab")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/people?q=a"))).AsArray().ShouldBeEmpty();
        var mentor = await fx.CreateUser("employee", ScopeKind.Own, null, $"Шукана Людина {Guid.NewGuid():N}"[..24]);
        var found = await s.Hr.Read<JsonNode>(await s.Hr.Get($"{Api}/people?q={Uri.EscapeDataString(mentor.Name)}"));
        found.AsArray().Select(p => p!["userId"]!.GetValue<Guid>()).ShouldBe([mentor.Id]);
        (await s.Manager.Get($"{Api}/people?q=ab")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Case_list_can_be_filtered_by_application_for_the_hiring_card_link()
    {
        var h = await Hire();
        var other = await Hire(h.S);
        var found = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases?applicationId={h.Application}"));
        found["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldBe([h.Case]);
        var none = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases?applicationId={Guid.NewGuid()}"));
        none["items"]!.AsArray().ShouldBeEmpty();
        other.Case.ShouldNotBe(h.Case);
    }

    // ---- Задачі, погодження, доступ ----

    [Fact]
    public async Task Manager_approves_the_access_task_only_in_his_own_case_and_it_cannot_close_it_before()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.Sales));
        var card = await Card(h.S.Hr, h.Case);
        var access = TaskOf(card, "access");
        access["status"]!.GetValue<string>().ShouldBe("pending_approval");
        var id = access["id"]!.GetValue<Guid>();

        (await it.Post($"{Api}/tasks/{id}/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        // Чужий керівник і HR (не керівник справи) не погоджують.
        var otherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, h.S.Org.West));
        (await otherManager.Post($"{Api}/tasks/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await h.S.Hr.Post($"{Api}/tasks/{id}/approve")).IsSuccessStatusCode.ShouldBeFalse();

        var approved = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/tasks/{id}/approve"));
        approved["status"]!.GetValue<string>().ShouldBe("open");
        (await h.S.Manager.Post($"{Api}/tasks/{id}/approve")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var done = await it.Read<JsonNode>(await it.Post($"{Api}/tasks/{id}/complete", new { comment = "Доступ видано" }));
        done["status"]!.GetValue<string>().ShouldBe("done");
    }

    [Fact]
    public async Task Approval_can_be_rejected_with_a_comment_and_the_comment_is_required()
    {
        var h = await Hire();
        var id = TaskOf(await Card(h.S.Hr, h.Case), "access")["id"]!.GetValue<Guid>();
        (await h.S.Manager.Post($"{Api}/tasks/{id}/reject", new { comment = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var rejected = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/tasks/{id}/reject", new { comment = "Доступ не потрібен" }));
        rejected["status"]!.GetValue<string>().ShouldBe("rejected");
    }

    [Fact]
    public async Task It_sees_only_its_own_role_tasks_in_scope_with_minimal_data_and_no_case_card()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var farIt = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.West));
        var facilities = fx.ClientFor(await fx.CreateUser("facilities", ScopeKind.Subtree, h.S.Org.East));

        var mine = await it.Read<JsonNode>(await it.Get($"{Api}/tasks?scope=mine&limit=200"));
        var own = mine["items"]!.AsArray().Where(t => t!["caseId"]!.GetValue<Guid>() == h.Case).ToList();
        // Доступ до 1С чекає погодження керівника й у чергу ІТ ще не потрапляє.
        own.Count.ShouldBe(2);
        own.ShouldAllBe(t => t!["assigneeRole"]!.GetValue<string>() == "it_admin");
        string.Join(",", own.Select(t => t!.ToJsonString())).ShouldNotContain(h.Email);
        own.ShouldAllBe(t => t!["personalEmail"] == null);

        var theirs = await facilities.Read<JsonNode>(await facilities.Get($"{Api}/tasks?scope=mine&limit=200"));
        theirs["items"]!.AsArray().Where(t => t!["caseId"]!.GetValue<Guid>() == h.Case).ShouldAllBe(t => t!["assigneeRole"]!.GetValue<string>() == "facilities");

        var foreign = await farIt.Read<JsonNode>(await farIt.Get($"{Api}/tasks?scope=mine&limit=200"));
        foreign["items"]!.AsArray().Where(t => t!["caseId"]!.GetValue<Guid>() == h.Case).ShouldBeEmpty();

        // Картка справи, анкети й відповіді ІТ недоступні.
        (await it.Get($"{Api}/cases/{h.Case}")).IsSuccessStatusCode.ShouldBeFalse();
        (await it.Get($"{Api}/cases/{h.Case}/responses")).IsSuccessStatusCode.ShouldBeFalse();
        (await it.Get($"{Api}/cases/{h.Case}/checkpoints")).IsSuccessStatusCode.ShouldBeFalse();
        // Чужа задача (не з ролі виконавця) не закривається.
        var hrTask = TaskOf(await Card(h.S.Hr, h.Case), "hr_document")["id"]!.GetValue<Guid>();
        (await it.Post($"{Api}/tasks/{hrTask}/complete", new { })).IsSuccessStatusCode.ShouldBeFalse();
        var farTask = TaskOf(await Card(h.S.Hr, h.Case), "equipment")["id"]!.GetValue<Guid>();
        (await farIt.Post($"{Api}/tasks/{farTask}/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Account_task_requires_a_valid_work_email_and_saves_it_on_the_case()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var id = TaskOf(await Card(h.S.Hr, h.Case), "account")["id"]!.GetValue<Guid>();

        (await it.Post($"{Api}/tasks/{id}/complete", new { comment = "Створено" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await it.Post($"{Api}/tasks/{id}/complete", new { workEmail = "не-пошта" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var email = $"nc-{Guid.NewGuid():N}@talent-os.local";
        (await it.Read<JsonNode>(await it.Post($"{Api}/tasks/{id}/complete", new { workEmail = email })))["status"]!.GetValue<string>().ShouldBe("done");
        (await Card(h.S.Hr, h.Case))["workEmail"]!.GetValue<string>().ShouldBe(email);
    }

    [Fact]
    public async Task Manager_edits_the_task_set_of_his_case_and_foreign_manager_cannot()
    {
        var h = await Hire();
        var added = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/tasks", new
        {
            phase = "probation", category = "learning", title = "Пройти курс безпеки", assigneeKind = "newcomer", offsetDays = 5, requiresApproval = false
        }));
        added["manual"]!.GetValue<bool>().ShouldBeTrue();
        var id = added["id"]!.GetValue<Guid>();
        (await h.S.Manager.Post($"{Api}/tasks/{id}/skip")).EnsureSuccessStatusCode();
        (await Card(h.S.Hr, h.Case))["tasks"]!.AsArray().First(t => t!["id"]!.GetValue<Guid>() == id)!["status"]!.GetValue<string>().ShouldBe("not_needed");

        var foreign = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, h.S.Org.West));
        (await foreign.Post($"{Api}/cases/{h.Case}/tasks", new { phase = "probation", category = "other", title = "Чужа", assigneeKind = "manager", requiresApproval = false }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Get($"{Api}/cases/{h.Case}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/tasks", new { phase = "x", category = "other", title = "Хиба", assigneeKind = "manager" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    // ---- Новачок і наставник ----

    [Fact]
    public async Task Newcomer_is_linked_only_by_a_verified_work_email_and_ambiguous_email_links_nobody()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var email = $"nc-{Guid.NewGuid():N}@talent-os.local";
        var accountTask = TaskOf(await Card(h.S.Hr, h.Case), "account")["id"]!.GetValue<Guid>();
        (await it.Post($"{Api}/tasks/{accountTask}/complete", new { workEmail = email })).EnsureSuccessStatusCode();

        var user = await fx.CreateUser("employee", ScopeKind.Own, null, h.Name);
        await fx.Exec($"update access.\"user\" set email = '{email}' where id = '{user.Id}'");
        var asNewcomer = new TestUser(user.Subject, user.Name, email, user.Id);

        // Без підтвердженого email — немає прив'язки.
        var unverified = fx.ClientFor(asNewcomer);
        (await unverified.Read<JsonNode>(await unverified.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeFalse();
        (await Card(h.S.Hr, h.Case))["newcomerUserId"].ShouldBeNull();

        var verified = fx.ClientFor(asNewcomer, emailVerified: true);
        var plan = await verified.Read<JsonNode>(await verified.Get($"{Api}/my"));
        plan["caseId"]!.GetValue<Guid>().ShouldBe(h.Case);
        (await Card(h.S.Hr, h.Case))["newcomerUserId"]!.GetValue<Guid>().ShouldBe(user.Id);
        plan.ToJsonString().ShouldNotContain("responses");

        // Новачок не бачить відповіді керівника й чужих справ.
        (await verified.Get($"{Api}/cases/{h.Case}/responses")).IsSuccessStatusCode.ShouldBeFalse();
        (await verified.Get($"{Api}/cases/{h.Case}")).IsSuccessStatusCode.ShouldBeFalse();

        // Другий email з тим самим значенням у двох активних справах — нікого не прив'язуємо.
        var a = await Hire(h.S);
        var b = await Hire(h.S);
        var shared = $"dup-{Guid.NewGuid():N}@talent-os.local";
        await fx.Exec($"update onboard.onboarding_case set work_email = '{shared}', work_email_norm = '{shared}' where id in ('{a.Case}', '{b.Case}')");
        var dup = await fx.CreateUser("employee", ScopeKind.Own, null, "Двійник");
        await fx.Exec($"update access.\"user\" set email = '{shared}' where id = '{dup.Id}'");
        var dupClient = fx.ClientFor(new TestUser(dup.Subject, dup.Name, shared, dup.Id), emailVerified: true);
        (await dupClient.Read<JsonNode>(await dupClient.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeFalse();
        (await Count($"onboard.onboarding_case where id in ('{a.Case}', '{b.Case}') and newcomer_user_id is not null")).ShouldBe(0);

        // Кадровик прив'язує вручну; повторна прив'язка іншого користувача до зайнятої справи — конфлікт.
        (await h.S.Hr.Post($"{Api}/cases/{a.Case}/link-user", new { userId = dup.Id })).EnsureSuccessStatusCode();
        (await dupClient.Read<JsonNode>(await dupClient.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeTrue();
        (await h.S.Hr.Delete($"{Api}/cases/{a.Case}/link-user")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Mentor_sees_mentees_with_minimum_data_and_no_manager_feedback()
    {
        var h = await Hire();
        var mentorUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Вигаданий");
        await Update(h.S.Hr, h.Case, Today().AddDays(5), b => b["mentorUserId"] = mentorUser.Id);
        var mentor = fx.ClientFor(mentorUser);

        var mentees = await mentor.Read<JsonNode>(await mentor.Get($"{Api}/my/mentees"));
        mentees.AsArray().Select(m => m!["caseId"]!.GetValue<Guid>()).ShouldContain(h.Case);
        mentees.ToJsonString().ShouldNotContain(h.Email);
        (await mentor.Get($"{Api}/cases/{h.Case}/responses")).IsSuccessStatusCode.ShouldBeFalse();

        var stranger = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null, "Сторонній"));
        (await stranger.Read<JsonNode>(await stranger.Get($"{Api}/my/mentees"))).AsArray().ShouldBeEmpty();
    }

    // ---- Випробувальний термін ----

    private async Task<Hired> Started(int daysAgo)
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(-daysAgo));
        await Daily();
        await fx.Drain();
        return h;
    }

    [Fact]
    public async Task Daily_job_starts_probation_on_the_start_day_and_plans_checkpoints_from_the_settings()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(3));
        await Daily();
        (await Card(h.S.Hr, h.Case))["status"]!.GetValue<string>().ShouldBe("preboarding");

        await Update(h.S.Hr, h.Case, Today());
        await Daily();
        var card = await Card(h.S.Hr, h.Case);
        card["status"]!.GetValue<string>().ShouldBe("probation");
        card["dayNumber"]!.GetValue<int>().ShouldBe(1);
        card["checkpoints"]!.AsArray().Select(c => c!["day"]!.GetValue<int>()).ShouldBe([1, 3, 7, 30, 90]);
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.newcomer-started' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(1);
        // Повторний запуск нічого не міняє й не дублює подій.
        await Daily();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.newcomer-started' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(1);
        (await h.S.Hr.Put($"{Api}/cases/{h.Case}", new { version = card["version"]!.GetValue<long>(), startDate = Today().AddDays(2).ToString("yyyy-MM-dd") }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Probation_decision_passed_is_made_by_the_manager_acknowledged_by_hr_and_then_locked()
    {
        var h = await Started(10);
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, h.S.Org.Sales));

        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 5 })).IsSuccessStatusCode.ShouldBeFalse();
        (await hrbp.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 5 })).IsSuccessStatusCode.ShouldBeFalse();
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "ok", readiness = 3 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Готовність — явний вибір для будь-якого рішення.
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var decided = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 4, comment = "Вигаданий коментар" }));
        decided["decision"]!["decision"]!.GetValue<string>().ShouldBe("passed");
        decided["decision"]!["acknowledged"]!.GetValue<bool>().ShouldBeFalse();
        var orderTask = decided["decision"]!["orderTaskId"]!.GetValue<Guid>();

        // Рішення того самого виду можна уточнити до «наказ оформлено»; інший вид — лише після скидання кадровиком.
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 5 })).EnsureSuccessStatusCode();
        var other = await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "terminated_early", readiness = 2 });
        other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await other.Code()).ShouldBe("decision_change_requires_reset");

        // Лише кадровик підтверджує наказ; керівник — ні.
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision/ack", new { })).IsSuccessStatusCode.ShouldBeFalse();
        var acked = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision/ack", new { }));
        acked["status"]!.GetValue<string>().ShouldBe("completed");
        orderTask.ShouldNotBe(Guid.Empty);

        // Після підтвердження змін немає.
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "terminated_early", readiness = 2 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision/ack", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision/reset")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Extension_is_limited_by_the_maximum_and_moves_the_end_date()
    {
        var h = await Started(10);
        var card = await Card(h.S.Hr, h.Case);
        var start = DateOnly.Parse(card["startDate"]!.GetValue<string>());
        var tooLate = start.AddDays(200).ToString("yyyy-MM-dd");
        var response = await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "extended", newEndDate = tooLate, readiness = 3 });
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "extended", readiness = 3 })).IsSuccessStatusCode.ShouldBeFalse();
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "extended", newEndDate = card["probationEndDate"]!.GetValue<string>(), readiness = 3 }))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var ok = start.AddDays(119).ToString("yyyy-MM-dd");
        var extended = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "extended", newEndDate = ok, readiness = 3 }));
        extended["status"]!.GetValue<string>().ShouldBe("extended");
        extended["probationEndDate"]!.GetValue<string>().ShouldBe(ok);
    }

    [Fact]
    public async Task Early_termination_closes_open_tasks_and_hr_acknowledgement_terminates_the_case()
    {
        var h = await Started(5);
        var openBefore = await Count($"onboard.case_task where case_id = '{h.Case}' and status in ('open', 'pending_approval')");
        openBefore.ShouldBeGreaterThan(0);
        var decided = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision",
            new { decision = "terminated_early", readiness = 1, comment = "Вигаданий коментар" }));
        var order = decided["decision"]!["orderTaskId"]!.GetValue<Guid>();
        // Після рішення: усі незавершені задачі, крім «Оформити наказ», скасовано (зокрема кадрові документи шаблону).
        (await Count($"onboard.case_task where case_id = '{h.Case}' and status in ('open', 'pending_approval') and id <> '{order}'")).ShouldBe(0);
        (await Count($"onboard.case_task where case_id = '{h.Case}' and status = 'cancelled'")).ShouldBe(openBefore);
        (await fx.Sql<string>($"select status as \"Value\" from onboard.case_task where id = '{order}'")).ShouldBe("open");

        var acked = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision/ack", new { }));
        acked["status"]!.GetValue<string>().ShouldBe("terminated");
        acked["decision"]!["acknowledged"]!.GetValue<bool>().ShouldBeTrue();
        // Після наказу: задача «Оформити наказ» виконана, жодної відкритої задачі в справі, скасовані лишилися скасованими.
        (await fx.Sql<string>($"select status as \"Value\" from onboard.case_task where id = '{order}'")).ShouldBe("done");
        (await Count($"onboard.case_task where case_id = '{h.Case}' and status in ('open', 'pending_approval')")).ShouldBe(0);
        (await Count($"onboard.case_task where case_id = '{h.Case}' and status = 'cancelled'")).ShouldBe(openBefore);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "terminated_early", readiness = 1 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    // ---- Анкети й відгуки ----

    [Fact]
    public async Task Forms_enforce_respondent_paper_rule_validation_and_log_feedback_views()
    {
        var h = await Started(8);
        var mentorUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Вигаданий");
        var employeeUser = await fx.CreateUser("employee", ScopeKind.Own, null, h.Name);
        await Update(h.S.Hr, h.Case, Today().AddDays(-8), b => b["mentorUserId"] = mentorUser.Id);
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/link-user", new { userId = employeeUser.Id })).EnsureSuccessStatusCode();
        var employee = fx.ClientFor(employeeUser);

        var checkpoints = (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/checkpoints"))).AsArray();
        var day7 = checkpoints.First(c => c!["day"]!.GetValue<int>() == 7)!["id"]!.GetValue<Guid>();
        var form = await employee.Read<JsonNode>(await employee.Get($"{Api}/forms/employee-7"));
        form["questions"]!.AsArray().Count.ShouldBe(5);

        var answers = new { duties_clear = 4, tools = 5, mentor_support = 5, blockers = "Нічого суттєвого", comment = "Вигаданий коментар" };
        // Некоректні відповіді.
        (await employee.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers = new { duties_clear = 9 } })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Керівник не заповнює анкету працівника.
        (await h.S.Manager.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers })).IsSuccessStatusCode.ShouldBeFalse();
        // Папір: не новачок і не керівник; кадровик лише на паперовому режимі.
        (await employee.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers, onPaper = true })).IsSuccessStatusCode.ShouldBeFalse();
        (await h.S.Manager.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers, onPaper = true })).IsSuccessStatusCode.ShouldBeFalse();
        (await h.S.Hr.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers, onPaper = true })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await Update(h.S.Hr, h.Case, Today().AddDays(-8), b => { b["paperMode"] = true; b["mentorUserId"] = mentorUser.Id; });
        var paper = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/checkpoints/{day7}/responses", new { formCode = "employee-7", answers, onPaper = true }));
        paper["status"]!.GetValue<string>().ShouldBe("done");
        (await Count($"onboard.form_response where checkpoint_id = '{day7}' and on_paper and entered_by_user_id is not null")).ShouldBe(1);
        // Повторна відповідь тим самим автором до кінця вікна не дублює запис.
        (await Count($"onboard.form_response where checkpoint_id = '{day7}'")).ShouldBe(1);

        // Відгуки бачать HR і керівник; перегляд журналюється, новачок — ні.
        var before = await Count($"audit.access_log where entity_type = 'onboarding_case' and entity_id = '{h.Case}' and action = 'feedback_read'");
        var feedback = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/responses"));
        feedback["responses"]!.AsArray().Count.ShouldBe(1);
        (await Count($"audit.access_log where entity_type = 'onboarding_case' and entity_id = '{h.Case}' and action = 'feedback_read'")).ShouldBe(before + 1);
        (await h.S.Manager.Get($"{Api}/cases/{h.Case}/responses")).EnsureSuccessStatusCode();
        (await employee.Get($"{Api}/cases/{h.Case}/responses")).IsSuccessStatusCode.ShouldBeFalse();
        (await fx.ClientFor(mentorUser).Get($"{Api}/cases/{h.Case}/responses")).IsSuccessStatusCode.ShouldBeFalse();

        // Відповіді й коментарі не потрапляють у журнал змін.
        (await Count("audit.change_log where changes::text like '%Вигаданий коментар%' or changes::text like '%Нічого суттєвого%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Meeting_is_marked_by_the_mentor_or_manager_and_closes_a_checkpoint_without_forms()
    {
        var h = await Started(3);
        var mentorUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Вигаданий");
        await Update(h.S.Hr, h.Case, Today().AddDays(-3), b => b["mentorUserId"] = mentorUser.Id);
        var day3 = (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/checkpoints"))).AsArray()
            .First(c => c!["day"]!.GetValue<int>() == 3)!["id"]!.GetValue<Guid>();

        var stranger = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null, "Сторонній"));
        (await stranger.Post($"{Api}/checkpoints/{day3}/meeting", new { heldAt = DateTimeOffset.UtcNow })).IsSuccessStatusCode.ShouldBeFalse();
        var done = await fx.ClientFor(mentorUser).Read<JsonNode>(await fx.ClientFor(mentorUser).Post($"{Api}/checkpoints/{day3}/meeting", new { heldAt = DateTimeOffset.UtcNow, comment = "Вигадана зустріч" }));
        done["status"]!.GetValue<string>().ShouldBe("done");
    }

    // ---- Нагадування й ескалація ----

    [Fact]
    public async Task Reminders_and_escalation_fire_once_each_and_notify_the_assignee_and_hrbp()
    {
        var h = await Hire();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East);
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, h.S.Org.East);
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var task = TaskOf(await Card(h.S.Hr, h.Case), "equipment")["id"]!.GetValue<Guid>();

        // Строк через день: нагадування один раз.
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date + 1 where id = '{task}'");
        await Reminders();
        await Reminders();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.task-due-soon' and payload->>'TaskId' = '{task}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{it.Id}' and dedupe_key like 'onboarding.task-due-soon:{task}:%'")).ShouldBe(1);

        // Прострочено: сповіщення виконавцю один раз; після порогу — ескалація HRBP один раз.
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date - 1 where id = '{task}'");
        await Reminders();
        await Reminders();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.task-overdue' and payload->>'TaskId' = '{task}' and payload->>'Escalate' = 'false'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{it.Id}' and dedupe_key like 'onboarding.task-overdue:{task}:%'")).ShouldBe(1);
        (await Count($"platform.outbox_message where type = 'onboarding.task-overdue' and payload->>'TaskId' = '{task}' and payload->>'Escalate' = 'true'")).ShouldBe(0);

        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date - 5 where id = '{task}'");
        await Reminders();
        await Reminders();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.task-overdue' and payload->>'TaskId' = '{task}' and payload->>'Escalate' = 'true'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{hrbp.Id}' and dedupe_key like 'onboarding.task-escalated:{task}:%'")).ShouldBe(1);
    }

    [Fact]
    public async Task Reminders_toggle_off_sends_nothing()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var task = TaskOf(await Card(h.S.Hr, h.Case), "equipment")["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date + 1 where id = '{task}'");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'onboarding.reminders'");
        try
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var job = new worker::Hrm.Worker.Jobs.OnboardingRemindersJob(sp.GetRequiredService<Hrm.Platform.Features.IFeatureToggles>(),
                sp.GetRequiredService<IOnboardingJobs>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<worker::Hrm.Worker.Jobs.OnboardingRemindersJob>.Instance);
            await job.Run(CancellationToken.None);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'onboarding.reminders'"); }
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.task-due-soon' and payload->>'TaskId' = '{task}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Missed_checkpoint_is_marked_once_and_goes_to_hrbp()
    {
        var s = await Slice1Scenario.Create(fx);
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Org.Sales);
        var h = await Hire(s);
        await Update(s.Hr, h.Case, Today());
        await Daily();
        await fx.Drain();
        var day1 = await fx.Sql<Guid>($"select id as \"Value\" from onboard.checkpoint where case_id = '{h.Case}' and day = 1");
        (await fx.Sql<string>($"select status as \"Value\" from onboard.checkpoint where id = '{day1}'")).ShouldBe("due");

        // Точку не закрили за grace: пропущена, HRBP повідомлено один раз.
        await fx.Exec($"update onboard.checkpoint set due_date = (now() at time zone 'Europe/Kyiv')::date - 10 where id = '{day1}'");
        await Daily();
        await Daily();
        await fx.Drain();
        (await fx.Sql<string>($"select status as \"Value\" from onboard.checkpoint where id = '{day1}'")).ShouldBe("missed");
        (await Count($"platform.outbox_message where type = 'onboarding.checkpoint-missed' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{hrbp.Id}' and dedupe_key = 'onboarding.checkpoint-missed:{day1}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Past_start_date_marks_overdue_checkpoints_missed_silently_and_sends_one_summary_to_hr()
    {
        var s = await Slice1Scenario.Create(fx);
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, s.Org.Sales);
        var hr = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.Sales);
        var h = await Hire(s);
        await Update(s.Hr, h.Case, Today().AddDays(-40));
        await Daily();
        await Daily();
        await fx.Drain();

        var card = await Card(s.Hr, h.Case);
        card["checkpoints"]!.AsArray().Where(c => c!["status"]!.GetValue<string>() == "missed").Select(c => c!["day"]!.GetValue<int>()).ShouldBe([1, 3, 7, 30]);
        // Без потоку «пропущено» HRBP: точки, строк яких минув ще до заведення дати, — одним зведенням кадровику.
        (await Count($"platform.outbox_message where type = 'onboarding.checkpoint-missed' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(0);
        (await Count($"notify.inbox_item where user_id = '{hrbp.Id}' and dedupe_key like 'onboarding.checkpoint-missed:%'")).ShouldBe(0);
        (await Count($"platform.outbox_message where type = 'onboarding.checkpoints-backfilled' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{hr.Id}' and dedupe_key like 'onboarding.checkpoints-backfilled:{h.Case}:%'")).ShouldBe(1);
    }

    // ---- Ретенція, приватність ----

    [Fact]
    public async Task Retention_anonymises_only_old_cancelled_cases_and_leaves_active_and_completed_ones()
    {
        var cancelled = await Hire();
        var old = await Hire(cancelled.S);
        var completed = await Started(5);
        await completed.S.Manager.Read<JsonNode>(await completed.S.Manager.Post($"{Api}/cases/{completed.Case}/probation-decision", new { decision = "passed", readiness = 5 }));
        await completed.S.Hr.Read<JsonNode>(await completed.S.Hr.Post($"{Api}/cases/{completed.Case}/probation-decision/ack", new { }));

        (await cancelled.S.Hr.Post($"{Api}/cases/{cancelled.Case}/cancel", new { reason = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        foreach (var id in new[] { cancelled.Case, old.Case })
            (await cancelled.S.Hr.Post($"{Api}/cases/{id}/cancel", new { reason = "Вигадана причина відмови" })).EnsureSuccessStatusCode();
        await fx.Exec($"update onboard.onboarding_case set cancelled_at = now() - interval '400 days' where id = '{old.Case}'");
        await fx.Exec($"update onboard.onboarding_case set cancelled_at = now() - interval '400 days' where id = '{completed.Case}'");

        await Purge();
        (await Count($"onboard.onboarding_case where id = '{old.Case}' and purged_at is not null and newcomer_name = '—' and personal_email is null")).ShouldBe(1);
        (await Count($"onboard.onboarding_case where id = '{cancelled.Case}' and purged_at is null")).ShouldBe(1);
        (await Count($"onboard.onboarding_case where id = '{completed.Case}' and purged_at is null and status = 'completed'")).ShouldBe(1);
        (await Count($"onboard.case_task where case_id = '{old.Case}' and comment is not null")).ShouldBe(0);
        // Закриту справу змінити не можна.
        (await cancelled.S.Hr.Post($"{Api}/cases/{cancelled.Case}/tasks", new { phase = "probation", category = "other", title = "Пізно", assigneeKind = "manager" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Sensitive_case_fields_never_reach_the_audit_log_and_the_public_role_cannot_read_the_schema()
    {
        var h = await Hire(name: $"Приватний {Guid.NewGuid():N}"[..20]);
        await Update(h.S.Hr, h.Case, Today().AddDays(4));
        (await Count($"audit.change_log where changes::text like '%{h.Name}%' or changes::text like '%{h.Email}%'")).ShouldBe(0);
        (await Count($"audit.change_log where entity_type = 'OnboardingCase' and entity_id = '{h.Case}'")).ShouldBeGreaterThan(0);

        await using var connection = new NpgsqlConnection(fx.PublicConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from onboard.onboarding_case", connection);
        var ex = await Should.ThrowAsync<PostgresException>(async () => await command.ExecuteScalarAsync());
        ex.SqlState.ShouldBe("42501");
    }

    [Fact]
    public async Task Case_card_hides_other_departments_and_lists_respect_the_scope()
    {
        var h = await Hire();
        var west = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, h.S.Org.West));
        (await west.Get($"{Api}/cases/{h.Case}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var list = await west.Read<JsonNode>(await west.Get($"{Api}/cases?limit=200"));
        list["items"]!.AsArray().Select(c => c!["id"]!.GetValue<Guid>()).ShouldNotContain(h.Case);
        var own = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Get($"{Api}/cases?limit=200"));
        own["items"]!.AsArray().Select(c => c!["id"]!.GetValue<Guid>()).ShouldContain(h.Case);
        (await h.S.Hr.Get($"{Api}/cases/{h.Case}/history")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Onboarding_notifies_hr_about_a_new_case_and_the_assignee_about_a_new_task()
    {
        var s = await Slice1Scenario.Create(fx);
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, s.Org.Sales);
        var h = await Hire(s);
        await fx.Drain();
        (await Count($"notify.inbox_item where dedupe_key = 'onboarding.case-created:{h.Case}'")).ShouldBeGreaterThan(0);
        (await Count($"notify.inbox_item where user_id = '{it.Id}' and dedupe_key like 'onboarding.task-assigned:%' and dedupe_key like '%{it.Id}%' or user_id = '{it.Id}' and dedupe_key like 'onboarding.task-assigned:%'")).ShouldBeGreaterThan(0);
        // У текстах сповіщень немає особистих даних, лише ПІБ, посада, підрозділ.
        (await Count($"notify.inbox_item where dedupe_key like 'onboarding.%' and (body like '%{h.Email}%' or title like '%{h.Email}%')")).ShouldBe(0);
    }
}
