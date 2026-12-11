using Hrm.Modules.Recruiting.Infrastructure;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>
/// Період «створено» за календарними днями Києва. Відносні періоди рахуються в момент запиту (<c>TimeProvider</c>), межі
/// <c>from</c>/<c>to</c> включні: верхня межа повертається як початок наступної доби.
/// </summary>
public static class CreatedRange
{
    public static readonly IReadOnlyList<string> Relative = ["today", "this_week", "last_7_days", "this_month", "last_30_days"];

    public static (DateOnly From, DateOnly To) Days(string relative, DateTimeOffset now)
    {
        var today = KyivCalendar.DateOf(now);
        return relative switch
        {
            "today" => (today, today),
            "this_week" => WeekOf(today),
            "last_7_days" => (today.AddDays(-6), today),
            "this_month" => (new DateOnly(today.Year, today.Month, 1), new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1)),
            "last_30_days" => (today.AddDays(-29), today),
            _ => throw new ArgumentOutOfRangeException(nameof(relative), relative, "Невідомий відносний період.")
        };
    }

    /// <summary>Тиждень з понеділка до неділі.</summary>
    private static (DateOnly, DateOnly) WeekOf(DateOnly day)
    {
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        return (monday, monday.AddDays(6));
    }

    /// <summary>Межі в UTC: <c>from</c> включно, <c>toExclusive</c> — початок доби після <c>to</c>.</summary>
    public static (DateTimeOffset? From, DateTimeOffset? ToExclusive) Resolve(DateRangeFilter? range, DateTimeOffset now)
    {
        if (range is null) return (null, null);
        if (range.Relative is { } relative)
        {
            var (from, to) = Days(relative, now);
            return (KyivCalendar.StartOf(from), KyivCalendar.StartOf(to.AddDays(1)));
        }
        return (range.From is { } f ? KyivCalendar.StartOf(f) : null, range.To is { } t ? KyivCalendar.StartOf(t.AddDays(1)) : null);
    }
}
