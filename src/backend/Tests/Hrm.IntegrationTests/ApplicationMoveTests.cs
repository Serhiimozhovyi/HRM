using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>
/// Етап найму з версією клієнта, SLA-поля за Києвом і стан листа (TDD «API для інтерфейсу найму», PR 2). Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class ApplicationMoveTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/recruiting";
    private readonly List<string> _emails = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        // Листи цих тестів у спільній черзі не лишаємо.
        foreach (var email in _emails)
            await fx.Exec($"delete from notify.email_outbox where to_email = '{email}'");
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'recruiting.letters'");
    }

    private async Task<(Slice1Scenario S, Guid Vacancy, Guid Candidate, Guid Application, string Email)> Started(bool sendLetter = false)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var email = Slice1Scenario.UniqueEmail("mv");
        _emails.Add(email);
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Перехід{s.Tag} Тестовий", email);
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate, sendLetter);
        return (s, vacancy, candidate, application, email);
    }

    private static async Task<JsonNode> Card(ApiClient client, Guid application) =>
        (await client.Read<JsonNode>(await client.Get($"{Api}/applications/{application}")));

    private static Task<HttpResponseMessage> Move(ApiClient client, Guid application, object body) =>
        client.Post($"{Api}/applications/{application}/move", body);

    private static DateTimeOffset UtcAt(int y, int m, int d, int h, int min) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    // ---- Версія ----

    [Fact]
    public async Task Move_with_the_current_version_returns_the_new_version_sla_fields_and_the_letter_state()
    {
        var (s, _, _, application, _) = await Started();
        var card = await Card(s.RecruiterEast, application);
        var version = card["application"]!["version"]!.GetValue<int>();
        card["application"]!["number"]!.GetValue<long>().ShouldBeGreaterThan(0);

        var response = await Move(s.RecruiterEast, application, new { stage = "hr_interview", sendLetter = false, version });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var moved = await s.RecruiterEast.Read<JsonNode>(response);
        moved["stage"]!.GetValue<string>().ShouldBe("hr_interview");
        moved["version"]!.GetValue<int>().ShouldBe(version + 1);
        moved["slaDays"]!.GetValue<int>().ShouldBe(5);
        moved["slaDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(moved["stageEnteredAt"]!.GetValue<DateTimeOffset>().AddDays(5));
        moved["isOverdue"]!.GetValue<bool>().ShouldBeFalse();
        moved["overdueDays"].ShouldBeNull();
        moved["daysOnStage"]!.GetValue<int>().ShouldBe(0);
        moved["letter"]!["requested"]!.GetValue<bool>().ShouldBeFalse();
        moved["letter"]!["status"]!.GetValue<string>().ShouldBe("not_requested");
        moved["transitionId"]!.GetValue<Guid>().ShouldBe(
            await fx.Sql<Guid>($"select id from recruit.stage_transition where application_id = '{application}' order by changed_at desc, id desc limit 1"));
        // Нова версія — це те, що тепер віддає карта найму й дошка.
        (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>().ShouldBe(moved["version"]!.GetValue<int>());
    }

    [Fact]
    public async Task Move_without_a_version_still_works_as_before()
    {
        var (s, _, _, application, _) = await Started();

        var response = await Move(s.RecruiterEast, application, new { stage = "screening", sendLetter = false });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterEast.Read<JsonNode>(response))["version"]!.GetValue<int>().ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task A_stale_version_gives_409_with_the_actual_stage_and_who_changed_it_and_changes_nothing()
    {
        var (s, _, _, application, email) = await Started();
        var colleagueUser = await fx.CreateUser("recruiter", ScopeKind.Subtree, s.Org.East, $"Колега{s.Tag} Рекрутер");
        var colleague = fx.ClientFor(colleagueUser);
        var stale = (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>();

        // Перша «вкладка» (колега) змінила найм; друга бачить стару версію.
        (await Move(colleague, application, new { stage = "hr_interview", sendLetter = false, version = stale })).StatusCode.ShouldBe(HttpStatusCode.OK);
        var transitionsBefore = await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where application_id = '{application}'");
        var outboxBefore = await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload->>'ApplicationId' = '{application}'");

        var conflict = await Move(s.RecruiterEast, application, new { stage = "rejected", sendLetter = true, rejectReason = "Не підходить", version = stale });

        conflict.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var body = JsonNode.Parse(await conflict.Content.ReadAsStringAsync())!;
        body["code"]!.GetValue<string>().ShouldBe("application_version_conflict");
        body["currentStage"]!.GetValue<string>().ShouldBe("hr_interview");
        body["currentStageName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        body["currentStatus"]!.GetValue<string>().ShouldBe("active");
        body["changedById"]!.GetValue<Guid>().ShouldBe(colleagueUser.Id);
        // Ім'я колеги інтерфейс бере за id: розширення ProblemDetails несуть лише id, коди й числа (Q-123).
        body.AsObject().ShouldNotContainKey("changedByName");
        body["changedAt"]!.GetValue<DateTimeOffset>().ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-5));
        body["version"]!.GetValue<int>().ShouldBe((await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>());
        body["version"]!.GetValue<int>().ShouldNotBe(stale);

        // Етап першої вкладки збережено; другий перехід, листа й подій немає.
        (await fx.Sql<string>($"select stage_code from recruit.application where id = '{application}'")).ShouldBe("hr_interview");
        (await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where application_id = '{application}'")).ShouldBe(transitionsBefore);
        (await fx.Sql<int>($"select count(*)::int from platform.outbox_message where payload->>'ApplicationId' = '{application}'")).ShouldBe(outboxBefore);
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where to_email = '{email}'")).ShouldBe(0);

        // З актуальною версією перехід проходить.
        var fresh = body["version"]!.GetValue<int>();
        (await Move(s.RecruiterEast, application, new { stage = "rejected", sendLetter = false, rejectReason = "Не підходить", version = fresh }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_stale_version_of_a_foreign_application_is_the_same_404_as_a_missing_one_not_a_409()
    {
        var (s, _, _, application, _) = await Started();

        var foreign = await Move(s.RecruiterWest, application, new { stage = "screening", version = 1 });
        var missing = await Move(s.RecruiterWest, Guid.NewGuid(), new { stage = "screening", version = 1 });

        foreign.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await foreign.Code()).ShouldBe(await missing.Code());
    }

    [Fact]
    public async Task Moving_one_application_leaves_the_other_applications_of_the_candidate_untouched()
    {
        var (s, _, candidate, first, _) = await Started();
        var secondVacancy = await s.OpenVacancy();
        var second = await s.Apply(s.RecruiterEast, secondVacancy, candidate, false);
        var before = (await Card(s.RecruiterEast, second))["application"]!;

        (await Move(s.RecruiterEast, first, new { stage = "hr_interview", sendLetter = false })).StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = (await Card(s.RecruiterEast, second))["application"]!;
        after["version"]!.GetValue<int>().ShouldBe(before["version"]!.GetValue<int>());
        after["stage"]!.GetValue<string>().ShouldBe(before["stage"]!.GetValue<string>());
        after["slaDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(before["slaDueAt"]!.GetValue<DateTimeOffset>());
    }

    [Fact]
    public async Task Service_writes_to_the_row_do_not_change_the_version_and_give_no_409()
    {
        var (s, _, _, application, _) = await Started();
        var version = (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>();
        var xminBefore = await fx.Sql<long>($"select xmin::text::bigint from recruit.application where id = '{application}'");

        // Денна задача SLA позначає прострочення, рекрутер ставить short list: рядок змінено (xmin), етап — ні.
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '1 day' where id = '{application}'");
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IRecruitingJobs>().NotifyOverdueApplications();
        (await fx.Sql<bool>($"select sla_notified_at is not null from recruit.application where id = '{application}'")).ShouldBeTrue();
        (await s.RecruiterEast.Post($"{Api}/applications/{application}/shortlist", new { shortlisted = true })).EnsureSuccessStatusCode();
        (await fx.Sql<long>($"select xmin::text::bigint from recruit.application where id = '{application}'")).ShouldNotBe(xminBefore);
        (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>().ShouldBe(version);

        var response = await Move(s.RecruiterEast, application, new { stage = "hr_interview", sendLetter = false, version });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await s.RecruiterEast.Read<JsonNode>(response))["version"]!.GetValue<int>().ShouldBe(version + 1);
    }

    /// <summary>
    /// Детермінована гонка: конкурент змінив рядок найму в незакоміченій транзакції. Запит перевірив версію (стару, закомічену), його UPDATE
    /// чекає на блокуванні рядка, а після коміту конкурента не знаходить рядок за старим xmin (DbUpdateConcurrencyException).
    /// </summary>
    private async Task<HttpResponseMessage> MoveAfterRival(ApiClient client, Guid application, object body, string rivalSql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var rival = new Npgsql.NpgsqlCommand(rivalSql, connection, transaction)) await rival.ExecuteNonQueryAsync();

        var request = Move(client, application, body);
        var waiting = 0;
        for (var i = 0; i < 200 && waiting == 0 && !request.IsCompleted; i++)
        {
            await Task.Delay(50);
            waiting = await fx.Sql<int>("""
                select count(*)::int from pg_stat_activity
                where wait_event_type = 'Lock' and query ilike '%update%recruit.application%'
                """);
        }
        waiting.ShouldBeGreaterThan(0, "запит мав чекати на блокуванні рядка найму");
        await transaction.CommitAsync();
        return await request;
    }

    [Fact]
    public async Task Two_moves_with_the_same_version_the_loser_gets_409_and_changes_nothing()
    {
        var (s, _, _, application, _) = await Started();
        var version = (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>();
        var transitionsBefore = await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where application_id = '{application}'");

        // Конкурент — перехід з тією самою версією, що встиг першим (етап і версія етапу змінились).
        var response = await MoveAfterRival(s.RecruiterEast, application, new { stage = "offer", sendLetter = false, version },
            $"update recruit.application set stage_code = 'hr_interview', stage_version = stage_version + 1, updated_at = now() where id = '{application}'");

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["code"]!.GetValue<string>().ShouldBe("application_version_conflict");
        body["currentStage"]!.GetValue<string>().ShouldBe("hr_interview");
        body["version"]!.GetValue<int>().ShouldBe(version + 1);
        (await fx.Sql<string>($"select stage_code from recruit.application where id = '{application}'")).ShouldBe("hr_interview");
        (await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where application_id = '{application}'")).ShouldBe(transitionsBefore);
    }

    [Fact]
    public async Task A_concurrent_write_that_kept_the_stage_is_retried_once_and_the_move_succeeds()
    {
        var (s, _, _, application, _) = await Started();
        var version = (await Card(s.RecruiterEast, application))["application"]!["version"]!.GetValue<int>();

        // Конкурент — службовий запис рядка (як позначка SLA): xmin змінився, версія етапу — ні.
        var response = await MoveAfterRival(s.RecruiterEast, application, new { stage = "hr_interview", sendLetter = false, version },
            $"update recruit.application set sla_notified_at = now(), updated_at = now() where id = '{application}'");

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await s.RecruiterEast.Read<JsonNode>(response))["version"]!.GetValue<int>().ShouldBe(version + 1);
        (await fx.Sql<string>($"select stage_code from recruit.application where id = '{application}'")).ShouldBe("hr_interview");
    }

    // ---- SLA за Києвом ----

    [Fact]
    public async Task Sla_days_follow_kyiv_calendar_dates_on_the_board_and_the_application_card()
    {
        var (s, vacancy, _, application, _) = await Started();
        // Увійшов 7 грудня о 23:30 за Києвом, строк — 9 грудня о 23:30 (зима: Київ = UTC+2).
        await fx.Exec($"update recruit.application set stage_entered_at = '2026-12-07 21:30:00+00', sla_due_at = '2026-12-09 21:30:00+00' where id = '{application}'");

        async Task<(JsonNode Board, JsonNode Card)> ReadAt(DateTimeOffset now)
        {
            var client = HrmFixture.ClientOn(At(now), s.RecruiterEastUser);
            var board = await client.Read<JsonNode>(await client.Get($"{Api}/vacancies/{vacancy}/board"));
            var card = board["columns"]!.AsArray().SelectMany(c => c!["cards"]!.AsArray()).Single(c => c!["applicationId"]!.GetValue<Guid>() == application)!;
            return (board, card);
        }

        // 23:00 9 грудня за Києвом: строк ще не минув.
        var (_, before) = await ReadAt(UtcAt(2026, 12, 9, 21, 0));
        before["isOverdue"]!.GetValue<bool>().ShouldBeFalse();
        before["overdueDays"].ShouldBeNull();
        before["daysOnStage"]!.GetValue<int>().ShouldBe(2);

        // 23:45 9 грудня: прострочено на 15 хвилин, тобто 0 діб; на етапі 2 доби.
        var (_, sameDay) = await ReadAt(UtcAt(2026, 12, 9, 21, 45));
        sameDay["isOverdue"]!.GetValue<bool>().ShouldBeTrue();
        sameDay["overdueDays"]!.GetValue<int>().ShouldBe(0);
        sameDay["daysOnStage"]!.GetValue<int>().ShouldBe(2);

        // 00:30 11 грудня за Києвом: дві календарні доби після строку, чотири доби на етапі.
        var late = UtcAt(2026, 12, 10, 22, 30);
        var (_, overdue) = await ReadAt(late);
        overdue["isOverdue"]!.GetValue<bool>().ShouldBeTrue();
        overdue["overdueDays"]!.GetValue<int>().ShouldBe(2);
        overdue["daysOnStage"]!.GetValue<int>().ShouldBe(4);
        overdue["number"]!.GetValue<long>().ShouldBeGreaterThan(0);

        // Карта найму показує ті самі значення й версію, що й дошка.
        var client2 = HrmFixture.ClientOn(At(late), s.RecruiterEastUser);
        var card = (await client2.Read<JsonNode>(await client2.Get($"{Api}/applications/{application}")))["application"]!;
        card["overdueDays"]!.GetValue<int>().ShouldBe(2);
        card["daysOnStage"]!.GetValue<int>().ShouldBe(4);
        card["slaDays"]!.GetValue<int>().ShouldBe(2);
        card["version"]!.GetValue<int>().ShouldBe(overdue["version"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_terminal_stage_has_no_sla_fields()
    {
        var (s, _, _, application, _) = await Started();

        var rejected = await s.RecruiterEast.Read<JsonNode>(await Move(s.RecruiterEast, application,
            new { stage = "rejected", sendLetter = false, rejectReason = "Не підійшов" }));

        rejected["slaDays"].ShouldBeNull();
        rejected["slaDueAt"].ShouldBeNull();
        rejected["overdueDays"].ShouldBeNull();
        rejected["daysOnStage"].ShouldBeNull();
        rejected["isOverdue"]!.GetValue<bool>().ShouldBeFalse();

        // Карта найму й дошка показують закритий найм так само: без SLA-полів.
        var card = (await Card(s.RecruiterEast, application))["application"]!;
        card["slaDays"].ShouldBeNull();
        card["daysOnStage"].ShouldBeNull();
        card["overdueDays"].ShouldBeNull();
        var vacancy = card["vacancyId"]!.GetValue<Guid>();
        var board = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/vacancies/{vacancy}/board"));
        var onBoard = board["columns"]!.AsArray().SelectMany(c => c!["cards"]!.AsArray()).Single(c => c!["applicationId"]!.GetValue<Guid>() == application)!;
        onBoard["daysOnStage"].ShouldBeNull();
        onBoard["overdueDays"].ShouldBeNull();
        onBoard["isOverdue"]!.GetValue<bool>().ShouldBeFalse();
        onBoard["version"]!.GetValue<int>().ShouldBe(rejected["version"]!.GetValue<int>());
    }

    // ---- Лист ----

    [Fact]
    public async Task Letter_is_queued_once_and_the_status_says_queued_not_sent()
    {
        var (s, _, _, application, email) = await Started();

        var moved = await s.RecruiterEast.Read<JsonNode>(await Move(s.RecruiterEast, application, new { stage = "offer", sendLetter = true }));

        moved["letter"]!["requested"]!.GetValue<bool>().ShouldBeTrue();
        moved["letter"]!["status"]!.GetValue<string>().ShouldBe("queued");
        (await fx.Sql<bool>($"select letter_sent from recruit.stage_transition where id = '{moved["transitionId"]!.GetValue<Guid>()}'")).ShouldBeTrue();
        await fx.Exec($"update platform.outbox_message set next_attempt_at = now() where status = 'pending' and payload->>'ApplicationId' = '{application}'");
        var key = $"application.stage-changed:{moved["transitionId"]!.GetValue<Guid>()}";
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where to_email = '{email}' and dedupe_key = '{key}'")).ShouldBe(1);

        // Повторна доставка тих самих подій листа не дублює.
        await fx.Exec($"update platform.outbox_message set status = 'pending', next_attempt_at = now() where type = 'recruiting.application-stage-changed' and payload->>'ApplicationId' = '{application}'");
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where to_email = '{email}' and dedupe_key = '{key}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Letter_status_names_why_a_requested_letter_was_not_queued()
    {
        var (s, vacancy, _, application, email) = await Started();
        var noEmail = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", new
        {
            fullName = $"БезПошти{s.Tag} Тест", phones = new[] { Slice1Scenario.RandomPhoneDigits() }, sourceCode = "referral", consentGivenOn = "2026-12-01"
        }));
        var noEmailApp = await s.Apply(s.RecruiterEast, vacancy, noEmail["id"]!.GetValue<Guid>(), false);

        async Task<string> Status(Guid id, string stage, bool send) =>
            (await s.RecruiterEast.Read<JsonNode>(await Move(s.RecruiterEast, id, new { stage, sendLetter = send, comment = "x" })))["letter"]!["status"]!.GetValue<string>();

        (await Status(noEmailApp, "offer", true)).ShouldBe("no_email");
        (await Status(application, "psych_check", true)).ShouldBe("no_template");
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'recruiting.letters'");
        (await Status(application, "offer", true)).ShouldBe("toggle_off");

        // Жоден із цих переходів не поставив лист: прапорець у історії знятий, у черзі листів нічого немає.
        foreach (var id in new[] { noEmailApp, application })
        {
            (await fx.Sql<int>($"select count(*)::int from recruit.stage_transition where application_id = '{id}' and letter_sent")).ShouldBe(0);
            await fx.Exec($"update platform.outbox_message set next_attempt_at = now() where status = 'pending' and payload->>'ApplicationId' = '{id}'");
        }
        await fx.Drain();
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where to_email = '{email}'")).ShouldBe(0);
        var transitions = $"select id from recruit.stage_transition where application_id in ('{noEmailApp}', '{application}')";
        (await fx.Sql<int>($"select count(*)::int from notify.email_outbox where dedupe_key in (select 'application.stage-changed:' || id from ({transitions}) t)"))
            .ShouldBe(0);
    }
}
