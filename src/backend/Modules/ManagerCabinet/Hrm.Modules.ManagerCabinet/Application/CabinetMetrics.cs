namespace Hrm.Modules.ManagerCabinet.Application;

/// <summary>Налаштування кабінету (Settings, ADR-0006): значення за замовчуванням у коді дублюються міграцією Settings.</summary>
public static class ManagerCabinetSettings
{
    public const string ClosingMonths = "manager-cabinet.closing-months";
    public const int DefaultClosingMonths = 12;
    public const string TurnoverMonths = "manager-cabinet.turnover-months";
    public const int DefaultTurnoverMonths = 12;
    public const string EarlyLeaveDays = "manager-cabinet.early-leave-days";
    public const int DefaultEarlyLeaveDays = 183;
    public const string EarlyLeaveDaysShort = "manager-cabinet.early-leave-days-short";
    public const int DefaultEarlyLeaveDaysShort = 90;
    public const string UnderstaffedThresholdPct = "manager-cabinet.understaffed-threshold-pct";
    public const int DefaultUnderstaffedThresholdPct = 85;
    public const string InboxMaxPerSource = "manager-cabinet.inbox-max-per-source";
    public const int DefaultInboxMaxPerSource = 100;

    public const string AbsenceMaxRangeDays = "manager-cabinet.absence-max-range-days";
    public const int DefaultAbsenceMaxRangeDays = 93;
    public const string OverlapPct = "manager-cabinet.overlap-pct";
    public const int DefaultOverlapPct = 30;
    public const string OverlapMinGroup = "manager-cabinet.overlap-min-group";
    public const int DefaultOverlapMinGroup = 3;
    public const string DeadlineDays = "manager-cabinet.deadline-days";
    public const int DefaultDeadlineDays = 30;
    public const string LongAbsenceDays = "manager-cabinet.long-absence-days";
    public const int DefaultLongAbsenceDays = 30;
    public const string VacationBalanceWarnDays = "manager-cabinet.vacation-balance-warn-days";
    public const int DefaultVacationBalanceWarnDays = 28;
    public const string AbsenceStaleHours = "manager-cabinet.absence-stale-hours";
    public const int DefaultAbsenceStaleHours = 48;

    public const string NoAbsencesMessage = "Відсутності ще не завантажено. Їх завантажує кадровик в «Оргструктура → Імпорт»";

    public const string EmptyScopeMessage = "Область не налаштована, зверніться до адміністратора HRM";
}

/// <summary>Календарні дні за Києвом.</summary>
public static class KyivTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone).DateTime);

    public static DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);

    /// <summary>Початок доби за Києвом як момент часу (UTC).</summary>
    public static DateTimeOffset StartOf(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);
}

/// <summary>
/// Метрики поверх даних, які віддали модулі-власники (TDD «Визначення метрик»). Усе, що потребує сирих рядків (FTE, трудові
/// відносини, звільнення), рахує Org; тут — відхилення, відсотки, вік вакансій.
/// </summary>
public static class CabinetMetrics
{
    /// <summary>Відхилення: факт − план (від'ємне — нестача).</summary>
    public static decimal Deviation(decimal planned, decimal filled) => filled - planned;

    /// <summary>Укомплектованість, %: факт / план × 100, один знак; план 0 — null (UI показує «—»).</summary>
    public static decimal? FillPercent(decimal planned, decimal filled) =>
        planned <= 0 ? null : Math.Round(filled / planned * 100m, 1, MidpointRounding.AwayFromZero);

    /// <summary>Непокриті вакантні ставки: max(0, (план − факт) − ставок до закриття вакансій).</summary>
    public static decimal UncoveredVacantRates(decimal planned, decimal filled, decimal ratesToClose) =>
        Math.Max(0m, (planned - filled) - ratesToClose);

    /// <summary>
    /// Те саме, але лише коли штат і вакансії взято з однієї області (<paramref name="sameScope"/>): інакше (область вакансій вужча чи
    /// ширша за область кабінету) вакантні ставки й вакансії не порівнянні, і показник — <c>null</c>.
    /// </summary>
    public static decimal? UncoveredVacantRates(decimal planned, decimal filled, decimal ratesToClose, bool sameScope) =>
        sameScope ? UncoveredVacantRates(planned, filled, ratesToClose) : null;

    /// <summary>Значення налаштування в допустимих межах, інакше значення за замовчуванням (сміття в Settings не ламає кабінет).</summary>
    public static int InRange(int value, int min, int max, int fallback) => value >= min && value <= max ? value : fallback;

    /// <summary>Ставок до закриття: Σ (openings − hired), не менше нуля для кожної вакансії.</summary>
    public static decimal RatesToClose(IEnumerable<(int Openings, int Hired)> vacancies) =>
        vacancies.Sum(v => (decimal)Math.Max(0, v.Openings - v.Hired));

    /// <summary>Вік вакансії: D − opened_at у календарних днях за Києвом.</summary>
    public static int AgeDays(DateOnly today, DateTimeOffset openedAt) => Math.Max(0, today.DayNumber - KyivTime.DateOf(openedAt).DayNumber);

    public static decimal? Average(IReadOnlyCollection<int> values) =>
        values.Count == 0 ? null : Math.Round((decimal)values.Average(), 1, MidpointRounding.AwayFromZero);

    /// <summary>Скільки вакансій мають вік не менше кожного порога (≥ 60, ≥ 90).</summary>
    public static IReadOnlyList<(int Days, int Count)> OlderThan(IReadOnlyCollection<int> ages, IReadOnlyList<int> thresholds) =>
        thresholds.Select(t => (t, ages.Count(a => a >= t))).ToList();

    public static decimal? Years(DateOnly from, DateOnly to) =>
        to < from ? null : Math.Round((decimal)((to.DayNumber - from.DayNumber) / 365.25), 1, MidpointRounding.AwayFromZero);

    /// <summary>Підрозділ підсвічується, коли його укомплектованість нижча за поріг (план 0 не підсвічується).</summary>
    public static bool BelowThreshold(decimal? fillPercent, decimal thresholdPercent) => fillPercent is { } p && p < thresholdPercent;
}
