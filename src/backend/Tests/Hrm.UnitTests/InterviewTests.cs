using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Domain;
using Shouldly;

namespace Hrm.UnitTests;

public class InterviewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);   // вівторок, 10:00 за Києвом
    private static InterviewTerms Terms(int hours = 24) =>
        new(InterviewKinds.Hr, InterviewFormats.Online, " https://meet.example.test/1 ", " ", Now.AddHours(hours), Now.AddHours(hours + 1), true);

    [Fact]
    public void Slots_skip_past_time_weekends_busy_intervals_and_absences()
    {
        var tuesday = new DateOnly(2026, 12, 22);
        BusyInterval[] busy =
        [
            new(Guid.NewGuid(), Now.AddHours(1), Now.AddHours(2), false),                                            // 11:00–12:00
            new(Guid.NewGuid(), new(2026, 12, 22, 22, 0, 0, TimeSpan.Zero), new(2026, 12, 23, 22, 0, 0, TimeSpan.Zero), true)   // середа за Києвом
        ];
        var slots = InterviewSlots.Find(tuesday, 7, 60, 9, 18, Now, busy, 500);

        // Вівторок: 10:00 уже настав, 10:30 і 11:30 перетинаються з 11:00–12:00; перший вільний — 12:00 (10:00 UTC).
        slots[0].StartsAt.ShouldBe(Now.AddHours(2));
        slots.Where(s => s.StartsAt < new DateTimeOffset(2026, 12, 22, 22, 0, 0, TimeSpan.Zero)).Max(s => s.EndsAt).ShouldBe(new DateTimeOffset(2026, 12, 22, 16, 0, 0, TimeSpan.Zero));
        slots.ShouldNotContain(s => s.StartsAt >= new DateTimeOffset(2026, 12, 22, 22, 0, 0, TimeSpan.Zero) && s.StartsAt < new DateTimeOffset(2026, 12, 23, 22, 0, 0, TimeSpan.Zero));
        slots.ShouldNotContain(s => s.StartsAt.DayOfWeek == DayOfWeek.Saturday || s.StartsAt.DayOfWeek == DayOfWeek.Sunday);
        slots.ShouldContain(s => s.StartsAt == new DateTimeOffset(2026, 12, 24, 7, 0, 0, TimeSpan.Zero));   // четвер 09:00
    }

    [Fact]
    public void Move_grows_the_sequence_and_allows_a_new_reminder()
    {
        var i = Interview.Plan(Guid.NewGuid(), Terms(), null);
        i.Place.ShouldBe("https://meet.example.test/1");
        i.Note.ShouldBeNull();
        i.Remind(Now);
        i.Remind(Now);
        i.IntegrationEvents.OfType<InterviewReminder>().Count().ShouldBe(1);

        var removed = Guid.NewGuid();
        i.Move(Terms(48), [removed]);
        i.Sequence.ShouldBe(1);
        i.RemindedAt.ShouldBeNull();
        i.IntegrationEvents.OfType<InterviewChanged>().Last().RemovedUserIds.ShouldBe([removed]);
    }

    [Fact]
    public void Finished_interview_does_not_change_and_the_result_waits_for_the_start()
    {
        var i = Interview.Plan(Guid.NewGuid(), Terms(), null);
        Should.Throw<AppException>(() => i.Complete(true, Now)).Code.ShouldBe("interview_not_started");
        i.Complete(false, Now.AddHours(25));
        i.Status.ShouldBe(InterviewStatuses.NoShow);
        Should.Throw<AppException>(() => i.Cancel("пізно")).Code.ShouldBe("interview_not_planned");
        Should.Throw<AppException>(() => i.Move(Terms(), [])).Code.ShouldBe("interview_not_planned");
    }

    [Fact]
    public void Ics_escapes_text_and_folds_long_lines()
    {
        var dto = new InterviewDto(Guid.NewGuid(), Guid.NewGuid(), "Вигаданий Кандидат; тест", Guid.NewGuid(), new string('Ж', 80), "Відділ", "hr", "office",
            "Київ, вул. Вигадана, 1", null, Now, Now.AddHours(1), "planned", null, null, [new(Guid.NewGuid(), "Учасник")], true, true);
        var ics = InterviewIcs.Build(dto, 3, Now);

        ics.ShouldContain("DTSTART:20261222T080000Z\r\n");
        ics.ShouldContain("SEQUENCE:3\r\n");
        var unfolded = ics.Replace("\r\n ", "");
        unfolded.ShouldContain("LOCATION:Київ\\, вул. Вигадана\\, 1");
        unfolded.ShouldContain("Кандидат\\; тест");
        ics.Split("\r\n").ShouldAllBe(l => System.Text.Encoding.UTF8.GetByteCount(l) <= 75);
        unfolded.ShouldContain(new string('Ж', 80));
    }
}
