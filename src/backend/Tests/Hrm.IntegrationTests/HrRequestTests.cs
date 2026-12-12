using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Запити керівника до HR (TDD manager-requests): життєвий цикл, видимість, шифрування, коментарі, файли, перемикачі. Усі дані вигадані;
/// кожен тест створює власні підрозділи, користувачів і запити.
/// </summary>
[Collection("hrm")]
public class HrRequestTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    [Fact]
    public async Task Request_goes_from_draft_through_claim_and_approval_to_done_with_inbox_items_and_notices()
    {
        await using var w = await NewWorld();
        var draft = await Create(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(draft);
        StatusOf(draft).ShouldBe("draft");
        draft["number"]!.GetValue<string>().ShouldStartWith("HR-");
        (await w.Hr.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var sent = await Submit(w.Manager, id);
        StatusOf(sent).ShouldBe("in_approval");
        sent["process"]!["engine"]!.GetValue<string>().ShouldBe("manual");
        sent["dueOn"]!.GetValue<string>().ShouldBe(Today().AddDays(3).ToString("yyyy-MM-dd"));

        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        (await w.Hr.GetJson($"{Api}?view=queue"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldContain(id);
        (await InboxKeys(w.Hr)).ShouldContain($"processes.approval:{runId}");
        (await InboxKeys(w.Manager)).ShouldNotContain($"processes.approval:{runId}");

        await fx.Drain();
        (await Notices(w.HrUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(1);
        (await Notices(w.ManagerUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(0);

        var claimed = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{id}/claim"));
        claimed["handlerUserId"]!.GetValue<Guid>().ShouldBe(w.HrUser.Id);
        claimed["actions"]!["canDecide"]!.GetValue<bool>().ShouldBeTrue();

        var approved = await Decide(w.Hr, id, true, "Вигадане рішення");
        approved.StatusCode.ShouldBe(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
        StatusOf(await w.Hr.Read<JsonNode>(approved)).ShouldBe("approved");
        await fx.Drain();
        (await Notices(w.ManagerUser.Id, $"hr-requests.decided:{id}")).ShouldBe(1);
        (await Notices(w.HrUser.Id, $"hr-requests.to-fulfil:{id}")).ShouldBe(1);
        (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.fulfil:{id}");
        (await InboxKeys(w.Hr)).ShouldNotContain($"processes.approval:{runId}");

        var asManager = await Card(w.Manager, id);
        asManager["decisionComment"]!.GetValue<string>().ShouldBe("Вигадане рішення");
        asManager["actions"]!["canDone"]!.GetValue<bool>().ShouldBeFalse();

        var done = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{id}/done", new { note = "Довідку підготовлено" }));
        StatusOf(done).ShouldBe("done");
        done["doneNote"]!.GetValue<string>().ShouldBe("Довідку підготовлено");
        await fx.Drain();
        (await Notices(w.ManagerUser.Id, $"hr-requests.done:{id}")).ShouldBe(1);
        (await InboxKeys(w.Hr)).ShouldNotContain($"hr-requests.fulfil:{id}");

        done["history"]!.AsArray().Select(h => h!["kind"]!.GetValue<string>())
            .ShouldBe(["created", "submitted", "process_started", "claimed", "approved", "done"]);
        (await w.Manager.Post($"{Api}/{id}/done", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Rejection_needs_a_comment_and_a_rejected_request_can_be_copied_into_a_new_draft()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var sent = await Sent(w.Manager, "training", TrainingForm(), e.Employment.Id);
        var id = IdOf(sent);

        var missing = await Decide(w.Hrbp, id, false);
        missing.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await missing.Code()).ShouldBe("comment_required");
        var rejected = await w.Hrbp.Read<JsonNode>(await Decide(w.Hrbp, id, false, "Немає бюджету"));
        StatusOf(rejected).ShouldBe("rejected");
        (await Decide(w.Hrbp, id, true)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Card(w.Manager, id))["decisionComment"]!.GetValue<string>().ShouldBe("Немає бюджету");

        var copy = await w.Manager.Read<JsonNode>(await w.Manager.Post($"{Api}/{id}/copy"));
        StatusOf(copy).ShouldBe("draft");
        copy["copiedFromId"]!.GetValue<Guid>().ShouldBe(id);
        copy["form"]!["program"]!.GetValue<string>().ShouldBe("Вигаданий курс");
        (await w.Manager.Post($"{Api}/{IdOf(copy)}/copy")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Initiator_cannot_decide_their_own_request_and_a_foreign_decider_gets_not_found()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var sent = await Sent(w.Hrbp, "mentor", new { mentorPersonId = (await NewEmployee(w)).Person.Id, periodFrom = Today().AddDays(2), periodTo = Today().AddDays(60), goal = "Вигадана мета" }, e.Employment.Id);
        var id = IdOf(sent);
        var own = await Decide(w.Hrbp, id, true);
        own.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await own.Code()).ShouldBe("self_approval");
        (await Decide(w.ForeignHr, id, true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Інший HRBP області вирішує без проблем.
        var other = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, w.Dept.Id));
        StatusOf(await other.Read<JsonNode>(await Decide(other, id, true))).ShouldBe("approved");
    }

    [Fact]
    public async Task Foreign_scope_is_not_found_for_subjects_departments_and_requests()
    {
        await using var w = await NewWorld();
        var inside = await NewEmployee(w);
        var outside = await NewEmployee(w, w.Other);
        var response = await w.Manager.Post(Api, new { type = "salary_change", subjectEmploymentId = outside.Employment.Id, form = SalaryForm() });
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Code()).ShouldBe("employment_not_found");
        (await w.Manager.Post(Api, new { type = "hr_question", departmentId = w.Other.Id, form = QuestionForm() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var sent = await Sent(w.Manager, "training", TrainingForm(), inside.Employment.Id);
        var id = IdOf(sent);
        (await w.ForeignManager.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.ForeignHr.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.ForeignManager.GetJson($"{Api}?view=all"))["items"]!.AsArray().ShouldBeEmpty();
        (await w.ForeignManager.Post($"{Api}/{id}/cancel", new { })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var people = await w.Manager.GetJson($"{Api}/people");
        people["items"]!.AsArray().Select(p => p!["personId"]!.GetValue<Guid>()).ShouldContain(inside.Person.Id);
        people["items"]!.AsArray().Select(p => p!["personId"]!.GetValue<Guid>()).ShouldNotContain(outside.Person.Id);
        (await w.Hr.Get($"{Api}/people")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Restricted_requests_are_seen_only_by_the_initiator_and_deciders_with_access_log_and_never_by_the_subject()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var draft = await Create(w.Manager, "salary_change", SalaryForm(), e.Employment.Id);
        var id = IdOf(draft);
        (await w.Cnb.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        await Submit(w.Manager, id);

        // Інший керівник тієї ж області й суб'єкт не бачать; кадровик, C&B бачать (restricted): перегляд пишеться в журнал доступу.
        (await w.Manager2.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager2.GetJson($"{Api}?view=all"))["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ShouldNotContain(id);

        var before = await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and details is distinct from 'salary'");
        (await w.Hr.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Cnb.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and details is distinct from 'salary'")).ShouldBe(before + 2);
        (await w.Manager.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and details is distinct from 'salary'")).ShouldBe(before + 2);
        (await w.Hrbp.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Вид «scope» (навчання) бачать керівники області, але не суб'єкт запиту.
        var training = await Sent(w.Manager, "training", TrainingForm(), e.Employment.Id);
        var subjectUser = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, w.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{subjectUser.Id}'");
        (await fx.ClientFor(subjectUser).Get($"{Api}/{IdOf(training)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager2.Get($"{Api}/{IdOf(training)}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Hrbp.Get($"{Api}/{IdOf(training)}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Content_is_encrypted_and_absent_from_change_log_events_and_process_data()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var marker = $"Вигадане-обґрунтування-{Guid.NewGuid():N}";
        var sent = await Sent(w.Manager, "salary_change", SalaryForm(marker), e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        await w.Hr.Post($"{Api}/{id}/claim");
        (await Decide(w.Hr, id, true, $"Коментар-{marker}")).EnsureSuccessStatusCode();
        await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = $"Питання-{marker}" });
        await fx.Drain();

        (await fx.Sql<string>($"select payload from hradmin.hr_request where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select decision_comment from hradmin.hr_request where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select subject_name from hradmin.hr_request where id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select body from hradmin.hr_request_comment where request_id = '{id}'")).ShouldStartWith("v1:");
        (await fx.Sql<string>($"select decision_comment from proc.process_run where id = '{runId}'")).ShouldStartWith("v1:");
        foreach (var table in new[] { "hradmin.hr_request", "hradmin.hr_request_comment", "hradmin.hr_request_event", "proc.process_run", "proc.run_event" })
            (await fx.Sql<int>($"select count(*)::int from {table} t where t::text like '%{marker}%'")).ShouldBe(0, table);
        (await fx.Sql<int>($"select count(*)::int from audit.change_log where changes::text like '%{marker}%' or (entity_id = '{id}' and changes::text like '%31000%')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload::text like '%{marker}%' or (payload::text like '%{id}%' and payload::text like '%31000%')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where body like '%{marker}%' or (dedupe_key like '%{id}%' and body like '%31000%')")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where body like '%{marker}%' or (dedupe_key like '%{id}%' and body like '%31000%')")).ShouldBe(0);
        fx.Log.Text().ShouldNotContain(marker);
        // Розшифрований вигляд для того, хто бачить.
        (await Card(w.Hr, id))["form"]!["justification"]!.GetValue<string>().ShouldBe(marker);
    }

    [Fact]
    public async Task Form_validation_failures_are_reported_per_field_and_nothing_is_stored()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var draft = await Create(w.Manager, "salary_change", new { newSalary = -5, effectiveDate = Today().AddDays(-90), justification = "" }, e.Employment.Id);
        var submit = await w.Manager.Post($"{Api}/{IdOf(draft)}/submit");
        submit.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await submit.Content.ReadAsStringAsync()).ShouldContain("newSalary");
        StatusOf(await Card(w.Manager, IdOf(draft))).ShouldBe("draft");
        (await w.Manager.Post(Api, new { type = "nonsense", form = new { } })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await w.Manager.Post(Api, new { type = "salary_change", subjectEmploymentId = e.Employment.Id, form = "[1]" })).StatusCode.ShouldBeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        // Редагування чернетки з перевіркою версії.
        var card = await Card(w.Manager, IdOf(draft));
        var updated = await w.Manager.Put($"{Api}/{IdOf(draft)}", new { version = card["version"]!.GetValue<long>(), subjectEmploymentId = e.Employment.Id, form = SalaryForm() });
        updated.StatusCode.ShouldBe(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        (await w.Manager.Put($"{Api}/{IdOf(draft)}", new { version = card["version"]!.GetValue<long>(), subjectEmploymentId = e.Employment.Id, form = SalaryForm() }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        StatusOf(await Submit(w.Manager, IdOf(draft))).ShouldBe("in_approval");
        (await w.Manager.Put($"{Api}/{IdOf(draft)}", new { version = 1, subjectEmploymentId = e.Employment.Id, form = SalaryForm() })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Initiator_cancels_before_the_decision_and_hr_cancels_an_approved_request_only_with_a_reason()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        var cancelled = await w.Manager.Read<JsonNode>(await w.Manager.Post($"{Api}/{id}/cancel", new { reason = "Вже не потрібно" }));
        StatusOf(cancelled).ShouldBe("cancelled");
        cancelled["cancelReason"]!.GetValue<string>().ShouldBe("Вже не потрібно");
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("cancelled");
        (await Decide(w.Hr, id, true)).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        await fx.Drain();
        (await InboxKeys(w.Hr)).ShouldNotContain($"processes.approval:{runId}");

        var approved = await Approved(w, "hr_question", QuestionForm(), null, w.Manager, w.Hr);
        var approvedId = IdOf(approved);
        (await w.Manager.Post($"{Api}/{approvedId}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var noReason = await w.Hr.Post($"{Api}/{approvedId}/cancel", new { });
        noReason.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await noReason.Code()).ShouldBe("reason_required");
        StatusOf(await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{approvedId}/cancel", new { reason = "Дублює інший запит" }))).ShouldBe("cancelled");
        await fx.Drain();
        (await Notices(w.ManagerUser.Id, $"hr-requests.cancelled:{approvedId}")).ShouldBe(1);
    }

    [Fact]
    public async Task Questions_answers_and_internal_notes_follow_visibility_and_set_who_is_awaited()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "question", body = "x" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        var asked = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Уточніть, будь ласка, період" }));
        asked["awaiting"]!.GetValue<string>().ShouldBe("initiator");
        // Прапорець internal має збігатися з видом: нотатка завжди внутрішня, питання — ні.
        var mismatch = await w.Hr.Post($"{Api}/{id}/comments", new { kind = "note", body = "Нотатка без прапорця", @internal = false });
        mismatch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await mismatch.Code()).ShouldBe("invalid_comment_internal");
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Питання як внутрішнє", @internal = true })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "note", body = "Внутрішня нотатка кадровика", @internal = true })).EnsureSuccessStatusCode();
        await fx.Drain();
        (await InboxKeys(w.Manager)).ShouldContain($"hr-requests.clarification:{id}");
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where user_id = '{w.ManagerUser.Id}' and dedupe_key like 'hr-requests.question:{id}%'")).ShouldBe(1);

        var asManager = await Card(w.Manager, id);
        asManager["comments"]!.AsArray().Select(c => c!["kind"]!.GetValue<string>()).ShouldBe(["question"]);
        (await Card(w.Hr, id))["comments"]!.AsArray().Select(c => c!["kind"]!.GetValue<string>()).ShouldBe(["question", "note"]);
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "note", body = "x" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var answered = await w.Manager.Read<JsonNode>(await w.Manager.Post($"{Api}/{id}/comments", new { body = "З 1 по 15 число" }));
        answered["awaiting"]!.GetValue<string>().ShouldBe("handler");
        await fx.Drain();
        (await InboxKeys(w.Manager)).ShouldNotContain($"hr-requests.clarification:{id}");
        (await InboxKeys(w.Hr)).ShouldContain($"hr-requests.reply:{id}");
        (await w.Manager2.Post($"{Api}/{id}/comments", new { kind = "answer", body = "x" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.ForeignHr.Post($"{Api}/{id}/comments", new { kind = "question", body = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Attachments_follow_status_and_role_are_checked_by_type_and_downloads_are_logged()
    {
        await using var w = await NewWorld();
        var draft = await Create(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(draft);
        var bytes = "%PDF-1.4 вигаданий файл"u8.ToArray();
        var exe = await w.Manager.PostUpload($"{Api}/{id}/files", bytes, "virus.exe", "application/octet-stream");
        exe.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        (await exe.Code()).ShouldBe("file_type_not_allowed");

        var withFile = await w.Manager.Read<JsonNode>(await w.Manager.PostUpload($"{Api}/{id}/files", bytes, "довідка.pdf", "application/pdf"));
        var fileId = withFile["files"]![0]!["fileId"]!.GetValue<Guid>();
        withFile["files"]![0]!["kind"]!.GetValue<string>().ShouldBe("attachment");
        (await w.Manager.Get($"{Api}/{id}/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'hr_request_file' and entity_id = '{fileId}' and action = 'download'")).ShouldBe(1);
        (await w.ForeignManager.Get($"{Api}/{id}/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        await Submit(w.Manager, id);
        (await w.Manager.PostUpload($"{Api}/{id}/files", bytes, "ще.pdf", "application/pdf")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await w.Manager.Delete($"{Api}/{id}/files/{fileId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Після питання HR ініціатор може додати файл; виконавець додає результат після погодження.
        await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Додайте ще довідку" });
        var more = await w.Manager.Read<JsonNode>(await w.Manager.PostUpload($"{Api}/{id}/files", bytes, "ще.pdf", "application/pdf"));
        more["files"]!.AsArray().Count.ShouldBe(2);
        (await Decide(w.Hr, id, true)).EnsureSuccessStatusCode();
        var fulfilled = await w.Hr.Read<JsonNode>(await w.Hr.PostUpload($"{Api}/{id}/files", bytes, "результат.pdf", "application/pdf"));
        fulfilled["files"]!.AsArray().Select(f => f!["kind"]!.GetValue<string>()).ShouldContain("fulfilment");
        var fulfilmentId = fulfilled["files"]!.AsArray().First(f => f!["kind"]!.GetValue<string>() == "fulfilment")!["fileId"]!.GetValue<Guid>();
        (await w.Hr.Get($"/api/v1/files/{fulfilmentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.ForeignHr.Get($"/api/v1/files/{fulfilmentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager.Delete($"{Api}/{id}/files/{fulfilmentId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Hr.Delete($"{Api}/{id}/files/{fulfilmentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Видалення чернетки прибирає її файли.
        var other = await Create(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        await w.Manager.PostUpload($"{Api}/{IdOf(other)}/files", bytes, "a.pdf", "application/pdf");
        (await w.Manager.Delete($"{Api}/{IdOf(other)}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await w.Manager.Get($"{Api}/{IdOf(other)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager.Delete($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Toggles_hide_the_module_and_the_kinds_and_dismissal_needs_offboarding()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var types = (await w.Manager.GetJson($"{Api}/types"))["types"]!.AsArray().Select(t => t!["code"]!.GetValue<string>()).ToList();
        types.ShouldBe(["transfer", "salary_change", "allowance", "training", "reserve", "mentor", "dismissal", "hr_question"]);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-requests.pay'");
        try
        {
            (await w.Manager.GetJson($"{Api}/types"))["types"]!.AsArray().Select(t => t!["code"]!.GetValue<string>()).ShouldNotContain("salary_change");
            var blocked = await w.Manager.Post(Api, new { type = "salary_change", subjectEmploymentId = e.Employment.Id, form = SalaryForm() });
            blocked.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await blocked.Code()).ShouldBe("type_unavailable");
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-requests.pay'"); }

        var draft = await Create(w.Manager, "dismissal", DismissalForm(), e.Employment.Id);
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'offboarding'");
        try
        {
            (await w.Manager.GetJson($"{Api}/types"))["types"]!.AsArray().Select(t => t!["code"]!.GetValue<string>()).ShouldNotContain("dismissal");
            (await w.Manager.Post($"{Api}/{IdOf(draft)}/submit")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'offboarding'"); }

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'hr-requests'");
        try
        {
            (await w.Manager.Get($"{Api}/types")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Hr.Get(Api)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.Post(Api, new { type = "hr_question", departmentId = w.Dept.Id, form = QuestionForm() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await InboxKeys(w.Manager)).ShouldNotContain(k => k.StartsWith("hr-requests."));
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'hr-requests'"); }
    }

    [Fact]
    public async Task Endpoints_need_permissions_and_roles_without_them_are_forbidden()
    {
        await using var w = await NewWorld();
        var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        (await employee.Get(Api)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await employee.Post(Api, new { type = "hr_question", form = QuestionForm() })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Hr.Post(Api, new { type = "hr_question", departmentId = w.Dept.Id, form = QuestionForm() })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Manager.Post($"{Api}/{Guid.NewGuid()}/done", new { })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Manager.Get("/api/v1/processes/runs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await w.Hr.Get("/api/v1/processes/runs")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await w.Hr.Get($"{Api}/{Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Hr.Get($"{Api}?view=bogus")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
