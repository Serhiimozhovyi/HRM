using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// «Нагадати виконавцям» (<c>POST /offboarding/cases/{id}/remind</c>): область (чужа справа — 404), ліміт частоти, виключення працівника
/// з адресатів чужих пунктів, зміст повідомлень без чутливих даних, історія справи й ідемпотентність. Усі дані вигадані.
/// </summary>
public partial class OnboardingTests
{
    private const string SecretReason = "Секретна причина вигадана";
    private const string SecretRehire = "Секретний коментар рекомендації";

    private static async Task<HttpResponseMessage> Remind(ApiClient client, Guid id, object? body = null, string? key = null)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ExitApi}/cases/{id}/remind") { Content = JsonContent.Create(body ?? new { }, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private async Task DrainOutbox()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending'");
        await fx.Drain();
    }

    private Task<int> Reminded(Guid caseId, Guid userId) =>
        Count($"notify.inbox_item where user_id = '{userId}' and dedupe_key like 'offboarding.assignees-reminded:{caseId}:%'");

    private Task<string?> ReminderText(Guid caseId, Guid userId) =>
        fx.Sql<string?>($"select string_agg(title || ' | ' || body, ' ## ') as \"Value\" from notify.inbox_item where user_id = '{userId}' and dedupe_key like 'offboarding.assignees-reminded:{caseId}:%'");

    private Task<string?> MailText(Guid caseId, Guid userId) =>
        fx.Sql<string?>($"select string_agg(subject || ' | ' || body, ' ## ') as \"Value\" from notify.email_outbox where user_id = '{userId}' and dedupe_key like 'offboarding.assignees-reminded:{caseId}:%'");

    private Task<string?> ReminderLink(Guid caseId, Guid userId) =>
        fx.Sql<string?>($"select min(link) as \"Value\" from notify.inbox_item where user_id = '{userId}' and dedupe_key like 'offboarding.assignees-reminded:{caseId}:%'");

    private Task<int> HistoryReminders(Guid caseId) => Count($"onboard.exit_case_event where case_id = '{caseId}' and kind = 'assignees_reminded'");

    private async Task<bool> NeverReminded(Guid caseId) =>
        await fx.Sql<bool>($"select last_reminded_at is null as \"Value\" from onboard.exit_case where id = '{caseId}'");

    private static JsonNode Group(JsonNode result, string kind, string? role = null) =>
        result["assignees"]!.AsArray().Single(a => a!["kind"]!.GetValue<string>() == kind && (role is null || a["role"]?.GetValue<string>() == role))!;

    [Fact]
    public async Task Remind_sends_each_assignee_one_message_with_their_open_tasks_excludes_the_leaver_from_foreign_tasks_and_keeps_secrets_out()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 10))["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        // Працівник сам має роль ІТ у підрозділі, але пункти ІТ — не його.
        await fx.Grant(l.User, "it_admin", ScopeKind.Subtree, w.Dept.Id);
        (await w.Hr.Put($"{ExitApi}/cases/{id}/reason", new { category = "voluntary", code = "pay", comment = SecretReason })).EnsureSuccessStatusCode();
        (await w.Manager.Post($"{ExitApi}/cases/{id}/manager-confirm", new { rehire = "no", comment = SecretRehire })).EnsureSuccessStatusCode();
        await DrainOutbox();
        var card = await ExitCard(w.Hr, id);
        var tasks = card["tasks"]!.AsArray();

        var response = await Remind(w.Hr, id);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await w.Hr.Read<JsonNode>(response);
        (result["tasksReminded"]!.GetValue<int>() + result["skippedNoRecipient"]!.GetValue<int>() + result["skippedNotOpen"]!.GetValue<int>()).ShouldBe(tasks.Count);
        result["tasksReminded"]!.GetValue<int>().ShouldBeGreaterThan(0);
        // ІТ: лише ті, хто не звільняється (w.It і it); працівник у кількості адресатів не враховується.
        Group(result, "role", "it_admin")["recipients"]!.GetValue<int>().ShouldBe(2);
        Group(result, "role", "it_admin")["tasks"]!.GetValue<int>().ShouldBe(tasks.Count(t => t!["assigneeRole"]?.GetValue<string>() == "it_admin"));
        Group(result, "manager")["userId"]!.GetValue<Guid>().ShouldBe(w.ManagerUser.Id);
        Group(result, "leaver")["userId"]!.GetValue<Guid>().ShouldBe(l.User.Id);
        result["nextAllowedAt"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThan(result["sentAt"]!.GetValue<DateTimeOffset>().AddHours(3));

        await DrainOutbox();
        (await Reminded(id, it.Id)).ShouldBe(1);
        (await Reminded(id, w.ManagerUser.Id)).ShouldBe(1);
        (await Reminded(id, l.User.Id)).ShouldBe(1);
        // Працівник отримує лише власний пункт, а не пункти ІТ, до ролі яких він належить.
        var leaverText = (await ReminderText(id, l.User.Id))!;
        leaverText.ShouldContain(tasks.First(t => t!["assigneeKind"]!.GetValue<string>() == "leaver" && t["status"]!.GetValue<string>() == "open")!["title"]!.GetValue<string>());
        var itTitles = tasks.Where(t => t!["assigneeRole"]?.GetValue<string>() == "it_admin" && t["status"]!.GetValue<string>() == "open")
            .Select(t => t!["title"]!.GetValue<string>()).ToList();
        itTitles.ShouldNotBeEmpty();
        foreach (var title in itTitles)
        {
            leaverText.ShouldNotContain(title);
            (await ReminderText(id, it.Id))!.ShouldContain(title);
        }
        (await ReminderText(id, it.Id))!.ShouldContain("Звільненко");

        // Жодних причин і рекомендацій у застосунку й у листах; у листа є підпис «сформовано автоматично».
        var everything = await fx.Sql<string?>(
            $"select string_agg(title || ' ' || body, ' ## ') as \"Value\" from notify.inbox_item where dedupe_key like 'offboarding.assignees-reminded:{id}:%'");
        var mail = await fx.Sql<string?>(
            $"select string_agg(subject || ' ' || body, ' ## ') as \"Value\" from notify.email_outbox where dedupe_key like 'offboarding.assignees-reminded:{id}:%'");
        mail.ShouldNotBeNull();
        foreach (var text in new[] { everything!, mail })
        {
            text.ShouldNotContain(SecretReason);
            text.ShouldNotContain(SecretRehire);
            // Код категорії й причини не з'являється як окреме слово (а не підрядок кириличного тексту).
            Regex.IsMatch(text, @"\b(voluntary|involuntary|pay|rehire)\b", RegexOptions.IgnoreCase).ShouldBeFalse(text);
        }
        // Шаблони беруть лише дозволені поля моделі: жодного поля причини, коментаря чи рекомендації.
        var templates = await fx.Sql<string>(
            "select string_agg(subject || ' ' || body, ' ') as \"Value\" from notify.template where code = 'offboarding.assignees-reminded'");
        var keys = Regex.Matches(templates, @"\{\{\s*([A-Za-z_][A-Za-z0-9_.]*)").Select(m => m.Groups[1].Value).Distinct().Order().ToList();
        keys.ShouldBe(["count", "department", "last_day", "leaver_name", "link", "position", "tasks"]);
        mail.ShouldContain("сформовано автоматично");
        (await Count($"notify.email_outbox where user_id = '{l.User.Id}' and dedupe_key like 'offboarding.assignees-reminded:{id}:%'")).ShouldBe(1);

        // Історія справи: одна подія лише з id й кількостями.
        (await HistoryReminders(id)).ShouldBe(1);
        var data = await fx.Sql<string>($"select data::text as \"Value\" from onboard.exit_case_event where case_id = '{id}' and kind = 'assignees_reminded'");
        data.ShouldNotContain(SecretReason);
        data.ShouldNotContain(itTitles[0]);
        (await w.Hr.GetJson($"{ExitApi}/cases/{id}/history")).AsArray().ShouldContain(h => h!["kind"]!.GetValue<string>() == "assignees_reminded");
        (await NeverReminded(id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Remind_with_task_ids_touches_only_those_tasks_and_counts_the_closed_ones_as_skipped()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var card = await CreateExit(w, l, 10);
        var id = card["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var access = ExitTaskOf(card, "access_revoke")["id"]!.GetValue<Guid>();
        var doneTask = ExitTaskOf(card, "hr_document")["id"]!.GetValue<Guid>();
        await fx.Exec($"update onboard.exit_task set status = 'done' where id = '{doneTask}'");
        await DrainOutbox();

        var response = await Remind(w.Hr, id, new { taskIds = new[] { access, doneTask } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await w.Hr.Read<JsonNode>(response);
        result["tasksReminded"]!.GetValue<int>().ShouldBe(1);
        result["skippedNotOpen"]!.GetValue<int>().ShouldBe(1);
        result["assignees"]!.AsArray().ShouldHaveSingleItem()!["role"]!.GetValue<string>().ShouldBe("it_admin");
        await DrainOutbox();
        (await Reminded(id, it.Id)).ShouldBe(1);
        (await Reminded(id, w.ManagerUser.Id)).ShouldBe(0);
        (await Reminded(id, l.User.Id)).ShouldBe(0);
        (await ReminderText(id, it.Id))!.ShouldNotContain("Видати копію наказу");
    }

    [Fact]
    public async Task Remind_validates_task_ids_and_open_work_before_it_touches_anything()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();
        var other = await CreateExit(w, await NewExitLeaver(w), 10);

        var unknown = await Remind(w.Hr, id, new { taskIds = new[] { Guid.NewGuid() } });
        unknown.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await unknown.Code()).ShouldBe("remind_task_unknown");
        // Пункт чужої справи не відрізняється від неіснуючого.
        var foreignTask = ExitTaskOf(other, "access_revoke")["id"]!.GetValue<Guid>();
        var foreign = await Remind(w.Hr, id, new { taskIds = new[] { foreignTask } });
        foreign.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await foreign.Code()).ShouldBe("remind_task_unknown");
        var tooMany = await Remind(w.Hr, id, new { taskIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() });
        tooMany.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooMany.Code()).ShouldBe("validation");
        JsonNode.Parse(await tooMany.Content.ReadAsStringAsync())!["errors"]!["TaskIds"]![0]!.GetValue<string>().ShouldContain("Не більше 100");
        var empty = await Remind(w.Hr, id, new { taskIds = new[] { Guid.Empty } });
        empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await empty.Code()).ShouldBe("validation");

        // Усі пункти закрито: нічого надсилати, а ліміт не витрачається.
        await fx.Exec($"update onboard.exit_task set status = 'done' where case_id = '{id}'");
        var nothing = await Remind(w.Hr, id);
        nothing.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await nothing.Code()).ShouldBe("remind_nothing_to_send");
        (await NeverReminded(id)).ShouldBeTrue();
        (await HistoryReminders(id)).ShouldBe(0);
        await DrainOutbox();
        (await Count($"notify.inbox_item where dedupe_key like 'offboarding.assignees-reminded:{id}:%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Remind_needs_the_manage_permission_in_the_department_and_a_foreign_case_looks_missing()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 10))["id"]!.GetValue<Guid>();

        (await Remind(w.ForeignHr, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Remind(w.Hr, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Без дозволу offboarding.case.manage: керівник справи, HRBP, ІТ і сам працівник.
        (await Remind(w.Manager, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Remind(w.Hrbp, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Remind(w.It, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Remind(l.Client, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        // Працівник, що звільняється, не може нагадувати навіть за власною справою, маючи роль кадровика.
        await fx.Grant(l.User, "hr_admin", ScopeKind.Subtree, w.Dept.Id);
        (await Remind(l.Client, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await NeverReminded(id)).ShouldBeTrue();
        (await HistoryReminders(id)).ShouldBe(0);
    }

    [Fact]
    public async Task Remind_is_rate_limited_per_case_with_retry_after_and_the_window_comes_from_settings()
    {
        await using var w = await NewExitWorld();
        var id = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var cooldownWas = await fx.Sql<string>("select value as \"Value\" from settings.setting where key = 'offboarding.remind-cooldown-hours'");
        try
        {
            (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.OK);

            var again = await Remind(w.Hr, id);
            again.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            (await again.Code()).ShouldBe("remind_rate_limited");
            var retry = int.Parse(again.Headers.GetValues("Retry-After").Single());
            retry.ShouldBeInRange(4 * 3600 - 120, 4 * 3600);
            JsonNode.Parse(await again.Content.ReadAsStringAsync())!["nextAllowedAt"].ShouldNotBeNull();
            // Лімит на справу, а не на кадровика: інший кадровик підрозділу теж отримує 429, а друга справа — вільна.
            var hr2 = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id));
            (await Remind(hr2, id)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            var secondCase = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
            (await Remind(w.Hr, secondCase)).StatusCode.ShouldBe(HttpStatusCode.OK);

            await DrainOutbox();
            (await Reminded(id, it.Id)).ShouldBe(1);
            (await HistoryReminders(id)).ShouldBe(1);

            // Минуло 5 годин: можна знову.
            await fx.Exec($"update onboard.exit_case set last_reminded_at = now() - interval '5 hours' where id = '{id}'");
            (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
            await DrainOutbox();
            (await Reminded(id, it.Id)).ShouldBe(2);

            // Вікно береться з Settings: 1 година.
            await fx.Exec("update settings.setting set value = '1' where key = 'offboarding.remind-cooldown-hours'");
            await fx.Exec($"update onboard.exit_case set last_reminded_at = now() - interval '30 minutes' where id = '{id}'");
            var soon = await Remind(w.Hr, id);
            soon.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            int.Parse(soon.Headers.GetValues("Retry-After").Single()).ShouldBeInRange(1, 1800);
            await fx.Exec($"update onboard.exit_case set last_reminded_at = now() - interval '90 minutes' where id = '{id}'");
            (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.OK);

            // Значення в БД поза межами 1–72 (правка в обхід API) приводиться до меж: 500 → 72 год, 0 → 1 год.
            await fx.Exec("update settings.setting set value = '500' where key = 'offboarding.remind-cooldown-hours'");
            await fx.Exec($"update onboard.exit_case set last_reminded_at = now() - interval '10 hours' where id = '{id}'");
            var capped = await Remind(w.Hr, id);
            capped.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
            int.Parse(capped.Headers.GetValues("Retry-After").Single()).ShouldBeInRange(61 * 3600, 62 * 3600);
            await fx.Exec("update settings.setting set value = '0' where key = 'offboarding.remind-cooldown-hours'");
            await fx.Exec($"update onboard.exit_case set last_reminded_at = now() - interval '90 minutes' where id = '{id}'");
            var floored = await Remind(w.Hr, id);
            floored.StatusCode.ShouldBe(HttpStatusCode.OK);
            var window = (await w.Hr.Read<JsonNode>(floored));
            (window["nextAllowedAt"]!.GetValue<DateTimeOffset>() - window["sentAt"]!.GetValue<DateTimeOffset>()).ShouldBe(TimeSpan.FromHours(1));
        }
        finally { await fx.Exec($"update settings.setting set value = '{cooldownWas}' where key = 'offboarding.remind-cooldown-hours'"); }
    }

    [Fact]
    public async Task Remind_with_an_idempotency_key_replays_the_answer_without_a_second_send()
    {
        await using var w = await NewExitWorld();
        var id = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var key = $"r{Guid.NewGuid():N}";

        var first = await Remind(w.Hr, id, null, key);
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        var second = await Remind(w.Hr, id, null, key);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());

        await DrainOutbox();
        (await Reminded(id, it.Id)).ShouldBe(1);
        (await HistoryReminders(id)).ShouldBe(1);
        // Той самий ключ з іншим тілом — інший запит.
        (await Remind(w.Hr, id, new { taskIds = new[] { Guid.NewGuid() } }, key)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        // Без ключа повтор упирається в ліміт частоти (природний захист ендпоінта).
        (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Remind_is_refused_for_a_cancelled_case()
    {
        await using var w = await NewExitWorld();
        var id = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        (await w.Hr.Post($"{ExitApi}/cases/{id}/cancel", new { reason = "Вигадана причина скасування" })).EnsureSuccessStatusCode();

        var response = await Remind(w.Hr, id);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Code()).ShouldBe("case_closed");
        (await NeverReminded(id)).ShouldBeTrue();
    }

    [Fact]
    public async Task Remind_skips_tasks_whose_assignee_cannot_be_reached_and_counts_them()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();
        // У підрозділі немає АГВ: пункти АГВ без адресатів. Керівника знято: пункти керівника теж.
        await fx.Exec($"update onboard.exit_task set assignee_user_id = null where case_id = '{id}' and assignee_kind in ('manager', 'leaver')");

        var response = await Remind(w.Hr, id);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await w.Hr.Read<JsonNode>(response);
        var unreachable = card["tasks"]!.AsArray().Count(t => t!["status"]!.GetValue<string>() == "open"
            && (t["assigneeKind"]!.GetValue<string>() is "manager" or "leaver" || t["assigneeRole"]?.GetValue<string>() == "facilities"));
        result["skippedNoRecipient"]!.GetValue<int>().ShouldBe(unreachable);
        var kinds = result["assignees"]!.AsArray().Select(a => a!["kind"]!.GetValue<string>()).ToList();
        kinds.ShouldNotContain("manager");
        kinds.ShouldNotContain("leaver");
    }

    [Fact]
    public async Task Two_parallel_reminds_for_one_case_let_exactly_one_through_with_one_history_row_and_one_message_per_recipient()
    {
        await using var w = await NewExitWorld();
        var id = (await CreateExit(w, await NewExitLeaver(w), 10))["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var hr2 = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id));

        var responses = await Task.WhenAll(Remind(w.Hr, id), Remind(hr2, id));

        responses.Select(r => r.StatusCode).Order().ToList().ShouldBe(new List<HttpStatusCode> { HttpStatusCode.OK, HttpStatusCode.TooManyRequests },
            customMessage: string.Join(" | ", await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()))));
        await DrainOutbox();
        (await HistoryReminders(id)).ShouldBe(1);
        (await Reminded(id, it.Id)).ShouldBe(1);
        (await Reminded(id, w.ManagerUser.Id)).ShouldBe(1);
        (await Count($"notify.email_outbox where user_id = '{it.Id}' and dedupe_key like 'offboarding.assignees-reminded:{id}:%'")).ShouldBe(1);
        (await Count($"notify.inbox_item where dedupe_key like 'offboarding.assignees-reminded:{id}:%'"))
            .ShouldBe(await Count($"(select distinct user_id from notify.inbox_item where dedupe_key like 'offboarding.assignees-reminded:{id}:%') u"));
    }

    [Fact]
    public async Task A_task_closed_after_the_request_but_before_delivery_is_skipped_by_the_notification()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var access = ExitTaskOf(card, "access_revoke")["id"]!.GetValue<Guid>();
        await DrainOutbox();

        (await Remind(w.Hr, id, new { taskIds = new[] { access } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        // Виконавець закрив пункт між запитом і доставкою події.
        await fx.Exec($"update onboard.exit_task set status = 'done' where id = '{access}'");
        await DrainOutbox();

        (await Reminded(id, it.Id)).ShouldBe(0);
        (await Count($"notify.email_outbox where dedupe_key like 'offboarding.assignees-reminded:{id}:%'")).ShouldBe(0);
        (await HistoryReminders(id)).ShouldBe(1);
    }

    [Fact]
    public async Task Deactivated_accounts_are_neither_counted_nor_notified_whether_role_members_the_manager_or_the_leaver()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 10))["id"]!.GetValue<Guid>();
        var active = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var gone = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        await fx.Exec($"update access.\"user\" set is_active = false where id in ('{gone.Id}', '{w.ManagerUser.Id}', '{l.User.Id}')");

        var response = await Remind(w.Hr, id);

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = await w.Hr.Read<JsonNode>(response);
        // ІТ: w.It й active; вимкнений gone не рахується.
        Group(result, "role", "it_admin")["recipients"]!.GetValue<int>().ShouldBe(2);
        result["assignees"]!.AsArray().Select(a => a!["kind"]!.GetValue<string>()).ShouldNotContain("manager");
        result["assignees"]!.AsArray().Select(a => a!["kind"]!.GetValue<string>()).ShouldNotContain("leaver");
        result["skippedNoRecipient"]!.GetValue<int>().ShouldBeGreaterThan(0);

        await DrainOutbox();
        (await Reminded(id, active.Id)).ShouldBe(1);
        (await Reminded(id, gone.Id)).ShouldBe(0);
        (await Reminded(id, w.ManagerUser.Id)).ShouldBe(0);
        (await Reminded(id, l.User.Id)).ShouldBe(0);
        (await Count($"notify.email_outbox where user_id in ('{gone.Id}', '{w.ManagerUser.Id}', '{l.User.Id}') and dedupe_key like 'offboarding.assignees-reminded:{id}:%'")).ShouldBe(0);
    }

    [Fact]
    public async Task The_link_depends_on_the_kinds_of_tasks_a_person_has_and_a_mixed_person_gets_the_case()
    {
        await using var w = await NewExitWorld();
        var l = await NewExitLeaver(w);
        var id = (await CreateExit(w, l, 10))["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        // Керівник справи ще й виконавець за роллю ІТ: його пункти двох видів.
        await fx.Grant(w.ManagerUser, "it_admin", ScopeKind.Subtree, w.Dept.Id);

        (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DrainOutbox();

        (await ReminderLink(id, it.Id)).ShouldBe("/onboarding/tasks");
        (await ReminderLink(id, l.User.Id)).ShouldBe("/my-exit");
        (await ReminderLink(id, w.ManagerUser.Id)).ShouldBe($"/offboarding/{id}");
    }

    [Fact]
    public async Task Emails_carry_only_template_task_titles_while_hr_added_tasks_show_a_neutral_label_and_the_app_shows_the_title()
    {
        await using var w = await NewExitWorld();
        var card = await CreateExit(w, await NewExitLeaver(w), 10);
        var id = card["id"]!.GetValue<Guid>();
        var it = await fx.CreateUser("it_admin", ScopeKind.Subtree, w.Dept.Id);
        var free = $"Вільний текст кадровика {Guid.NewGuid():N}"[..40];
        var added = await w.Hr.Post($"{ExitApi}/cases/{id}/tasks", new { phase = "last_day", category = "other", title = free, assigneeKind = "role", assigneeRole = "it_admin" });
        added.StatusCode.ShouldBe(HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        await DrainOutbox();

        (await Remind(w.Hr, id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await DrainOutbox();

        var inApp = (await ReminderText(id, it.Id))!;
        var mail = (await MailText(id, it.Id))!;
        inApp.ShouldContain(free);
        mail.ShouldNotContain(free);
        mail.ShouldContain("Додаткова задача");
        // Назви з шаблону лишаються в листі.
        var templateTitle = card["tasks"]!.AsArray().First(t => t!["assigneeRole"]?.GetValue<string>() == "it_admin" && t["status"]!.GetValue<string>() == "open")!["title"]!.GetValue<string>();
        mail.ShouldContain(templateTitle);
        inApp.ShouldContain(templateTitle);
    }
}
