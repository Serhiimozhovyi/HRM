using ClosedXML.Excel;

namespace Hrm.IntegrationTests;

/// <summary>Збирає файл імпорту курсів і проходжень LMS. Лише вигадані дані.</summary>
public static class LmsWorkbook
{
    public sealed record CourseRow(string ExtRef, string Title, string Direction = "hard", string Format = "online", string Hours = "2", string Url = "", string Active = "так");

    public sealed record CompletionRow(string CourseExtRef, string Learner, string CompletedOn, string Score = "", string Hours = "");

    public static byte[] Build(IEnumerable<CourseRow>? courses, IEnumerable<CompletionRow>? completions)
    {
        using var wb = new XLWorkbook();
        if (courses is not null)
            Sheet(wb, "courses", ["ext_ref", "title", "direction", "format", "hours", "url", "active"],
                courses.Select(c => new[] { c.ExtRef, c.Title, c.Direction, c.Format, c.Hours, c.Url, c.Active }));
        if (completions is not null)
            Sheet(wb, "completions", ["course_ext_ref", "learner", "completed_on", "score", "hours"],
                completions.Select(c => new[] { c.CourseExtRef, c.Learner, c.CompletedOn, c.Score, c.Hours }));
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static string Csv(IEnumerable<CourseRow> courses) =>
        "ext_ref,title,direction,format,hours,url,active\n" + string.Join('\n', courses.Select(c => $"{c.ExtRef},\"{c.Title}\",{c.Direction},{c.Format},{c.Hours},{c.Url},{c.Active}")) + "\n";

    public static string Csv(IEnumerable<CompletionRow> rows) =>
        "course_ext_ref,learner,completed_on,score,hours\n" + string.Join('\n', rows.Select(c => $"{c.CourseExtRef},{c.Learner},{c.CompletedOn},{c.Score},{c.Hours}")) + "\n";

    private static void Sheet(XLWorkbook wb, string name, string[] headers, IEnumerable<string?[]> rows)
    {
        var ws = wb.AddWorksheet(name);
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++)
                if (!string.IsNullOrEmpty(row[c])) ws.Cell(r, c + 1).Value = row[c];
            r++;
        }
    }

    /// <summary>Зразок для deploy/local/samples: 12 курсів заглушки й проходження для E-001…E-007 з абсолютними датами.</summary>
    public static byte[] Sample()
    {
        var courses = Hrm.Modules.Development.Application.StubLmsData.Courses
            .Select(c => new CourseRow(c.ExtRef, c.Title, c.Direction, c.Format, c.Hours.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var completions = new List<CompletionRow>();
        var today = new DateOnly(2026, 12, 1);
        foreach (var i in Enumerable.Range(1, 7))
            foreach (var (course, date, score, hours) in Hrm.Modules.Development.Application.StubLmsData.CompletionsOf($"E-{i:000}", today))
                completions.Add(new CompletionRow(course, $"E-{i:000}", date.ToString("yyyy-MM-dd"), score.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    hours.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
        return Build(courses, completions);
    }
}
