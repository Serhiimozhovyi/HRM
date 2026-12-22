using Hrm.Modules.Development.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>ТЗ 8, PR 5: строк виправлення факту й інструктажу; факт кінцевого стану; призначення після виправлення.</summary>
public class FactRulesTests
{
    [Theory]
    [InlineData("2026-12-01", "2027-01-31")]
    [InlineData("2026-12-31", "2027-01-31")]
    [InlineData("2026-01-31", "2026-02-28")]
    public void Records_stay_editable_till_the_end_of_the_next_month(string on, string until)
    {
        var date = DateOnly.Parse(on, System.Globalization.CultureInfo.InvariantCulture);
        var last = DateOnly.Parse(until, System.Globalization.CultureInfo.InvariantCulture);
        FactRules.EditableUntil(date).ShouldBe(last);
        FactRules.Editable(date, last).ShouldBeTrue();
        FactRules.Editable(date, last.AddDays(1)).ShouldBeFalse();
    }

    [Fact]
    public void Cancelled_event_has_no_fact()
    {
        var now = DateTimeOffset.UtcNow;
        var e = TrainingEvent.Create(Guid.NewGuid(), new TrainingEventFields(null, now, now.AddHours(1), 1, null, null, Guid.NewGuid(), null, 1, null));
        e.Cancel("вигадана причина");
        e.SetFact(DateOnly.FromDateTime(now.Date), 1, Guid.NewGuid(), now).ShouldBeFalse();
        e.Status.ShouldBe(TrainingEventStatuses.Cancelled);
    }

    [Theory]
    [InlineData(false, "assigned")]
    [InlineData(true, "cancelled")]
    public void Reopened_assignment_is_active_again_unless_replaced(bool replaced, string status)
    {
        var a = Assignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), null, "mandatory", "manual", null, null, DateTimeOffset.UtcNow, null, EnrolStatuses.NotNeeded);
        a.Complete(new DateOnly(2026, 12, 1), CompletionSources.Event, Guid.NewGuid());
        a.Reopen(replaced, lmsCourse: false, DateTimeOffset.UtcNow);
        a.Status.ShouldBe(status);
        a.CompletionId.ShouldBeNull();
        a.CompletedOn.ShouldBeNull();
    }
}
