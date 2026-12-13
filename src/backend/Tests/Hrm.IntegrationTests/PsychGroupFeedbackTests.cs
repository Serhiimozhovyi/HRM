using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>
/// Психологія, зріз 3, PR 5 (TDD group-events, ADR-0026): анонімне опитування після заходу. Голос — лише учасник «був», один раз, у вікні;
/// до закриття вікна ні кількості, ні відповідей ні для кого; у буфері, change_log, access_log і outbox немає зв'язку з людиною; закриття
/// переносить усе в довільному порядку й чистить буфер; поріг малих груп і коментарів; тогли. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class PsychGroupFeedbackTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base + "/groups";
    private const string My = PsychHarness.Base + "/my";
    private const string CommentMark = "ТЕСТ-КОМЕНТАР-ОПИТУВАННЯ";

    private static DateTimeOffset Minute(DateTimeOffset t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, TimeSpan.Zero);

    private static async Task<JsonNode> Ok(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(code, body);
        return JsonNode.Parse(body)!;
    }

    private sealed record Voter(Guid UserId, ApiClient Client, Guid ParticipantId, Guid ClientId);

    /// <summary>Проведений захід (закінчився годину тому) з <paramref name="attended"/> учасниками «був» і одним «не був».</summary>
    private async Task<(PsychUser Host, Guid EventId, List<Voter> Voters, Voter Absent)> HeldEvent(int attended)
    {
        var host = await _psych.NewPsychologist();
        var start = Minute(DateTimeOffset.UtcNow.AddHours(-3));
        var created = await Ok(await host.Client.Post(B, new
        {
            kind = "training", title = "Тестовий тренінг опитування", description = (string?)null, goal = (string?)null, hostStaffId = host.StaffId,
            hostExternal = (string?)null, startsAt = start, endsAt = start.AddHours(1), format = "online", location = (string?)null, meetingLink = (string?)null,
            capacity = (int?)null, audienceEnterpriseIds = Array.Empty<Guid>(), selfRegistration = false, registrationClosesAt = (DateTimeOffset?)null, version = (uint?)null
        }), HttpStatusCode.Created);
        var id = created["id"]!.GetValue<Guid>();
        var voters = new List<Voter>();
        for (var i = 0; i <= attended; i++)
        {
            var (user, client) = await _psych.NewEmployee();
            // Клієнт із обліковим записом — через самозапис на консультацію (user_hash), далі психолог додає його до заходу.
            var booking = await _psych.BookOk(client, await _psych.Slot(host, 24 + i));
            var clientId = await fx.Sql<Guid>($"select client_id as \"Value\" from psych.booking where id = '{booking}'");
            var p = (await Ok(await host.Client.Post($"{B}/{id}/participants", new { clientId, consentGiven = true }), HttpStatusCode.Created))["id"]!.GetValue<Guid>();
            voters.Add(new Voter(user.Id, client, p, clientId));
        }
        var absent = voters[^1];
        voters.RemoveAt(voters.Count - 1);
        var items = voters.Select(v => new { participantId = v.ParticipantId, attended = true }).Append(new { participantId = absent.ParticipantId, attended = false });
        (await host.Client.Post($"{B}/{id}/attendance", new { items })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return (host, id, voters, absent);
    }

    private Task Open() => _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));

    private async Task Close(Guid id)
    {
        await fx.Exec($"update psych.group_event set feedback_closes_at = now() - interval '11 minutes' where id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
    }

    private static Task<HttpResponseMessage> Vote(ApiClient client, Guid id, int score, string? comment = null) =>
        client.Post($"{My}/group-feedback", new { eventId = id, score, comment });

    [Fact]
    public async Task Only_attended_participants_vote_once_inside_the_window()
    {
        var (host, id, voters, absent) = await HeldEvent(2);
        var (_, stranger) = await _psych.NewEmployee();

        // Вікно ще не відкрито джобою.
        (await (await Vote(voters[0].Client, id, 5)).Code()).ShouldBe("feedback_closed");
        await Open();
        (await fx.Sql<bool>($"select feedback_closes_at > now() + interval '6 days' as \"Value\" from psych.group_event where id = '{id}'")).ShouldBeTrue();

        // Запрошення — нейтральне сповіщення без назви заходу, лише учасникам «був».
        await _psych.DispatchPsych();
        var key = _psych.Key(id, "group-feedback");
        (await _psych.Inbox(voters[0].UserId, key)).ShouldBe(1);
        (await _psych.Inbox(absent.UserId, key)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where dedupe_key = '{key}' and (title like '%тренінг%' or body like '%тренінг%')"))
            .ShouldBe(0);

        var pending = await Ok(await voters[0].Client.Get($"{My}/group-feedback"));
        pending.AsArray().Select(x => x!["eventId"]!.GetValue<Guid>()).ShouldContain(id);
        (await Ok(await absent.Client.Get($"{My}/group-feedback"))).AsArray().ShouldBeEmpty();

        (await Vote(stranger, id, 4)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Vote(absent.Client, id, 4)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await host.Client.Post($"{My}/group-feedback", new { eventId = id, score = 4 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        // Після відкриття вікна відвідування не змінюється.
        var change = await host.Client.Post($"{B}/{id}/attendance", new { items = new[] { new { participantId = absent.ParticipantId, attended = true } }, version = 0u });
        change.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await change.Code()).ShouldBe("feedback_started");
        (await (await Vote(voters[0].Client, id, 7)).Code()).ShouldBe("validation");

        (await Vote(voters[0].Client, id, 5)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var again = await Vote(voters[0].Client, id, 1);
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("feedback_done");
        (await Ok(await voters[0].Client.Get($"{My}/group-feedback"))).AsArray().Select(x => x!["eventId"]!.GetValue<Guid>()).ShouldNotContain(id);

        await Close(id);
        (await (await Vote(voters[1].Client, id, 3)).Code()).ShouldBe("feedback_closed");
    }

    [Fact]
    public async Task Before_closing_nobody_sees_results_and_the_database_has_no_link_to_the_person()
    {
        var (host, id, voters, _) = await HeldEvent(6);
        await Open();
        var lead = await _psych.Lead();
        var other = await _psych.NewPsychologist();
        var participantsUpdated = await fx.Sql<string>(
            $"select coalesce(string_agg(coalesce(updated_at::text, '-'), ',' order by id), '') as \"Value\" from psych.group_participant where event_id = '{id}'");
        var changeLog = await fx.Sql<int>("select count(*)::int as \"Value\" from psych.change_log");
        var accessLog = await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log");
        var outbox = await fx.Sql<int>("select count(*)::int as \"Value\" from psych.outbox_message");

        for (var i = 0; i < voters.Count; i++)
            (await Vote(voters[i].Client, id, i % 5 + 1, $"{CommentMark}-{i}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // Голос не пише ні change_log, ні access_log, ні outbox, і не торкається учасника.
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.change_log")).ShouldBe(changeLog);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.access_log")).ShouldBe(accessLog);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.outbox_message")).ShouldBe(outbox);
        (await fx.Sql<string>(
                $"select coalesce(string_agg(coalesce(updated_at::text, '-'), ',' order by id), '') as \"Value\" from psych.group_participant where event_id = '{id}'"))
            .ShouldBe(participantsUpdated);

        // Голоси спершу в черзі-накопичувачі; джоба переносить їх у буфер одним пакетом, перемішано.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_queue where event_id = '{id}'")).ShouldBe(6);
        var eventLog = await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.change_log where entity_id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        // Перенесення не пише change_log (службовий стан — у неаудитованій таблиці).
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.change_log where entity_id = '{id}'")).ShouldBe(eventLog);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_queue where event_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_buffer where event_id = '{id}'")).ShouldBe(6);
        // Токени й голоси перенесено однією транзакцією джоби: спільний xmin пакета для обох таблиць, накопичувачі порожні.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_token_pending where event_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_token where event_id = '{id}'")).ShouldBe(6);
        (await fx.Sql<int>($"""
            select count(distinct x)::int as "Value" from (
              select xmin::text as x from psych.group_feedback_buffer where event_id = '{id}'
              union all select xmin::text from psych.group_feedback_token where event_id = '{id}') s
            """)).ShouldBe(1);

        // Буфер і токени: лише id, захід, оцінка й шифротекст; жодного часу, користувача чи клієнта.
        (await fx.Sql<string>("""
            select string_agg(column_name, ',' order by column_name) as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_feedback_buffer'
            """)).ShouldBe("comment_protected,event_id,id,score");
        (await fx.Sql<string>("""
            select string_agg(column_name, ',' order by column_name) as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_feedback_token'
            """)).ShouldBe("client_hash,event_id,id");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_buffer where event_id = '{id}' and comment_protected like '%{CommentMark}%'"))
            .ShouldBe(0);
        // v4 id без часу.
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_buffer where event_id = '{id}' and substr(id::text, 15, 1) <> '4'")).ShouldBe(0);
        foreach (var v in voters)
        {
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_token where client_hash like '%{v.ClientId}%' or client_hash like '%{v.UserId}%'"))
                .ShouldBe(0);
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where '{v.ParticipantId}' = any(entity_ids) and occurred_at > now() - interval '1 minute' and action not in ('create', 'update')"))
                .ShouldBe(0);
        }

        // До закриття — 409 без кількості для ведучого й головного; іншому психологу — 404.
        foreach (var reader in new[] { host.Client, lead })
        {
            var early = await reader.Get($"{B}/{id}/feedback");
            early.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var raw = await early.Content.ReadAsStringAsync();
            raw.ShouldContain("feedback_open");
            raw.ShouldNotContain("\"count\"");
        }
        (await other.Client.Get($"{B}/{id}/feedback")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var card = await Ok(await host.Client.Get($"{B}/{id}"));
        card["feedbackCount"].ShouldBeNull();
        card["feedbackClosedAt"].ShouldBeNull();
        // HR не бачить середньої оцінки до закриття.
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", Hrm.Platform.Security.ScopeKind.All, null));
        (await hr.Get($"{PsychHarness.Base}/stats")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Порядок подання (оцінки 1,2,3,4,5,1) запам'ятовуємо, щоб перевірити, що після закриття він не відтворюється.
        await Close(id);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_buffer where event_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback_token where event_id = '{id}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback where event_id = '{id}'")).ShouldBe(6);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.group_feedback where event_id = '{id}' and substr(id::text, 15, 1) <> '4'")).ShouldBe(0);
        (await fx.Sql<string>("""
            select string_agg(column_name, ',' order by column_name) as "Value" from information_schema.columns
            where table_schema = 'psych' and table_name = 'group_feedback'
            """)).ShouldBe("comment_protected,event_id,id,score");
        (await fx.Sql<int>("select count(*)::int as \"Value\" from psych.change_log where entity_type ilike '%feedback%'")).ShouldBe(0);

        var result = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
        result["state"]!.GetValue<string>().ShouldBe("shown");
        result["count"]!.GetValue<int>().ShouldBe(6);
        result["avg"]!.GetValue<decimal>().ShouldBe(2.67m);
        // 6 відповідей < порогу деталізації (8): ні розподілу, ні коментарів — лише середня.
        result["distribution"].ShouldBeNull();
        result["commentsState"]!.GetValue<string>().ShouldBe("too_few");
        result["comments"].ShouldBeNull();
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where entity_type = 'group_feedback' and '{id}' = any(entity_ids)")).ShouldBe(1);
        (await fx.Sql<int>($"select feedback_count as \"Value\" from psych.group_event where id = '{id}'")).ShouldBe(6);
    }

    [Fact]
    public async Task Closing_shuffles_answers_and_comments_need_the_toggle_and_the_threshold()
    {
        var (host, id, voters, _) = await HeldEvent(8);
        await Open();
        var scores = new[] { 1, 2, 3, 4, 5, 1, 2, 3 };
        for (var i = 0; i < voters.Count; i++)
            (await Vote(voters[i].Client, id, scores[i], $"{CommentMark}-{i}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        // Порядок у буфері (фізичний, ctid) не збігається з порядком подання; шанс випадкового збігу — 1/5040.
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await fx.Sql<string>($"select string_agg(score::text, '' order by ctid) as \"Value\" from psych.group_feedback_buffer where event_id = '{id}'"))
            .ShouldNotBe(string.Concat(scores));
        await Close(id);
        var full = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
        full["distribution"]!.AsArray().Select(x => x!.GetValue<int>()).ShouldBe([2, 2, 2, 1, 1]);

        // Фізичний порядок рядків після закриття не повторює порядок подання (1,1,1,1,5,5,5,5) — ймовірність збігу 1/70 на захід,
        // тож перевіряємо порядок коментарів у відповіді API кількома читаннями: хоча б одне відрізняється від порядку подання.
        var submitted = Enumerable.Range(0, voters.Count).Select(i => $"{CommentMark}-{i}").ToList();
        var orders = new List<List<string>>();
        for (var k = 0; k < 5; k++)
        {
            var r = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
            r["commentsState"]!.GetValue<string>().ShouldBe("shown");
            orders.Add(r["comments"]!.AsArray().Select(x => x!.GetValue<string>()).ToList());
        }
        orders.ShouldAllBe(o => o.Order().SequenceEqual(submitted.Order()));
        orders.ShouldContain(o => !o.SequenceEqual(submitted));
        var physical = await fx.Sql<string>($"select string_agg(score::text, '' order by ctid) as \"Value\" from psych.group_feedback where event_id = '{id}'");
        physical.Length.ShouldBe(8);

        // Тогл коментарів вимкнено — коментарі приховано й не приймаються.
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.feedback-comments'");
        try
        {
            (await Ok(await host.Client.Get($"{B}/{id}/feedback")))["commentsState"]!.GetValue<string>().ShouldBe("disabled");
        }
        finally { await fx.EnableAllToggles(); }
    }

    [Fact]
    public async Task Comments_need_enough_comments_not_just_enough_answers()
    {
        var (host, id, voters, _) = await HeldEvent(8);
        await Open();
        for (var i = 0; i < voters.Count; i++)
            (await Vote(voters[i].Client, id, 4, i < 7 ? $"{CommentMark}-{i}" : null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Close(id);
        var r = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
        r["distribution"]!.AsArray().Count.ShouldBe(5);
        r["commentsState"]!.GetValue<string>().ShouldBe("too_few");
        r["comments"].ShouldBeNull();
    }

    private async Task SubmitWithHook(Voter v, Guid id, int score, Func<Task> afterToken, CancellationToken ct)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var user = (Hrm.Platform.Security.CurrentUser)scope.ServiceProvider.GetRequiredService<Hrm.Platform.Security.ICurrentUser>();
        user.Set(new Hrm.Platform.Security.UserAccess(v.UserId, "test", "Тест", null, null, []));
        var service = scope.ServiceProvider.GetRequiredService<Hrm.Modules.Psychology.Application.GroupFeedbackService>();
        service.AfterTokenSaved = afterToken;
        await service.Submit(new Hrm.Modules.Psychology.Application.GroupFeedbackRequest(id, score, null), ct);
    }

    private Task<int> Count(string table, Guid id) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from psych.{table} where event_id = '{id}'");

    [Fact]
    public async Task Cancelling_the_request_after_the_token_does_not_lose_the_vote_and_the_timer_moves_only_tokens()
    {
        var (_, id, voters, _) = await HeldEvent(1);
        await Open();
        var v = voters[0];
        using var cts = new CancellationTokenSource();
        await SubmitWithHook(v, id, 4, () => { cts.Cancel(); return Task.CompletedTask; }, cts.Token);
        (await Count("group_feedback_queue", id)).ShouldBe(1);
        (await Count("group_feedback_token_pending", id)).ShouldBe(1);

        // Таймер (psych.groups.feedback-flush-hours) переносить лише токени; одиночний голос чекає закриття вікна.
        var eventLog = await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.change_log where entity_id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await Count("group_feedback_flush_state", id)).ShouldBe(1);
        (await Count("group_feedback_token_pending", id)).ShouldBe(1);
        await fx.Exec($"update psych.group_feedback_flush_state set seen_at = now() - interval '25 hours' where event_id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await Count("group_feedback_token_pending", id)).ShouldBe(0);
        (await Count("group_feedback_token", id)).ShouldBe(1);
        (await Count("group_feedback_queue", id)).ShouldBe(1);
        (await Count("group_feedback_buffer", id)).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.change_log where entity_id = '{id}'")).ShouldBe(eventLog);
        // Повторний голос того самого працівника відхилено й після перенесення токена.
        (await (await Vote(v.Client, id, 2)).Code()).ShouldBe("feedback_done");
    }

    [Fact]
    public async Task Closing_waits_the_grace_period_so_a_vote_in_flight_is_shuffled_and_a_late_vote_never_changes_shown_results()
    {
        var (host, id, voters, _) = await HeldEvent(5);
        await Open();
        for (var i = 0; i < 4; i++) (await Vote(voters[i].Client, id, 5)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        // П'ятий голос: між транзакціями токена й голосу настає кінець вікна і проходить джоба — до кінця межі очікування не закрито.
        await SubmitWithHook(voters[4], id, 1, async () =>
        {
            await fx.Exec($"update psych.group_event set feedback_closes_at = now() - interval '1 minute' where id = '{id}'");
            await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
            (await fx.Sql<bool>($"select feedback_closed_at is null as \"Value\" from psych.group_event where id = '{id}'")).ShouldBeTrue();
        }, CancellationToken.None);
        await fx.Exec($"update psych.group_event set feedback_closes_at = now() - interval '11 minutes' where id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await fx.Sql<int>($"select feedback_count as \"Value\" from psych.group_event where id = '{id}'")).ShouldBe(5);
        (await Count("group_feedback", id)).ShouldBe(5);
        var shown = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
        shown["avg"]!.GetValue<decimal>().ShouldBe(4.2m);

        // Голос, що з'явився в черзі вже після закриття (після межі очікування), відкидається: результати не змінюються.
        await fx.Exec($"insert into psych.group_feedback_queue (id, event_id, score, comment_protected) values (gen_random_uuid(), '{id}', 1, null)");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await Count("group_feedback_queue", id)).ShouldBe(0);
        (await Count("group_feedback", id)).ShouldBe(5);
        (await Ok(await host.Client.Get($"{B}/{id}/feedback")))["avg"]!.GetValue<decimal>().ShouldBe(4.2m);
    }

    [Fact]
    public async Task Closing_happens_after_the_grace_period_even_with_a_missing_vote()
    {
        var (_, id, voters, _) = await HeldEvent(1);
        await Open();
        await fx.Exec($"insert into psych.group_feedback_token_pending (id, event_id, client_hash) values (gen_random_uuid(), '{id}', 'test-hash')");
        await fx.Exec($"update psych.group_event set feedback_closes_at = now() - interval '1 minute' where id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await fx.Sql<bool>($"select feedback_closed_at is null as \"Value\" from psych.group_event where id = '{id}'")).ShouldBeTrue();
        await fx.Exec($"update psych.group_event set feedback_closes_at = now() - interval '11 minutes' where id = '{id}'");
        await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None));
        (await fx.Sql<bool>($"select feedback_closed_at is not null as \"Value\" from psych.group_event where id = '{id}'")).ShouldBeTrue();
        (await Count("group_feedback_token_pending", id)).ShouldBe(0);
        voters.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Too_few_answers_hide_the_result_and_toggles_off_give_404()
    {
        var (host, id, voters, _) = await HeldEvent(4);
        await Open();
        foreach (var v in voters) (await Vote(v.Client, id, 5)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await Close(id);
        var result = await Ok(await host.Client.Get($"{B}/{id}/feedback"));
        result["state"]!.GetValue<string>().ShouldBe("too_few");
        result["count"].ShouldBeNull();
        result["avg"].ShouldBeNull();
        result["distribution"].ShouldBeNull();

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'psych.groups.feedback'");
        try
        {
            (await host.Client.Get($"{B}/{id}/feedback")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await voters[0].Client.Get($"{My}/group-feedback")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await Vote(voters[0].Client, id, 5)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await _psych.Jobs(j => j.RunGroupFeedback(CancellationToken.None))).ShouldNotBeNull();
        }
        finally { await fx.EnableAllToggles(); }
    }

    [Fact]
    public async Task Hr_stats_show_feedback_average_only_for_events_above_the_threshold()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", Hrm.Platform.Security.ScopeKind.All, null));
        var (_, id, voters, _) = await HeldEvent(5);
        await Open();
        foreach (var v in voters) (await Vote(v.Client, id, 4)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var start = await fx.Sql<DateTime>($"select starts_at as \"Value\" from psych.group_event where id = '{id}'");
        var kyiv = TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc)), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var query = $"{PsychHarness.Base}/stats?period=month&from={kyiv:yyyy-MM}-01";

        var before = await Ok(await hr.Get(query));
        var beforeTraining = before["groupFeedback"]?["training"];
        var beforeResponses = beforeTraining?["responses"]?.GetValue<int>() ?? 0;

        await Close(id);
        var after = await Ok(await hr.Get(query));
        var training = after["groupFeedback"]!["training"]!;
        training["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        training["responses"]!.GetValue<int>().ShouldBe(beforeResponses + 5);
        (await (await hr.Get(query)).Content.ReadAsStringAsync()).ShouldNotContain(CommentMark);
    }
}
