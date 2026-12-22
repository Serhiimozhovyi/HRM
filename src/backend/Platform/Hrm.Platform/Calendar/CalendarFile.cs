using System.Globalization;
using System.Text;

namespace Hrm.Platform.Calendar;

/// <summary>Подія для файлу календаря. <c>Sequence</c> — номер зміни (null, якщо зміни не нумеруються), <c>Private</c> — подію позначено приватною.</summary>
public sealed record CalendarEntry(
    string Uid, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string Summary, string? Description = null, string? Location = null,
    int? Sequence = null, bool Cancelled = false, bool Private = false);

/// <summary>Файл календаря (RFC 5545) з однією подією для Outlook, Google Calendar чи Apple Calendar. Текст повністю задає модуль, що викликає.</summary>
public static class CalendarFile
{
    public const string ContentType = "text/calendar; charset=utf-8";

    public static string Build(CalendarEntry e, string product, DateTimeOffset now)
    {
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR", "VERSION:2.0", $"PRODID:-//AgriChain HRM//{product}//UK", "CALSCALE:GREGORIAN",
            $"METHOD:{(e.Cancelled ? "CANCEL" : "PUBLISH")}", "BEGIN:VEVENT", $"UID:{e.Uid}@hrm"
        };
        if (e.Sequence is { } sequence) lines.Add($"SEQUENCE:{sequence}");
        lines.AddRange([$"DTSTAMP:{Utc(now)}", $"DTSTART:{Utc(e.StartsAt)}", $"DTEND:{Utc(e.EndsAt)}", $"SUMMARY:{Escape(e.Summary)}"]);
        if (e.Location is not null) lines.Add($"LOCATION:{Escape(e.Location)}");
        if (e.Description is not null) lines.Add($"DESCRIPTION:{Escape(e.Description)}");
        if (e.Private) lines.Add("CLASS:PRIVATE");
        lines.AddRange([$"STATUS:{(e.Cancelled ? "CANCELLED" : "CONFIRMED")}", "END:VEVENT", "END:VCALENDAR"]);
        return string.Concat(lines.Select(l => Fold(l) + "\r\n"));
    }

    private static string Utc(DateTimeOffset at) => at.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");

    /// <summary>Рядок не довший за 75 байтів UTF-8; продовження починається з пробілу, символ не розривається.</summary>
    private static string Fold(string line)
    {
        var result = new StringBuilder();
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 74) { result.Append("\r\n "); bytes = 1; }
            result.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return result.ToString();
    }
}
