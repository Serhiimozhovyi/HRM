using System.Globalization;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Налаштування строків, військового обліку й перевірки даних (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class HrControlSettings
{
    public const string Thresholds = "hr-deadlines.thresholds";
    public const string DefaultThresholds = "30,14,7";
    public const string DisabledKinds = "hr-deadlines.disabled-kinds";
    public const string ReservationSteps = "hr-military.reservation-steps";
    public const string DefaultReservationSteps = "60:task,30:repeat,14:manager,7:lead,0:expired";
    public const string EventLookbackDays = "hr-military.event-lookback-days";
    public const int DefaultEventLookbackDays = 30;

    public const string MaxFte = "hr-data-check.max-fte";
    public const decimal DefaultMaxFte = 1.0m;
    public const string DisabledRules = "hr-data-check.disabled-rules";
    public const string ReturnLookbackDays = "hr-data-check.return-lookback-days";
    public const int DefaultReturnLookbackDays = 30;
    public const string ReservationGraceDays = "hr-data-check.reservation-grace-days";
    public const int DefaultReservationGraceDays = 3;
    public const string FixDays = "hr-data-check.fix-days";
    public const int DefaultFixDays = 5;

    public const string DeleteMaxRows = "hr-military.delete-max-rows";
    public const int DefaultDeleteMaxRows = 50;
    public const string DeleteMaxPercent = "hr-military.delete-max-percent";
    public const int DefaultDeleteMaxPercent = 10;

    public const string TaskRetentionDays = "hr-control.task-retention-days";
    public const int DefaultTaskRetentionDays = 1095;
    public const string DeadlineRetentionDays = "hr-control.deadline-retention-days";
    public const int DefaultDeadlineRetentionDays = 400;
    public const string RunRetentionDays = "hr-control.run-retention-days";
    public const int DefaultRunRetentionDays = 90;
    public const string MilitaryRetentionDaysAfterExit = "hr-military.retention-days-after-exit";
    public const int DefaultMilitaryRetentionDaysAfterExit = 90;
    public const string MilitaryChangeRetentionDays = "hr-military.change-retention-days";
    public const int DefaultMilitaryChangeRetentionDays = 1095;
    public const string MilitaryImportRetentionDays = "hr-military.import-retention-days";
    public const int DefaultMilitaryImportRetentionDays = 365;

    /// <summary>Кадровик відкриває «Перевірити зараз» не частіше, ніж раз на стільки хвилин.</summary>
    public const int ManualRunPauseMinutes = 10;

    public static string ThresholdsFor(string kind) => $"hr-deadlines.thresholds.{kind}";
    public static string AudiencesFor(string kind) => $"hr-deadlines.audiences.{kind}";

    /// <summary>Адресати видів строку за замовчуванням (Q-91).</summary>
    public static IReadOnlyList<string> DefaultAudiences(string kind) => kind == TermEndKinds.TemporaryAllowanceEnd
        ? [DeadlineAudiences.Hr, DeadlineAudiences.Manager, DeadlineAudiences.Cnb]
        : [DeadlineAudiences.Hr, DeadlineAudiences.Manager];

    /// <summary>Усі налаштування зрізу: ключ → значення за замовчуванням (для міграції Settings і тестів сіду).</summary>
    public static IReadOnlyDictionary<string, string> Defaults() => new Dictionary<string, string>
    {
        [Thresholds] = DefaultThresholds, [DisabledKinds] = "", [ReservationSteps] = DefaultReservationSteps,
        [EventLookbackDays] = "30", [MaxFte] = "1.0", [DisabledRules] = "", [ReturnLookbackDays] = "30", [ReservationGraceDays] = "3", [FixDays] = "5",
        [DeleteMaxRows] = "50", [DeleteMaxPercent] = "10", [TaskRetentionDays] = "1095", [DeadlineRetentionDays] = "400", [RunRetentionDays] = "90",
        [MilitaryRetentionDaysAfterExit] = "90", [MilitaryChangeRetentionDays] = "1095", [MilitaryImportRetentionDays] = "365"
    };
}

/// <summary>Розбір пороговів: числа від 0 до 366, без повторів, за спаданням.</summary>
public static class ThresholdParser
{
    public const int Max = 366;

    /// <summary>
    /// Порожній текст — порожній список (повідомлення виду вимкнено), це допустиме значення. Некоректний — значення за замовчуванням
    /// (<paramref name="fallback"/>) і <see cref="ThresholdList.Valid"/> = false (джоба фіксує <c>bad_setting</c>).
    /// </summary>
    public static ThresholdList Parse(string? text, IReadOnlyList<int> fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return new ThresholdList([], true);
        var values = new List<int>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value > Max)
                return new ThresholdList(fallback, false);
            if (values.Count > 0 && value >= values[^1]) return new ThresholdList(fallback, false);
            values.Add(value);
        }
        return new ThresholdList(values, true);
    }

    public static readonly IReadOnlyList<int> DefaultThresholds = [30, 14, 7];
}

