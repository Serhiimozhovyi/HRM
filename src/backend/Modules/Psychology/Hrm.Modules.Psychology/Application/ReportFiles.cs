using System.Collections.Concurrent;
using System.Globalization;
using ClosedXML.Excel;
using Hrm.Modules.Psychology.Domain;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace Hrm.Modules.Psychology.Application;

/// <summary>
/// Файли звіту (TDD reporting-export §4): рендерять готовий <see cref="ReportDto"/>, жодних запитів до даних. Прихована клітинка у файлі —
/// той самий підпис, що на екрані («&lt; порогу» або «—»), і ніколи не число чи примітка з числом.
/// </summary>
public static class ReportFiles
{
    public const string Xlsx = "xlsx";
    public const string Pdf = "pdf";

    private static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("uk-UA");
    private static readonly IReadOnlyDictionary<string, string> Profiles = new Dictionary<string, string>
    {
        [ReportProfiles.Hr] = "Підприємства в межах доступу", [ReportProfiles.Service] = "Уся служба", [ReportProfiles.Own] = "Власна діяльність"
    };

    /// <summary>Найдовша назва рядка у файлі: довша не вміститься на сторінку, а в клітинку Excel — не довше 32 767 символів.</summary>
    private const int MaxLabel = 300;

    public static byte[] Render(string format, ReportDto report, string author)
    {
        var fitted = report with { Sections = report.Sections.Select(s => s with { Rows = s.Rows.Select(r => r with { Label = Fit(r.Label), Group = r.Group is null ? null : Fit(r.Group) }).ToList() }).ToList() };
        return format == Pdf ? ToPdf(fitted, Fit(author)) : ToXlsx(fitted, Fit(author));
    }

    private static string Fit(string text) => text.Length <= MaxLabel ? text : text[..(MaxLabel - 1)] + "…";

    public static string ContentType(string format) => format == Pdf ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Шапка файлу: назва й період, гриф, хто й коли сформував, пояснення порогу.</summary>
    public static IReadOnlyList<string> Header(ReportDto r, string author)
    {
        var at = TimeZoneInfo.ConvertTime(r.GeneratedAt, BookingRules.Kyiv).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        List<string> lines =
        [
            $"{r.Title}: {r.From:yyyy-MM-dd} – {r.To:yyyy-MM-dd}",
            "Конфіденційно. Агрегати без персональних даних.",
            $"Обсяг: {Profiles[r.Profile]}. Сформовано {at} (Київ), {author}."
        ];
        if (r.Profile != ReportProfiles.Own) lines.Add($"Групи менше {r.MinGroup} осіб не показуються: замість чисел — «< {r.MinGroup}». Сусіднє число теж може бути приховане, щоб мале не вирахували.");
        return lines;
    }

    private static bool Grouped(ReportSection s) => s.Rows.Any(r => r.Group is not null);

    private static string HiddenText(ReportDto r, ReportColumn c) => r.Profile == ReportProfiles.Own && c.Kind != "score" ? "—" : $"< {r.MinGroup}";

    private static string Text(ReportDto r, ReportColumn c, ReportCell cell) => cell.Suppressed || cell.Value is not { } v ? HiddenText(r, c)
        : c.Kind == "percent" ? $"{Math.Round(v * 100, MidpointRounding.AwayFromZero)}%" : v.ToString("#,0.##", Uk);

    // ——— Excel ———

