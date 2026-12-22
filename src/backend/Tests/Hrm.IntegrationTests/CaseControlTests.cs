using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>«Контроль справ» (TDD «case-control»): види проблем обох процесів, область і дозволи, документи, розрахунок, особова справа. Дані вигадані.</summary>
public partial class OnboardingTests
{
    private const string Control = "/api/v1/onboarding/control";

    private async Task<JsonNode> CreateNewcomer(ExitWorld w, int startOffset = 5)
    {
        var response = await w.Hr.Post("/api/v1/onboarding/cases", new
        {
            staffingUnitId = w.Unit.Id, fullName = $"Новаченко{Guid.NewGuid():N}"[..16], personalEmail = $"{Guid.NewGuid():N}@example.test",
            managerUserId = w.ManagerUser.Id, startDate = Today().AddDays(startOffset)
        });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await w.Hr.Read<JsonNode>(response);
    }

    private static async Task<JsonNode?> ControlRow(ApiClient client, Guid id, string query = "")
    {
        var page = await client.GetJson($"{Control}?limit=100{query}");
        return page["items"]!.AsArray().SingleOrDefault(r => r!["caseId"]!.GetValue<Guid>() == id);
    }

    private static int ControlCount(JsonNode page, string issue) => page["counts"]![issue]!.GetValue<int>();

    private Task DocumentTask(Guid task, string table = "exit_task") =>
        fx.Exec($"update onboard.{table} set category = 'hr_document', document_required = true where id = '{task}'");

