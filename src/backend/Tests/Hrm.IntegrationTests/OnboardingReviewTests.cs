using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Зріз 4, виправлення після рев'ю (2026-12-09): права кадровика, самодії, прив'язка новачка, рішення по ВТ, ретенція.</summary>
public partial class OnboardingTests
{
    private static JsonObject Body(JsonNode card, Action<JsonObject>? tweak = null)
    {
        var body = new JsonObject
        {
            ["version"] = card["version"]!.GetValue<long>(),
            ["startDate"] = card["startDate"]?.GetValue<string>(),
            ["firstDayTime"] = card["firstDayTime"] is { } t ? $"{t.GetValue<string>()}:00" : null,
            ["workAddress"] = card["workAddress"]?.GetValue<string>(),
            ["meetBy"] = card["meetBy"]?.GetValue<string>(),
            ["mentorUserId"] = card["mentorUserId"]?.GetValue<Guid>(),
            ["managerUserId"] = card["managerUserId"]?.GetValue<Guid>()
        };
        tweak?.Invoke(body);
        return body;
    }

    private async Task<Guid> CompleteAccount(ApiClient it, Hired h, string email)
    {
        var id = TaskOf(await Card(h.S.Hr, h.Case), "account")["id"]!.GetValue<Guid>();
        (await it.Post($"{Api}/tasks/{id}/complete", new { workEmail = email })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<Guid> Upload(ApiClient client, Guid task, string name = "Документ.pdf")
    {
        var response = await client.PostUpload($"{Api}/tasks/{task}/files", Slice1Scenario.Pdf(Guid.NewGuid().ToString()), name, "application/pdf");
        return (await client.Read<JsonNode>(response))["fileId"]!.GetValue<Guid>();
    }

    // ---- 1, 11: керівник не підставляється, погодження без керівника — кадровику ----

    [Fact]
    public async Task Case_without_a_requisition_author_has_no_manager_and_hr_approves_until_a_manager_is_assigned()
    {
        var s = await Slice1Scenario.Create(fx);
        var hrUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, s.Org.Sales);
        var hr = fx.ClientFor(hrUser);
        async Task<(Guid Application, Guid Case)> HireWithoutManager(string name)
        {
            var vacancy = await s.OpenVacancy();
            await fx.Exec($"update recruit.requisition set created_by = null where id = (select requisition_id from recruit.vacancy where id = '{vacancy}')");
            var candidate = await s.NewCandidate(s.RecruiterEast, name, Slice1Scenario.UniqueEmail("nm"));
            var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter: false);
            await s.MoveOk(s.RecruiterEast, application, "hired", sendLetter: false);
            await fx.Drain();
            return (application, await FindCase(s, application));
        }

        var (application, id) = await HireWithoutManager("Без Керівника Вигаданий");
        var card = await Card(hr, id);
        card["managerUserId"].ShouldBeNull();
        card["managerMissing"]!.GetValue<bool>().ShouldBeTrue();
        card["canApprove"]!.GetValue<bool>().ShouldBeTrue();
        // Рекрутер, що вів заявку, керівником новачка не стає.
        (await Count($"onboard.onboarding_case where id = '{id}' and manager_user_id is not null")).ShouldBe(0);
        var list = await hr.Read<JsonNode>(await hr.Get($"{Api}/cases?applicationId={application}"));
        list["items"]![0]!["managerMissing"]!.GetValue<bool>().ShouldBeTrue();

        // Запит на погодження — кадровику підрозділу; кадровик і погоджує.
        var first = TaskOf(card, "access")["id"]!.GetValue<Guid>();
        (await Count($"notify.inbox_item where user_id = '{hrUser.Id}' and dedupe_key = 'onboarding.task-approval:{first}'")).ShouldBe(1);
        (await s.RecruiterEast.Post($"{Api}/tasks/{first}/approve")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hr.Read<JsonNode>(await hr.Post($"{Api}/tasks/{first}/approve")))["status"]!.GetValue<string>().ShouldBe("open");

        // Інша справа: керівника призначили, поки пункт чекає, — запит іде йому, кадровик більше не погоджує.
        var (_, other) = await HireWithoutManager("Інший Без Керівника Вигаданий");
        var second = TaskOf(await Card(hr, other), "access")["id"]!.GetValue<Guid>();
        (await hr.Put($"{Api}/cases/{other}", Body(await Card(hr, other), b => b["managerUserId"] = s.ManagerUser.Id))).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Count($"notify.inbox_item where user_id = '{s.ManagerUser.Id}' and dedupe_key = 'onboarding.task-approval:{second}'")).ShouldBe(1);
        (await hr.Post($"{Api}/tasks/{second}/approve")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await s.Manager.Post($"{Api}/tasks/{second}/approve")).EnsureSuccessStatusCode();
    }

    // ---- 4: рекрутер — лише дата, адреса й лист ----

    [Fact]
    public async Task Recruiter_keeps_only_dates_address_and_the_letter_and_hr_only_powers_need_case_manage()
    {
        var h = await Hire();
        var r = h.S.RecruiterEast;
        var start = Today().AddDays(15);
        (await Update(r, h.Case, start, b => b["workAddress"] = "м. Дніпро, вул. Вигадана, 7"))["workAddress"]!.GetValue<string>().ShouldBe("м. Дніпро, вул. Вигадана, 7");
        var card = await Card(r, h.Case);
        var mentor = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Рекрутерський");

        (await r.Put($"{Api}/cases/{h.Case}", Body(card, b => b["personalEmail"] = Slice1Scenario.UniqueEmail("pe")))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Put($"{Api}/cases/{h.Case}", Body(card, b => b["paperMode"] = true))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Put($"{Api}/cases/{h.Case}", Body(card, b => b["probationEndDate"] = start.AddDays(60).ToString("yyyy-MM-dd")))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Put($"{Api}/cases/{h.Case}", Body(card, b => b["mentorUserId"] = mentor.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Put($"{Api}/cases/{h.Case}", Body(card, b => b["managerUserId"] = mentor.Id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Post($"{Api}/cases/{h.Case}/cancel", new { reason = "Вигадана" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Post($"{Api}/cases/{h.Case}/link-user", new { userId = mentor.Id })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Post($"{Api}/cases/{h.Case}/template", new { templateId = card["templateId"]!.GetValue<Guid>() })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Put($"{Api}/cases/{h.Case}/mentor", new { mentorUserId = mentor.Id })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Post($"{Api}/cases", new { staffingUnitId = h.S.Org.EastUnit, fullName = "Ручний Рекрутерський" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await r.Get($"{Api}/people?q=Наставник")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        card["canManage"]!.GetValue<bool>().ShouldBeFalse();
        (await Card(h.S.Hr, h.Case))["canManage"]!.GetValue<bool>().ShouldBeTrue();
    }

    // ---- 8: особистий email і відбиток листа ----

    [Fact]
    public async Task Hr_edits_the_personal_email_which_outdates_the_welcome_letter_and_never_reaches_the_audit_log()
    {
        var h = await Hire();
        var start = Today().AddDays(20);
        var card = await Update(h.S.Hr, h.Case, start);
        if (card["welcomeVersion"]!.GetValue<int>() == 0)
            card = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send"));
        card["welcomeOutdated"]!.GetValue<bool>().ShouldBeFalse();

        (await h.S.Hr.Put($"{Api}/cases/{h.Case}", Body(card, b => b["personalEmail"] = "не-пошта"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var email = Slice1Scenario.UniqueEmail("pe");
        var updated = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Put($"{Api}/cases/{h.Case}", Body(card, b => b["personalEmail"] = email)));
        updated["personalEmail"]!.GetValue<string>().ShouldBe(email);
        updated["welcomeOutdated"]!.GetValue<bool>().ShouldBeTrue();
        (await Count($"onboard.case_event where case_id = '{h.Case}' and kind = 'personal_email_changed'")).ShouldBe(1);
        (await Count($"audit.change_log where changes::text like '%{email}%'")).ShouldBe(0);
        (await Count($"onboard.onboarding_case where id = '{h.Case}' and welcome_fingerprint like '%@%'")).ShouldBe(0);

        // Новий наставник — новий контакт у листі: теж «застарів».
        var resent = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send"));
        resent["welcomeOutdated"]!.GetValue<bool>().ShouldBeFalse();
        var mentor = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Новий");
        (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Put($"{Api}/cases/{h.Case}", Body(resent, b => b["mentorUserId"] = mentor.Id))))["welcomeOutdated"]!.GetValue<bool>().ShouldBeTrue();
        await fx.Drain();
        (await Count($"notify.email_outbox where dedupe_key = 'onboarding.welcome:{h.Case}:{resent["welcomeVersion"]!.GetValue<int>()}' and to_email = '{email}'")).ShouldBe(1);
    }

    // ---- 5: PUT не скасовує продовження ----

    [Fact]
    public async Task Editing_the_case_after_the_start_keeps_an_extension_and_the_probation_end_is_locked()
    {
        var h = await Started(10);
        var card = await Card(h.S.Hr, h.Case);
        var start = DateOnly.Parse(card["startDate"]!.GetValue<string>());
        var newEnd = start.AddDays(119);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "extended", newEndDate = newEnd.ToString("yyyy-MM-dd"), readiness = 3 }))
            .EnsureSuccessStatusCode();

        var updated = await Update(h.S.Hr, h.Case, start, b => b["workAddress"] = "м. Одеса, вул. Вигадана, 3");
        updated["probationEndDate"]!.GetValue<string>().ShouldBe(newEnd.ToString("yyyy-MM-dd"));
        updated["checkpoints"]!.AsArray().Max(c => DateOnly.Parse(c!["dueDate"]!.GetValue<string>())).ShouldBe(newEnd);

        var locked = await h.S.Hr.Put($"{Api}/cases/{h.Case}", Body(updated, b => b["probationEndDate"] = start.AddDays(140).ToString("yyyy-MM-dd")));
        locked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await locked.Code()).ShouldBe("probation_end_locked");
    }

    // ---- 3: новачок із кадровою роллю не діє щодо своєї справи ----

    [Fact]
    public async Task Newcomer_with_an_hr_role_cannot_act_on_his_own_case_and_the_manager_cannot_be_the_newcomer()
    {
        var h = await Hire();
        var selfUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, h.S.Org.Sales);
        var self = fx.ClientFor(selfUser);
        var card = await Card(self, h.Case);
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/link-user", new { userId = selfUser.Id })).EnsureSuccessStatusCode();

        (await self.Get($"{Api}/cases/{h.Case}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Get($"{Api}/cases/{h.Case}/responses")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Get($"{Api}/cases/{h.Case}/history")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Post($"{Api}/cases/{h.Case}/cancel", new { reason = "Сам собі" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Delete($"{Api}/cases/{h.Case}/link-user")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Put($"{Api}/cases/{h.Case}", Body(card, b => b["paperMode"] = true))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await self.Post($"{Api}/cases/{h.Case}/tasks", new { phase = "probation", category = "other", title = "Сам собі", assigneeKind = "manager" }))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var hrTask = TaskOf(await Card(h.S.Hr, h.Case), "hr_document")["id"]!.GetValue<Guid>();
        (await self.Post($"{Api}/tasks/{hrTask}/complete", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Count($"onboard.onboarding_case where id = '{h.Case}' and newcomer_user_id = '{selfUser.Id}'")).ShouldBe(1);

        // Керівник не може бути новачком: ні прив'язкою, ні призначенням.
        var other = await Hire(h.S);
        var link = await h.S.Hr.Post($"{Api}/cases/{other.Case}/link-user", new { userId = h.S.ManagerUser.Id });
        link.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await link.Code()).ShouldBe("manager_is_newcomer");
        var assign = await h.S.Hr.Put($"{Api}/cases/{h.Case}", Body(await Card(h.S.Hr, h.Case), b => b["managerUserId"] = selfUser.Id));
        assign.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await assign.Code()).ShouldBe("manager_is_newcomer");
    }

    // ---- 2: хто закриває «обліковий запис», не обирає новачка ----

    [Fact]
    public async Task Work_email_of_an_existing_account_or_another_case_never_auto_links_and_the_account_issuer_cannot_be_linked()
    {
        var h = await Hire();
        var itUser = await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East);
        var it = fx.ClientFor(itUser);
        var email = $"nc-{Guid.NewGuid():N}@talent-os.local";

        // Обліковий запис з цією адресою вже був у HRM до видачі пошти (чинний працівник): автоприв'язки немає, кадровику — запис.
        var existing = await fx.CreateUser("employee", ScopeKind.Own, null, "Чинний Працівник");
        await fx.Exec($"update access.\"user\" set email = '{email}' where id = '{existing.Id}'");
        await CompleteAccount(it, h, email);
        var existingClient = fx.ClientFor(new TestUser(existing.Subject, existing.Name, email, existing.Id), emailVerified: true);
        (await existingClient.Read<JsonNode>(await existingClient.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeFalse();
        (await Card(h.S.Hr, h.Case))["newcomerUserId"].ShouldBeNull();
        (await Count($"onboard.case_event where case_id = '{h.Case}' and kind = 'link_needs_hr' and data->>'reason' = 'account_existed'")).ShouldBe(1);

        // Та сама адреса в іншій активній справі — 409.
        var other = await Hire(h.S);
        var otherTask = TaskOf(await Card(h.S.Hr, other.Case), "account")["id"]!.GetValue<Guid>();
        var dup = await it.Post($"{Api}/tasks/{otherTask}/complete", new { workEmail = email.ToUpperInvariant() });
        dup.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await dup.Code()).ShouldBe("work_email_in_use");

        // Той, хто видав пошту, — не новачок; ручна прив'язка кадровиком фіксує, хто видав пошту.
        var issuer = await h.S.Hr.Post($"{Api}/cases/{h.Case}/link-user", new { userId = itUser.Id });
        issuer.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await issuer.Code()).ShouldBe("link_is_account_issuer");
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/link-user", new { userId = existing.Id })).EnsureSuccessStatusCode();
        (await Count($"onboard.case_event where case_id = '{h.Case}' and kind = 'user_linked' and data->>'accountIssuedBy' = '{itUser.Id}'")).ShouldBe(1);
    }

    // ---- Q-402: роль «працівник» під час першого входу ----

    [Fact]
    public async Task First_login_of_a_newcomer_grants_the_employee_role_once_and_opens_the_plan()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var email = $"nc-{Guid.NewGuid():N}@talent-os.local";
        await CompleteAccount(it, h, email);

        // Непідтверджений чи незнайомий email ролі не дає.
        var subject = Guid.NewGuid().ToString();
        (await SignIn(subject, email, verified: false)).Grants.ShouldBeEmpty();
        (await SignIn(Guid.NewGuid().ToString(), $"x-{Guid.NewGuid():N}@talent-os.local", verified: true)).Grants.ShouldBeEmpty();

        var access = (await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SignIn(subject, email.ToUpperInvariant(), verified: true))))[0];
        access = await SignIn(subject, email, verified: true);
        var grant = access.Grants.ShouldHaveSingleItem();
        grant.RoleCode.ShouldBe("employee");
        grant.Scope.ShouldBe(ScopeKind.Own);
        var newcomer = fx.ClientFor(new TestUser(subject, "Новачок Вигаданий", email, access.UserId), emailVerified: true);
        (await newcomer.Read<JsonNode>(await newcomer.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeTrue();

        // Адміністратор зняв роль: наступний вхід її не повертає.
        await fx.Exec($"delete from access.role_assignment where user_id = '{access.UserId}'");
        (await SignIn(subject, email, verified: true)).Grants.ShouldBeEmpty();
    }

    private async Task<UserAccess> SignIn(string subject, string email, bool verified)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAccessResolver>()
            .Provision(subject, "Новачок Вигаданий", email, verified, CancellationToken.None);
    }

    [Fact]
    public async Task Account_issued_by_the_mentor_never_auto_links_the_mentor()
    {
        var h = await Hire();
        var mentorUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Вигаданий");
        await Update(h.S.Hr, h.Case, Today().AddDays(5), b => b["mentorUserId"] = mentorUser.Id);
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        await CompleteAccount(it, h, mentorUser.Email);
        var mentor = fx.ClientFor(mentorUser, emailVerified: true);
        (await mentor.Read<JsonNode>(await mentor.Get($"{Api}/my")))["hasPlan"]!.GetValue<bool>().ShouldBeFalse();
        (await Count($"onboard.case_event where case_id = '{h.Case}' and kind = 'link_needs_hr' and data->>'reason' = 'participant'")).ShouldBe(1);
    }

    // ---- 15: один користувач — одна активна справа; повторний найм ----

    [Fact]
    public async Task One_user_is_linked_to_one_active_case_and_a_rehired_newcomer_gets_the_active_plan()
    {
        var a = await Hire();
        var b = await Hire(a.S);
        var user = await fx.CreateUser("employee", ScopeKind.Own, null, "Повторно Найнятий");
        (await a.S.Hr.Post($"{Api}/cases/{a.Case}/link-user", new { userId = user.Id })).EnsureSuccessStatusCode();
        var twice = await a.S.Hr.Post($"{Api}/cases/{b.Case}/link-user", new { userId = user.Id });
        twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await twice.Code()).ShouldBe("user_linked_elsewhere");

        await fx.Exec($"update onboard.onboarding_case set status = 'completed' where id = '{a.Case}'");
        (await a.S.Hr.Post($"{Api}/cases/{b.Case}/link-user", new { userId = user.Id })).EnsureSuccessStatusCode();
        var client = fx.ClientFor(user);
        (await client.Read<JsonNode>(await client.Get($"{Api}/my")))["caseId"]!.GetValue<Guid>().ShouldBe(b.Case);
    }

    // ---- 9: картку відкривають керівник і наставник справи ----

    [Fact]
    public async Task Case_manager_and_mentor_open_the_card_but_the_mentor_sees_neither_feedback_nor_the_personal_email()
    {
        var h = await Hire();
        var westHrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, h.S.Org.West);
        var mentor = fx.ClientFor(westHrbp);
        (await mentor.Get($"{Api}/cases/{h.Case}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await Update(h.S.Hr, h.Case, Today().AddDays(5), b => b["mentorUserId"] = westHrbp.Id);
        var card = await Card(mentor, h.Case);
        card["personalEmail"].ShouldBeNull();
        card["canSeeFeedback"]!.GetValue<bool>().ShouldBeFalse();
        (await mentor.Get($"{Api}/cases/{h.Case}/responses")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var westManagerUser = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, h.S.Org.West);
        await Update(h.S.Hr, h.Case, Today().AddDays(5), b => b["managerUserId"] = westManagerUser.Id);
        var westManager = fx.ClientFor(westManagerUser);
        (await Card(westManager, h.Case))["canEditPlan"]!.GetValue<bool>().ShouldBeTrue();
        (await westManager.Get($"{Api}/cases/{h.Case}/responses")).EnsureSuccessStatusCode();
        (await Card(h.S.Hr, h.Case))["personalEmail"]!.GetValue<string>().ShouldBe(h.Email);
    }

    [Fact]
    public async Task Case_manager_assigns_the_mentor_through_the_narrow_endpoint()
    {
        var h = await Hire();
        var mentorUser = await fx.CreateUser("employee", ScopeKind.Own, null, "Наставник Від Керівника");
        var card = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Put($"{Api}/cases/{h.Case}/mentor", new { mentorUserId = mentorUser.Id }));
        card["mentorUserId"]!.GetValue<Guid>().ShouldBe(mentorUser.Id);
        TaskOf(card, "meeting")["assigneeUserId"]!.GetValue<Guid>().ShouldBe(mentorUser.Id);
        (await Count($"onboard.case_event where case_id = '{h.Case}' and kind = 'mentor_assigned' and actor_user_id = '{h.S.ManagerUser.Id}'")).ShouldBe(1);

        var foreign = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, h.S.Org.West));
        (await foreign.Put($"{Api}/cases/{h.Case}/mentor", new { mentorUserId = mentorUser.Id })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Пошук людей — лише ім'я й id, без email.
        var found = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Get($"{Api}/people?q={Uri.EscapeDataString(mentorUser.Name)}"));
        found.ToJsonString().ShouldNotContain("@");
        found.AsArray().ShouldAllBe(p => p!["email"] == null);
    }

    // ---- 10, 7: файли задач ----

    [Fact]
    public async Task Executors_download_files_of_their_tasks_and_hr_documents_stay_with_feedback_holders()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var card = await Card(h.S.Hr, h.Case);
        var equipment = await Upload(it, TaskOf(card, "equipment")["id"]!.GetValue<Guid>(), "Акт.pdf");
        (await it.Get($"/api/v1/files/{equipment}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await h.S.RecruiterEast.Get($"/api/v1/files/{equipment}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var document = await Upload(h.S.Hr, TaskOf(card, "hr_document")["id"]!.GetValue<Guid>(), "Наказ.pdf");
        (await h.S.Hr.Get($"/api/v1/files/{document}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await h.S.Manager.Get($"/api/v1/files/{document}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await h.S.RecruiterEast.Get($"/api/v1/files/{document}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await it.Get($"/api/v1/files/{document}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Reapplying_a_template_keeps_a_replaced_task_with_a_file_as_cancelled()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var task = TaskOf(await Card(h.S.Hr, h.Case), "equipment")["id"]!.GetValue<Guid>();
        var file = await Upload(it, task);
        var template = (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/templates", new
        {
            name = $"Перезастосування {h.S.Tag}", departmentId = h.S.Org.West,
            items = new[] { new { phase = "preboarding", category = "other", title = "Новий пункт", assigneeKind = "manager", offsetDays = (int?)-1, requiresApproval = false } }
        })))["id"]!.GetValue<Guid>();
        try
        {
            (await h.S.Hr.Post($"{Api}/cases/{h.Case}/template", new { templateId = template })).EnsureSuccessStatusCode();
            (await fx.Sql<string>($"select status as \"Value\" from onboard.case_task where id = '{task}' and file_id = '{file}'")).ShouldBe("cancelled");
            (await Count($"files.file where id = '{file}'")).ShouldBe(1);
        }
        finally { await h.S.Hr.Post($"{Api}/templates/{template}/archive"); }
    }

    [Fact]
    public async Task Upload_whose_task_update_fails_does_not_leave_an_orphan_file()
    {
        var h = await Hire();
        var it = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.Subtree, h.S.Org.East));
        var task = TaskOf(await Card(h.S.Hr, h.Case), "equipment")["id"]!.GetValue<Guid>();
        var trigger = $"test_fail_{Guid.NewGuid():N}"[..20];
        await fx.Exec("create or replace function onboard.test_fail_task_update() returns trigger language plpgsql as $$ begin raise exception 'test failure'; end $$");
        await fx.Exec($"create trigger {trigger} before update on onboard.case_task for each row when (new.id = '{task}') execute function onboard.test_fail_task_update()");
        try
        {
            var response = await it.PostUpload($"{Api}/tasks/{task}/files", Slice1Scenario.Pdf(), "Акт.pdf", "application/pdf");
            response.IsSuccessStatusCode.ShouldBeFalse();
        }
        finally { await fx.Exec($"drop trigger {trigger} on onboard.case_task"); }
        (await Count($"files.file where owner_id = '{task}'")).ShouldBe(0);
    }

    // ---- 7: ретенція й захист тіл листів ----

    [Fact]
    public async Task Retention_removes_the_notifications_of_the_case_and_the_welcome_body_is_protected()
    {
        var h = await Hire(name: $"Ретенція {Guid.NewGuid():N}"[..20]);
        var card = await Update(h.S.Hr, h.Case, Today().AddDays(20));
        if (card["welcomeVersion"]!.GetValue<int>() == 0) await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send");
        await fx.Drain();
        var welcome = $"notify.email_outbox where dedupe_key like 'onboarding.welcome:{h.Case}:%'";
        (await Count($"{welcome} and body_protected and body not like '%{h.Name}%'")).ShouldBe(1);
        var related = $"(dedupe_key like '%{h.Case}%' or exists (select 1 from onboard.case_task t where t.case_id = '{h.Case}' and dedupe_key like '%' || t.id || '%'))";
        (await Count($"notify.inbox_item where dedupe_key like 'onboarding.%' and {related}")).ShouldBeGreaterThan(0);

        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/cancel", new { reason = "Вигадана причина" })).EnsureSuccessStatusCode();
        await fx.Exec($"update onboard.onboarding_case set cancelled_at = now() - interval '400 days' where id = '{h.Case}'");
        await Purge();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.case-purged' and payload->>'CaseId' = '{h.Case}'")).ShouldBe(1);
        (await Count(welcome)).ShouldBe(0);
        (await Count($"notify.inbox_item where dedupe_key like 'onboarding.%' and {related}")).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key like 'onboarding.%' and {related}")).ShouldBe(0);
    }

    // ---- 14: застаріла версія листа й закрита справа ----

    [Fact]
    public async Task Welcome_event_of_a_superseded_version_or_a_cancelled_case_sends_nothing()
    {
        var h = await Hire();
        var card = await Update(h.S.Hr, h.Case, Today().AddDays(20));
        if (card["welcomeVersion"]!.GetValue<int>() == 0) await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send");
        await Update(h.S.Hr, h.Case, Today().AddDays(20), b => b["workAddress"] = "м. Харків, вул. Вигадана, 9");
        (await h.S.Hr.Post($"{Api}/cases/{h.Case}/welcome-letter/send")).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Count($"notify.email_outbox where dedupe_key = 'onboarding.welcome:{h.Case}:1'")).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key = 'onboarding.welcome:{h.Case}:2'")).ShouldBe(1);

        var cancelled = await Hire(h.S);
        var c = await Update(h.S.Hr, cancelled.Case, Today().AddDays(20));
        if (c["welcomeVersion"]!.GetValue<int>() == 0) await h.S.Hr.Post($"{Api}/cases/{cancelled.Case}/welcome-letter/send");
        (await h.S.Hr.Post($"{Api}/cases/{cancelled.Case}/cancel", new { reason = "Не вийшов" })).EnsureSuccessStatusCode();
        await fx.Drain();
        (await Count($"notify.email_outbox where dedupe_key like 'onboarding.welcome:{cancelled.Case}:%'")).ShouldBe(0);
    }

    // ---- 11: нагадування погоджувачу ----

    [Fact]
    public async Task Pending_approval_with_a_close_deadline_reminds_the_approver_once()
    {
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var task = TaskOf(await Card(h.S.Hr, h.Case), "access")["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.case_task set due_date = (now() at time zone 'Europe/Kyiv')::date + 1 where id = '{task}'");
        await Reminders();
        await Reminders();
        await fx.Drain();
        (await Count($"platform.outbox_message where type = 'onboarding.task-approval-requested' and payload->>'TaskId' = '{task}' and payload->>'Reminder' = 'true'")).ShouldBe(1);
        (await Count($"notify.inbox_item where user_id = '{h.S.ManagerUser.Id}' and dedupe_key = 'onboarding.task-approval:{task}:reminder'")).ShouldBe(1);
        (await Count($"platform.outbox_message where type in ('onboarding.task-due-soon', 'onboarding.task-overdue') and payload->>'TaskId' = '{task}'")).ShouldBe(0);
    }

    // ---- 13: зміна рішення лише після скидання кадровиком ----

    [Fact]
    public async Task Hr_reset_reverts_an_unacknowledged_decision_so_the_manager_can_decide_differently()
    {
        var h = await Started(10);
        var openBefore = await Count($"onboard.case_task where case_id = '{h.Case}' and status in ('open', 'pending_approval')");
        var terminated = await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "terminated_early", readiness = 1 }));
        terminated["status"]!.GetValue<string>().ShouldBe("terminated");
        var order = terminated["decision"]!["orderTaskId"]!.GetValue<Guid>();
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 4 })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision/reset")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await h.S.RecruiterEast.Post($"{Api}/cases/{h.Case}/probation-decision/reset")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var reset = await h.S.Hr.Read<JsonNode>(await h.S.Hr.Post($"{Api}/cases/{h.Case}/probation-decision/reset"));
        reset["status"]!.GetValue<string>().ShouldBe("probation");
        reset["decision"].ShouldBeNull();
        (await Count($"onboard.case_task where case_id = '{h.Case}' and status in ('open', 'pending_approval')")).ShouldBe(openBefore);
        (await fx.Sql<string>($"select status as \"Value\" from onboard.case_task where id = '{order}'")).ShouldBe("cancelled");
        (await Count($"onboard.probation_decision where case_id = '{h.Case}' and revoked_at is not null")).ShouldBe(1);
        (await h.S.Manager.Read<JsonNode>(await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 4 })))
            ["status"]!.GetValue<string>().ShouldBe("completed");

        // Скидання продовження повертає кінець ВТ і підсумкову точку.
        var e = await Started(10);
        var before = await Card(e.S.Hr, e.Case);
        var start = DateOnly.Parse(before["startDate"]!.GetValue<string>());
        var finalBefore = before["checkpoints"]!.AsArray().Max(c => DateOnly.Parse(c!["dueDate"]!.GetValue<string>()));
        (await e.S.Manager.Post($"{Api}/cases/{e.Case}/probation-decision", new { decision = "extended", newEndDate = start.AddDays(119).ToString("yyyy-MM-dd"), readiness = 3 }))
            .EnsureSuccessStatusCode();
        var back = await e.S.Hr.Read<JsonNode>(await e.S.Hr.Post($"{Api}/cases/{e.Case}/probation-decision/reset"));
        back["status"]!.GetValue<string>().ShouldBe("probation");
        back["probationEndDate"]!.GetValue<string>().ShouldBe(before["probationEndDate"]!.GetValue<string>());
        back["checkpoints"]!.AsArray().Max(c => DateOnly.Parse(c!["dueDate"]!.GetValue<string>())).ShouldBe(finalBefore);
    }

    // ---- 16: зміст рішення в історії ----

    [Fact]
    public async Task History_shows_the_decision_only_to_feedback_holders_and_logs_that_view()
    {
        var h = await Started(10);
        (await h.S.Manager.Post($"{Api}/cases/{h.Case}/probation-decision", new { decision = "passed", readiness = 4 })).EnsureSuccessStatusCode();
        var recruiterView = (await h.S.RecruiterEast.Read<JsonNode>(await h.S.RecruiterEast.Get($"{Api}/cases/{h.Case}/history"))).AsArray();
        var hidden = recruiterView.First(e => e!["kind"]!.GetValue<string>() == "decision")!;
        hidden["data"]!["decision"].ShouldBeNull();

        var log = $"audit.access_log where entity_type = 'onboarding_case' and entity_id = '{h.Case}' and action = 'feedback_read'";
        var before = await Count(log);
        var hrView = (await h.S.Hr.Read<JsonNode>(await h.S.Hr.Get($"{Api}/cases/{h.Case}/history"))).AsArray();
        hrView.First(e => e!["kind"]!.GetValue<string>() == "decision")!["data"]!["decision"]!.GetValue<string>().ShouldBe("passed");
        (await Count(log)).ShouldBe(before + 1);
        // Рішення й готовність не потрапляють у журнал змін.
        (await Count($"audit.change_log where entity_type = 'ProbationDecision' and (changes::text like '%passed%' or changes->'readiness'->>'new' = '4')")).ShouldBe(0);
    }
}