    private static byte[] ToXlsx(ReportDto r, string author)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Звіт");
        var row = 1;
        foreach (var line in Header(r, author)) ws.Cell(row++, 1).SetValue(line);
        ws.Cell(1, 1).Style.Font.SetBold().Font.SetFontSize(14);
        ws.Cell(2, 1).Style.Font.SetBold();
        foreach (var s in r.Sections)
        {
            row++;
            ws.Cell(row++, 1).SetValue(s.Title).Style.Font.SetBold().Font.SetFontSize(12);
            if (s.Rows.Count == 0) ws.Cell(row++, 1).SetValue("Немає даних");
            else
            {
                // Підприємство завжди в першій колонці, тож ширини колонок спільні для всіх розділів.
                var grouped = Grouped(s);
                var first = grouped ? 3 : 2;
                if (grouped) ws.Cell(row, 1).SetValue("Підприємство");
                ws.Cell(row, first - 1).SetValue(s.RowTitle);
                for (var i = 0; i < s.Columns.Count; i++) ws.Cell(row, first + i).SetValue(s.Columns[i].Title).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                ws.Range(row, 1, row, first + s.Columns.Count - 1).Style.Font.SetBold().Border.SetBottomBorder(XLBorderStyleValues.Thin).Alignment.SetWrapText();
                row++;
                foreach (var line in s.Rows)
                {
                    // SetValue з рядком пише текст, а не формулу: назви з БД не виконуються.
                    if (grouped) ws.Cell(row, 1).SetValue(line.Group ?? "");
                    ws.Cell(row, first - 1).SetValue(line.Label);
                    ws.Range(row, 1, row, first - 1).Style.Alignment.SetWrapText().Alignment.SetVertical(XLAlignmentVerticalValues.Top);
                    for (var i = 0; i < s.Columns.Count; i++)
                    {
                        var cell = ws.Cell(row, first + i);
                        if (line.Cells[i] is { Suppressed: false, Value: { } v })
                            cell.SetValue(s.Columns[i].Kind == "percent" ? Math.Round(v, 2, MidpointRounding.AwayFromZero) : v).Style.NumberFormat.SetFormat(s.Columns[i].Kind switch { "percent" => "0%", "hours" => "#,##0.0", "score" => "0.00", _ => "#,##0" });
                        else cell.SetValue(HiddenText(r, s.Columns[i])).Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                    }
                    row++;
                }
            }
            if (s.Note is not null) ws.Cell(row++, 1).SetValue(s.Note).Style.Font.SetItalic();
        }
        ws.Column(1).Width = 38;
        ws.Column(2).Width = 30;
        ws.Columns(3, 14).Width = 15;
        ws.PageSetup.PageOrientation = XLPageOrientation.Landscape;
        ws.PageSetup.FitToPages(1, 0);
        using var stream = new MemoryStream();
        wb.SaveAs(stream);
        return stream.ToArray();
    }

    // ——— PDF ———

    private const double PageWidth = 842, PageHeight = 595, Margin = 36, Bottom = 48, Size = 9, Line = 12;

    private static byte[] ToPdf(ReportDto r, string author)
    {
        using var doc = new PdfDocumentBuilder { ArchiveStandard = PdfAStandard.None };
        doc.DocumentInformation.Title = r.Title;
        doc.DocumentInformation.Producer = "HRM AgriChain";
        var canvas = new Canvas(doc, doc.AddTrueTypeFont(Font("LiberationSans-Regular.ttf")), doc.AddTrueTypeFont(Font("LiberationSans-Bold.ttf")));
        var header = Header(r, author);
        for (var i = 0; i < header.Count; i++) canvas.Paragraph(header[i], i < 2, i == 0 ? 14 : Size);
        foreach (var s in r.Sections)
        {
            canvas.Space(14, 4 * Line);
            canvas.Paragraph(s.Title, true, 11);
            if (s.Rows.Count == 0) canvas.Paragraph("Немає даних", false, Size);
            else Table(canvas, r, s);
            if (s.Note is not null) canvas.Paragraph(s.Note, false, 8);
        }
        return doc.Build();
    }

    private static void Table(Canvas canvas, ReportDto r, ReportSection s)
    {
        var grouped = Grouped(s);
        const double total = PageWidth - 2 * Margin;
        var labels = grouped ? 2 : 1;
        var number = Math.Min(110, (total - labels * 150) / s.Columns.Count);
        var label = Math.Min(260, (total - number * s.Columns.Count) / labels);
        List<double> widths = [.. Enumerable.Repeat(label, labels), .. Enumerable.Repeat(number, s.Columns.Count)];
        List<string> head = [.. grouped ? new[] { "Підприємство", s.RowTitle } : [s.RowTitle], .. s.Columns.Select(c => c.Title)];
        canvas.Row(head, widths, labels, true, null);
        foreach (var line in s.Rows)
            canvas.Row([.. grouped ? new[] { line.Group ?? "", line.Label } : [line.Label], .. line.Cells.Select((c, i) => Text(r, s.Columns[i], c))], widths, labels, false, head);
    }

    private static readonly ConcurrentDictionary<string, byte[]> Fonts = new();

    private static byte[] Font(string name) => Fonts.GetOrAdd(name, static n =>
    {
        using var stream = typeof(ReportFiles).Assembly.GetManifestResourceStream($"Hrm.Modules.Psychology.Assets.{n}") ?? throw new InvalidOperationException($"Немає шрифту {n}.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    });

    /// <summary>
    /// Рядки тексту згори вниз з переносом слів і сторінок. PdfPig тримає до 255 різних символів шрифту й кидає виняток на незнайомому, тому символи
    /// поза набором друкуються як «?».
    /// </summary>
    private sealed class Canvas(PdfDocumentBuilder doc, PdfDocumentBuilder.AddedFont regular, PdfDocumentBuilder.AddedFont bold)
    {
        private const string Extra = "Ґґ’‘“”„«»–—…№•·°×";
        private PdfPageBuilder? _page;
        private double _y;
        private int _number;

        private static string Clean(string text) => string.Concat(text.Select(c => c is >= ' ' and <= '~' or >= 'Ё' and <= 'џ' || Extra.Contains(c) ? c : char.IsWhiteSpace(c) ? ' ' : c == 'ʼ' ? '’' : '?'));

        private PdfPageBuilder Page(double height)
        {
            if (_page is not null && _y - height >= Bottom) return _page;
            _page = doc.AddPage(PageWidth, PageHeight);
            _y = PageHeight - Margin;
            _page.AddText($"Конфіденційно. Сторінка {++_number}", 8, new PdfPoint(Margin, 26), regular);
            return _page;
        }

        /// <summary>Відступ; якщо після нього не лишиться <paramref name="keep"/>, далі — нова сторінка (заголовок не відривається від таблиці).</summary>
        public void Space(double gap, double keep)
        {
            _y -= gap;
            if (_y - keep < Bottom) _page = null;
        }

        public void Paragraph(string text, bool strong, double size)
        {
            foreach (var line in Wrap(text, PageWidth - 2 * Margin, strong, size))
            {
                var page = Page(size + 4);
                _y -= size + 4;
                page.AddText(line, size, new PdfPoint(Margin, _y), strong ? bold : regular);
            }
        }

        public void Row(IReadOnlyList<string> cells, IReadOnlyList<double> widths, int labels, bool strong, IReadOnlyList<string>? head)
        {
            var lines = cells.Select((c, i) => Wrap(c, widths[i] - 8, strong, Size)).ToList();
            var height = lines.Max(l => l.Count) * Line + 4;
            var before = _page;
            var page = Page(height);
            if (before != page && head is not null)
            {
                Row(head, widths, labels, true, null);
                page = Page(height);
            }
            var x = Margin;
            for (var i = 0; i < cells.Count; i++)
            {
                for (var l = 0; l < lines[i].Count; l++)
                    if (lines[i][l].Length > 0)
                        page.AddText(lines[i][l], Size, new PdfPoint(i < labels ? x : x + widths[i] - 8 - Width(lines[i][l], strong, Size), _y - Line * (l + 1)), strong ? bold : regular);
                x += widths[i];
            }
            _y -= height;
            page.SetStrokeColor(200, 200, 200);
            page.DrawLine(new PdfPoint(Margin, _y), new PdfPoint(x - 8, _y), strong ? 1 : 0.5);
            page.ResetColor();
        }

        private double Width(string text, bool strong, double size) =>
            text.Length == 0 ? 0 : Letters(text, strong, size).Max();

        /// <summary>Права межа кожного символу рядка, зліва направо.</summary>
        private IEnumerable<double> Letters(string text, bool strong, double size) =>
            (_page ?? Page(0)).MeasureText(text, size, new PdfPoint(0, 0), strong ? bold : regular).Select(l => l.EndBaseLine.X);

        private List<string> Wrap(string text, double width, bool strong, double size)
        {
            var lines = new List<string>();
            var current = "";
            foreach (var word in Clean(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var rest = word;
                var joined = current.Length == 0 ? rest : $"{current} {rest}";
                if (Width(joined, strong, size) <= width) { current = joined; continue; }
                if (current.Length > 0) lines.Add(current);
                // Слово, довше за колонку, ділиться посимвольно.
                while (rest.Length > 1 && Width(rest, strong, size) > width)
                {
                    var n = Math.Max(1, Letters(rest, strong, size).TakeWhile(x => x <= width).Count());
                    lines.Add(rest[..n]);
                    rest = rest[n..];
                }
                current = rest;
            }
            lines.Add(current);
            return lines;
        }
    }
}