public sealed record ThresholdList(IReadOnlyList<int> Values, bool Valid);

/// <summary>Крок ланцюжка: поріг у днях, адресати (коди) і ознака «лише коли строк минув».</summary>
public sealed record ChainStep(int Threshold, IReadOnlyList<string> Audiences, bool RequiresOverdue = false);

/// <summary>Ланцюжок бронювання БВ-7 з налаштування (<c>60:task,30:repeat,14:manager,7:lead,0:expired</c>).</summary>
public static class ReservationChain
{
    public static readonly IReadOnlyList<string> Actions =
    [DeadlineAudiences.MilitaryTask, DeadlineAudiences.MilitaryRepeat, DeadlineAudiences.MilitaryManager, DeadlineAudiences.MilitaryLead, DeadlineAudiences.MilitaryExpired];

    public static IReadOnlyList<ChainStep> Default => Parse(HrControlSettings.DefaultReservationSteps).Steps;

    public static (IReadOnlyList<ChainStep> Steps, bool Valid) Parse(string? text)
    {
        var steps = new List<ChainStep>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(':', StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || !int.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out var threshold) || threshold > ThresholdParser.Max
                || !Actions.Contains(pair[1]) || (steps.Count > 0 && threshold >= steps[^1].Threshold))
                return (steps.Count == 0 && string.IsNullOrWhiteSpace(text) ? [] : DefaultSteps(), false);
            steps.Add(new ChainStep(threshold, [pair[1]], pair[1] == DeadlineAudiences.MilitaryExpired));
        }
        return (steps, true);
    }

    private static IReadOnlyList<ChainStep> DefaultSteps() =>
        [new(60, [DeadlineAudiences.MilitaryTask]), new(30, [DeadlineAudiences.MilitaryRepeat]), new(14, [DeadlineAudiences.MilitaryManager]),
         new(7, [DeadlineAudiences.MilitaryLead]), new(0, [DeadlineAudiences.MilitaryExpired], true)];
}

/// <summary>Вид строку: назва для екранів і повідомлень (без ПІБ) і область.</summary>
public static class DeadlineKinds
{
    public const string Reservation = "reservation_end";
    public const string Deferral = "deferral_end";

    public static string Name(string kind) => kind switch
    {
        TermEndKinds.ContractEnd => "строковий договір",
        TermEndKinds.ProbationEnd => "випробувальний термін",
        TermEndKinds.TemporaryAllowanceEnd => "тимчасова доплата",
        TermEndKinds.CombinationEnd => "суміщення",
        TermEndKinds.ActingEnd => "виконання обов'язків",
        TermEndKinds.TemporaryTransferEnd => "тимчасове переведення",
        TermEndKinds.MaternityLeaveEnd => "декретна відпустка",
        Reservation => "строк бронювання",
        Deferral => "строк відстрочки",
        _ => kind
    };

    public static readonly IReadOnlyList<string> All = [.. TermEndKinds.All, Reservation, Deferral];
}
