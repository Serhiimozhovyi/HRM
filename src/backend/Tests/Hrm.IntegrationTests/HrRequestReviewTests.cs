using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Запити керівника до HR, виправлення після рев'ю (TDD, «Зміни після рев'ю»): суб'єкт не бачить запиту про себе ні у вхідних, ні в
/// повідомленнях; звільнення при вимкненому процесі звільнення; гонка скасування й запуску; нерозподілені запити; журнал доступу на діях;
/// відповідь ініціатора; звірка виконавця; файли «Виконано»; повтор скасування в BPMS і ретенція запусків. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrRequestReviewTests(HrmFixture fixture) : HrRequestHarness(fixture)
{
    private async Task<int> NoticesLike(Guid userId, string prefix) =>
        await fx.Sql<int>($"select count(*)::int from notify.inbox_item where user_id = '{userId}' and dedupe_key like '{prefix}%'");

    /// <summary>Користувач-суб'єкт: обліковий запис прив'язано до особи до першого запиту (кеш користувача тримає employee_id).</summary>
    private async Task<(TestUser User, ApiClient Client)> SubjectAccount(string role, World w, Employee e)
    {
        var user = await fx.CreateUser(role, ScopeKind.Subtree, w.Dept.Id);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    [Fact]
    public async Task Subject_of_a_request_about_them_gets_no_inbox_item_notification_or_access_even_with_deciding_rights()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        // Суб'єкт — кадровик області (decide-pay і handle): без виключення бачив би крок погодження й отримував би листи HR.
        var (subjectUser, subject) = await SubjectAccount("hr_admin", w, e);
        var sent = await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        (await fx.Sql<Guid>($"select subject_user_id from hradmin.hr_request where id = '{id}'")).ShouldBe(subjectUser.Id);
        (await fx.Sql<string>($"select excluded_user_ids::text from proc.process_run where id = '{runId}'")).ShouldContain(subjectUser.Id.ToString());
        await fx.Drain();

        (await InboxKeys(w.Hr)).ShouldContain($"processes.approval:{runId}");
        (await InboxKeys(subject)).ShouldNotContain($"processes.approval:{runId}");
        (await Notices(w.HrUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(1);
        (await Notices(subjectUser.Id, $"hr-requests.submitted:{id}")).ShouldBe(0);
        (await subject.Get($"{Api}/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await subject.Post($"{Api}/{id}/claim")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Decide(subject, id, true)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // Питання HR і відповідь ініціатора: відповідь іде кадровикам області, але не суб'єкту.
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Вигадане уточнення" })).EnsureSuccessStatusCode();
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "answer", body = "Вигадана відповідь" })).EnsureSuccessStatusCode();
        (await Decide(w.Hr, id, true)).EnsureSuccessStatusCode();
        await fx.Drain();
        (await NoticesLike(w.HrUser.Id, $"hr-requests.answer:{id}")).ShouldBe(1);
        (await NoticesLike(subjectUser.Id, $"hr-requests.answer:{id}")).ShouldBe(0);
        (await Notices(w.HrUser.Id, $"hr-requests.to-fulfil:{id}")).ShouldBe(1);
        (await Notices(subjectUser.Id, $"hr-requests.to-fulfil:{id}")).ShouldBe(0);
        (await InboxKeys(subject)).ShouldNotContain($"hr-requests.fulfil:{id}");

        // Вид «scope» (навчання): суб'єкт — HRBP області (decide-development і копія прострочень HRBP).
        var e2 = await NewEmployee(w);
        var (hrbpSubjectUser, hrbpSubject) = await SubjectAccount("hrbp", w, e2);
        var training = await Sent(w.Manager, "training", TrainingForm(), e2.Employment.Id);
        var trainingId = IdOf(training);
        var trainingRun = training["process"]!["runId"]!.GetValue<Guid>();
        await fx.Drain();
        (await InboxKeys(w.Hrbp)).ShouldContain($"processes.approval:{trainingRun}");
        (await InboxKeys(hrbpSubject)).ShouldNotContain($"processes.approval:{trainingRun}");
        (await Notices(w.HrbpUser.Id, $"hr-requests.submitted:{trainingId}")).ShouldBe(1);
        (await Notices(hrbpSubjectUser.Id, $"hr-requests.submitted:{trainingId}")).ShouldBe(0);

        // Прострочення: виконавцям і копія HRBP — без суб'єктів.
        (await Daily(DateTimeOffset.UtcNow.AddDays(30))).ShouldBeGreaterThanOrEqualTo(2);
        await DrainNow();
        (await Notices(w.HrUser.Id, $"hr-requests.overdue:{id}")).ShouldBe(1);
        (await Notices(subjectUser.Id, $"hr-requests.overdue:{id}")).ShouldBe(0);
        (await Notices(w.HrbpUser.Id, $"hr-requests.overdue:{trainingId}")).ShouldBe(1);
        (await Notices(hrbpSubjectUser.Id, $"hr-requests.overdue:{trainingId}")).ShouldBe(0);
    }

    [Fact]
    public async Task Dismissal_is_not_approved_while_offboarding_is_off_and_a_handover_lost_meanwhile_is_resent_by_sync()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var sent = await Sent(w.Manager, "dismissal", DismissalForm(14), e.Employment.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();

        await WithToggleOff("offboarding", async () =>
        {
            var blocked = await Decide(w.Hr, id, true);
            blocked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await blocked.Code()).ShouldBe("offboarding_unavailable");
            (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("running");
            // Результат, що прийшов подією (BPMS чи довершення), теж не робить запит «передано».
            await Deliver(new ProcessCompleted(runId, "HrAdmin", "hr-requests.dismissal", id, "approved", w.HrUser.Id, DateTimeOffset.UtcNow));
            StatusOf(await Card(w.Manager, id)).ShouldBe("in_approval");
        });

        StatusOf(await w.Hr.Read<JsonNode>(await Decide(w.Hr, id, true))).ShouldBe("done");
        var delivered = $"select status from platform.outbox_message where type = 'hr-requests.dismissal-approved' and payload::text like '%{id}%'";

        // Процес звільнення вимкнули між погодженням і доставкою: обробник нічого не пише й не кидає (жодного dead-letter).
        await WithToggleOff("offboarding", async () =>
        {
            await fx.Drain();
            (await fx.Sql<string>(delivered)).ShouldBe("processed");
            (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}'")).ShouldBe(0);
            // Поки процес вимкнено, sync чекає.
            await Sync(AtTime(DateTimeOffset.UtcNow.AddHours(1)));
            (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handover_retry'")).ShouldBe(0);
        });

        // Тогли повернули: sync надсилає подію знову, Onboarding створює справу, наступний прохід позначає передачу.
        (await Sync(AtTime(DateTimeOffset.UtcNow.AddHours(1)))).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handover_retry'")).ShouldBe(1);
        await DrainNow();
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}' and source = 'hradmin'")).ShouldBe(1);
        await Sync();
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handed_over'")).ShouldBe(1);
        await Sync(AtTime(DateTimeOffset.UtcNow.AddHours(3)));
        (await fx.Sql<int>($"select count(*)::int from hradmin.hr_request_event where request_id = '{id}' and kind = 'handover_retry'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int from onboard.exit_case where request_id = '{id}'")).ShouldBe(1);
    }

    /// <summary>Порт процесу з гачком після справжнього Start (імітація паралельної дії між двома збереженнями).</summary>
    private sealed class HookedEngine(IProcessEngine inner, Func<ProcessStart, Task> afterStart) : IProcessEngine
    {
        public async Task<ProcessStarted> Start(ProcessStart start, CancellationToken ct = default)
        {
            var started = await inner.Start(start, ct);
            await afterStart(start);
            return started;
        }

        public Task Cancel(Guid runId, CancellationToken ct = default) => inner.Cancel(runId, ct);
        public Task<IReadOnlyList<ProcessRunInfo>> Get(IReadOnlyCollection<Guid> runIds, CancellationToken ct = default) => inner.Get(runIds, ct);
        public Task Purge(Guid runId, CancellationToken ct = default) => inner.Purge(runId, ct);
        public Task<IReadOnlyList<ProcessRunInfo>> FindByCorrelation(string sourceModule, IReadOnlyCollection<Guid> correlationIds, CancellationToken ct = default) =>
            inner.FindByCorrelation(sourceModule, correlationIds, ct);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithAfterStart(Func<ProcessStart, Task> hook) =>
        With(services => Decorate<IProcessEngine>(services, (_, inner) => new HookedEngine(inner, hook)));

    [Fact]
    public async Task Cancel_racing_with_start_leaves_no_open_run_and_submit_answers_with_the_cancelled_card()
    {
        await using var w = await NewWorld();
        // Ініціатор скасовує саме тоді, коли запуск уже створено, а HR Admin ще не записав його (конфлікт xmin при другому збереженні).
        var raced = WithAfterStart(start => fx.Exec(
            $"update hradmin.hr_request set status = 'cancelled', cancelled_at = now(), cancelled_by = initiator_user_id where id = '{start.CorrelationId}'"));
        var manager = ClientOn(raced, w.ManagerUser);
        var id = IdOf(await Create(manager, "hr_question", QuestionForm(), department: w.Dept.Id));
        var response = await manager.Post($"{Api}/{id}/submit");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        StatusOf(await manager.Read<JsonNode>(response)).ShouldBe("cancelled");
        var runId = await fx.Sql<Guid>($"select id from proc.process_run where correlation_id = '{id}'");
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("cancelled");
        (await fx.Sql<Guid>($"select process_run_id from hradmin.hr_request where id = '{id}'")).ShouldBe(runId);
        (await InboxKeys(w.Hr)).ShouldNotContain($"processes.approval:{runId}");

        // Збій одразу після Start (процес упав до прив'язки), потім скасування: запуск без власника знаходить sync за кореляцією.
        var crashed = WithAfterStart(_ => throw new InvalidOperationException("Вигаданий збій після запуску"));
        var manager2 = ClientOn(crashed, w.ManagerUser);
        var id2 = IdOf(await Create(manager2, "hr_question", QuestionForm(), department: w.Dept.Id));
        StatusOf(await Submit(manager2, id2)).ShouldBe("submitted");
        var orphan = await fx.Sql<Guid>($"select id from proc.process_run where correlation_id = '{id2}'");
        (await w.Manager.Post($"{Api}/{id2}/cancel", new { })).EnsureSuccessStatusCode();
        (await InboxKeys(w.Hr)).ShouldContain($"processes.approval:{orphan}");
        (await Sync()).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<string>($"select status from proc.process_run where id = '{orphan}'")).ShouldBe("cancelled");
        (await fx.Sql<Guid>($"select process_run_id from hradmin.hr_request where id = '{id2}'")).ShouldBe(orphan);
        (await InboxKeys(w.Hr)).ShouldNotContain($"processes.approval:{orphan}");
        StatusOf(await Card(w.Manager, id2)).ShouldBe("cancelled");
    }

    /// <summary>Довідник Access, що бачить лише користувачів цього тесту (у спільній БД є десятки кадровиків з областю «все»).</summary>
    private sealed class OnlyUsers(IAccessDirectory inner, IReadOnlySet<Guid> allowed) : IAccessDirectory
    {
        public async Task<IReadOnlyList<UserRef>> FindUsersByRole(string roleCode, Guid departmentId, CancellationToken ct = default) =>
            (await inner.FindUsersByRole(roleCode, departmentId, ct)).Where(u => allowed.Contains(u.UserId)).ToList();

        public async Task<IReadOnlyList<UserRef>> FindUsersByPermission(string permission, Guid departmentId, CancellationToken ct = default) =>
            (await inner.FindUsersByPermission(permission, departmentId, ct)).Where(u => allowed.Contains(u.UserId)).ToList();

        public async Task<IReadOnlyList<UserRef>> FindUsersByPermissionInAllScope(string permission, CancellationToken ct = default) =>
            (await inner.FindUsersByPermissionInAllScope(permission, ct)).Where(u => allowed.Contains(u.UserId)).ToList();

        public Task<IReadOnlyList<UserRef>> GetUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) => inner.GetUsers(userIds, ct);
        public Task<IReadOnlyList<UserRef>> GetActiveUsers(IReadOnlyCollection<Guid> userIds, CancellationToken ct = default) => inner.GetActiveUsers(userIds, ct);
        public Task<IReadOnlyList<UserRef>> SearchUsers(string query, int take, CancellationToken ct = default) => inner.SearchUsers(query, take, ct);
        public Task<DateTimeOffset?> GetCreatedAt(Guid userId, CancellationToken ct = default) => inner.GetCreatedAt(userId, ct);
        public Task<Guid?> FindUserByEmployee(Guid employeeId, CancellationToken ct = default) => inner.FindUserByEmployee(employeeId, ct);
    }

    [Fact]
    public async Task Unrouted_requests_go_to_handlers_with_enterprise_scope_and_initiator_or_subject_are_not_counted_as_deciders()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        // Єдиний кадровик області (w.Hr) — суб'єкт запиту: вирішувати він не може, тож запит нікому погодити.
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{w.HrUser.Id}'");
        // Роль лише з «виконувати» (без рішення) в області «підприємство»: бачить нерозподілені запити своїх підрозділів.
        await fx.Exec("""
            insert into access.role (id, code, name, is_system, created_at) values (md5('access.role:test_hr_handle')::uuid, 'test_hr_handle', 'Тест: виконавець запитів', false, now()) on conflict (code) do nothing;
            insert into access.role_permission (role_id, permission_code) values (md5('access.role:test_hr_handle')::uuid, 'hradmin.request.handle') on conflict do nothing;
            insert into access.role_permission (role_id, permission_code) values (md5('access.role:test_hr_handle')::uuid, 'hradmin.request.read') on conflict do nothing;
            """);
        var viewerUser = await fx.CreateUser("test_hr_handle", ScopeKind.Enterprise, w.Dept.Id);
        var foreignViewerUser = await fx.CreateUser("test_hr_handle", ScopeKind.Subtree, w.Other.Id);
        var allowed = new HashSet<Guid> { w.ManagerUser.Id, w.Manager2User.Id, w.HrUser.Id, w.HrbpUser.Id, viewerUser.Id, foreignViewerUser.Id };
        var isolated = With(services => Decorate<IAccessDirectory>(services, (_, inner) => new OnlyUsers(inner, allowed)));
        var viewer = ClientOn(isolated, viewerUser);

        var aboutHr = IdOf(await Sent(w.Manager, "hr_question", QuestionForm(), e.Employment.Id));
        var plain = IdOf(await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id));

        var keys = await InboxKeys(viewer);
        keys.ShouldContain($"hr-requests.unrouted:{aboutHr}");
        // Звичайний запит може вирішити кадровик області: не «нерозподілений».
        keys.ShouldNotContain($"hr-requests.unrouted:{plain}");
        (await InboxKeys(ClientOn(isolated, foreignViewerUser))).ShouldNotContain($"hr-requests.unrouted:{aboutHr}");
        (await InboxKeys(ClientOn(isolated, w.HrUser))).ShouldNotContain($"hr-requests.unrouted:{aboutHr}");
    }

    [Fact]
    public async Task Every_card_of_a_restricted_request_returned_to_a_non_initiator_is_logged()
    {
        await using var w = await NewWorld();
        var e = await NewEmployee(w);
        var id = IdOf(await Sent(w.Manager, "salary_change", SalaryForm(), e.Employment.Id));
        var logged = $"select count(*)::int from audit.access_log where entity_type = 'hr_request' and entity_id = '{id}' and action = 'view' and details is distinct from 'salary'";
        var before = await fx.Sql<int>(logged);

        (await w.Hr.Post($"{Api}/{id}/claim")).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 1);
        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Вигадане питання" })).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 2);
        // Відповіді ініціатору не журналюються.
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "answer", body = "Вигадана відповідь" })).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 2);
        (await Decide(w.Hr, id, true)).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 3);
        (await w.Hr.PostUpload($"{Api}/{id}/files", "%PDF-1.4 наказ"u8.ToArray(), "наказ.pdf", "application/pdf")).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 4);
        (await w.Hr.Post($"{Api}/{id}/done", new { note = "Вигадана примітка" })).EnsureSuccessStatusCode();
        (await fx.Sql<int>(logged)).ShouldBe(before + 5);
    }

    [Fact]
    public async Task Initiator_answers_only_when_hr_asked()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        sent["actions"]!["canComment"]!.GetValue<bool>().ShouldBeFalse();
        var early = await w.Manager.Post($"{Api}/{id}/comments", new { kind = "answer", body = "Відповідь без питання" });
        early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await early.Code()).ShouldBe("not_awaiting_answer");

        (await w.Hr.Post($"{Api}/{id}/comments", new { kind = "question", body = "Вигадане питання" })).EnsureSuccessStatusCode();
        (await Card(w.Manager, id))["actions"]!["canComment"]!.GetValue<bool>().ShouldBeTrue();
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "answer", body = "Вигадана відповідь" })).EnsureSuccessStatusCode();
        // Друга відповідь без нового питання — ні.
        (await w.Manager.Post($"{Api}/{id}/comments", new { kind = "answer", body = "Ще одна" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Card(w.Manager, id))["actions"]!["canComment"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Claim_saved_only_in_processes_is_reconciled_by_sync()
    {
        await using var w = await NewWorld();
        var sent = await Sent(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();
        // Processes зберіг «взяти», а збереження HR Admin упало (конфлікт): виконавця в запиті немає.
        await fx.Exec($"update proc.process_run set assignee_user_id = '{w.HrUser.Id}', claimed_at = now() where id = '{runId}'");
        (await fx.Sql<Guid?>($"select handler_user_id from hradmin.hr_request where id = '{id}'")).ShouldBeNull();
        (await Sync()).ShouldBeGreaterThanOrEqualTo(1);
        (await fx.Sql<Guid>($"select handler_user_id from hradmin.hr_request where id = '{id}'")).ShouldBe(w.HrUser.Id);
        (await Card(w.Manager, id))["handlerUserId"]!.GetValue<Guid>().ShouldBe(w.HrUser.Id);
        (await Sync()).ShouldBe(0);
    }

    [Fact]
    public async Task Files_named_in_done_become_fulfilment_files()
    {
        await using var w = await NewWorld();
        var draft = await Create(w.Manager, "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(draft);
        var withFile = await w.Manager.Read<JsonNode>(await w.Manager.PostUpload($"{Api}/{id}/files", "%PDF-1.4 заява"u8.ToArray(), "заява.pdf", "application/pdf"));
        var fileId = withFile["files"]![0]!["fileId"]!.GetValue<Guid>();
        await Submit(w.Manager, id);
        (await Decide(w.Hr, id, true)).EnsureSuccessStatusCode();
        var done = await w.Hr.Read<JsonNode>(await w.Hr.Post($"{Api}/{id}/done", new { note = "Виконано", fileIds = new[] { fileId } }));
        StatusOf(done).ShouldBe("done");
        done["files"]!.AsArray().Single(f => f!["fileId"]!.GetValue<Guid>() == fileId)!["kind"]!.GetValue<string>().ShouldBe("fulfilment");
        // Чужий файл — 422, запит не змінюється.
        var other = IdOf(await Approved(w, "hr_question", QuestionForm(), null, w.Manager, w.Hr));
        var foreign = await w.Hr.Post($"{Api}/{other}/done", new { fileIds = new[] { fileId } });
        foreign.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        StatusOf(await Card(w.Hr, other)).ShouldBe("approved");
    }

    [Fact]
    public async Task Bpms_cancel_failures_are_retried_with_backoff_beyond_two_days_with_attention_and_closed_runs_expire()
    {
        await using var w = await NewWorld();
        var factory = WithBpmsStub();
        var sent = await Sent(ClientOn(factory, w.ManagerUser), "hr_question", QuestionForm(), department: w.Dept.Id);
        var id = IdOf(sent);
        var runId = sent["process"]!["runId"]!.GetValue<Guid>();

        // BPMS не приймає скасування: запит скасовано, запуск чекає повтору (без помилки для користувача).
        var failing = WithBpmsStub(failures: "cancel");
        (await ClientOn(failing, w.ManagerUser).Post($"{Api}/{id}/cancel", new { })).EnsureSuccessStatusCode();
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("running");
        (await fx.Sql<int>($"select count(*)::int from proc.process_run where id = '{runId}' and cancel_requested_at is not null and attempts = 1")).ShouldBe(1);

        // Через 3 дні й далі (колишня межа — 2 дні) повтори тривають з паузою; після N спроб — увага адміністратора.
        var start = DateTimeOffset.UtcNow.AddDays(3);
        for (var i = 1; i <= 5; i++) await ProcessSync(WithBpmsStub(failures: "cancel", at: start.AddHours(2 * i)));
        (await fx.Sql<int>($"select attempts from proc.process_run where id = '{runId}'")).ShouldBeGreaterThanOrEqualTo(5);
        var attention = (await ClientOn(factory, w.HrUser).GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray()
            .FirstOrDefault(i => i!["key"]!.GetValue<string>() == $"processes.attention:{runId}");
        attention.ShouldNotBeNull();
        attention!["title"]!.GetValue<string>().ShouldBe("BPMS не прийняв скасування");
        (await Sync(AtTime(start.AddDays(1)))).ShouldBeGreaterThanOrEqualTo(0);

        // BPMS знову доступний: наступний повтор закриває запуск.
        await ProcessSync(WithBpmsStub(at: start.AddDays(2)));
        (await fx.Sql<string>($"select status from proc.process_run where id = '{runId}'")).ShouldBe("cancelled");
        (await InboxKeys(ClientOn(factory, w.HrUser))).ShouldNotContain($"processes.attention:{runId}");

        // Ретенція Processes: закритий запуск будь-якого власника видаляється разом з історією; картка запиту працює без нього.
        await fx.Exec($"update proc.process_run set completed_at = now() - interval '4 years' where id = '{runId}'");
        await ProcessSync();
        (await fx.Sql<int>($"select count(*)::int from proc.process_run where id = '{runId}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int from proc.run_event where run_id = '{runId}'")).ShouldBe(0);
        StatusOf(await Card(w.Manager, id)).ShouldBe("cancelled");
    }
}
