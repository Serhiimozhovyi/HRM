using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Settings.Application;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Modules;
using NSubstitute;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>TDD «API для UI, прогалини»: ручне нагадування виконавцям справи звільнення й перевірка значень налаштувань. Дані вигадані.</summary>
public class UiApiGapsTests
{
    private static ExitCase NewCase(Guid? leaver = null) =>
        ExitCase.Create(ExitSources.Manual, null, Guid.NewGuid(), Guid.NewGuid(), "Вигаданий Працівник", leaver ?? Guid.NewGuid(), Guid.NewGuid(), "Відділ",
            Guid.NewGuid(), "Посада", Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 20), null, null);

    // ---- Нагадування виконавцям ----

    [Fact]
    public void Reminding_stamps_the_time_and_raises_one_event_with_ids_only()
    {
        var c = NewCase();
        c.ClearEvents();
        var now = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
        var reminder = Guid.NewGuid();
        var target = new OffboardingReminderTarget(Guid.NewGuid(), AssigneeKinds.Role, "it_admin", null);

        c.RemindAssignees(now, reminder, [target]);

        c.LastRemindedAt.ShouldBe(now);
        var evt = c.IntegrationEvents.ShouldHaveSingleItem().ShouldBeOfType<OffboardingAssigneesReminded>();
        evt.CaseId.ShouldBe(c.Id);
        evt.ReminderId.ShouldBe(reminder);
        evt.Targets.ShouldBe([target]);
        // Подія несе лише id, роль і коди: ні ПІБ, ні причин.
        typeof(OffboardingAssigneesReminded).GetProperties().Select(p => p.PropertyType).ShouldAllBe(t => t != typeof(string));
    }

    [Fact]
    public void A_closed_case_cannot_be_reminded()
    {
        var c = NewCase();
        c.Cancel("Вигадана причина", DateTimeOffset.UtcNow);
        var ex = Should.Throw<AppException>(() => c.RemindAssignees(DateTimeOffset.UtcNow, Guid.NewGuid(), []));
        ex.Code.ShouldBe("case_closed");
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(6, 6)]
    [InlineData(500, 72)]
    public async Task The_cooldown_comes_from_settings_with_hard_bounds(int? configured, int expected)
    {
        var settings = Substitute.For<ISettings>();
        settings.Get(OffboardingSettings.RemindCooldownHours, OffboardingSettings.DefaultRemindCooldownHours, Arg.Any<CancellationToken>())
            .Returns(configured ?? OffboardingSettings.DefaultRemindCooldownHours);
        (await OffboardingSettings.ReadRemindCooldownHours(settings, CancellationToken.None)).ShouldBe(expected);
    }

    // ---- Значення налаштувань ----

    private static SettingDefinition Def(SettingValueType type, decimal? min = null, decimal? max = null, int maxLength = 500) =>
        new("test.key", "Вигадане", type, "1", min, max, maxLength);

    [Theory]
    [InlineData(SettingValueType.Int, "5", 5, 10, true)]
    [InlineData(SettingValueType.Int, "4", 5, 10, false)]
    [InlineData(SettingValueType.Int, "11", 5, 10, false)]
    [InlineData(SettingValueType.Int, "abc", null, null, false)]
    [InlineData(SettingValueType.Int, "1.5", null, null, false)]
    [InlineData(SettingValueType.Decimal, "0.6", 0, 1, true)]
    [InlineData(SettingValueType.Decimal, "1.1", 0, 1, false)]
    [InlineData(SettingValueType.Bool, "TRUE", null, null, true)]
    [InlineData(SettingValueType.Bool, "так", null, null, false)]
    [InlineData(SettingValueType.Time, "00:15", null, null, true)]
    [InlineData(SettingValueType.Time, "25:00", null, null, false)]
    [InlineData(SettingValueType.Time, "0:15", null, null, false)]
    [InlineData(SettingValueType.IntList, "30, 14,7", 1, 90, true)]
    [InlineData(SettingValueType.IntList, "30,0,7", 1, 90, false)]
    [InlineData(SettingValueType.IntList, "", 1, 90, false)]
    [InlineData(SettingValueType.IntList, "30;14", 1, 90, false)]
    [InlineData(SettingValueType.Text, "будь-що", null, null, true)]
    public void Values_are_checked_against_type_and_hard_bounds(SettingValueType type, string value, int? min, int? max, bool valid) =>
        (SettingValues.Validate(Def(type, min, max), value) is null).ShouldBe(valid);

    [Fact]
    public void Text_longer_than_the_limit_is_rejected_with_a_code()
    {
        var problem = SettingValues.Validate(Def(SettingValueType.Text, maxLength: 3), "довге");
        problem.ShouldNotBeNull().Code.ShouldBe("setting_too_long");
    }

    [Fact]
    public void Range_violations_have_distinct_codes()
    {
        SettingValues.Validate(Def(SettingValueType.Int, 5, 10), "4")!.Code.ShouldBe("setting_below_min");
        SettingValues.Validate(Def(SettingValueType.Int, 5, 10), "11")!.Code.ShouldBe("setting_above_max");
        SettingValues.Validate(Def(SettingValueType.Int, 5, 10), "x")!.Code.ShouldBe("setting_invalid_value");
    }

    [Theory]
    [InlineData(SettingValueType.Int, " 007 ", "7")]
    [InlineData(SettingValueType.Decimal, "0.60", "0.60")]
    [InlineData(SettingValueType.Bool, " TRUE", "true")]
    [InlineData(SettingValueType.IntList, "30, 14 ,7", "30,14,7")]
    [InlineData(SettingValueType.Time, "00:15", "00:15")]
    [InlineData(SettingValueType.Text, "  текст ", "текст")]
    public void Normalization_gives_the_canonical_form(SettingValueType type, string raw, string expected) =>
        SettingValues.Normalize(Def(type), raw).ShouldBe(expected);
}
