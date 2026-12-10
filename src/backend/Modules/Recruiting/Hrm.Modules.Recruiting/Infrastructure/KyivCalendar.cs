namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>Календарні дні за Києвом (вік вакансії, час закриття, строки вхідних дій): одна мірка для всіх метрик Recruiting у кабінеті.</summary>
internal static class KyivCalendar
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);

    /// <summary>Початок київської доби як момент часу (UTC).</summary>
    public static DateTimeOffset StartOf(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);
}
