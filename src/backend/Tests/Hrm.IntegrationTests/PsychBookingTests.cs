using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class PsychBookingTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);

    [Fact]
    public async Task Parallel_booking_of_one_slot_gives_one_201_and_one_409()
    {
        var p = await _psych.NewPsychologist();
        var slot = await _psych.Slot(p, 72);
        var (_, a) = await _psych.NewEmployee();
        var (_, b) = await _psych.NewEmployee();

        var results = await Task.WhenAll(_psych.Book(a, slot), _psych.Book(b, slot));

        results.Select(r => (int)r.StatusCode).Order().ToList().ShouldBe([201, 409]);
        (await results.Single(r => r.StatusCode == HttpStatusCode.Conflict).Code()).ShouldBe("slot_taken");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.booking where slot_id = '{slot}' and status = 'booked'")).ShouldBe(1);
    }

    [Fact]
    public async Task Active_bookings_are_limited_also_under_parallel_requests_and_freed_by_cancelling()
    {
        var p = await _psych.NewPsychologist();
        var slots = new List<Guid>();
        for (var i = 0; i < 4; i++) slots.Add(await _psych.Slot(p, 96 + i));
        var (_, e) = await _psych.NewEmployee();

        var first = await _psych.BookOk(e, slots[0]);
        var parallel = await Task.WhenAll(_psych.Book(e, slots[1]), _psych.Book(e, slots[2]));
        parallel.Select(r => (int)r.StatusCode).Order().ToList().ShouldBe([201, 429]);
        (await parallel.Single(r => r.StatusCode == HttpStatusCode.TooManyRequests).Code()).ShouldBe("too_many_active");

        (await e.Post($"{PsychHarness.Base}/my/bookings/{first}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _psych.Book(e, slots[3])).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Booking_rules_lead_time_horizon_consent_format_and_foreign_records()
    {
        var p = await _psych.NewPsychologist();
        var soon = await _psych.Slot(p, 1);
        var far = await _psych.Slot(p, 24 * 40);
        var phoneOnly = await _psych.Slot(p, 130, formats: ["phone"]);
        var ok = await _psych.Slot(p, 140);
        var (_, e) = await _psych.NewEmployee();
        var (_, other) = await _psych.NewEmployee();

        var late = await _psych.Book(e, soon);
        late.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await late.Code()).ShouldBe("too_late");
        (await (await _psych.Book(e, far)).Code()).ShouldBe("outside_horizon");
        (await (await _psych.Book(e, ok, consent: 0)).Code()).ShouldBe("consent_required");
        (await (await _psych.Book(e, phoneOnly, "online")).Code()).ShouldBe("format_not_offered");
        (await _psych.Book(e, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var id = await _psych.BookOk(e, ok, "online", "x");
        // Чужий запис не видно й не скасувати: 404, а не 403.
        (await other.Post($"{PsychHarness.Base}/my/bookings/{id}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Post($"{PsychHarness.Base}/my/bookings/{id}/reschedule", new { slotId = ok })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await other.Read<JsonNode>(await other.Get($"{PsychHarness.Base}/my/bookings"))).AsArray().ShouldBeEmpty();
        (await e.Read<JsonNode>(await e.Get($"{PsychHarness.Base}/my/bookings"))).AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Free_slots_exclude_taken_ones_and_show_no_other_clients()
    {
        var p = await _psych.NewPsychologist();
        var taken = await _psych.Slot(p, 150);
        var free = await _psych.Slot(p, 151);
        var (_, a) = await _psych.NewEmployee();
        var (_, b) = await _psych.NewEmployee();
        await _psych.BookOk(a, taken);

        var slots = await b.Read<JsonNode>(await b.Get($"{PsychHarness.Base}/my/slots?staffId={p.StaffId}"));
        var ids = slots.AsArray().Select(s => s!["id"]!.GetValue<Guid>()).ToList();
        ids.ShouldContain(free);
        ids.ShouldNotContain(taken);
    }

    [Fact]
    public async Task Reschedule_cancels_the_old_booking_and_books_the_new_one_in_one_step()
    {
        var p = await _psych.NewPsychologist();
        var first = await _psych.Slot(p, 160);
        var second = await _psych.Slot(p, 161);
        var (_, e) = await _psych.NewEmployee();
        var old = await _psych.BookOk(e, first);

        (await e.Post($"{PsychHarness.Base}/my/bookings/{old}/reschedule", new { slotId = first })).StatusCode
            .ShouldBe(HttpStatusCode.UnprocessableEntity);
        var moved = await e.Read<JsonNode>(await e.Post($"{PsychHarness.Base}/my/bookings/{old}/reschedule", new { slotId = second }));

        moved["rescheduledFromId"]!.GetValue<Guid>().ShouldBe(old);
        moved["request"]!.GetValue<string>().ShouldBe(PsychHarness.RequestText);
        (await fx.Sql<string>($"select status as \"Value\" from psych.booking where id = '{old}'")).ShouldBe("cancelled_by_client");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.booking where slot_id = '{first}' and status = 'booked'")).ShouldBe(0);
    }

    [Fact]
    public async Task Calendar_file_is_neutral_own_only_and_keeps_its_uid_after_reschedule()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var (_, stranger) = await _psych.NewEmployee();
        var first = await _psych.BookOk(e, await _psych.Slot(p, 165));
        var url = $"{PsychHarness.Base}/my/bookings/{first}/calendar";
        (await p.Client.Put($"{PsychHarness.Base}/bookings/{first}/meeting-link", new { link = "https://meet.example.test/private" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var response = await e.Get(url);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/calendar");
        response.Content.Headers.ContentDisposition!.FileName.ShouldBe("zustrich.ics");
        var ics = (await response.Content.ReadAsStringAsync()).Replace("\r\n ", "");
        ics.ShouldContain("SUMMARY:Зустріч\r\n");
        ics.ShouldContain("CLASS:PRIVATE\r\n");
        ics.ShouldNotContain("сихолог", Case.Insensitive);
        ics.ShouldNotContain("psych", Case.Insensitive);
        foreach (var hidden in new[] { p.Name, user.Name, PsychHarness.RequestText, "meet.example.test", first.ToString() }) ics.ShouldNotContain(hidden);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.access_log where action = 'export' and staff_kind = 'client' and user_id is null and '{first}' = any(entity_ids)")).ShouldBe(1);

        (await stranger.Get(url)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var moved = await e.Read<JsonNode>(await e.Post($"{PsychHarness.Base}/my/bookings/{first}/reschedule", new { slotId = await _psych.Slot(p, 166) }));
        (await (await e.Get(url)).Code()).ShouldBe("booking_not_active");
        var second = (await (await e.Get($"{PsychHarness.Base}/my/bookings/{moved["id"]!.GetValue<Guid>()}/calendar")).Content.ReadAsStringAsync()).Replace("\r\n ", "");
        Line(second, "UID:").ShouldBe(Line(ics, "UID:"));
        Line(second, "DTSTART:").ShouldNotBe(Line(ics, "DTSTART:"));

        static string Line(string text, string prefix) => text.Split("\r\n").Single(l => l.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Schedule_pattern_slots_and_staff_actions()
    {
        var p = await _psych.NewPsychologist();
        var from = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(20);
        var pattern = await p.Client.Read<JsonNode>(await p.Client.Post($"{PsychHarness.Base}/slots/pattern",
            new { weekdays = new[] { 1, 2, 3, 4, 5, 6, 7 }, from, to = from.AddDays(1), times = new[] { "10:00", "11:00-12:50" }, durationMin = 50 }));
        pattern["created"]!.GetValue<int>().ShouldBe(6);
        var again = await p.Client.Read<JsonNode>(await p.Client.Post($"{PsychHarness.Base}/slots/pattern",
            new { weekdays = new[] { 1, 2, 3, 4, 5, 6, 7 }, from, to = from.AddDays(1), times = new[] { "10:00", "11:00-12:50" }, durationMin = 50 }));
        again["created"]!.GetValue<int>().ShouldBe(0);

        var slot = await _psych.Slot(p, 170);
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, slot);
        (await p.Client.Post($"{PsychHarness.Base}/slots", new { startsAt = DateTimeOffset.UtcNow.AddHours(170), endsAt = DateTimeOffset.UtcNow.AddHours(171) }))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await p.Client.Delete($"{PsychHarness.Base}/slots/{slot}")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var schedule = await p.Client.Read<JsonNode>(await p.Client.Get(
            $"{PsychHarness.Base}/schedule?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(160).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(180).ToString("O"))}"));
        schedule["items"]!.AsArray().Single(i => i!["slotId"]!.GetValue<Guid>() == slot)!["booking"]!["clientName"]!.GetValue<string>().ShouldBe(user.Name);

        (await p.Client.Put($"{PsychHarness.Base}/bookings/{booking}/meeting-link", new { link = "https://meet.example.test/room-fake" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var mine = (await e.Read<JsonNode>(await e.Get($"{PsychHarness.Base}/my/bookings"))).AsArray().Single();
        mine!["meetingLink"]!.GetValue<string>().ShouldBe("https://meet.example.test/room-fake");
        (await fx.Sql<string>($"select meeting_link_protected as \"Value\" from psych.booking where id = '{booking}'")).ShouldNotContain("meet.example.test");

        (await p.Client.Post($"{PsychHarness.Base}/bookings/{booking}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await fx.Sql<string>($"select status as \"Value\" from psych.booking where id = '{booking}'")).ShouldBe("cancelled_by_staff");
        // Чужий психолог не керує чужим розкладом.
        var stranger = await _psych.NewPsychologist();
        (await stranger.Client.Post($"{PsychHarness.Base}/bookings/{booking}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.Delete($"{PsychHarness.Base}/slots/{slot}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Signals_are_content_free_and_the_platform_outbox_never_sees_psych_events()
    {
        var p = await _psych.NewPsychologist();
        var slot = await _psych.Slot(p, 180);
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, slot, "online", PsychHarness.RequestText);

        (await _psych.DispatchPsych()).ShouldBeGreaterThan(0);
        (await _psych.Inbox(user.Id, booking, "created")).ShouldBe(1);
        (await _psych.Inbox(p.User.Id, booking, "created", PsychNotifier.StaffRecipient)).ShouldBe(1);
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, booking, "created")).ShouldBe(1);

        var text = await fx.Sql<string>($"select title || ' ' || body as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key = '{_psych.Key(booking, "created")}'");
        text.ShouldNotContain(PsychHarness.RequestText);
        text.ShouldNotContain(p.Name);
        text.ShouldNotContain(user.Name);
        (await fx.Sql<string>($"select template_code as \"Value\" from notify.inbox_item where user_id = '{user.Id}' and dedupe_key = '{_psych.Key(booking, "created")}'")).ShouldBe("care.booking-confirmed");

        (await e.Post($"{PsychHarness.Base}/my/bookings/{booking}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();
        (await _psych.Inbox(p.User.Id, booking, "cancelled", PsychNotifier.StaffRecipient)).ShouldBe(1);

        var other = await _psych.Slot(p, 181);
        var second = await _psych.BookOk(e, other);
        (await p.Client.Post($"{PsychHarness.Base}/bookings/{second}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, second, "cancelled")).ShouldBe(1);

        (await fx.Sql<int>("select count(*)::int as \"Value\" from platform.outbox_message where type like 'psych.%'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.outbox_message where payload->>'BookingId' = '{booking}'")).ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Reminders_are_sent_once_per_kind_and_skip_bookings_made_inside_the_window()
    {
        var p = await _psych.NewPsychologist();
        var slot = await _psych.Slot(p, 30);
        var lateSlot = await _psych.Slot(p, 20);
        var (user, e) = await _psych.NewEmployee();
        var booking = await _psych.BookOk(e, slot);
        var fresh = await _psych.BookOk(e, lateSlot);
        await fx.Exec($"update psych.booking set created_at = now() - interval '2 days', starts_at = now() + interval '23 hours' where id = '{booking}'");

        (await _psych.Jobs(j => j.RunReminders(CancellationToken.None))).ShouldBeGreaterThanOrEqualTo(1);
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, booking, "reminder-day")).ShouldBe(1);
        (await fx.Sql<bool>($"select reminded_day_at is null as \"Value\" from psych.booking where id = '{fresh}'")).ShouldBeTrue();

        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, booking, "reminder-day")).ShouldBe(1);
        (await _psych.Inbox(user.Id, booking, "reminder-2h")).ShouldBe(0);

        await fx.Exec($"update psych.booking set starts_at = now() + interval '100 minutes' where id = '{booking}'");
        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, booking, "reminder-2h")).ShouldBe(1);
        (await _psych.Inbox(user.Id, booking, "reminder-day")).ShouldBe(1);
        (await fx.Sql<string>($"select template_code as \"Value\" from notify.inbox_item where dedupe_key = '{_psych.Key(booking, "reminder-2h")}'")).ShouldBe("care.reminder");

        // Скасований запис нагадування не отримує.
        var (_, e2) = await _psych.NewEmployee();
        var cancelled = await _psych.BookOk(e2, await _psych.Slot(p, 60));
        (await e2.Post($"{PsychHarness.Base}/my/bookings/{cancelled}/cancel")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await fx.Exec($"update psych.booking set created_at = now() - interval '2 days', starts_at = now() + interval '23 hours' where id = '{cancelled}'");
        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        (await fx.Sql<bool>($"select reminded_day_at is null as \"Value\" from psych.booking where id = '{cancelled}'")).ShouldBeTrue();
    }

    [Fact]
    public async Task Psychologist_moves_a_booking_and_the_employee_gets_one_neutral_notice()
    {
        var p = await _psych.NewPsychologist();
        var stranger = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var (_, other) = await _psych.NewEmployee();
        var first = await _psych.Slot(p, 190);
        var free = await _psych.Slot(p, 191);
        var phoneOnly = await _psych.Slot(p, 192, formats: ["phone"]);
        var taken = await _psych.Slot(p, 193);
        var foreign = await _psych.Slot(stranger, 194);
        await _psych.BookOk(other, taken);
        var old = await _psych.BookOk(e, first);
        (await p.Client.Put($"{PsychHarness.Base}/bookings/{old}/meeting-link", new { link = "https://meet.example.test/move" })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();

        var url = $"{PsychHarness.Base}/bookings/{old}";
        (await stranger.Client.Get($"{url}/move-slots")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.Client.Post($"{url}/move", new { slotId = foreign })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await e.Post($"{url}/move", new { slotId = free })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var slots = (await p.Client.Read<JsonNode>(await p.Client.Get($"{url}/move-slots"))).AsArray().Select(s => s!["id"]!.GetValue<Guid>()).ToList();
        slots.ShouldBe([free]);
        (await (await p.Client.Post($"{url}/move", new { slotId = taken })).Code()).ShouldBe("slot_taken");
        (await (await p.Client.Post($"{url}/move", new { slotId = phoneOnly })).Code()).ShouldBe("format_not_offered");
        (await p.Client.Post($"{url}/move", new { slotId = foreign })).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await p.Client.Post($"{url}/move", new { slotId = free })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await (await p.Client.Post($"{url}/move", new { slotId = await _psych.Slot(p, 195) })).Code()).ShouldBe("booking_not_active");
        var mine = (await e.Read<JsonNode>(await e.Get($"{PsychHarness.Base}/my/bookings"))).AsArray().Single(b => b!["status"]!.GetValue<string>() == "booked")!;
        var moved = mine["id"]!.GetValue<Guid>();
        mine["request"]!.GetValue<string>().ShouldBe(PsychHarness.RequestText);
        mine["meetingLink"]!.GetValue<string>().ShouldBe("https://meet.example.test/move");

        await _psych.DispatchPsych();
        (await _psych.Inbox(user.Id, moved, "created")).ShouldBe(1);
        (await _psych.Inbox(user.Id, old, "cancelled")).ShouldBe(0);
        (await _psych.Inbox(p.User.Id, moved, "created", PsychNotifier.StaffRecipient)).ShouldBe(0);
        var text = await fx.Sql<string>($"select template_code || ' ' || title || ' ' || body as \"Value\" from notify.inbox_item where dedupe_key = '{_psych.Key(moved, "created")}'");
        text.ShouldStartWith("care.booking-rescheduled");
        foreach (var hidden in new[] { p.Name, user.Name, PsychHarness.RequestText, "сихолог" }) text.ShouldNotContain(hidden);

        // Головний переносить запис колеги: колега дізнається про старий і новий час.
        (await (await _psych.Lead()).Post($"{PsychHarness.Base}/bookings/{moved}/move", new { slotId = first })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await _psych.DispatchPsych();
        (await _psych.Inbox(p.User.Id, moved, "cancelled", PsychNotifier.StaffRecipient)).ShouldBe(1);
    }

    [Fact]
    public async Task Psychologist_gets_one_neutral_reminder_about_the_day()
    {
        var p = await _psych.NewPsychologist();
        var idle = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var a = await _psych.BookOk(e, await _psych.Slot(p, 200));
        var b = await _psych.BookOk(e, await _psych.Slot(p, 201));
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv).DateTime);
        // Час нагадування вже настав (00:00), обидва записи — сьогодні до півночі, один зроблено після часу нагадування.
        await fx.Exec("update settings.setting set value = '00:00' where key = 'psych.reminder.staff-time'");
        await fx.Exec($"update psych.booking set created_at = now() - interval '2 days', starts_at = now() + (((date_trunc('day', now() at time zone 'Europe/Kyiv') + interval '1 day') at time zone 'Europe/Kyiv') - now()) / 2 where id = '{a}'");
        await fx.Exec($"update psych.booking set starts_at = now() + (((date_trunc('day', now() at time zone 'Europe/Kyiv') + interval '1 day') at time zone 'Europe/Kyiv') - now()) / 3 where id = '{b}'");
        try
        {
            await _psych.Jobs(j => j.RunStaffDay(CancellationToken.None));
            await _psych.Jobs(j => j.RunStaffDay(CancellationToken.None));
        }
        finally { await fx.Exec("update settings.setting set value = '08:00' where key = 'psych.reminder.staff-time'"); }

        var key = _psych.Key(p.StaffId, $"staff-day-{today:yyyy-MM-dd}", PsychNotifier.StaffRecipient);
        (await _psych.Inbox(p.User.Id, key)).ShouldBe(1);
        (await _psych.Inbox(idle.User.Id, _psych.Key(idle.StaffId, $"staff-day-{today:yyyy-MM-dd}", PsychNotifier.StaffRecipient))).ShouldBe(0);
        var text = await fx.Sql<string>($"select title || ' ' || body as \"Value\" from notify.inbox_item where dedupe_key = '{key}'");
        text.ShouldContain(": 1. Перша о ");
        foreach (var hidden in new[] { user.Name, PsychHarness.RequestText, "сихолог", "онсультац" }) text.ShouldNotContain(hidden);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where dedupe_key = '{key}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Skipped_bookings_beyond_the_batch_do_not_starve_a_later_reminder()
    {
        var p = await _psych.NewPsychologist();
        var (user, e) = await _psych.NewEmployee();
        var skipped = await _psych.BookOk(e, await _psych.Slot(p, 30));
        var later = await _psych.BookOk(e, await _psych.Slot(p, 40));
        // Запис зроблено вже у вікні нагадування (5 хв тому), початок через ~година: ні «за день», ні «за 2 год» не йдуть.
        await fx.Exec($"update psych.booking set created_at = now() - interval '5 minutes', starts_at = now() + interval '1 hour' where id = '{skipped}'");
        await fx.Exec($"update psych.booking set created_at = now() - interval '2 days', starts_at = now() + interval '23 hours' where id = '{later}'");
        // Понад Batch (200) «пропущених» записів із раннім початком: кожен у власному слоті (один активний запис на слот).
        await fx.Exec($"""
            do $$
            declare s uuid; b uuid;
            begin
              for i in 1..205 loop
                s := gen_random_uuid(); b := gen_random_uuid();
                create temp table if not exists tmp_slot as select * from psych.slot limit 0;
                create temp table if not exists tmp_booking as select * from psych.booking limit 0;
                truncate tmp_slot, tmp_booking;
                insert into tmp_booking select * from psych.booking where id = '{skipped}';
                insert into tmp_slot select sl.* from psych.slot sl join psych.booking bk on bk.slot_id = sl.id where bk.id = '{skipped}';
                update tmp_slot set id = s, starts_at = now() + interval '3 days' + make_interval(hours => i), ends_at = now() + interval '3 days' + make_interval(hours => i, mins => 50);
                update tmp_booking set id = b, slot_id = s, starts_at = now() + interval '1 hour' - make_interval(secs => i);
                insert into psych.slot select * from tmp_slot;
                insert into psych.booking select * from tmp_booking;
              end loop;
            end $$;
            """);

        await _psych.Jobs(j => j.RunReminders(CancellationToken.None));
        await _psych.DispatchPsych();

        (await _psych.Inbox(user.Id, later, "reminder-day")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.booking where staff_id = '{p.StaffId}' and status = 'booked' and starts_at < now() + interval '2 hours' and (reminded_day_at is not null or reminded2h_at is not null)")).ShouldBe(0);
    }
}
