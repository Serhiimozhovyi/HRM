using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Звільнення (другий вид справи модуля Onboarding): справи, обхідний лист, причина й анкети (рівні видимості), малі групи, вимкнення облікового
/// запису за київським часом, звірка з Org, вхідні дії, кабінет керівника. Усі дані вигадані (використовує допоміжні методи <see cref="OnboardingTests"/>).
/// </summary>
public partial class OnboardingTests
{
    private const string ExitApi = "/api/v1/offboarding";

    private sealed class ExitWorld : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required Department Other { get; init; }
        public required Position Pos { get; init; }
        public required StaffingUnit Unit { get; init; }
        public required ApiClient Hr { get; init; }
        public required ApiClient Hrbp { get; init; }
        public required ApiClient Manager { get; init; }
        public required TestUser ManagerUser { get; init; }
        public required ApiClient It { get; init; }
        public required ApiClient ForeignHr { get; init; }
        public required ApiClient ForeignHrbp { get; init; }
        public required ApiClient OtherManager { get; init; }

        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private sealed record ExitLeaver(Person Person, Employment Employment, TestUser User, ApiClient Client);

    private async Task<ExitWorld> NewExitWorld()
    {
        var org = await OrgData.Create(fx);
        var dept = await org.Dept("Підрозділ Звільнення");
        var other = await org.Dept("Чужий Звільнення");
        var pos = await org.Position("Агроном Звільнення");
        var unit = await org.Unit(dept, pos, 10m);
        var manager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        return new ExitWorld
        {
            Org = org, Dept = dept, Other = other, Pos = pos, Unit = unit,
            Hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, dept.Id)),
            Hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, dept.Id)),
            Manager = fx.ClientFor(manager), ManagerUser = manager,
            It = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, dept.Id)),
            ForeignHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, other.Id)),
            ForeignHrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, other.Id)),
            OtherManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, other.Id))
        };
    }

    private async Task<ExitLeaver> NewExitLeaver(ExitWorld w, DateOnly? orgEnd = null, StaffingUnit? unit = null)
    {
        var person = await w.Org.Person($"Звільненко{Guid.NewGuid():N}"[..14], "Тест");
        var employment = await w.Org.Employ(person, unit ?? w.Unit, Today().AddDays(-800), orgEnd);
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{person.Id}' where id = '{user.Id}'");
        return new ExitLeaver(person, employment, user, fx.ClientFor(user));
    }

    private async Task<JsonNode> CreateExit(ExitWorld w, ExitLeaver l, int lastDayOffset = 10, string? category = null)
    {
        var response = await w.Hr.Post($"{ExitApi}/cases", new
        {
            employmentId = l.Employment.Id, lastDay = Today().AddDays(lastDayOffset), managerUserId = w.ManagerUser.Id, reasonCategory = category
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return await w.Hr.Read<JsonNode>(response);
    }

    private static Task<JsonNode> ExitCard(ApiClient client, Guid id) => client.GetJson($"{ExitApi}/cases/{id}");

    private static JsonNode ExitTaskOf(JsonNode card, string category, string? role = null) =>
        card["tasks"]!.AsArray().First(t => t!["category"]!.GetValue<string>() == category && (role is null || t["assigneeRole"]?.GetValue<string>() == role))!;

    private static readonly object LeaverAnswers = new
    {
        main_reason = "pay", tasks = 3, manager = 4, conditions = 3, pay = 2, growth = 3, recommend = true, comment = "Вигаданий коментар працівника"
    };

    private static DateTimeOffset KyivAt(DateOnly day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>Access, що падає для одного облікового запису (вигаданий збій мережі чи БД): решта викликів — справжні.</summary>
    private sealed class FailingLifecycle(IUserAccountLifecycle inner, Guid failFor) : IUserAccountLifecycle
    {
        public Task<AccountLifecycleResult> Deactivate(Guid userId, string module, string reference, CancellationToken ct = default) =>
            userId == failFor ? throw new InvalidOperationException("Вигаданий збій Access") : inner.Deactivate(userId, module, reference, ct);

        public Task<AccountLifecycleResult> Reactivate(Guid userId, string module, string reference, CancellationToken ct = default) =>
            userId == failFor ? throw new InvalidOperationException("Вигаданий збій Access") : inner.Reactivate(userId, module, reference, ct);
    }

    private async Task<int> ExitJob(DateTimeOffset? at = null, Guid? failFor = null)
    {
        var factory = at is null && failFor is null
            ? fx.Factory
            : fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            {
                if (at is { } now)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(new FixedTime(now));
                }
                if (failFor is { } broken)
                {
                    var real = services.Last(d => d.ServiceType == typeof(IUserAccountLifecycle)).ImplementationType!;
                    services.RemoveAll<IUserAccountLifecycle>();
                    services.AddScoped(real);
                    services.AddScoped<IUserAccountLifecycle>(sp => new FailingLifecycle((IUserAccountLifecycle)sp.GetRequiredService(real), broken));
                }
            }));
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().RunOffboardingDaily();
    }

    private async Task<JsonNode> ExitUpdate(ApiClient client, JsonNode card, DateOnly lastDay) =>
        await client.Read<JsonNode>(await client.Put($"{ExitApi}/cases/{card["id"]!.GetValue<Guid>()}", new
        {
            version = card["version"]!.GetValue<long>(), lastDay, managerUserId = card["managerUserId"]!.GetValue<Guid>()
        }));

    // ---- Створення, шаблон, 409, область ----

    [Fact]
    public async Task Exit_case_copies_the_exit_template_counts_deadlines_from_the_last_day_and_refuses_a_second_active_case()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var last = Today().AddDays(10);

        card["status"]!.GetValue<string>().ShouldBe("in_progress");
        card["source"]!.GetValue<string>().ShouldBe("manual");
        card["tasksTotal"]!.GetValue<int>().ShouldBe(9);
        DateOnly Due(JsonNode t) => DateOnly.Parse(t["dueDate"]!.GetValue<string>());
        Due(ExitTaskOf(card, "hr_document")).ShouldBe(last.AddDays(-2));
        Due(ExitTaskOf(card, "access_revoke")).ShouldBe(last);
        Due(ExitTaskOf(card, "settlement")).ShouldBe(last.AddDays(1));
        ExitTaskOf(card, "handover", null)["assigneeKind"]!.GetValue<string>().ShouldBeOneOf("leaver", "manager");
        card["tasks"]!.AsArray().Where(t => t!["assigneeKind"]!.GetValue<string>() == "leaver").ShouldAllBe(t => t!["assigneeUserId"]!.GetValue<Guid>() == l.User.Id);
        (await Count($"onboard.exit_task where case_id = '{card["id"]!.GetValue<Guid>()}' and process_step in (1, 5)")).ShouldBe(2);

        var second = await w.Hr.Post($"{ExitApi}/cases", new { employmentId = l.Employment.Id, lastDay = Today().AddDays(5) });
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await second.Code()).ShouldBe("exit_case_exists");

        // Чужий кадровик не знає цих трудових відносин; шаблони прийому й звільнення розділені.
        (await w.ForeignHr.Post($"{ExitApi}/cases", new { employmentId = l.Employment.Id, lastDay = Today().AddDays(5) })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var exitTemplates = await w.Hr.GetJson("/api/v1/onboarding/templates?process=offboarding");
        exitTemplates.AsArray().ShouldNotBeEmpty();
        exitTemplates.AsArray().ShouldAllBe(t => t!["process"]!.GetValue<string>() == "offboarding");
        (await w.Hr.GetJson("/api/v1/onboarding/templates")).AsArray().ShouldAllBe(t => t!["process"]!.GetValue<string>() == "onboarding");
    }

    [Fact]
    public async Task Last_day_change_recalculates_open_deadlines_but_not_hand_set_ones_and_rejects_wild_dates()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();
        var taskId = ExitTaskOf(card, "settlement")["id"]!.GetValue<Guid>();
        var access = ExitTaskOf(card, "access_revoke")["id"]!.GetValue<Guid>();
        (await w.Hr.Put($"/api/v1/onboarding/tasks/{access}", new { title = "Закрити доступи", description = (string?)null, assigneeKind = "role", assigneeRole = "it_admin", dueDate = Today().AddDays(20) }))
            .EnsureSuccessStatusCode();

        var moved = await ExitUpdate(w.Hr, await ExitCard(w.Hr, id), Today().AddDays(14));
        DateOnly Due(JsonNode c, Guid task) => DateOnly.Parse(c["tasks"]!.AsArray().First(t => t!["id"]!.GetValue<Guid>() == task)!["dueDate"]!.GetValue<string>());
        Due(moved, taskId).ShouldBe(Today().AddDays(15));
        Due(moved, access).ShouldBe(Today().AddDays(20));

        var wild = await w.Hr.Put($"{ExitApi}/cases/{id}", new { version = moved["version"]!.GetValue<long>(), lastDay = Today().AddDays(400), managerUserId = w.ManagerUser.Id });
        wild.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await wild.Code()).ShouldBe("last_day_out_of_range");
    }

    // ---- Причина: видимість за ролями ----

    [Fact]
    public async Task Reason_category_is_visible_to_case_readers_but_code_and_comments_need_the_reason_permission_and_never_reach_the_change_log()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var id = card["id"]!.GetValue<Guid>();

        // Наказ без категорії причини — 422 reason_required.
        var early = await w.Hr.Post($"{ExitApi}/cases/{id}/order-ack", new { });
        early.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await early.Code()).ShouldBe("reason_required");

        var comment = $"Вигаданий коментар причини {Guid.NewGuid():N}";
        var set = await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = "voluntary", code = "pay", legalBasis = "kzpp-38", comment });
        set.EnsureSuccessStatusCode();
        // Код причини з іншої категорії — 422.
        (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = "involuntary", code = "pay" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var rehireComment = $"Вигадана рекомендація {Guid.NewGuid():N}";
        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "no" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "no", comment = rehireComment })).EnsureSuccessStatusCode();

        foreach (var client in new[] { w.Hr, w.Hrbp })
        {
            var full = await ExitCard(client, id);
            full["reasonCategory"]!.GetValue<string>().ShouldBe("voluntary");
            full["reasonCode"]!.GetValue<string>().ShouldBe("pay");
            full["reasonComment"]!.GetValue<string>().ShouldBe(comment);
            full["rehire"]!.GetValue<string>().ShouldBe("no");
            full["rehireComment"]!.GetValue<string>().ShouldBe(rehireComment);
        }
        // Керівник бачить категорію й власну рекомендацію, але не код і коментар причини.
        var managerView = await ExitCard(w.Manager, id);
        managerView["reasonCategory"]!.GetValue<string>().ShouldBe("voluntary");
        managerView["reasonCode"].ShouldBeNull();
        managerView["legalBasis"].ShouldBeNull();
        managerView["reasonComment"].ShouldBeNull();
        managerView["rehire"]!.GetValue<string>().ShouldBe("no");
        var raw = await (await w.Manager.Get($"{ExitApi}/cases/{id}")).Content.ReadAsStringAsync();
        raw.ShouldNotContain(comment);

        // Чужий підрозділ і виконавець ІТ справи не бачать; працівник — теж (404, а не 403).
        foreach (var client in new[] { w.ForeignHr, w.ForeignHrbp, w.OtherManager })
            (await client.Get($"{ExitApi}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Get($"{ExitApi}/cases/{id}")).IsSuccessStatusCode.ShouldBeFalse();
        (await w.It.Get($"{ExitApi}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await w.Hr.Post($"{ExitApi}/cases/{id}/order-ack", new { })).EnsureSuccessStatusCode();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/order-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // [Sensitive] поля не потрапляють у журнал змін, а історія справи не містить причини й коментарів.
        (await Count($"audit.change_log where changes::text like '%{comment}%' or changes::text like '%{rehireComment}%'")).ShouldBe(0);
        var history = await (await w.Hr.Get($"{ExitApi}/cases/{id}/history")).Content.ReadAsStringAsync();
        history.ShouldNotContain(comment);
        history.ShouldNotContain(rehireComment);
        history.ShouldContain("reason_set");
    }

    // ---- Самодії працівника ----

    [Fact]
    public async Task The_leaver_cannot_act_on_their_own_case_even_with_hr_roles_except_their_own_tasks_and_interview()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var id = card["id"]!.GetValue<Guid>();
        await fx.Grant(l.User, "hr_admin", ScopeKind.Subtree, w.Dept.Id);
        await fx.Grant(l.User, "hrbp", ScopeKind.Subtree, w.Dept.Id);

        (await l.Client.Get($"{ExitApi}/cases/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.GetJson($"{ExitApi}/cases")).ToJsonString().ShouldNotContain(id.ToString());
        (await l.Client.Post($"{ExitApi}/cases/{id}/order-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Post($"{ExitApi}/cases/{id}/close", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Get($"{ExitApi}/cases/{id}/interview")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Post($"{ExitApi}/cases/{id}/tasks", new { phase = "last_day", category = "other", title = "Свій пункт", assigneeKind = "leaver" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Пункти кадровика й ІТ у власній справі — теж 404; власний пункт працівник закриває.
        var hrTask = ExitTaskOf(card, "hr_document")["id"]!.GetValue<Guid>();
        var itTask = ExitTaskOf(card, "access_revoke")["id"]!.GetValue<Guid>();
        (await l.Client.Post($"/api/v1/onboarding/tasks/{hrTask}/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Post($"/api/v1/onboarding/tasks/{itTask}/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var own = card["tasks"]!.AsArray().First(t => t!["assigneeKind"]!.GetValue<string>() == "leaver" && !t["requiresApproval"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();
        (await l.Client.Post($"/api/v1/onboarding/tasks/{own}/complete", new { comment = "Вигадано" })).EnsureSuccessStatusCode();

        // «Мій вихід»: лише власні пункти, без причини й чужих пунктів.
        var mine = await l.Client.GetJson($"{ExitApi}/my");
        mine["caseId"]!.GetValue<Guid>().ShouldBe(id);
        mine["tasks"]!.AsArray().ShouldNotBeEmpty();
        mine["tasks"]!.AsArray().ShouldAllBe(t => t!["assigneeUserId"]!.GetValue<Guid>() == l.User.Id);
        (await (await l.Client.Get($"{ExitApi}/my")).Content.ReadAsStringAsync()).ShouldNotContain("reasonCategory");

        // Власна анкета — єдина дія над власним виходом.
        (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers, comment = "Вигадано" })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Only_the_case_manager_confirms_and_hr_confirms_only_when_the_case_has_no_manager()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();

        (await w.Hr.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.OtherManager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var confirmed = await w.Manager.Read<JsonNode>(await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" }));
        confirmed["managerConfirmedAt"].ShouldNotBeNull();
        // Підтвердження можна змінити до наказу, але не відмовити в наказі без причини.
        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "no", comment = "Вигадано" })).EnsureSuccessStatusCode();

        await fx.Exec($"update onboard.exit_case set manager_user_id = null, manager_confirmed_at = null where id = '{id}'");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Late_manager_still_answers_about_rehire_after_the_order_but_cannot_change_the_answer()
    {
        await using var w = await NewExitWorld();
        var id = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = "voluntary", code = "pay", legalBasis = "kzpp-38" })).EnsureSuccessStatusCode();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/order-ack", new { })).EnsureSuccessStatusCode();
        await fx.Exec($"update onboard.exit_case set status = 'separated' where id = '{id}'");

        (await InboxKeys(w.Manager)).ShouldContain($"offboarding.manager-confirm:{id}");
        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).EnsureSuccessStatusCode();
        (await InboxKeys(w.Manager)).ShouldNotContain($"offboarding.manager-confirm:{id}");
        var again = await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "no", comment = "Вигадано" });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("exit_order_acked");
    }

    // ---- Анкети ----

    [Fact]
    public async Task Individual_interview_answers_are_visible_only_to_the_hrbp_of_the_department_and_every_view_is_logged()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var id = card["id"]!.GetValue<Guid>();
        var answer = $"Вигаданий коментар {Guid.NewGuid():N}";

        var bad = await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = new { main_reason = "unknown-code" } });
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await l.Client.Post($"{ExitApi}/my/interview", new
        {
            declined = false, answers = new { main_reason = "career", tasks = 2, manager = 3, conditions = 3, pay = 3, growth = 1, recommend = false }, comment = answer
        })).EnsureSuccessStatusCode();
        (await w.Manager.Post($"{ExitApi}/cases/{id}/interview", new
        {
            formCode = "exit-manager", answers = new { main_reason = "career", regrettable = true, handover = 4 }
        })).EnsureSuccessStatusCode();

        // Керівник, кадровик (без interview.read), чужий HRBP, ІТ і сам працівник відповідей не бачать.
        foreach (var client in new[] { w.Manager, w.Hr, w.ForeignHrbp })
            (await client.Get($"{ExitApi}/cases/{id}/interview")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await l.Client.Get($"{ExitApi}/cases/{id}/interview")).IsSuccessStatusCode.ShouldBeFalse();
        (await w.It.Get($"{ExitApi}/cases/{id}/interview")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Стан анкет у картці — без відповідей.
        var managerCard = await (await w.Manager.Get($"{ExitApi}/cases/{id}")).Content.ReadAsStringAsync();
        managerCard.ShouldNotContain(answer);
        (await ExitCard(w.Manager, id))["interviews"]!.AsArray().ShouldAllBe(i => i!["submitted"]!.GetValue<bool>());

        var log = $"audit.access_log where entity_type = 'exit_case' and entity_id = '{id}' and action = 'interview_read'";
        (await Count(log)).ShouldBe(0);
        var view = await w.Hrbp.GetJson($"{ExitApi}/cases/{id}/interview");
        view["interviews"]!.AsArray().Count.ShouldBe(2);
        view["interviews"]!.AsArray().Single(i => i!["formCode"]!.GetValue<string>() == "exit-leaver")!["comment"]!.GetValue<string>().ShouldBe(answer);
        (await Count(log)).ShouldBe(1);
        (await w.Hrbp.Get($"{ExitApi}/cases/{id}/interview")).EnsureSuccessStatusCode();
        (await Count(log)).ShouldBe(2);

        // Відповіді й коментар анкети не потрапляють у журнал змін.
        (await Count($"audit.change_log where changes::text like '%{answer}%'")).ShouldBe(0);
        // Працівник не може подати анкету керівника, а керівник — анкету працівника.
        (await l.Client.Post($"{ExitApi}/cases/{id}/interview", new { formCode = "exit-manager", answers = new { main_reason = "pay", regrettable = true, handover = 3 } }))
            .IsSuccessStatusCode.ShouldBeFalse();
        (await w.Manager.Post($"{ExitApi}/cases/{id}/interview", new { formCode = "exit-leaver", mode = "conversation", answers = LeaverAnswers })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_hrbp_enters_the_answers_from_a_conversation_or_paper_and_records_a_refusal()
    {
        await using var w = await NewExitWorld();
        var spoken = await CreateExit(w, await NewExitLeaver(w), 10);
        var refused = await CreateExit(w, await NewExitLeaver(w), 10);

        var wrongMode = await w.Hrbp.Post($"{ExitApi}/cases/{spoken["id"]!.GetValue<Guid>()}/interview", new { formCode = "exit-leaver", mode = "self", answers = LeaverAnswers });
        wrongMode.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await wrongMode.Code()).ShouldBe("interview_mode_invalid");
        var statuses = await w.Hrbp.Read<JsonNode>(await w.Hrbp.Post($"{ExitApi}/cases/{spoken["id"]!.GetValue<Guid>()}/interview",
            new { formCode = "exit-leaver", mode = "conversation", answers = LeaverAnswers }));
        statuses.AsArray().Single(i => i!["formCode"]!.GetValue<string>() == "exit-leaver")!["mode"]!.GetValue<string>().ShouldBe("conversation");

        (await w.Hrbp.Post($"{ExitApi}/cases/{refused["id"]!.GetValue<Guid>()}/interview", new { formCode = "exit-leaver", mode = "paper", declined = true, answers = new { } })).EnsureSuccessStatusCode();
        var view = await w.Hrbp.GetJson($"{ExitApi}/cases/{refused["id"]!.GetValue<Guid>()}/interview");
        var row = view["interviews"]!.AsArray().Single()!;
        row["declined"]!.GetValue<bool>().ShouldBeTrue();
        row["answers"]!.AsObject().Count.ShouldBe(0);
        // Кадровик без права на відповіді їх не вносить, чужий HRBP — теж.
        (await w.ForeignHrbp.Post($"{ExitApi}/cases/{spoken["id"]!.GetValue<Guid>()}/interview", new { formCode = "exit-leaver", mode = "paper", answers = LeaverAnswers })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Hr.Post($"{ExitApi}/cases/{spoken["id"]!.GetValue<Guid>()}/interview", new { formCode = "exit-leaver", mode = "paper", answers = LeaverAnswers })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- Агрегати ----

    [Fact]
    public async Task Aggregates_hide_small_groups_and_complementary_cells_so_a_hidden_value_cannot_be_derived()
    {
        await using var w = await NewExitWorld();
        var yesterday = Today().AddDays(-1);
        // 6 звільнених за добу: 5 добровільних і 1 недобровільне — загальна сума видима, але клітинку 1 вирахувати не можна.
        for (var i = 0; i < 6; i++)
        {
            var card = await CreateExit(w, await NewExitLeaver(w), -1, i < 5 ? "voluntary" : "involuntary");
            var id = card["id"]!.GetValue<Guid>();
            (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = i < 5 ? "voluntary" : "involuntary", code = i < 5 ? "pay" : "redundancy" })).EnsureSuccessStatusCode();
        }
        (await ExitJob()).ShouldBeGreaterThan(0);

        var stats = await w.Hrbp.GetJson($"{ExitApi}/analytics?period=month&from={yesterday:yyyy-MM-dd}");
        stats["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        stats["total"]!.GetValue<int>().ShouldBe(6);
        stats["minGroup"]!.GetValue<int>().ShouldBeGreaterThanOrEqualTo(5);
        var cells = stats["byCategory"]!;
        cells["involuntary"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        cells["involuntary"]!["value"].ShouldBeNull();
        // Додаткове приховування: інакше voluntary = 6 − involuntary.
        cells["voluntary"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        stats["byReason"]!.AsObject().All(r => r.Value!["suppressed"]!.GetValue<bool>()).ShouldBeTrue();
        (await w.ForeignHrbp.GetJson($"{ExitApi}/analytics?period=month&from={yesterday:yyyy-MM-dd}"))["total"].ShouldBeNull();

        // Керівник без дозволу аналітики — 403.
        (await w.Manager.Get($"{ExitApi}/analytics")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_department_with_fewer_than_five_leavers_shows_nothing_at_all()
    {
        await using var w = await NewExitWorld();
        for (var i = 0; i < 4; i++)
        {
            var card = await CreateExit(w, await NewExitLeaver(w), -1, "voluntary");
            (await w.Hr.Put($"{ExitApi}/cases/{card["id"]!.GetValue<Guid>()}/reason", new { category = "voluntary", code = "pay" })).EnsureSuccessStatusCode();
        }
        await ExitJob();
        var stats = await w.Hrbp.GetJson($"{ExitApi}/analytics?period=month&from={Today().AddDays(-1):yyyy-MM-dd}");
        stats["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        stats["total"].ShouldBeNull();
        stats["byCategory"].ShouldBeNull();
    }

    // ---- Облікові записи: час за Києвом, ідемпотентність, повернення ----

    [Fact]
    public async Task The_account_is_deactivated_at_0015_kyiv_the_day_after_the_last_day_once_and_the_session_then_fails()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 3);
        var id = card["id"]!.GetValue<Guid>();
        var last = Today().AddDays(3);
        (await l.Client.Get($"{ExitApi}/my")).EnsureSuccessStatusCode();

        await ExitJob(KyivAt(last.AddDays(1), 0, 14));
        (await Count($"onboard.exit_case where id = '{id}' and status = 'in_progress'")).ShouldBe(1);
        (await Count($"access.\"user\" where id = '{l.User.Id}' and is_active")).ShouldBe(1);

        var first = await ExitJob(KyivAt(last.AddDays(1), 0, 15));
        first.ShouldBeGreaterThan(0);
        (await Count($"onboard.exit_case where id = '{id}' and status = 'separated' and account_deactivated_by_case")).ShouldBe(1);
        (await Count($"access.\"user\" where id = '{l.User.Id}' and not is_active and deactivated_by_module = 'Offboarding' and deactivation_ref = '{id}'")).ShouldBe(1);
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'account_deactivated'")).ShouldBe(1);
        // Без облікового запису — без прав (тестова схема заголовків); справжню cookie-сесію (401) перевіряє окремий тест.
        (await l.Client.Get($"{ExitApi}/my")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Другий запуск у ту ж добу нічого не змінює.
        (await ExitJob(KyivAt(last.AddDays(1), 8, 0))).ShouldBe(0);
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'account_deactivated'")).ShouldBe(1);
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'separated'")).ShouldBe(1);
    }

    [Fact]
    public async Task Moving_the_last_day_forward_reopens_the_case_and_reactivates_only_an_account_this_case_deactivated()
    {
        await using var w = await NewExitWorld();
        var own = await NewExitLeaver(w);
        var foreign = await NewExitLeaver(w);
        var ownCard = await CreateExit(w, own, 3);
        var foreignCard = await CreateExit(w, foreign, 3);
        // Обліковий запис другого вимкнено іншим модулем ще до справи.
        await fx.Exec($"update access.\"user\" set is_active = false, deactivated_at = now(), deactivated_by_module = 'Другий модуль', deactivation_ref = 'x' where id = '{foreign.User.Id}'");
        await ExitJob(KyivAt(Today().AddDays(4), 0, 15));
        (await Count($"onboard.exit_case where id = '{foreignCard["id"]!.GetValue<Guid>()}' and status = 'separated' and not account_deactivated_by_case")).ShouldBe(1);
        (await Count($"access.\"user\" where id = '{own.User.Id}' and not is_active")).ShouldBe(1);

        var moved = await ExitUpdate(w.Hr, await ExitCard(w.Hr, ownCard["id"]!.GetValue<Guid>()), Today().AddDays(20));
        moved["status"]!.GetValue<string>().ShouldBe("in_progress");
        moved["accountDeactivatedAt"].ShouldBeNull();
        (await Count($"access.\"user\" where id = '{own.User.Id}' and is_active and deactivated_by_module is null and deactivated_at is null")).ShouldBe(1);
        (await own.Client.Get($"{ExitApi}/my")).EnsureSuccessStatusCode();

        await ExitUpdate(w.Hr, await ExitCard(w.Hr, foreignCard["id"]!.GetValue<Guid>()), Today().AddDays(20));
        (await Count($"access.\"user\" where id = '{foreign.User.Id}' and not is_active and deactivated_by_module = 'Другий модуль'")).ShouldBe(1);
    }

    [Fact]
    public async Task With_the_deactivation_toggle_off_the_case_separates_but_the_account_stays_and_a_later_run_catches_up()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 2);
        var at = KyivAt(Today().AddDays(3), 0, 20);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'offboarding.deactivate-account'");
        try
        {
            await ExitJob(at);
            (await Count($"onboard.exit_case where id = '{card["id"]!.GetValue<Guid>()}' and status = 'separated' and account_deactivated_at is null")).ShouldBe(1);
            (await Count($"access.\"user\" where id = '{l.User.Id}' and is_active")).ShouldBe(1);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'offboarding.deactivate-account'"); }
        await ExitJob(at.AddHours(1));
        (await Count($"access.\"user\" where id = '{l.User.Id}' and not is_active")).ShouldBe(1);
    }

    [Fact]
    public async Task Open_tasks_of_the_leaver_pass_to_the_manager_when_the_case_separates()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 2);
        var id = card["id"]!.GetValue<Guid>();
        await ExitJob(KyivAt(Today().AddDays(3), 0, 15));
        var after = await ExitCard(w.Hr, id);
        after["tasks"]!.AsArray().Where(t => t!["status"]!.GetValue<string>() == "open").ShouldNotContain(t => t!["assigneeKind"]!.GetValue<string>() == "leaver");
        var handed = after["tasks"]!.AsArray().Where(t => t!["assigneeUserId"]?.GetValue<Guid>() == w.ManagerUser.Id).ToList();
        handed.Count.ShouldBeGreaterThanOrEqualTo(2);
    }

    // ---- Закриття, скасування, розрахунок ----

    [Fact]
    public async Task Close_needs_separation_and_no_open_tasks_and_cancel_is_only_before_the_last_day()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 2);
        var id = card["id"]!.GetValue<Guid>();

        var tooEarly = await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { });
        tooEarly.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await tooEarly.Code()).ShouldBe("exit_not_separated");
        await ExitJob(KyivAt(Today().AddDays(3), 0, 15));
        var open = await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { });
        open.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await open.Code()).ShouldBe("exit_tasks_open");
        var cancel = await w.Hr.Post($"{ExitApi}/cases/{id}/cancel", new { reason = "Вигадано" });
        cancel.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await cancel.Code()).ShouldBe("exit_not_cancellable");

        await fx.Exec($"update onboard.exit_task set status = 'done' where case_id = '{id}'");
        // БВ-12: наказ → розрахунок → закриття; відкладена позначка після закриття вже неможлива.
        (await (await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { })).Code()).ShouldBe("exit_order_missing");
        await fx.Exec($"update onboard.exit_case set order_ack_at = now() where id = '{id}'");
        (await (await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { })).Code()).ShouldBe("exit_settlement_missing");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { })).EnsureSuccessStatusCode();
        var closed = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { }));
        closed["status"]!.GetValue<string>().ShouldBe("closed");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var other = await CreateExit(w, await NewExitLeaver(w), 10);
        var cancelled = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{ExitApi}/cases/{other["id"]!.GetValue<Guid>()}/cancel", new { reason = "Вигадано: залишається" }));
        cancelled["status"]!.GetValue<string>().ShouldBe("cancelled");
        (await Count($"onboard.exit_task where case_id = '{other["id"]!.GetValue<Guid>()}' and status <> 'cancelled'")).ShouldBe(0);
    }

    [Fact]
    public async Task Settlement_ack_closes_the_settlement_task_in_one_step_and_foreign_files_are_refused()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 2);
        var id = card["id"]!.GetValue<Guid>();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { fileId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var acked = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { }));
        acked["settlementAckAt"].ShouldNotBeNull();
        ExitTaskOf(acked, "settlement")["status"]!.GetValue<string>().ShouldBe("done");
    }

    // ---- Черга задач, вхідні дії ----

    [Fact]
    public async Task Task_queue_shows_executors_only_their_own_tasks_and_both_processes_together()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();

        var items = (await w.It.GetJson("/api/v1/onboarding/tasks?scope=mine&limit=100"))["items"]!.AsArray();
        var mine = items.Where(t => t!["caseId"]!.GetValue<Guid>() == id).ToList();
        mine.Select(t => t!["category"]!.GetValue<string>()).Order().ShouldBe(["access_revoke", "asset_return"]);
        mine.ShouldAllBe(t => t!["process"]!.GetValue<string>() == "offboarding" && t["assigneeRole"]!.GetValue<string>() == "it_admin");
        mine.ShouldAllBe(t => t!["lastDay"]!.GetValue<string>() == Today().AddDays(10).ToString("yyyy-MM-dd"));
        // Пункти кадровика, АГВ і працівника ІТ не бачить.
        items.Count(t => t!["caseId"]!.GetValue<Guid>() == id && (t["category"]!.GetValue<string>() == "hr_document" || t["category"]!.GetValue<string>() == "settlement" || t["category"]!.GetValue<string>() == "exit_interview")).ShouldBe(0);

        // Той самий виконавець бачить і пункти прийому: «Мої задачі» віддає обидва процеси.
        var onboarding = await Started(5);
        var itAll = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        var processes = new HashSet<string>();
        string? cursor = null;
        do
        {
            var page = await itAll.GetJson($"/api/v1/onboarding/tasks?scope=mine&limit=100{(cursor is null ? "" : "&cursor=" + cursor)}");
            foreach (var t in page["items"]!.AsArray()) processes.Add(t!["process"]!.GetValue<string>());
            cursor = page["nextCursor"]?.GetValue<string>();
        } while (cursor is not null && processes.Count < 2);
        processes.ShouldBe(["offboarding", "onboarding"], ignoreOrder: true);
        onboarding.Case.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task Inbox_gets_the_four_exit_kinds_for_the_right_people_and_each_clears_after_the_action()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 2);
        var id = card["id"]!.GetValue<Guid>();
        var leaverTask = card["tasks"]!.AsArray().First(t => t!["assigneeKind"]!.GetValue<string>() == "leaver" && !t["requiresApproval"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();

        var manager = await InboxKeys(w.Manager);
        manager.ShouldContain($"offboarding.manager-confirm:{id}");
        manager.ShouldContain($"offboarding.manager-form:{id}");
        (await InboxKeys(l.Client)).ShouldContain($"offboarding.task:{leaverTask}");
        (await InboxKeys(l.Client)).ShouldNotContain($"offboarding.manager-confirm:{id}");
        // Чужі користувачі й кадровик (у справи є керівник) підтвердження й анкети не бачать; кадровику — «потрібна увага» (наказ перед останнім днем).
        (await InboxKeys(w.OtherManager)).ShouldNotContain(k => k.Contains(id.ToString()));
        (await InboxKeys(w.Hr)).ShouldNotContain($"offboarding.manager-confirm:{id}");
        (await InboxKeys(w.Hr)).ShouldContain($"offboarding.hr-attention:{id}");
        (await InboxKeys(w.ForeignHr)).ShouldNotContain(k => k.Contains(id.ToString()));

        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "yes" })).EnsureSuccessStatusCode();
        (await w.Manager.Post($"{ExitApi}/cases/{id}/interview", new { formCode = "exit-manager", answers = new { main_reason = "pay", regrettable = false, handover = 5 } })).EnsureSuccessStatusCode();
        (await l.Client.Post($"/api/v1/onboarding/tasks/{leaverTask}/complete", new { comment = "Вигадано" })).EnsureSuccessStatusCode();
        (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = "voluntary", code = "pay" })).EnsureSuccessStatusCode();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/order-ack", new { })).EnsureSuccessStatusCode();

        var after = await InboxKeys(w.Manager);
        after.ShouldNotContain($"offboarding.manager-confirm:{id}");
        after.ShouldNotContain($"offboarding.manager-form:{id}");
        (await InboxKeys(l.Client)).ShouldNotContain($"offboarding.task:{leaverTask}");
        (await InboxKeys(w.Hr)).ShouldNotContain($"offboarding.hr-attention:{id}");
    }

    // ---- Звірка з Org ----

    [Fact]
    public async Task A_differing_org_end_date_raises_an_hr_inbox_item_and_hrm_never_writes_to_org()
    {
        await using var w = await NewExitWorld();
        var orgEnd = Today().AddDays(22);
        var l = await NewExitLeaver(w, orgEnd);
        var card = await CreateExit(w, l, 20);
        var id = card["id"]!.GetValue<Guid>();
        (await InboxKeys(w.Hr)).ShouldNotContain($"offboarding.hr-attention:{id}");

        await ExitJob();
        var synced = await ExitCard(w.Hr, id);
        synced["orgEndDate"]!.GetValue<string>().ShouldBe(orgEnd.ToString("yyyy-MM-dd"));
        synced["orgDateDiffers"]!.GetValue<bool>().ShouldBeTrue();
        (await InboxKeys(w.Hr)).ShouldContain($"offboarding.hr-attention:{id}");
        (await InboxKeys(w.ForeignHr)).ShouldNotContain($"offboarding.hr-attention:{id}");
        (await Count($"onboard.exit_case where id = '{id}' and org_end_date = '{orgEnd:yyyy-MM-dd}'")).ShouldBe(1);
        // Org лишається як було: HRM її не виправляє.
        (await fx.Sql<string>($"select end_date::text as \"Value\" from org.employment where id = '{l.Employment.Id}'")).ShouldBe(orgEnd.ToString("yyyy-MM-dd"));

        // Кадровик виправляє останній день на дату з 1С: розбіжності немає, вхідна дія зникає.
        var fixedCard = await ExitUpdate(w.Hr, synced, orgEnd);
        fixedCard["orgDateDiffers"]!.GetValue<bool>().ShouldBeFalse();
        (await InboxKeys(w.Hr)).ShouldNotContain($"offboarding.hr-attention:{id}");
    }

    // ---- Кабінет керівника ----

    [Fact]
    public async Task Manager_deadlines_list_the_last_working_day_of_active_cases_in_scope_without_reasons()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 12);
        var foreign = await w.Org.Employ(await w.Org.Person("Чужий", "Звільнений"), await w.Org.Unit(w.Other, w.Pos, 1m), Today().AddDays(-300));
        (await w.ForeignHr.Post($"{ExitApi}/cases", new { employmentId = foreign.Id, lastDay = Today().AddDays(12) })).EnsureSuccessStatusCode();
        await w.Hr.Put($"{ExitApi}/cases/{card["id"]!.GetValue<Guid>()}/reason", new { category = "voluntary", code = "pay", comment = "Вигаданий коментар" });

        var text = await (await w.Manager.Get("/api/v1/manager/deadlines?days=30")).Content.ReadAsStringAsync();
        var items = JsonNode.Parse(text)!["items"]!.AsArray().Where(i => i!["kind"]!.GetValue<string>() == "last_working_day").ToList();
        items.Count.ShouldBe(1);
        items[0]!["date"]!.GetValue<string>().ShouldBe(Today().AddDays(12).ToString("yyyy-MM-dd"));
        items[0]!["fullName"]!.GetValue<string>().ShouldContain("Звільненко");
        text.ShouldNotContain("voluntary");
        text.ShouldNotContain("Вигаданий коментар");

        // Справа поза горизонтом не показується; скасована — теж.
        JsonNode.Parse(await (await w.Manager.Get("/api/v1/manager/deadlines?days=5")).Content.ReadAsStringAsync())!["items"]!.AsArray()
            .Count(i => i!["kind"]!.GetValue<string>() == "last_working_day").ShouldBe(0);
        (await w.Hr.Post($"{ExitApi}/cases/{card["id"]!.GetValue<Guid>()}/cancel", new { reason = "Вигадано" })).EnsureSuccessStatusCode();
        JsonNode.Parse(await (await w.Manager.Get("/api/v1/manager/deadlines?days=30")).Content.ReadAsStringAsync())!["items"]!.AsArray()
            .Count(i => i!["kind"]!.GetValue<string>() == "last_working_day").ShouldBe(0);
    }

    // ---- Справа з адаптації ----

    [Fact]
    public async Task An_onboarding_case_ended_early_becomes_an_exit_case_once_and_only_after_the_order()
    {
        var h = await Started(5);
        var id = h.Case;
        var fresh = await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { });
        fresh.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await fresh.Code()).ShouldBe("exit_source_not_terminated");

        (await h.S.Manager.Post($"{Api}/cases/{id}/probation-decision", new { decision = "terminated_early", readiness = 2 })).EnsureSuccessStatusCode();
        (await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await h.S.Hr.Post($"{Api}/cases/{id}/probation-decision/ack", new { })).EnsureSuccessStatusCode();

        var created = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { }));
        created["source"]!.GetValue<string>().ShouldBe("probation");
        created["onboardingCaseId"]!.GetValue<Guid>().ShouldBe(id);
        created["reasonCategory"]!.GetValue<string>().ShouldBe("probation_failed");
        created["lastDay"]!.GetValue<string>().ShouldBe(Today().ToString("yyyy-MM-dd"));
        created["tasksTotal"]!.GetValue<int>().ShouldBe(9);
        // Повторний виклик віддає ту саму справу.
        var again = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { }));
        again["id"]!.GetValue<Guid>().ShouldBe(created["id"]!.GetValue<Guid>());
        (await Count($"onboard.exit_case where onboarding_case_id = '{id}'")).ShouldBe(1);

        // Скасовану справу ідемпотентність не повертає: після скасування заводиться нова.
        (await h.S.Hr.Post($"{ExitApi}/cases/{created["id"]!.GetValue<Guid>()}/cancel", new { reason = "Вигадано: помилка" })).EnsureSuccessStatusCode();
        var renewed = await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { });
        renewed.StatusCode.ShouldBe(HttpStatusCode.Created, await renewed.Content.ReadAsStringAsync());
        var renewedId = (await h.S.Hr.Read<JsonNode>(renewed))["id"]!.GetValue<Guid>();
        renewedId.ShouldNotBe(created["id"]!.GetValue<Guid>());
        (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{ExitApi}/cases/from-onboarding/{id}", new { })))["id"]!.GetValue<Guid>().ShouldBe(renewedId);
        (await Count($"onboard.exit_case where onboarding_case_id = '{id}' and status <> 'cancelled'")).ShouldBe(1);
    }

    // ---- Ретенція ----

    [Fact]
    public async Task Retention_wipes_old_interview_answers_and_anonymises_old_cancelled_cases_but_leaves_closed_cases_alone()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var kept = await CreateExit(w, l, 2);
        var keptId = kept["id"]!.GetValue<Guid>();
        (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers, comment = "Вигаданий коментар" })).EnsureSuccessStatusCode();
        await ExitJob(KyivAt(Today().AddDays(3), 0, 15));
        await fx.Exec($"update onboard.exit_task set status = 'done' where case_id = '{keptId}'");
        await fx.Exec($"update onboard.exit_case set order_ack_at = now(), settlement_ack_at = now() where id = '{keptId}'");
        (await w.Hr.Post($"{ExitApi}/cases/{keptId}/close", new { })).EnsureSuccessStatusCode();

        var cancelled = await CreateExit(w, await NewExitLeaver(w), 10);
        var cancelledId = cancelled["id"]!.GetValue<Guid>();
        (await w.Hr.Post($"{ExitApi}/cases/{cancelledId}/cancel", new { reason = "Вигадано" })).EnsureSuccessStatusCode();

        // Строк зберігання відповідей рахується від останнього дня, а не від подання анкети.
        await fx.Exec($"update onboard.exit_case set last_day = last_day - 2000 where id = '{keptId}'");
        await fx.Exec($"update onboard.exit_case set cancelled_at = now() - interval '400 days' where id = '{cancelledId}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeCancelled()).ShouldBeGreaterThanOrEqualTo(2);

        (await Count($"onboard.exit_interview where case_id = '{keptId}' and answers = '{{}}'::jsonb and comment is null and answers_purged_at is not null")).ShouldBe(1);
        (await Count($"onboard.exit_case where id = '{keptId}' and status = 'closed' and leaver_name <> '—' and purged_at is null")).ShouldBe(1);
        (await Count($"onboard.exit_case where id = '{cancelledId}' and purged_at is not null and leaver_name = '—' and cancel_reason is null")).ShouldBe(1);
        (await Count($"onboard.exit_task where case_id = '{keptId}'")).ShouldBe(9);
        // Повторна ретенція нічого не міняє.
        await using var again = fx.Factory.Services.CreateAsyncScope();
        (await again.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeCancelled()).ShouldBeGreaterThanOrEqualTo(0);
        (await Count($"onboard.exit_case where id = '{cancelledId}' and purged_at is not null")).ShouldBe(1);
    }

    [Fact]
    public async Task Retention_never_goes_below_the_policy_floor_even_when_the_stored_value_is_lower()
    {
        await using var w = await NewExitWorld();
        var interviewWas = await fx.Sql<string?>("select value as \"Value\" from settings.setting where key = 'offboarding.interview-retention-days'");
        var cancelledWas = await fx.Sql<string?>("select value as \"Value\" from settings.setting where key = 'offboarding.cancelled-retention-days'");
        var l = await NewExitLeaver(w);
        var keptId = (await CreateExit(w, l, 2))["id"]!.GetValue<Guid>();
        (await l.Client.Post($"{ExitApi}/my/interview", new { declined = false, answers = LeaverAnswers, comment = "Вигаданий коментар" })).EnsureSuccessStatusCode();
        var cancelledId = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        (await w.Hr.Post($"{ExitApi}/cases/{cancelledId}/cancel", new { reason = "Вигадано" })).EnsureSuccessStatusCode();
        try
        {
            // У БД (правка в обхід API) 30 днів: жорстка межа політики 1095 і 180 днів сильніша.
            await fx.Exec("update settings.setting set value = '30' where key in ('offboarding.interview-retention-days', 'offboarding.cancelled-retention-days')");
            await fx.Exec($"update onboard.exit_case set last_day = current_date - 400 where id = '{keptId}'");
            await fx.Exec($"update onboard.exit_case set cancelled_at = now() - interval '100 days' where id = '{cancelledId}'");
            await using (var scope = fx.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeCancelled();

            (await Count($"onboard.exit_interview where case_id = '{keptId}' and answers_purged_at is null")).ShouldBe(1, "відповіді молодші за 1095 днів");
            (await Count($"onboard.exit_case where id = '{cancelledId}' and purged_at is null")).ShouldBe(1, "скасована справа молодша за 180 днів");

            // Старші за межу політики стираються й за заниженим значенням.
            await fx.Exec($"update onboard.exit_case set last_day = current_date - 1200 where id = '{keptId}'");
            await fx.Exec($"update onboard.exit_case set cancelled_at = now() - interval '200 days' where id = '{cancelledId}'");
            await using (var scope = fx.Factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<IOnboardingJobs>().PurgeCancelled();
            (await Count($"onboard.exit_interview where case_id = '{keptId}' and answers_purged_at is not null")).ShouldBe(1);
            (await Count($"onboard.exit_case where id = '{cancelledId}' and purged_at is not null")).ShouldBe(1);
        }
        finally
        {
            await fx.Exec($"update settings.setting set value = '{interviewWas}' where key = 'offboarding.interview-retention-days'");
            await fx.Exec($"update settings.setting set value = '{cancelledWas}' where key = 'offboarding.cancelled-retention-days'");
        }
    }

    // ---- Права: кожен ендпоінт за ролями ----

    [Fact]
    public async Task Offboarding_is_hidden_when_its_toggle_is_off_and_the_manager_list_excludes_foreign_cases()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var list = (await w.Manager.GetJson($"{ExitApi}/cases"))["items"]!.AsArray();
        list.Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(card["id"]!.GetValue<Guid>());
        (await w.OtherManager.GetJson($"{ExitApi}/cases"))["items"]!.AsArray().ShouldNotContain(i => i!["id"]!.GetValue<Guid>() == card["id"]!.GetValue<Guid>());

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'offboarding'");
        try
        {
            (await w.Hr.Get($"{ExitApi}/cases")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Hr.Get("/api/v1/onboarding/templates?process=offboarding")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await InboxKeys(w.Manager)).ShouldNotContain(k => k.StartsWith("offboarding."));
            (await ExitJob(KyivAt(Today().AddDays(11), 0, 15))).ShouldBe(0);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'offboarding'"); }
        (await Count($"onboard.exit_case where id = '{card["id"]!.GetValue<Guid>()}' and status = 'in_progress'")).ShouldBe(1);
    }
}