    [Fact]
    public async Task Control_shows_overdue_approval_and_the_step_with_its_responsible_and_drops_the_case_once_solved()
    {
        await using var w = await NewExitWorld();
        var card = await CreateNewcomer(w);
        var id = card["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.case_task set status = 'not_needed' where case_id = '{id}'");
        (await ControlRow(w.Hr, id)).ShouldBeNull();

        var tasks = card["tasks"]!.AsArray().Select(t => t!["id"]!.GetValue<Guid>()).Take(2).ToList();
        await fx.Exec($"update onboard.case_task set status = 'open', due_date = '{Today().AddDays(-3):yyyy-MM-dd}', assignee_kind = 'role', assignee_role = 'it_admin', assignee_user_id = null, title = 'Прострочений крок' where id = '{tasks[0]}'");
        await fx.Exec($"update onboard.case_task set status = 'pending_approval', due_date = '{Today().AddDays(-4):yyyy-MM-dd}' where id = '{tasks[1]}'");

        var row = (await ControlRow(w.Hr, id, "&issue=overdue"))!;
        row["process"]!.GetValue<string>().ShouldBe("onboarding");
        row["overdue"]!.GetValue<int>().ShouldBe(1);
        row["approvals"]!.GetValue<int>().ShouldBe(1);
        // Першим стоїть пункт на погодженні: діяти має керівник, а не виконавець пункту.
        row["step"]!["taskId"]!.GetValue<Guid>().ShouldBe(tasks[1]);
        row["step"]!["assigneeKind"]!.GetValue<string>().ShouldBe("manager");
        row["step"]!["assigneeName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        (await ControlRow(w.Hr, id, "&issue=approval")).ShouldNotBeNull();
        (await ControlRow(w.Hr, id, "&issue=documents")).ShouldBeNull();
        (await ControlRow(w.Hr, id, "&process=offboarding")).ShouldBeNull();

        (await w.Manager.Post($"/api/v1/onboarding/tasks/{tasks[1]}/approve", new { })).EnsureSuccessStatusCode();
        (await ControlRow(w.Hr, id, "&issue=approval")).ShouldBeNull();
        await fx.Exec($"update onboard.case_task set status = 'done' where id = '{tasks[1]}'");
        row = (await ControlRow(w.Hr, id))!;
        row["step"]!["title"]!.GetValue<string>().ShouldBe("Прострочений крок");
        row["step"]!["assigneeRole"]!.GetValue<string>().ShouldBe("it_admin");
        (await w.Hr.Post($"/api/v1/onboarding/tasks/{tasks[0]}/skip", new { })).EnsureSuccessStatusCode();
        (await ControlRow(w.Hr, id)).ShouldBeNull();
    }

    [Fact]
    public async Task Control_lists_a_missing_document_until_hr_adds_a_file_or_marks_the_paper_original()
    {
        await using var w = await NewExitWorld();
        var card = await CreateNewcomer(w);
        var id = card["id"]!.GetValue<Guid>();
        // Типовий шаблон: єдиний документ — ознайомлення з посадовою інструкцією.
        var documents = card["tasks"]!.AsArray().Where(t => t!["documentRequired"]!.GetValue<bool>()).ToList();
        documents.ShouldHaveSingleItem()!["title"]!.GetValue<string>().ShouldBe("Посадова інструкція: ознайомити");
        var task = documents[0]!["id"]!.GetValue<Guid>();
        (await w.Hr.Post($"/api/v1/onboarding/tasks/{task}/paper-original", new { })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var done = await w.Hr.Read<JsonNode>(await w.Hr.Post($"/api/v1/onboarding/tasks/{task}/complete", new { }));
        done["documentMissing"]!.GetValue<bool>().ShouldBeTrue();
        (await ControlRow(w.Hr, id, "&issue=documents"))!["documentsMissing"]!.GetValue<int>().ShouldBe(1);

        // Виконаний пункт без документа доповнює кадровик; ІТ чи чужий кадровик — ні.
        (await w.It.PostUpload($"/api/v1/onboarding/tasks/{task}/files", Slice1Scenario.Pdf(), "Вигадано.pdf", "application/pdf")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.ForeignHr.Post($"/api/v1/onboarding/tasks/{task}/paper-original", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var added = await w.Hr.Read<JsonNode>(await w.Hr.PostUpload($"/api/v1/onboarding/tasks/{task}/files", Slice1Scenario.Pdf(), "Вигадано.pdf", "application/pdf"));
        added["documentMissing"]!.GetValue<bool>().ShouldBeFalse();
        (await ControlRow(w.Hr, id, "&issue=documents")).ShouldBeNull();
        // Достроково завершена справа лишається, доки документа бракує.
        await fx.Exec($"update onboard.onboarding_case set status = 'terminated' where id = '{id}'");
        await fx.Exec($"update onboard.case_task set file_id = null where id = '{task}'");
        var terminated = (await ControlRow(w.Hr, id, "&issue=documents"))!;
        terminated["overdue"]!.GetValue<int>().ShouldBe(0);
        (await w.Hr.Post($"/api/v1/onboarding/tasks/{task}/paper-original", new { })).EnsureSuccessStatusCode();
        (await ControlRow(w.Hr, id)).ShouldBeNull();
        // Документ є: замінити його у виконаному пункті вже не можна.
        (await w.Hr.PostUpload($"/api/v1/onboarding/tasks/{task}/files", Slice1Scenario.Pdf(), "Інший.pdf", "application/pdf")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Count($"onboard.case_event where case_id = '{id}' and kind = 'document_added'")).ShouldBe(2);
    }

    [Fact]
    public async Task Control_paper_original_is_only_for_document_tasks_and_never_by_the_person_of_the_case()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 5);
        var id = card["id"]!.GetValue<Guid>();
        var own = card["tasks"]!.AsArray().First(t => t!["assigneeKind"]!.GetValue<string>() == "leaver" && t["category"]!.GetValue<string>() != "exit_interview")!["id"]!.GetValue<Guid>();

        var plain = await l.Client.Post($"/api/v1/onboarding/tasks/{own}/complete", new { paperOriginal = true });
        plain.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await DocumentTask(own);
        await fx.Exec($"update onboard.exit_task set status = 'open' where id = '{own}'");
        (await l.Client.Post($"/api/v1/onboarding/tasks/{own}/complete", new { paperOriginal = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await l.Client.Post($"/api/v1/onboarding/tasks/{own}/complete", new { })).EnsureSuccessStatusCode();
        (await l.Client.Post($"/api/v1/onboarding/tasks/{own}/paper-original", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ControlRow(w.Hr, id, "&issue=documents")).ShouldNotBeNull();
        var marked = await w.Hr.Read<JsonNode>(await w.Hr.Post($"/api/v1/onboarding/tasks/{own}/paper-original", new { }));
        marked["paperOriginal"]!.GetValue<bool>().ShouldBeTrue();
        // Повтор — конфлікт, а не «не знайдено», хоч кадровик і не виконавець пункту.
        (await (await w.Hr.Post($"/api/v1/onboarding/tasks/{own}/paper-original", new { })).Code()).ShouldBe("document_not_missing");
        (await ControlRow(w.Hr, id, "&issue=documents")).ShouldBeNull();

        var access = ExitTaskOf(card, "access_revoke")["id"]!.GetValue<Guid>();
        var refused = await w.It.Post($"/api/v1/onboarding/tasks/{access}/complete", new { paperOriginal = true });
        (await refused.Code()).ShouldBe("paper_original_not_applicable");
    }

    [Fact]
    public async Task Control_leads_an_exit_from_settlement_to_the_personal_file_and_the_archive_ack_has_its_conflicts()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 1);
        var id = card["id"]!.GetValue<Guid>();
        async Task<string?> Archive(HttpStatusCode expected)
        {
            var response = await w.Hr.Post($"{ExitApi}/cases/{id}/archive-ack", new { reference = "ОС-15" });
            response.StatusCode.ShouldBe(expected);
            return await response.Code();
        }

        (await ControlRow(w.Hr, id, "&issue=settlement")).ShouldBeNull();
        (await Archive(HttpStatusCode.Conflict)).ShouldBe("exit_not_separated");
        await ExitJob(KyivAt(Today().AddDays(2), 0, 15));
        await fx.Exec($"update onboard.exit_case set last_day = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{id}'");
        (await ControlRow(w.Hr, id, "&issue=settlement"))!["settlement"]!.GetValue<bool>().ShouldBeTrue();
        (await ControlRow(w.Hr, id, "&issue=archive")).ShouldBeNull();

        var document = ExitTaskOf(card, "asset_return")["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.exit_task set status = 'not_needed' where case_id = '{id}' and category <> 'settlement' and id <> '{document}'");
        await DocumentTask(document);

        var future = await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { settledOn = Today().AddDays(1) });
        (await future.Code()).ShouldBe("settled_on_out_of_range");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { reference = new string('1', 65) })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var settled = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{ExitApi}/cases/{id}/settlement-ack", new { settledOn = Today().AddDays(-1), reference = " В-7 " }));
        settled["settlementRef"]!.GetValue<string>().ShouldBe("В-7");
        settled["settledOn"]!.GetValue<string>().ShouldBe(Today().AddDays(-1).ToString("yyyy-MM-dd"));
        settled["settlementAckByName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        // Керівник бачить факт, але не реквізити.
        var forManager = await ExitCard(w.Manager, id);
        forManager["settlementAckAt"].ShouldNotBeNull();
        forManager["settlementRef"].ShouldBeNull();
        forManager["settledOn"].ShouldBeNull();

        // Документа бракує, доки пункт відкритий і коли його закрито без файлу.
        settled["documentsMissing"]!.GetValue<int>().ShouldBe(1);
        (await ControlRow(w.Hr, id, "&issue=documents"))!["documentsMissing"]!.GetValue<int>().ShouldBe(1);
        (await Archive(HttpStatusCode.Conflict)).ShouldBe("exit_documents_missing");
        await fx.Exec($"update onboard.exit_task set status = 'done', done_by = '{w.ManagerUser.Id}', done_at = now() where id = '{document}'");
        (await Archive(HttpStatusCode.Conflict)).ShouldBe("exit_documents_missing");
        // Справу закрито: документ і передача лишаються можливими, а зведення їх показує.
        await fx.Exec($"update onboard.exit_case set order_ack_at = now() where id = '{id}'");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { })).EnsureSuccessStatusCode();
        var closed = (await ControlRow(w.Hr, id))!;
        closed["archive"]!.GetValue<bool>().ShouldBeTrue();
        closed["documentsMissing"]!.GetValue<int>().ShouldBe(1);
        closed["step"].ShouldBeNull();
        (await w.Hr.Post($"/api/v1/onboarding/tasks/{document}/paper-original", new { })).EnsureSuccessStatusCode();
        (await w.Manager.Post($"{ExitApi}/cases/{id}/archive-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.ForeignHr.Post($"{ExitApi}/cases/{id}/archive-ack", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await Archive(HttpStatusCode.OK);
        (await ControlRow(w.Hr, id)).ShouldBeNull();
        (await Archive(HttpStatusCode.Conflict)).ShouldBe("exit_archive_acked");
        var final = await ExitCard(w.Hr, id);
        final["archiveRef"]!.GetValue<string>().ShouldBe("ОС-15");
        final["archiveAckByName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        (await Count($"onboard.exit_case_event where case_id = '{id}' and kind = 'archive_acked'")).ShouldBe(1);
    }

    [Fact]
    public async Task Exit_with_a_paper_original_closes_only_after_the_archive_ack()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 1);
        var id = card["id"]!.GetValue<Guid>();
        await ExitJob(KyivAt(Today().AddDays(2), 0, 15));
        var document = ExitTaskOf(card, "asset_return")["id"]!.GetValue<Guid>();
        await DocumentTask(document);
        await fx.Exec($"update onboard.exit_task set status = 'done', done_by = '{w.ManagerUser.Id}', done_at = now() where case_id = '{id}'");
        await fx.Exec($"update onboard.exit_case set order_ack_at = now(), settlement_ack_at = now(), last_day = '{Today().AddDays(-1):yyyy-MM-dd}' where id = '{id}'");
        (await w.Hr.Post($"/api/v1/onboarding/tasks/{document}/paper-original", new { })).EnsureSuccessStatusCode();

        var refused = await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { });
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Code()).ShouldBe("exit_archive_missing");
        (await w.Hr.Post($"{ExitApi}/cases/{id}/archive-ack", new { reference = "ОС-16" })).EnsureSuccessStatusCode();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/close", new { })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Control_respects_scope_permissions_the_toggle_and_carries_no_sensitive_fields()
    {
        await using var w = await NewExitWorld();
        var newcomer = (await CreateNewcomer(w))["id"]!.GetValue<Guid>();
        var l = await NewExitLeaver(w);
        var exit = (await CreateExit(w, l, 5, "voluntary"))["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.case_task set status = 'open', due_date = current_date - 5 where case_id = '{newcomer}'");
        await fx.Exec($"update onboard.exit_task set status = 'open', due_date = current_date - 5 where case_id = '{exit}'");

        var page = await w.Hr.GetJson($"{Control}?limit=100");
        page["items"]!.AsArray().Select(r => r!["caseId"]!.GetValue<Guid>()).ShouldBe([newcomer, exit], ignoreOrder: true);
        ControlCount(page, "all").ShouldBe(2);
        ControlCount(page, "overdue").ShouldBe(2);
        ControlCount(page, "settlement").ShouldBe(0);
        foreach (var hidden in new[] { "reason", "rehire", "comment", "answers", "email", "legalBasis" }) page.ToJsonString().ShouldNotContain($"\"{hidden}", Case.Insensitive);

        // Сторінка по одному рядку: курсор не губить і не дублює справ, лічильники не залежать від сторінки.
        var first = await w.Hr.GetJson($"{Control}?limit=1");
        var second = await w.Hr.GetJson($"{Control}?limit=1&cursor={Uri.EscapeDataString(first["nextCursor"]!.GetValue<string>())}");
        new[] { first, second }.Select(p => p["items"]![0]!["caseId"]!.GetValue<Guid>()).ShouldBe([newcomer, exit], ignoreOrder: true);
        second["nextCursor"].ShouldBeNull();
        ControlCount(second, "all").ShouldBe(2);

        (await ControlRow(w.ForeignHr, exit)).ShouldBeNull();
        (await ControlRow(w.ForeignHr, newcomer)).ShouldBeNull();
        (await ControlRow(w.Hr, exit, $"&departmentId={w.Other.Id}")).ShouldBeNull();
        (await ControlRow(w.Hr, exit, $"&departmentId={w.Dept.Id}")).ShouldNotBeNull();
        foreach (var client in new[] { w.Manager, w.Hrbp, w.It, l.Client })
            (await client.Get(Control)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Лише прийом: без offboarding.case.manage рядків звільнення й фільтра за ними немає.
        var role = await fx.CreateRole("onboarding.case.manage");
        var onlyOnboarding = fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, w.Dept.Id));
        (await ControlRow(onlyOnboarding, newcomer)).ShouldNotBeNull();
        (await ControlRow(onlyOnboarding, exit)).ShouldBeNull();
        ControlCount(await onlyOnboarding.GetJson($"{Control}?process=offboarding"), "all").ShouldBe(0);

