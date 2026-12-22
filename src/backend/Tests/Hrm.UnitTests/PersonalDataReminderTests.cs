using Hrm.Modules.HrAdmin.Domain;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Нагадування про зміну облікових даних (ТЗ 3 §19, Q-309): день прийому, річниця, вікно наздоганяння.</summary>
public class PersonalDataReminderTests
{
    [Theory]
    [InlineData("2026-12-22", "2026-12-22", "2026-12-22")]
    [InlineData("2026-12-15", "2026-12-22", "2026-12-15")]
    [InlineData("2026-12-14", "2026-12-22", null)]
    [InlineData("2026-12-23", "2026-12-22", null)]
    [InlineData("2020-12-20", "2026-12-22", "2026-12-20")]
    [InlineData("2020-12-23", "2026-12-22", null)]
    [InlineData("2023-12-30", "2027-01-02", "2026-12-30")]
    [InlineData("2024-02-29", "2027-03-01", "2027-02-28")]
    [InlineData("2024-02-29", "2028-02-29", "2028-02-29")]
    public void Due_date_is_hire_day_or_anniversary_within_catch_up_window(string start, string today, string? expected) =>
        PersonalDataReminder.DueDate(DateOnly.Parse(start), DateOnly.Parse(today)).ShouldBe(expected is null ? null : DateOnly.Parse(expected));
}
