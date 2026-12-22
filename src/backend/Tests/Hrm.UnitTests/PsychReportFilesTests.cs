using ClosedXML.Excel;
using Hrm.Modules.Psychology.Application;
using Shouldly;
using UglyToad.PdfPig;

namespace Hrm.UnitTests;

/// <summary>Файли звіту (TDD reporting-export §4): кирилиця, шапка, переноси сторінок, приховані клітинки. Дані вигадані.</summary>
public class PsychReportFilesTests
{
    private static ReportDto Report(int rows, string label = "Вигадане підприємство «Ґанок»", string profile = ReportProfiles.Service) =>
        new("consultations", "Психологічні консультації", profile, "month", new(2026, 11, 1), new(2026, 11, 30), 5, new DateTimeOffset(2026, 12, 1, 22, 30, 0, TimeSpan.Zero),
        [
            new("enterprises", "За підприємствами", "Підприємство", [new("count", "Консультації", "count"), new("share", "Частка звернень", "percent")],
                Enumerable.Range(1, rows).Select(i => new ReportRow($"r{i}", null, $"{label} {i}", [new(1234, false), new(null, true)])).ToList(), "Примітка розділу."),
            new("empty", "За темами", "Тема", [new("count", "Кількість", "count")], [], null)
        ]);

    [Fact]
    public void Pdf_has_cyrillic_text_a_header_and_the_table_head_on_every_page()
    {
        using var pdf = PdfDocument.Open(ReportFiles.Render("pdf", Report(80), "Вигадана Особа"));
        pdf.NumberOfPages.ShouldBeGreaterThan(1);
        var pages = pdf.GetPages().Select(p => p.Text.Replace(" ", "").Replace("\u00a0", "")).ToList();
        pages[0].ShouldContain("Конфіденційно.Агрегатибезперсональнихданих.");
        pages[0].ShouldContain("Сформовано2026-12-0200:30(Київ),ВигаданаОсоба.");
        pages[0].ShouldContain("<5");
        pages[0].ShouldContain("1234");
        for (var i = 0; i < pages.Count - 1; i++) pages[i].ShouldContain("Частказвернень");
        string.Concat(pages).ShouldContain("«Ґанок»80");
        string.Concat(pages).ShouldContain("Немаєданих");
    }

    [Theory]
    [InlineData("漢字 🙂\t\n назва")]
    [InlineData("ДужеДовгеСловоБезПробілівЯкеНеВміщуєтьсяВЖоднуКолонкуТаблиціІМаєПереноситисяПосимвольноДуже")]
    [InlineData("")]
    public void Unusual_names_do_not_break_the_files(string label)
    {
        ReportFiles.Render("pdf", Report(2, label), label).Length.ShouldBeGreaterThan(1000);
        ReportFiles.Render("xlsx", Report(2, label), label).Length.ShouldBeGreaterThan(1000);
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("xlsx")]
    public void A_very_long_name_is_cut_and_stays_on_the_page(string format)
    {
        foreach (var label in new[] { new string('Ж', 40_000), string.Concat(Enumerable.Repeat("слово ", 7_000)) })
        {
            var file = ReportFiles.Render(format, Report(3, label), label);
            if (format == "xlsx") continue;
            using var pdf = PdfDocument.Open(file);
            pdf.GetPages().SelectMany(p => p.Letters).ShouldAllBe(l => l.StartBaseLine.Y > 20 && l.EndBaseLine.X < 842);
        }
    }

    [Fact]
    public void Excel_keeps_numbers_hides_small_groups_and_does_not_run_formulas()
    {
        using var wb = new XLWorkbook(new MemoryStream(ReportFiles.Render("xlsx", Report(1, "=1+1"), "=2+2")));
        var ws = wb.Worksheet(1);
        ws.CellsUsed().ShouldAllBe(c => !c.HasFormula);
        var row = ws.RowsUsed().Single(r => r.Cell(1).GetString() == "=1+1 1");
        row.Cell(2).GetValue<int>().ShouldBe(1234);
        row.Cell(3).GetString().ShouldBe("< 5");

        using var own = new XLWorkbook(new MemoryStream(ReportFiles.Render("xlsx", Report(1, profile: ReportProfiles.Own), "Вигадана Особа")));
        own.Worksheet(1).CellsUsed().ShouldNotContain(c => c.GetString().Contains("< 5"));
    }
}