        // Кадровик, що сам звільняється чи адаптується, власної справи у зведенні не бачить.
        var hrUser = await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id);
        var self = fx.ClientFor(hrUser);
        await fx.Exec($"update onboard.exit_case set leaver_user_id = '{hrUser.Id}' where id = '{exit}'");
        await fx.Exec($"update onboard.onboarding_case set newcomer_user_id = '{hrUser.Id}' where id = '{newcomer}'");
        ControlCount(await self.GetJson(Control), "all").ShouldBe(0);

        (await w.Hr.Get($"{Control}?issue=unknown")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await w.Hr.Get($"{Control}?process=unknown")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'offboarding'");
        try
        {
            (await ControlRow(w.Hr, exit)).ShouldBeNull();
            (await ControlRow(w.Hr, newcomer)).ShouldNotBeNull();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'offboarding'"); }
    }

    [Fact]
    public async Task Control_template_keeps_the_document_flag_only_for_hr_documents()
    {
        await using var w = await NewExitWorld();
        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        object Body(string category) => new
        {
            name = "Вигаданий шаблон документів", departmentId = w.Dept.Id,
            items = new[] { new { phase = "first_day", category, title = "Вигаданий документ", assigneeKind = "role", assigneeRole = "hr_admin", requiresApproval = false, documentRequired = true } }
        };
        (await admin.Post("/api/v1/onboarding/templates", Body("learning"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var template = await admin.Read<JsonNode>(await admin.Post("/api/v1/onboarding/templates", Body("hr_document")));
        template["items"]![0]!["documentRequired"]!.GetValue<bool>().ShouldBeTrue();
        // Справа підрозділу копіює ознаку зі свого шаблону.
        var card = await CreateNewcomer(w);
        card["tasks"]!.AsArray().Single(t => t!["title"]!.GetValue<string>() == "Вигаданий документ")!["documentRequired"]!.GetValue<bool>().ShouldBeTrue();
        (await admin.Post($"/api/v1/onboarding/templates/{template["id"]!.GetValue<Guid>()}/archive", new { })).EnsureSuccessStatusCode();
    }
}
