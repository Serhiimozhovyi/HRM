using Hrm.Modules.Reports.Domain;
using Hrm.Platform.Analytics;
using Hrm.Platform.Features;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Reports.Application;

/// <summary>
/// Налаштування Reports (Settings, ADR-0006). Значення за замовчуванням є в коді й у міграції Settings; некоректне значення — значення за замовчуванням і
/// попередження в журнал з ключем (без значення).
/// </summary>
public static class ReportsSettingKeys
{
    public const string BackfillMonths = "reports.backfill-months";
    public const int DefaultBackfillMonths = 24;
    public const string RetentionMonths = "reports.snapshot-retention-months";
    public const int DefaultRetentionMonths = 60;
    public const string EarlyLeaveDays = "reports.early-leave-days";
    public const int DefaultEarlyLeaveDays = 90;
    /// <summary>Друге вікно ранньої плинності (ТЗ 5 §4: «у перші 3–6 місяців»).</summary>
    public const string EarlyLeaveDaysLong = "reports.early-leave-days-long";
    public const int DefaultEarlyLeaveDaysLong = 183;

    /// <summary>Квота бронювання, % військовозобов'язаних («припущення — підтвердити», Q-323).</summary>
    public const string MilitaryQuotaPct = "reports.military-quota-pct";
    public const int DefaultMilitaryQuotaPct = 50;
    public const string LongAbsenceDays = "reports.long-absence-days";
    public const int DefaultLongAbsenceDays = 30;
    public const string ExitCategoryMap = "reports.exit-category-map";
    public const string ExitBasisMap = "reports.exit-basis-map";
    public const string SensitiveDepths = "reports.sensitive-depths";
    public const string DefaultSensitiveDepths = "1,2";
    public const string MaxCells = "reports.max-cells";
    public const int DefaultMaxCells = 300;

    // Алерти (PR 2).
    public const string CriticalFunctions = "reports.critical-functions";
    public const string AlertStaffingMinPct = "reports.alert.staffing-min-pct";
    public const int DefaultAlertStaffingMinPct = 85;
    public const string AlertStaffingMinRate = "reports.alert.staffing-min-rate";
    public const int DefaultAlertStaffingMinRate = 5;
    public const string AlertEarlyTurnoverPct = "reports.alert.early-turnover-pct";
    public const int DefaultAlertEarlyTurnoverPct = 5;
    public const string AlertTurnoverDeltaPp = "reports.alert.turnover-delta-pp";
    public const int DefaultAlertTurnoverDeltaPp = 5;
    public const string AlertTurnoverMinHeadcount = "reports.alert.turnover-min-headcount";
    public const int DefaultAlertTurnoverMinHeadcount = 10;
    public const string AlertPayrollOverPct = "reports.alert.payroll-over-pct";
    public const int DefaultAlertPayrollOverPct = 0;
    public const string AlertDepartmentDepth = "reports.alert.department-depth";
    public const int DefaultAlertDepartmentDepth = 2;
    public const string AlertDisabled = "reports.alert.disabled";
    public const string AlertFixDays = "reports.alert.fix-days";
    public const int DefaultAlertFixDays = 14;

    /// <summary>Закриті алерти зберігаються 1095 днів.</summary>
    public const int ClosedAlertRetentionDays = 1095;

    /// <summary>Журнал побудов зберігається 365 днів (крім останнього рядка кожного місяця — стану місяця).</summary>
    public const int RunRetentionDays = 365;
}

public sealed record ReportsConfig(
    int MinGroup, int CloseDay, int BackfillMonths, int RetentionMonths, int EarlyLeaveDays, int LongAbsenceDays, ExitKindMaps Maps,
    IReadOnlyList<int> SensitiveDepths, int MaxCells, int EarlyLeaveDaysLong, int MilitaryQuotaPct, int StaffingMinPct);

/// <summary>Налаштування алертів: порожні критичні функції вимикають <c>staffing-critical</c> (Q-161).</summary>
public sealed record AlertConfig(
    AlertThresholds Thresholds, IReadOnlySet<string> CriticalFunctions, int DepartmentDepth, IReadOnlySet<string> Disabled, int FixDays);

