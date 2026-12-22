using Hrm.Platform.Analytics;

namespace Hrm.Modules.ManagerCabinet.Application;

public static class RiskKinds
{
    public const string Turnover = "turnover";
    public const string Understaffing = "understaffing";
    public const string Burnout = "burnout";
}

/// <summary>Стан ризику й окремої ознаки.</summary>
public static class RiskStates
{
    public const string Fired = "fired";
    public const string Ok = "ok";

    /// <summary>Замала група: число не показується й на висновок не впливає.</summary>
    public const string Hidden = "hidden";

    /// <summary>Даних немає (джерело не завантажено, немає дозволу чи знімків).</summary>
    public const string NoData = "no_data";
}

public static class RiskSignals
{
    public const string TurnoverYear = "turnover_year";
    public const string TurnoverRecent = "turnover_recent";
    public const string UnderstaffedStreak = "understaffed_streak";
    public const string VacationBalance = "vacation_balance";
    public const string SickLeaves = "sick_leaves";
    public const string VacancyLevel = "vacancy_level";
    public const string Overtime = "overtime";
}

/// <summary>Пороги ризиків (Settings, ADR-0006).</summary>
public sealed record RiskThresholdsDto(
    int TurnoverPercent, int TurnoverRecentPercent, int TurnoverRecentMonths, int TurnoverMinExits, int UnderstaffedMonths, int StaffingMinPercent,
    int BalanceDays, int BalancePercent, int SickLeaves, int SickPercent, int VacantPercent, int BurnoutMinSignals, int MinGroup, int OvertimeHours, int OvertimePercent);

/// <summary>Числа одного підрозділу; null — даних немає. Лише власні працівники й ставки, без підпорядкованих.</summary>
public sealed record RiskFacts(
    decimal? AverageHeadcount, int Exits, int ExitsRecent, int StaffingMonths, int MonthsBelow, int Streak,
    decimal PlannedRate, decimal FilledFte, int? StrainPeople, int FrequentSick, int BalanceKnown, int BalanceAbove, int? OvertimePeople = null, int OvertimeAbove = 0);

/// <summary>
/// Правила HR-ризиків (БВ-7): чисті функції. Приховування — як у звітах: група менша за поріг або від 1 до «поріг − 1» людей з ознакою не показуються,
/// а висновок рахується лише з видимих ознак (інакше він сам відкрив би приховане).
/// </summary>
public static class RiskRules
{
    public static IReadOnlyList<RiskDto> Evaluate(RiskFacts f, RiskThresholdsDto t) => [Turnover(f, t), Understaffing(f, t), Burnout(f, t)];

    private static RiskDto Turnover(RiskFacts f, RiskThresholdsDto t)
    {
        RiskSignalDto Signal(string code, int exits, int threshold)
        {
            if (f.AverageHeadcount is not { } average) return new RiskSignalDto(code, RiskStates.NoData, null, threshold, null, null);
            if (average < t.MinGroup) return new RiskSignalDto(code, RiskStates.Hidden, null, threshold, null, null);
            var percent = Percent(exits, average);
            // Одне-два звільнення в невеликому відділі дають великий відсоток, але це не масова плинність.
            var state = percent >= threshold && exits >= t.TurnoverMinExits ? RiskStates.Fired : RiskStates.Ok;
            return new RiskSignalDto(code, state, percent, threshold, exits, average);
        }
        return Risk(RiskKinds.Turnover, 1,
            Signal(RiskSignals.TurnoverYear, f.Exits, t.TurnoverPercent), Signal(RiskSignals.TurnoverRecent, f.ExitsRecent, t.TurnoverRecentPercent));
    }

    private static RiskDto Understaffing(RiskFacts f, RiskThresholdsDto t) => Risk(RiskKinds.Understaffing, 1,
        f.StaffingMonths == 0
            ? new RiskSignalDto(RiskSignals.UnderstaffedStreak, RiskStates.NoData, null, t.UnderstaffedMonths, null, null)
            : new RiskSignalDto(RiskSignals.UnderstaffedStreak, f.Streak >= t.UnderstaffedMonths ? RiskStates.Fired : RiskStates.Ok, f.Streak, t.UnderstaffedMonths,
                f.MonthsBelow, f.StaffingMonths));

    private static RiskDto Burnout(RiskFacts f, RiskThresholdsDto t) => Risk(RiskKinds.Burnout, t.BurnoutMinSignals,
        People(RiskSignals.VacationBalance, f.BalanceAbove, f.StrainPeople is null ? null : f.BalanceKnown, t.BalancePercent, t.MinGroup),
        People(RiskSignals.SickLeaves, f.FrequentSick, f.StrainPeople, t.SickPercent, t.MinGroup),
        f.PlannedRate <= 0
            ? new RiskSignalDto(RiskSignals.VacancyLevel, RiskStates.NoData, null, t.VacantPercent, null, null)
            : Vacancy(Percent(Math.Max(0, f.PlannedRate - f.FilledFte), f.PlannedRate), f, t),
        // Табеля немає або його вимкнено (Q-325): «без даних», а не нуль.
        People(RiskSignals.Overtime, f.OvertimeAbove, f.OvertimePeople, t.OvertimePercent, t.MinGroup));

    private static RiskSignalDto Vacancy(decimal percent, RiskFacts f, RiskThresholdsDto t) =>
        new(RiskSignals.VacancyLevel, percent >= t.VacantPercent ? RiskStates.Fired : RiskStates.Ok, percent, t.VacantPercent, Math.Max(0, f.PlannedRate - f.FilledFte), f.PlannedRate);

    private static RiskSignalDto People(string code, int count, int? group, int threshold, int minGroup)
    {
        if (group is not { } of || of == 0) return new RiskSignalDto(code, RiskStates.NoData, null, threshold, null, null);
        if (SmallCellSuppression.Suppressed(of, minGroup) || (count > 0 && SmallCellSuppression.Suppressed(count, minGroup)))
            return new RiskSignalDto(code, RiskStates.Hidden, null, threshold, null, null);
        var percent = Percent(count, of);
        return new RiskSignalDto(code, count > 0 && percent >= threshold ? RiskStates.Fired : RiskStates.Ok, percent, threshold, count, of);
    }

    /// <summary>Спрацював, якщо вистачає видимих ознак; якщо прихованих чи відсутніх стільки, що висновок міг бути іншим, — так і кажемо.</summary>
    private static RiskDto Risk(string kind, int needed, params RiskSignalDto[] signals)
    {
        var fired = signals.Count(s => s.State == RiskStates.Fired);
        if (fired >= needed) return new RiskDto(kind, RiskStates.Fired, signals);
        // Без табеля понаднормові на висновок не впливають: про них сказано окремою приміткою.
        var open = signals.Where(s => s.Code != RiskSignals.Overtime || s.State != RiskStates.NoData).ToList();
        var hidden = open.Count(s => s.State == RiskStates.Hidden);
        var missing = open.Count(s => s.State == RiskStates.NoData);
        if (fired + hidden + missing < needed) return new RiskDto(kind, RiskStates.Ok, signals);
        return new RiskDto(kind, hidden > 0 ? RiskStates.Hidden : missing > 0 ? RiskStates.NoData : RiskStates.Ok, signals);
    }

    private static decimal Percent(decimal part, decimal whole) => whole <= 0 ? 0 : Math.Round(part / whole * 100m, 1, MidpointRounding.AwayFromZero);
}
