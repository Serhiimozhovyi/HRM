using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Розвиток персоналу, зріз 3 (ТЗ 8), PR 4: перенесення й скасування з повідомленнями, статус «триває» в час початку, нагадування за 7 днів / 1 день / 1 годину
/// без дублів, люди без облікового запису — у відповідального (Q-296), «мій захід» лише відповідальному. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class DevelopmentEventLifecycleTests(HrmFixture fixture) : DevelopmentHarness(fixture)
{
    private const string Events = Api + "/events";
    private const string MyEvents = Api + "/my-events";

    private sealed record Setup(Guid Course, string CourseTitle, Guid Event, Employee Trainer, TestUser TrainerUser, ApiClient TrainerClient, Employee WithAccount, TestUser AccountUser, Employee NoAccount, DateOnly Day);

    private static object Body(Guid course, Guid responsible, DateOnly day, Guid enterprise, int hour = 9) => new
    {
        courseId = course, title = "Вигадана група", startsAt = KyivAt(day, hour, 0), endsAt = KyivAt(day, hour + 4, 0), location = "Навчальний клас", onlineLinkText = (string?)null,
        responsiblePersonId = responsible, capacity = 10, enterpriseId = enterprise
    };

    /// <summary>Захід через <paramref name="inDays"/> днів о 09:00: відповідальний з обліковим записом, учасник з ним і учасник без нього.</summary>
    private async Task<Setup> Prepare(World w, int inDays)
    {
        var title = "Вигаданий захід " + Guid.NewGuid().ToString("N")[..6];
        var course = await NewCourse(w.Admin, title);
        var trainer = await NewEmployee(w);
        var (trainerUser, trainerClient) = await Account(trainer);
        var known = await NewEmployee(w);
        var (knownUser, _) = await Account(known);
        var unknown = await NewEmployee(w);
        var day = Today().AddDays(inDays);
        var r = await w.Admin.Post(Events, Body(course, trainer.Person.Id, day, w.Org.EnterpriseId));
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        var ev = (await w.Admin.Read<JsonNode>(r))["id"]!.GetValue<Guid>();
        (await w.Admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { known.Person.Id, unknown.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);
        return new Setup(course, title, ev, trainer, trainerUser, trainerClient, known, knownUser, unknown, day);
    }

    private async Task Tick(DateTimeOffset at)
    {
        await using var factory = AtTime(at);
        var jobs = Jobs(factory, out var scope);
        await using (scope) await jobs.RunEvents();
    }

    private async Task Deliver()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
    }

    private Task<int> Reminders(Guid ev, string where) => Count($"develop.event_reminder where event_id = '{ev}' and {where}");

    private Task<int> Inbox(TestUser user, Guid ev, string like) => Count($"notify.inbox_item where user_id = '{user.Id}' and dedupe_key like 'development:event:{ev}:{like}'");

    [Fact]
    public async Task Reminders_go_once_per_step_and_people_without_account_are_left_to_the_responsible()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 10);
            var start = KyivAt(s.Day, 9, 0);

            await Tick(start.AddDays(-7).AddMinutes(-1));
            (await Reminders(s.Event, "true")).ShouldBe(0);
            await Tick(start.AddDays(-7));
            await Tick(start.AddDays(-7).AddMinutes(5));
            (await Reminders(s.Event, "step = 'd7'")).ShouldBe(3, "учасники й відповідальний, один раз");
            (await Reminders(s.Event, $"step = 'd7' and person_id = '{s.NoAccount.Person.Id}' and status = 'skipped_no_user'")).ShouldBe(1);
            await Tick(start.AddDays(-1));
            await Tick(start.AddHours(-1));
            (await Reminders(s.Event, "step = 'd1'")).ShouldBe(3);
            (await Reminders(s.Event, "step = 'h1'")).ShouldBe(3);

            await Deliver();
            (await Inbox(s.AccountUser, s.Event, "%")).ShouldBe(3);
            (await Inbox(s.TrainerUser, s.Event, "%")).ShouldBe(3);
            // Лист і повідомлення відповідального — кількість без ПІБ.
            var texts = await fx.Sql<string>($"select string_agg(subject_text, ' ') from (select title || ' ' || body as subject_text from notify.inbox_item where dedupe_key like 'development:event:{s.Event}:%') t");
            texts.ShouldContain("без облікового запису: 1");
            texts.ShouldContain(s.CourseTitle);
            texts.ShouldContain("09:00");
            foreach (var e in new[] { s.Trainer, s.WithAccount, s.NoAccount }) texts.ShouldNotContain(e.Person.LastName);
            texts.ShouldNotContain("{{");

            // Вхідна дія й картка відповідального.
            (await InboxKeys(s.TrainerClient)).ShouldContain($"development.event-notify:{s.Event}");
            var mine = await s.TrainerClient.GetJson($"{MyEvents}/{s.Event}");
            mine["withoutAccount"]!.GetValue<int>().ShouldBe(1);
            mine["participants"]!.AsArray().Single(p => !p!["hasAccount"]!.GetValue<bool>())!["personId"]!.GetValue<Guid>().ShouldBe(s.NoAccount.Person.Id);
            (await Count($"audit.access_log where entity_type = 'training_participant' and entity_id = '{s.NoAccount.Person.Id}' and user_id = '{s.TrainerUser.Id}'")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Event_starts_by_itself_and_then_cannot_be_moved_only_cancelled()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 3);
            var start = KyivAt(s.Day, 9, 0);
            await Tick(start.AddSeconds(-1));
            (await w.Admin.GetJson($"{Events}/{s.Event}"))["status"]!.GetValue<string>().ShouldBe("planned");
            await Tick(start);
            (await w.Admin.GetJson($"{Events}/{s.Event}"))["status"]!.GetValue<string>().ShouldBe("in_progress");
            (await w.Admin.Post($"{Events}/{s.Event}/reschedule", new { startsAt = start.AddDays(5), endsAt = start.AddDays(5).AddHours(4) })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "Вигадана причина" })).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "Вигадана причина" })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        });
    }

    [Fact]
    public async Task Rescheduling_notifies_everyone_keeps_history_and_reminds_again()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 5);
            await Tick(KyivAt(Today(), 12, 0));
            (await Reminders(s.Event, "step = 'd7' and version = 0")).ShouldBe(3);

            // Дату заходу з учасниками PUT не змінює: лише перенесення з повідомленнями.
            var put = await w.Admin.Put($"{Events}/{s.Event}", Body(s.Course, s.Trainer.Person.Id, s.Day.AddDays(1), w.Org.EnterpriseId));
            put.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await put.Content.ReadAsStringAsync()).ShouldContain("dates_locked");

            var day = s.Day.AddDays(20);
            var version = (await w.Admin.GetJson($"{Events}/{s.Event}"))["version"]!.GetValue<uint>();
            var body = new { startsAt = KyivAt(day, 10, 0), endsAt = KyivAt(day, 16, 0), reason = "Вигадана причина", version };
            var r = await w.Admin.Post($"{Events}/{s.Event}/reschedule", body);
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            var dto = await w.Admin.Read<JsonNode>(r);
            dto["status"]!.GetValue<string>().ShouldBe("planned");
            dto["rescheduleCount"]!.GetValue<int>().ShouldBe(1);
            dto["durationHours"]!.GetValue<decimal>().ShouldBe(6m);
            (await w.Admin.Post($"{Events}/{s.Event}/reschedule", body)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "ті самі дати");
            (await w.Admin.Post($"{Events}/{s.Event}/reschedule", new { startsAt = KyivAt(day.AddDays(1), 10, 0), endsAt = KyivAt(day.AddDays(1), 16, 0), version }))
                .StatusCode.ShouldBe(HttpStatusCode.Conflict, "застаріла версія");
            (await w.Admin.Post($"{Events}/{s.Event}/reschedule", new { startsAt = KyivAt(Today().AddDays(-2), 10, 0), endsAt = KyivAt(Today().AddDays(-2), 12, 0) }))
                .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var history = (await w.Admin.GetJson($"{Events}/{s.Event}/reschedules")).AsArray();
            history.Count.ShouldBe(1);
            history[0]!["reason"]!.GetValue<string>().ShouldBe("Вигадана причина");
            (await Count($"audit.change_log where entity_type like '%eschedule%' and changes::text like '%Вигадана причина%'")).ShouldBe(0);

            await Tick(KyivAt(day.AddDays(-7), 10, 0));
            (await Reminders(s.Event, "step = 'd7' and version = 1")).ShouldBe(3, "після перенесення нагадування надсилаються заново");
            await Deliver();
            (await Inbox(s.AccountUser, s.Event, "rescheduled:1")).ShouldBe(1);
            (await Inbox(s.TrainerUser, s.Event, "rescheduled:1")).ShouldBe(1);
            // Крок старої версії, який не встигли доставити до перенесення, вже не надсилається.
            (await Inbox(s.AccountUser, s.Event, "%:d7:0")).ShouldBe(0);
            (await Inbox(s.AccountUser, s.Event, "%:d7:1")).ShouldBe(1);
        });
    }

    [Fact]
    public async Task Moving_to_a_near_date_does_not_double_the_message()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 30);
            var day = Today().AddDays(3);
            (await w.Admin.Post($"{Events}/{s.Event}/reschedule", new { startsAt = KyivAt(day, 9, 0), endsAt = KyivAt(day, 13, 0) })).StatusCode.ShouldBe(HttpStatusCode.OK);
            await Tick(DateTimeOffset.UtcNow);
            (await Reminders(s.Event, "step = 'd7' and status = 'skipped_late'")).ShouldBe(3);
            (await Reminders(s.Event, "status = 'sent' and step <> 'rescheduled'")).ShouldBe(0);
            await Tick(KyivAt(day.AddDays(-1), 9, 0));
            (await Reminders(s.Event, "step = 'd1' and status = 'sent'")).ShouldBe(2);
        });
    }

    [Fact]
    public async Task Cancelling_needs_a_reason_notifies_people_and_hides_the_reason()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 12);
            (await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "  " })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var r = await w.Admin.Post($"{Events}/{s.Event}/cancel", new { reason = "Таємна причина" });
            r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
            (await w.Admin.Read<JsonNode>(r))["cancelReason"]!.GetValue<string>().ShouldBe("Таємна причина");
            await Deliver();
            (await Inbox(s.AccountUser, s.Event, "cancelled:0")).ShouldBe(1);
            (await Inbox(s.TrainerUser, s.Event, "cancelled:0")).ShouldBe(1);
            (await Count($"notify.inbox_item where dedupe_key like 'development:event:{s.Event}:%' and body like '%Таємна%'")).ShouldBe(0);
            (await InboxKeys(s.TrainerClient)).ShouldContain($"development.event-notify:{s.Event}");
            // Ні лист, ні журнал змін причини не містять; ПІБ у листах немає.
            var mails = await fx.Sql<string>($"select coalesce(string_agg(o::text, ' '), '') from notify.email_outbox o where o::text like '%{s.CourseTitle}%'");
            mails.ShouldNotBeEmpty();
            mails.ShouldNotContain("Таємна");
            foreach (var e in new[] { s.Trainer, s.WithAccount, s.NoAccount }) mails.ShouldNotContain(e.Person.LastName);
            (await Count("audit.change_log where changes::text like '%Таємна%'")).ShouldBe(0);
            await Tick(KyivAt(s.Day.AddDays(-1), 9, 0));
            (await Reminders(s.Event, "step <> 'cancelled'")).ShouldBe(0);
        });
    }

    [Fact]
    public async Task A_disabled_account_is_not_a_way_to_notify_and_the_active_one_wins()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 10);
            await fx.Exec($"update access.\"user\" set is_active = false where id = '{s.AccountUser.Id}'");
            var start = KyivAt(s.Day, 9, 0);
            await Tick(start.AddDays(-7));
            (await Reminders(s.Event, "step = 'd7' and status = 'skipped_no_user'")).ShouldBe(2);
            (await s.TrainerClient.GetJson($"{MyEvents}/{s.Event}"))["withoutAccount"]!.GetValue<int>().ShouldBe(2);

            // Повернувся з новим записом: старий, вимкнений, не перехоплює повідомлення.
            var (fresh, _) = await Account(s.WithAccount);
            await Tick(start.AddDays(-1));
            await Deliver();
            (await Inbox(fresh, s.Event, "%:d1:0")).ShouldBe(1);
            (await s.TrainerClient.GetJson($"{MyEvents}/{s.Event}"))["withoutAccount"]!.GetValue<int>().ShouldBe(1);
        });
    }

    [Fact]
    public async Task Enrolment_waiting_for_a_cancellation_does_not_get_into_the_cancelled_event()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 12);
            var late = await NewEmployee(w);
            await w.Admin.EnsureAntiforgery();
            await using var connection = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await using (var cmd = new Npgsql.NpgsqlCommand($"update develop.training_event set status = 'cancelled' where id = '{s.Event}'", connection, tx)) await cmd.ExecuteNonQueryAsync();
            var add = w.Admin.Post($"{Events}/{s.Event}/participants", new { personIds = new[] { late.Person.Id } });
            var remove = w.Admin.Delete($"{Events}/{s.Event}/participants/{s.WithAccount.Person.Id}");
            await Task.Delay(1500);
            add.IsCompleted.ShouldBeFalse("запис чекає на замок заходу");
            await tx.CommitAsync();
            (await add).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await remove).StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await Count($"develop.training_participant where event_id = '{s.Event}'")).ShouldBe(2);
        });
    }

    [Fact]
    public async Task Company_wide_event_is_moved_only_by_a_company_wide_admin()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 12);
            await fx.Exec($"update develop.training_event set enterprise_id = null where id = '{s.Event}'");
            var narrow = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, w.Dept.Id));
            (await narrow.GetJson($"{Events}/{s.Event}"))["manageable"]!.GetValue<bool>().ShouldBeFalse();
            (await narrow.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await narrow.Post($"{Events}/{s.Event}/reschedule", new { startsAt = KyivAt(s.Day.AddDays(1), 9, 0), endsAt = KyivAt(s.Day.AddDays(1), 13, 0) })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            var all = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.All, null));
            (await all.GetJson($"{Events}/{s.Event}"))["manageable"]!.GetValue<bool>().ShouldBeTrue();
            (await all.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        });
    }

    [Fact]
    public async Task Only_the_admin_moves_events_and_only_the_responsible_opens_my_event()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            var s = await Prepare(w, 12);
            var move = new { startsAt = KyivAt(s.Day.AddDays(1), 9, 0), endsAt = KyivAt(s.Day.AddDays(1), 13, 0) };
            var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
            foreach (var c in new[] { w.Manager, hrbp, s.TrainerClient })
            {
                (await c.Post($"{Events}/{s.Event}/reschedule", move)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                (await c.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }
            await using var foreignOrg = await OrgData.Create(fx);
            var foreignDept = await foreignOrg.Dept("Інше підприємство");
            var foreignAdmin = fx.ClientFor(await fx.CreateUser("learning_admin", ScopeKind.Subtree, foreignDept.Id));
            (await foreignAdmin.Post($"{Events}/{s.Event}/reschedule", move)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await foreignAdmin.Post($"{Events}/{s.Event}/cancel", new { reason = "x" })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            (await s.TrainerClient.Get($"{MyEvents}/{s.Event}")).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await s.TrainerClient.GetJson(MyEvents)).AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ShouldBe([s.Event]);
            foreach (var c in new[] { w.Admin, w.Manager, hrbp }) (await c.Get($"{MyEvents}/{s.Event}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await w.Manager.GetJson(MyEvents)).AsArray().ShouldBeEmpty();
        });
        await WithEvents(false, async () => (await w.Admin.Get(MyEvents)).StatusCode.ShouldBe(HttpStatusCode.NotFound));
    }
}
