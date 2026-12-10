using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Запити керівника до HR: взаємодія з Processes (ADR-0016): два збереження й джоби, AI BPMS через заглушку, перехід на ручне погодження,
/// звільнення → справа в Onboarding, ретенція й прострочення. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrRequestProcessTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    [Fact]
    public async Task A_failed_process_start_leaves_the_request_submitted_and_sync_finishes_it_without_duplicates()
    {
        await using var w = await NewWorld();
        var failing = WithFailingStart();
        var manager = ClientOn(failing, w.ManagerUser);
        var draft = await Create(manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(draft);
        var sent = await Submit(manager, id);
        StatusOf(sent).ShouldBe("submitted");
        sent["process"]!["runId"].ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int from proc.process_run where correlation_id = '{id}'")).ShouldBe(0);

        // Не раніше ніж за хвилину після надсилання: інакше джоба конкурувала б із самим запитом.
        (await Sync()).ShouldBe(0);
        var later = AtTime(DateTimeOffset.UtcNow.AddMinutes(10));
        (await Sync(later)).ShouldBeGreaterThanOrEqualTo(1);
        var card = await Card(w.Manager, id);
        StatusOf(card).ShouldBe("in_approval");
        (await fx.Sql<int>($"select count(*)::int from proc.process_run where correlation_id = '{id}'")).ShouldBe(1);
        (await Sync(later)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where type = 'hr-requests.submitted' and payload::text like '%{id}%'")).ShouldBe(1);
    }

    [Fact]
    public async Task Sync_cancels_the_run_of_a_cancelled_request_and_applies_a_lost_result()
    {
        await using var w = await NewWorld();
        var lost = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var cancelled = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var cancelledRun = cancelled["process"]!["runId"]!.GetValue<Guid>();
        var lostRun = lost["process"]!["runId"]!.GetValue<Guid>();

        // Збій між двома збереженнями: запит скасовано, а запуск ще відкритий; результат запуску не дійшов подією.
        await fx.Exec($"update hradmin.hr_request set status = 'cancelled', cancelled_at = now(), cancelled_by = initiator_user_id where id = '{IdOf(cancelled)}'");
        await fx.Exec($"update proc.process_run set status = 'completed', outcome = 'approved', decided_by_user_id = '{w.HrUser.Id}', decided_at = now(), completed_at = now() where id = '{lostRun}'");
        (await Sync()).ShouldBeGreaterThanOrEqualTo(2);
        (await fx.Sql<string>($"select status from proc.process_run where id = '{cancelledRun}'")).ShouldBe("cancelled");
        var card = await Card(w.Manager, IdOf(lost));
        StatusOf(card).ShouldBe("approved");
        card["outcome"]!.GetValue<string>().ShouldBe("approved");
        (await Sync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_repeated_or_late_process_event_changes_nothing_and_a_cancelled_request_stays_cancelled()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        (await Decide(w.Hr, id, true, "Так")).EnsureSuccessStatusCode();
        await fx.Drain();
        var decided = $"select count(*)::int from platform.outbox_message where type = 'hr-requests.decided' and payload::text like '%{id}%'";
        (await fx.Sql<int>(decided)).ShouldBe(1);

        var now = DateTimeOffset.UtcNow;
        await Deliver(new ProcessCompleted(runId, "HrAdmin", "hr-requests.hr_question", id, "approved", w.HrUser.Id, now));
        await Deliver(new ProcessCompleted(runId, "HrAdmin", "hr-requests.hr_question", id, "rejected", w.HrUser.Id, now));
        await Deliver(new ProcessCompleted(runId, "Other", "x", id, "rejected", null, now));
        (await fx.Sql<int>(decided)).ShouldBe(1);
        StatusOf(await Card(w.Manager, id)).ShouldBe("approved");

        var second = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        (await w.Manager.Post($"{Api}/{IdOf(second)}/cancel", new { })).EnsureSuccessStatusCode();
        await Deliver(new ProcessCompleted(second["process"]!["runId"]!.GetValue<Guid>(), "HrAdmin", "hr-requests.hr_question", IdOf(second), "approved", w.HrUser.Id, now));
        StatusOf(await Card(w.Manager, IdOf(second))).ShouldBe("cancelled");
    }

    [Fact]
    public async Task Bpms_stub_runs_the_process_outside_hrm_and_the_result_arrives_as_an_event()
    {
        await using var w = await NewWorld();
        // Ключі й тогл BPMS — лише у фабриці тесту (без змін глобальних налаштувань).
        var factory = WithBpmsStub();
        var manager = ClientOn(factory, w.ManagerUser);
        var hr = ClientOn(factory, w.HrUser);
        var sent = await Sent(manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        sent["process"]!["engine"]!.GetValue<string>().ShouldBe("bpms");
        sent["process"]!["status"]!.GetValue<string>().ShouldBe("running");
        (await fx.Sql<string>($"select external_id from proc.process_run where id = '{runId}'")).ShouldNotBeNullOrEmpty();
        // У payload запуску лише id, коди й дати.
        var data = await fx.Sql<string>($"select data::text from proc.process_run where id = '{runId}'");
        data.ShouldNotContain("Вигадане");
        await fx.Drain();
        (await Notices(w.HrUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(0);
        (await InboxKeys(w.Hr)).ShouldNotContain($"processes.approval:{runId}");

        var decision = await Decide(hr, id, true);
        decision.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await decision.Code()).ShouldBe("external_process");
        (await Card(hr, id))["actions"]!["canDecide"]!.GetValue<bool>().ShouldBeFalse();
        // Прийнятий BPMS запуск на ручне погодження не переводиться: два погодження одного запиту.
        var refused = await hr.Post($"/api/v1/processes/runs/{runId}/fallback-manual");
        refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await refused.Code()).ShouldBe("run_not_starting");

        // Відповідь BPMS (заглушка): тільки через ендпоінт для Local і Testing.
        (await manager.Post($"/api/v1/processes/runs/{runId}/stub-complete", new { approve = true })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var done = await hr.Post($"/api/v1/processes/runs/{runId}/stub-complete", new { approve = false, comment = "Вигадана відмова BPMS" });
        done.StatusCode.ShouldBe(HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        await fx.Drain();
        var card = await Card(manager, id);
        StatusOf(card).ShouldBe("rejected");
        card["decisionComment"]!.GetValue<string>().ShouldBe("Вигадана відмова BPMS");
        (await Notices(w.ManagerUser.Id, $"hr-requests.decided:{id}")).ShouldBe(1);
        // Повторна відповідь не змінює результат.
        (await hr.Post($"/api/v1/processes/runs/{runId}/stub-complete", new { approve = true })).StatusCode.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.Conflict);
        StatusOf(await Card(manager, id)).ShouldBe("rejected");
    }

    [Fact]
    public async Task Hr_can_fall_back_from_bpms_that_never_accepted_the_run_and_sync_updates_the_request_engine()
    {
        await using var w = await NewWorld();
        // BPMS недоступний (заглушка падає на запуску): запуск лишається в starting, processes-sync повторює з паузою.
        var factory = WithBpmsStub(failures: "start");
        var manager = ClientOn(factory, w.ManagerUser);
        var hr = ClientOn(factory, w.HrUser);
        var sent = await Sent(manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        sent["process"]!["engine"]!.GetValue<string>().ShouldBe("bpms");
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("starting");
        (await fx.Sql<string>($"select last_error from proc.process_run where id = '{runId}'")).ShouldBe("bpms_unavailable");
        for (var i = 1; i <= 5; i++)
            await ProcessSync(WithBpmsStub(failures: "start", at: DateTimeOffset.UtcNow.AddHours(2 * i)));
        (await fx.Sql<int>($"select attempts from proc.process_run where id = '{runId}'")).ShouldBeGreaterThanOrEqualTo(5);
        (await InboxKeys(hr)).ShouldContain($"processes.attention:{runId}");

        (await manager.Post($"/api/v1/processes/runs/{runId}/fallback-manual")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var runs = await hr.GetJson("/api/v1/processes/runs?attention=true");
        runs.AsArray().First(r => r!["id"]!.GetValue<Guid>() == runId)!["attention"]!.GetValue<bool>().ShouldBeTrue();
        var fallback = await hr.Post($"/api/v1/processes/runs/{runId}/fallback-manual");
        fallback.StatusCode.ShouldBe(HttpStatusCode.OK, await fallback.Content.ReadAsStringAsync());
        (await InboxKeys(hr)).ShouldContain($"processes.approval:{runId}");
        (await InboxKeys(hr)).ShouldNotContain($"processes.attention:{runId}");

        // Запит ще пам'ятає BPMS; hr-requests-sync звіряє рушій і пише подію в історію.
        (await fx.Sql<string>($"select engine from hradmin.hr_request where id = '{id}'")).ShouldBe("bpms");
        (await Sync(factory)).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<string>($"select engine from hradmin.hr_request where id = '{id}'")).ShouldBe("manual");
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'engine_changed'")).ShouldBe(1);
        var card = await Card(hr, id);
        card["process"]!["engine"]!.GetValue<string>().ShouldBe("manual");
        card["process"]!["engineChanged"]!.GetValue<bool>().ShouldBeFalse();
        card["actions"]!["canDecide"]!.GetValue<bool>().ShouldBeTrue();
        StatusOf(await hr.Read<JsonNode>(await Decide(hr, id, true))).ShouldBe("approved");
        // Повторний перехід на ручне — 409: запуск уже не в starting.
        (await hr.Post($"/api/v1/processes/runs/{runId}/fallback-manual")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Bpms_without_a_client_or_with_the_toggle_off_falls_back_to_manual_approval()
    {
        await using var w = await NewWorld();
        // Клієнта в хості немає: ключ у списку нічого не міняє — погодження ручне.
        var keysOnly = WithBpmsKeys("hr-requests.hr_question");
        (await Sent(ClientOn(keysOnly, w.ManagerUser), "hr_question", QuestionForm(), department: w.Dept.Id))["process"]!["engine"]!.GetValue<string>().ShouldBe("manual");
        // Тогл вимкнено — теж ручне, навіть із заглушкою.
        var toggleOff = WithBpmsStub(toggle: false);
        (await Sent(ClientOn(toggleOff, w.ManagerUser), "hr_question", QuestionForm(), department: w.Dept.Id))["process"]!["engine"]!.GetValue<string>().ShouldBe("manual");
    }

    [Fact]
    public async Task Stub_completion_route_is_absent_without_the_stub_client_even_for_a_real_bpms_run()
    {
        await using var w = await NewWorld();
        // Справжній запуск BPMS (через фабрику із заглушкою), а відповідь — у хості без заглушки.
        var factory = WithBpmsStub();
        var sent = await Sent(ClientOn(factory, w.ManagerUser), "hr_question", QuestionForm(), department: w.Dept.Id);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        sent["process"]!["engine"]!.GetValue<string>().ShouldBe("bpms");

        static List<string> Routes(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> f) =>
            f.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
                .Select(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IEndpointNameMetadata>()?.EndpointName).OfType<string>().ToList();
        Routes(factory).ShouldContain("completeProcessRunStub");
        Routes(fx.Factory).ShouldNotContain("completeProcessRunStub");

        var response = await w.Hr.Post($"/api/v1/processes/runs/{runId}/stub-complete", new { approve = true });
        response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
        // Не відповідь обробника («запуск не знайдено»), а відсутній маршрут: запуск не змінився.
        (await response.Content.ReadAsStringAsync()).ShouldNotContain("run_not_found");
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("running");
    }

    [Fact]
    public async Task Approved_dismissal_creates_one_exit_case_with_source_hradmin_and_repeated_delivery_does_not_duplicate_it()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var sent = await Sent(w.Manager, "dismissal", DismissalForm(14), e.Employment.Id);
        var id = IdOf(sent);
        (await w.Hrbp.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var approved = await w.Hr.Read<JsonNode>(await Decide(w.Hr, id, true, "Погоджено"));
        // Звільнення «виконується» самою справою: запит одразу «виконано», без ручного кроку.
        StatusOf(approved).ShouldBe("done");
        await fx.Drain();

        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}' and source = 'hradmin'")).ShouldBe(1);
        (await fx.Sql<Guid>($"select manager_user_id from onboard.exit_case where request_id = '{id}'")).ShouldBe(w.ManagerUser.Id);
        (await fx.Sql<string>($"select last_day::text from onboard.exit_case where request_id = '{id}'")).ShouldBe(Today().AddDays(14).ToString("yyyy-MM-dd"));
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_task t join onboard.exit_case c on c.id = t.case_id where c.request_id = '{id}'")).ShouldBeGreaterThan(0);

        await Deliver(new HrDismissalApproved(id, e.Employment.Id, w.Dept.Id, Today().AddDays(14), w.ManagerUser.Id));
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}'")).ShouldBe(1);

        // Фронтенд знаходить справу за requestId; HR Admin про Onboarding нічого не знає.
        var cases = await w.Hr.GetJson($"/api/v1/offboarding/cases?requestId={id}");
        cases["items"]!.AsArray().Count.ShouldBe(1);
        cases["items"]![0]!["source"]!.GetValue<string>().ShouldBe("hradmin");
    }

    [Fact]
    public async Task Dismissal_for_an_employee_who_already_has_an_active_exit_case_links_the_request_and_asks_hr_to_check()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var existing = await w.Hr.Post("/api/v1/offboarding/cases", new { employmentId = e.Employment.Id, lastDay = Today().AddDays(20), managerUserId = w.ManagerUser.Id });
        existing.StatusCode.ShouldBe(HttpStatusCode.Created, await existing.Content.ReadAsStringAsync());
        var caseId = (await w.Hr.Read<JsonNode>(existing))["id"]!.GetValue<Guid>();

        var sent = await Sent(w.Manager, "dismissal", DismissalForm(14), e.Employment.Id);
        var id = IdOf(sent);
        (await Decide(w.Hr, id, true)).EnsureSuccessStatusCode();
        await fx.Drain();

        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where employment_id = '{e.Employment.Id}' and status in ('in_progress', 'separated')")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<Guid>($"select linked_request_id from onboard.exit_case where id = '{caseId}'")).ShouldBe(id);
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case_event where case_id = '{caseId}' and kind = 'request_linked'")).ShouldBe(1);
        (await w.Hr.GetJson($"/api/v1/offboarding/cases?requestId={id}"))["items"]!.AsArray().Count.ShouldBe(1);
        var inbox = await w.Hr.GetJson("/api/v1/manager/inbox?limit=200");
        inbox["items"]!.AsArray().First(i => i!["key"]!.GetValue<string>() == $"offboarding.hr-attention:{caseId}")!["title"]!.GetValue<string>()
            .ShouldContain("справа звільнення вже є");
    }

    [Fact]
    public async Task Overdue_event_is_raised_once_and_hrbp_gets_a_copy_only_for_non_restricted_kinds()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var scope = await Sent(w.Manager, "training", TrainingForm(), e.Employment.Id);
        var restricted = await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id);
        var later = DateTimeOffset.UtcNow.AddDays(30);
        (await Daily(later)).ShouldBeGreaterThanOrEqualTo(2);
        (await Daily(later)).ShouldBe(0);
        // Події створено «майбутнім» часом тесту: виводимо їх у чергу зараз.
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending'");
        (await Card(w.Manager, IdOf(scope)))["overdue"]!.GetValue<bool>().ShouldBeFalse();
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{IdOf(scope)}' and kind = 'overdue'")).ShouldBe(1);
        await fx.Drain();
        (await Notices(w.HrbpUser.Id, $"hr-requests.overdue:{IdOf(scope)}")).ShouldBe(1);
        (await Notices(w.HrbpUser.Id, $"hr-requests.overdue:{IdOf(restricted)}")).ShouldBe(0);
        (await Notices(w.HrUser.Id, $"hr-requests.overdue:{IdOf(restricted)}")).ShouldBe(1);
        (await Notices(w.ManagerUser.Id, $"hr-requests.overdue:{IdOf(scope)}")).ShouldBe(0);
    }

    [Fact]
    public async Task Retention_erases_the_content_of_old_closed_requests_and_deletes_old_drafts_with_their_files()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm("Вигадане питання для стирання"), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Питання для стирання" })).EnsureSuccessStatusCode();
        (await Decide(w.Hr, id, true, "Коментар для стирання")).EnsureSuccessStatusCode();
        var withFile = await w.Hr.Read<JsonNode>(await w.Hr.PostUpload($"{Api}/{id}/files", "%PDF-1.4 x"u8.ToArray(), "результат.pdf", "application/pdf"));
        var fileId = withFile["files"]![0]!["fileId"]!.GetValue<Guid>();
        (await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{id}/done", new { note = "Примітка для стирання" })))["status"]!.GetValue<string>().ShouldBe("done");
        await fx.Drain();
        (await Notices(w.ManagerUser.Id, $"hr-requests.done:{id}")).ShouldBe(1);

        var oldDraft = await Create(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        await w.Manager.PostUpload($"{Api}/{IdOf(oldDraft)}/files", "%PDF-1.4 y"u8.ToArray(), "чернетка.pdf", "application/pdf");
        await fx.Exec($"update hradmin.hr_request set updated_at = now() - interval '60 days', created_at = now() - interval '60 days' where id = '{IdOf(oldDraft)}'");

        // Закрито давно: 4 роки тому.
        await fx.Exec($"update hradmin.hr_request set done_at = now() - interval '4 years' where id = '{id}'");
        (await Daily(DateTimeOffset.UtcNow)).ShouldBeGreaterThanOrEqualTo(2);
        await fx.Drain();

        var card = await Card(w.Manager, id);
        card["purged"]!.GetValue<bool>().ShouldBeTrue();
        card["decisionComment"].ShouldBeNull();
        card["doneNote"].ShouldBeNull();
        card["form"]!.AsObject().Count.ShouldBe(0);
        card["comments"]!.AsArray().Count.ShouldBe(0);
        card["files"]!.AsArray().Count.ShouldBe(0);
        StatusOf(card).ShouldBe("done");
        (await fx.Sql<string>($"select payload from hradmin.hr_request where id = '{id}'")).ShouldBe("");
        (await fx.Sql<string>($"select decision_comment from proc.process_run where id = '{runId}'")).ShouldBeNullOrEmpty();
        (await fx.Sql<int>($"select count(*)::int from files.file where id = '{fileId}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from notify.inbox_item where dedupe_key like 'hr-requests.%{id}%'")).ShouldBe(0);
        (await w.Manager.Get($"{Api}/{IdOf(oldDraft)}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await w.Manager.Post($"{Api}/{id}/copy")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Daily(DateTimeOffset.UtcNow)).ShouldBe(0);
    }
}
