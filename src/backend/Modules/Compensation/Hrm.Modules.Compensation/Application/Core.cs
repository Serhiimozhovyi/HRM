using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Analytics;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Compensation.Application;

public static class Kyiv
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);

    public static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    public static DateOnly EndOf(DateOnly month) => month.AddMonths(1).AddDays(-1);
}

/// <summary>Налаштування Compensation (Settings, ADR-0006): значення за замовчуванням є в коді й у міграції Settings.</summary>
public static class CompSettingKeys
{
    public const string DeleteMaxPercent = "comp.delete-max-percent";
    public const int DefaultDeleteMaxPercent = 20;

    /// <summary>Ретенція знімків окладів і замінених діапазонів (місяці, Q-164); через API не редагується.</summary>
    public const string RetentionMonths = "comp.salary-retention-months";
    public const int DefaultRetentionMonths = 60;

    /// <summary>Від скількох днів відсутність довга: спільне з HR-метриками Reports налаштування.</summary>
    public const string LongAbsenceDays = "reports.long-absence-days";
    public const int DefaultLongAbsenceDays = 30;

    /// <summary>Журнал імпортів зберігається 365 днів.</summary>
    public const int ImportRetentionDays = 365;
}

public sealed record CompConfig(int MinGroup, int CloseDay, int DeleteMaxPercent, int RetentionMonths, int LongAbsenceDays);

internal sealed class CompSettings(ISettings settings, ILogger<CompSettings> log)
{
    public async Task<CompConfig> Read(CancellationToken ct) => new(
        await AnalyticsSettings.ReadMinGroup(settings, ct),
        await AnalyticsSettings.ReadMonthCloseDay(settings, ct),
        await Int(CompSettingKeys.DeleteMaxPercent, CompSettingKeys.DefaultDeleteMaxPercent, 0, 100, ct),
        await Int(CompSettingKeys.RetentionMonths, CompSettingKeys.DefaultRetentionMonths, 13, 240, ct),
        await Int(CompSettingKeys.LongAbsenceDays, CompSettingKeys.DefaultLongAbsenceDays, 1, 365, ct));

    private async Task<int> Int(string key, int fallback, int min, int max, CancellationToken ct)
    {
        int value;
        try { value = await settings.Get(key, fallback, ct); }
        catch (FormatException) { Warn(key); return fallback; }
        if (value >= min && value <= max) return value;
        Warn(key);
        return fallback;
    }

    private void Warn(string key) => log.LogWarning("Некоректне налаштування {Key}: використано значення за замовчуванням", key);
}

internal static class CompGate
{
    /// <summary>Діапазони, знімок і API окладів працюють лише з тоглами <c>comp</c> і <c>comp.salary</c>.</summary>
    public static async Task<bool> IsOn(IFeatureToggles toggles, CancellationToken ct) =>
        await toggles.IsEnabled(CompensationFeatureKeys.Module, ct) && await toggles.IsEnabled(CompensationFeatureKeys.Salary, ct);

    /// <summary>Контроль ФОП: тогли <c>comp</c> і <c>comp.payroll</c>.</summary>
    public static async Task<bool> PayrollIsOn(IFeatureToggles toggles, CancellationToken ct) =>
        await toggles.IsEnabled(CompensationFeatureKeys.Module, ct) && await toggles.IsEnabled(CompensationFeatureKeys.Payroll, ct);
}

/// <summary>Підприємства, які користувач бачить на рівні підприємства за дозволом: область «все» (усі) або «підприємство». Піддерево не дає нічого.</summary>
internal sealed record EnterpriseAccess(bool All, IReadOnlySet<Guid> Ids)
{
    public bool Any => All || Ids.Count > 0;
    public bool Allows(Guid id) => All || Ids.Contains(id);
}

internal sealed class CompAccess(ICurrentUser user, IEmployeeDirectory employees)
{
    public Guid? Me => user.UserId;

    public async Task<EnterpriseAccess> Enterprises(string permission, CancellationToken ct)
    {
        var grants = user.Grants.Where(g => g.Permissions.Contains(permission)).ToList();
        if (grants.Any(g => g.Scope == ScopeKind.All)) return new EnterpriseAccess(true, new HashSet<Guid>());
        var roots = grants.Where(g => g.Scope == ScopeKind.Enterprise && g.RootDepartmentId is not null).Select(g => g.RootDepartmentId!.Value).ToHashSet();
        if (roots.Count == 0) return new EnterpriseAccess(false, new HashSet<Guid>());
        var enterprises = await employees.ListEnterprises(ct);
        return new EnterpriseAccess(false, enterprises.Where(e => e.DepartmentIds.Any(roots.Contains)).Select(e => e.Id).ToHashSet());
    }
}
