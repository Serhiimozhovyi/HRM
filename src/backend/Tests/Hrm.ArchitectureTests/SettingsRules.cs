using Hrm.Modules.Settings.Application;
using Hrm.Platform.Modules;
using Hrm.Platform.Web;
using Shouldly;

namespace Hrm.ArchitectureTests;

/// <summary>Налаштування, оголошені модулями для <c>POST /settings/batch</c>: ключі унікальні, значення за замовчуванням самі проходять перевірку.</summary>
public class SettingsRules
{
    private static List<SettingDefinition> All => ModuleCatalog.All.SelectMany(m => m.Settings).ToList();

    [Fact]
    public void Setting_definitions_have_unique_keys_with_a_module_prefix_and_a_title()
    {
        All.Count.ShouldBeGreaterThan(0);
        All.Select(d => d.Key).ShouldBeUnique();
        foreach (var d in All)
        {
            d.Key.ShouldContain(".", customMessage: $"{d.Key}: ключ має починатися з префікса модуля");
            d.Title.ShouldNotBeNullOrWhiteSpace(d.Key);
        }
    }

    [Fact]
    public void Every_default_value_passes_its_own_validation_and_bounds_are_ordered()
    {
        foreach (var d in All)
        {
            SettingValues.Validate(d, d.Default).ShouldBeNull($"{d.Key}: значення за замовчуванням «{d.Default}» не проходить власну перевірку");
            if (d.Min is { } min && d.Max is { } max) min.ShouldBeLessThanOrEqualTo(max, d.Key);
        }
    }

    [Fact]
    public void The_small_group_threshold_cannot_be_lowered_below_its_floor()
    {
        var d = All.Single(x => x.Key == "platform.analytics-min-group");
        d.Min.ShouldBe(5m);
        SettingValues.Validate(d, "4")!.Code.ShouldBe("setting_below_min");
    }

    [Fact]
    public void Retention_periods_are_not_editable_through_the_api_because_purging_is_irreversible()
    {
        All.Where(d => d.Key.Contains("retention", StringComparison.OrdinalIgnoreCase)).Select(d => d.Key).ShouldBeEmpty();
    }

    [Fact]
    public void A_setting_permission_is_registered_by_a_module_and_hr_policy_settings_do_not_use_the_it_permission()
    {
        var registered = ModuleCatalog.All.SelectMany(m => m.Permissions).Select(p => p.Code).ToHashSet();
        foreach (var d in All)
            registered.ShouldContain(d.RequiredPermission, $"{d.Key}: дозвіл не зареєстровано модулем");
        // Кадрова політика (звільнення, нагадування) змінюється дозволом кадровика, а не ІТ.
        foreach (var key in new[] { "platform.analytics-min-group", "offboarding.rehire-comment-required-on-no", "offboarding.remind-cooldown-hours",
                     "onboarding.remind-before-days", "onboarding.escalate-after-days", "onboarding.workplace-remind-days" })
            All.Single(d => d.Key == key).RequiredPermission.ShouldBe(SettingDefinition.HrPolicyPermission, key);
    }
}
