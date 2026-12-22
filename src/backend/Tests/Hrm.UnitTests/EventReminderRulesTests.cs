using Hrm.Modules.Development.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Розвиток персоналу, зріз 3 (ТЗ 8), PR 4: стани заходу й кроки нагадувань з наздоганянням. Дані вигадані.</summary>
public class EventReminderRulesTests
{
    private static readonly DateTimeOffset Start = new(2027, 3, 10, 7, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyList<EventReminderOffset> Steps = EventReminderRules.Parse("7d,1d,1h");

    private static (string? Send, string Skipped) Due(TimeSpan before, params string[] done)
    {
        var (send, skipped) = EventReminderRules.Due(Start, Start - before, Steps, done.ToHashSet());
        return (send, string.Join(",", skipped));
    }

    [Fact]
    public void Each_step_comes_exactly_at_its_offset()
    {
        Due(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1)).ShouldBe((null, ""));
        Due(TimeSpan.FromDays(7)).ShouldBe(("d7", ""));
        Due(TimeSpan.FromDays(3), "d7").ShouldBe((null, ""));
        Due(TimeSpan.FromDays(1), "d7").ShouldBe(("d1", ""));
        Due(TimeSpan.FromHours(1), "d7", "d1").ShouldBe(("h1", ""));
        Due(TimeSpan.FromMinutes(1), "d7", "d1", "h1").ShouldBe((null, ""));
    }

    [Fact]
    public void Only_the_nearest_step_is_sent_after_a_pause_and_none_after_the_start()
    {
        Due(TimeSpan.FromHours(5)).ShouldBe(("d1", "d7"));
        Due(TimeSpan.FromMinutes(30)).ShouldBe(("h1", "d1,d7"));
        Due(TimeSpan.FromMinutes(30), "h1").ShouldBe((null, "d1,d7"));
        Due(TimeSpan.Zero).ShouldBe((null, ""));
        Due(TimeSpan.FromHours(-1)).ShouldBe((null, ""));
    }

    [Fact]
    public void Unknown_settings_fall_back_to_the_default_steps()
    {
        EventReminderRules.Parse("1h, 7d, 7d, щось").Select(s => s.Step).ShouldBe(["d7", "h1"]);
        EventReminderRules.Parse("").Select(s => s.Step).ShouldBe(["d7", "d1", "h1"]);
        EventReminderRules.Parse(null).Count.ShouldBe(3);
    }

    private static TrainingEvent New() => TrainingEvent.Create(Guid.NewGuid(),
        new TrainingEventFields(null, Start, Start.AddHours(4), 4m, null, null, Guid.NewGuid(), null, 10, null));

    [Fact]
    public void State_machine_allows_only_the_designed_transitions()
    {
        var by = Guid.NewGuid();
        var e = New();
        e.Start(Start.AddMinutes(-1)).ShouldBeFalse();
        var moved = e.Reschedule(Start.AddDays(1), Start.AddDays(1).AddHours(3), 3m, "Вигадана причина", by, Start.AddDays(-2)).ShouldNotBeNull();
        (moved.OldStartsAt, moved.NewStartsAt).ShouldBe((Start, Start.AddDays(1)));
        (e.Status, e.RescheduleCount, e.StartsAt, e.DurationHours).ShouldBe(("planned", 1, Start.AddDays(1), 3m));

        e.Start(Start.AddDays(1)).ShouldBeTrue();
        e.Status.ShouldBe("in_progress");
        e.Start(Start.AddDays(2)).ShouldBeFalse();
        e.Reschedule(Start.AddDays(5), Start.AddDays(6), 3m, null, by, Start).ShouldBeNull("захід, що триває, не переноситься");
        e.Cancel("Вигадана причина").ShouldBeTrue();
        e.Status.ShouldBe("cancelled");

        e.Cancel("ще раз").ShouldBeFalse();
        e.Start(Start.AddDays(9)).ShouldBeFalse();
        e.Reschedule(Start.AddDays(5), Start.AddDays(6), 3m, null, by, Start).ShouldBeNull();
        e.CancelReason.ShouldBe("Вигадана причина");
    }
}