internal sealed class ReportsSettings(ISettings settings, ILogger<ReportsSettings> log)
{
    public async Task<AlertConfig> ReadAlerts(CancellationToken ct)
    {
        var minGroup = await AnalyticsSettings.ReadMinGroup(settings, ct);
        var thresholds = new AlertThresholds(
            await Int(ReportsSettingKeys.AlertStaffingMinPct, ReportsSettingKeys.DefaultAlertStaffingMinPct, 1, 100, ct),
            await Int(ReportsSettingKeys.AlertStaffingMinRate, ReportsSettingKeys.DefaultAlertStaffingMinRate, 0, 100000, ct),
            await Int(ReportsSettingKeys.AlertEarlyTurnoverPct, ReportsSettingKeys.DefaultAlertEarlyTurnoverPct, 0, 100, ct),
            await Int(ReportsSettingKeys.AlertTurnoverDeltaPp, ReportsSettingKeys.DefaultAlertTurnoverDeltaPp, 0, 1000, ct),
            await Int(ReportsSettingKeys.AlertTurnoverMinHeadcount, ReportsSettingKeys.DefaultAlertTurnoverMinHeadcount, 1, 100000, ct),
            minGroup,
            await Int(ReportsSettingKeys.AlertPayrollOverPct, ReportsSettingKeys.DefaultAlertPayrollOverPct, 0, 1000, ct));
        return new AlertConfig(thresholds,
            AlertRules.ParseFunctions(await settings.Get(ReportsSettingKeys.CriticalFunctions, "", ct)),
            await Int(ReportsSettingKeys.AlertDepartmentDepth, ReportsSettingKeys.DefaultAlertDepartmentDepth, 1, 20, ct),
            AlertRules.ParseDisabled(await settings.Get(ReportsSettingKeys.AlertDisabled, "", ct)),
            await Int(ReportsSettingKeys.AlertFixDays, ReportsSettingKeys.DefaultAlertFixDays, 1, 365, ct));
    }

    public async Task<ReportsConfig> Read(CancellationToken ct)
    {
        var categoryMap = await settings.Get(ReportsSettingKeys.ExitCategoryMap, ExitKindMaps.DefaultCategoryMap, ct);
        var basisMap = await settings.Get(ReportsSettingKeys.ExitBasisMap, ExitKindMaps.DefaultBasisMap, ct);
        if (!ExitKindMaps.IsValid(categoryMap)) { Warn(ReportsSettingKeys.ExitCategoryMap); categoryMap = ExitKindMaps.DefaultCategoryMap; }
        if (!ExitKindMaps.IsValid(basisMap)) { Warn(ReportsSettingKeys.ExitBasisMap); basisMap = ExitKindMaps.DefaultBasisMap; }
        return new ReportsConfig(
            await AnalyticsSettings.ReadMinGroup(settings, ct),
            await AnalyticsSettings.ReadMonthCloseDay(settings, ct),
            await Int(ReportsSettingKeys.BackfillMonths, ReportsSettingKeys.DefaultBackfillMonths, 0, 60, ct),
            await Int(ReportsSettingKeys.RetentionMonths, ReportsSettingKeys.DefaultRetentionMonths, 13, 240, ct),
            await Int(ReportsSettingKeys.EarlyLeaveDays, ReportsSettingKeys.DefaultEarlyLeaveDays, 1, 365, ct),
            await Int(ReportsSettingKeys.LongAbsenceDays, ReportsSettingKeys.DefaultLongAbsenceDays, 1, 365, ct),
            new ExitKindMaps(categoryMap, basisMap),
            await Depths(ct),
            await Int(ReportsSettingKeys.MaxCells, ReportsSettingKeys.DefaultMaxCells, 1, 5000, ct),
            await Int(ReportsSettingKeys.EarlyLeaveDaysLong, ReportsSettingKeys.DefaultEarlyLeaveDaysLong, 1, 365, ct),
            await Int(ReportsSettingKeys.MilitaryQuotaPct, ReportsSettingKeys.DefaultMilitaryQuotaPct, 1, 100, ct),
            await Int(ReportsSettingKeys.AlertStaffingMinPct, ReportsSettingKeys.DefaultAlertStaffingMinPct, 1, 100, ct));
    }

    private async Task<int> Int(string key, int fallback, int min, int max, CancellationToken ct)
    {
        int value;
        try { value = await settings.Get(key, fallback, ct); }
        catch (FormatException) { Warn(key); return fallback; }
        if (value >= min && value <= max) return value;
        Warn(key);
        return fallback;
    }

    private async Task<IReadOnlyList<int>> Depths(CancellationToken ct)
    {
        var raw = await settings.Get(ReportsSettingKeys.SensitiveDepths, ReportsSettingKeys.DefaultSensitiveDepths, ct);
        var parts = (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var depths = new List<int>();
        foreach (var p in parts)
        {
            if (!int.TryParse(p, out var d) || d < 1 || d > 20) { Warn(ReportsSettingKeys.SensitiveDepths); return [1, 2]; }
            depths.Add(d);
        }
        if (depths.Count == 0) { Warn(ReportsSettingKeys.SensitiveDepths); return [1, 2]; }
        return depths.Distinct().Order().ToList();
    }

    private void Warn(string key) => log.LogWarning("Некоректне налаштування {Key}: використано значення за замовчуванням", key);
}
