using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Settings.Application;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Modules;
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
        // Подія несе лише id, дати й коди: ні ПІБ, ні назв пунктів, ні причин (рекурсивно, зокрема елементи колекцій).
        var strings = new List<string>();
        CollectStringFields(typeof(OffboardingAssigneesReminded), "", strings, []);
        strings.Order().ShouldBe(["Targets.AssigneeKind", "Targets.AssigneeRole"]);
    }

    private static readonly HashSet<Type> SafeScalars = [typeof(Guid), typeof(int), typeof(bool), typeof(DateTimeOffset), typeof(DateOnly)];

    /// <summary>Обходить властивості типу рекурсивно (вкладені записи, <c>T?</c>, елементи колекцій); дозволені лише <see cref="SafeScalars"/>, а рядки збирає (мають бути відомими кодами).</summary>
    private static void CollectStringFields(Type type, string path, List<string> strings, HashSet<Type> visiting)
    {
        if (!visiting.Add(type)) return;
        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                     .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract"))
        {
            var t = property.PropertyType;
            var name = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)) t = t.GetGenericArguments()[0];
            t = Nullable.GetUnderlyingType(t) ?? t;
            if (t == typeof(string)) strings.Add(name);
            else if (SafeScalars.Contains(t)) continue;
            else if (t.IsClass && t.Namespace?.StartsWith("Hrm.", StringComparison.Ordinal) == true) CollectStringFields(t, name, strings, visiting);
            else Assert.Fail($"{name}: тип {t} не дозволений у події (лише Guid, int, bool, DateTimeOffset, DateOnly, вкладені записи та коди-рядки)");
        }
        visiting.Remove(type);
    }

    [Fact]
    public void A_closed_case_cannot_be_reminded()
    {
        var c = NewCase();
        c.Cancel("Вигадана причина", DateTimeOffset.UtcNow);
        var ex = Should.Throw<AppException>(() => c.RemindAssignees(DateTimeOffset.UtcNow, Guid.NewGuid(), []));
        ex.Code.ShouldBe("case_closed");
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
    [InlineData(SettingValueType.Decimal, "1,000", null, null, false)]
    [InlineData(SettingValueType.Decimal, "1e3", null, null, false)]
    [InlineData(SettingValueType.Decimal, "1 000", null, null, false)]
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
    [InlineData(SettingValueType.Decimal, "0.60", "0.6")]
    [InlineData(SettingValueType.Decimal, " 007.50 ", "7.5")]
    [InlineData(SettingValueType.Decimal, "-0.0", "0")]
    [InlineData(SettingValueType.Decimal, "100", "100")]
    [InlineData(SettingValueType.Bool, " TRUE", "true")]
    [InlineData(SettingValueType.IntList, "30, 14 ,7", "30,14,7")]
    [InlineData(SettingValueType.Time, "00:15", "00:15")]
    [InlineData(SettingValueType.Text, "  текст ", "текст")]
    public void Normalization_gives_the_canonical_form(SettingValueType type, string raw, string expected) =>
        SettingValues.Normalize(Def(type), raw).ShouldBe(expected);

    [Fact]
    public void A_setting_without_its_own_permission_needs_the_technical_one()
    {
        Def(SettingValueType.Int).RequiredPermission.ShouldBe("settings.toggle.write");
        (Def(SettingValueType.Int) with { Permission = SettingDefinition.HrPolicyPermission }).RequiredPermission.ShouldBe("settings.setting.write");
    }
}
