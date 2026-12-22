namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>Календарні дні за Києвом (вік вакансії, час закриття, строки вхідних дій): одна мірка для всіх метрик Recruiting у кабінеті.</summary>
internal static class KyivCalendar
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    public static DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Zone).DateTime);

    /// <summary>Хвилина <paramref name="minutes"/> від півночі київського дня як момент часу (UTC).</summary>
    public static DateTimeOffset At(DateOnly day, int minutes) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes), Zone), TimeSpan.Zero);

    /// <summary>«22.12.2026, 10:00–11:00» за Києвом.</summary>
    public static string Text(DateTimeOffset from, DateTimeOffset to) =>
        $"{TimeZoneInfo.ConvertTime(from, Zone):dd.MM.yyyy, HH:mm}–{TimeZoneInfo.ConvertTime(to, Zone):HH:mm}";

    /// <summary>Початок київської доби як момент часу (UTC).</summary>
    public static DateTimeOffset StartOf(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Zone), TimeSpan.Zero);
}
