using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Hrm.Modules.Files.Contracts;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Hrm.Modules.Files.Application;

/// <summary>PDF — PdfPig, DOCX — OpenXml. Текст не зберігається: його віддають агентові з пам'яті.</summary>
internal sealed class FileTextExtractor : IFileTextExtractor
{
    public const int MaxChars = 200_000;
    private const int MaxPdfPages = 100;

    public Task<string?> Extract(Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        try
        {
            var text = extension switch
            {
                "pdf" => Pdf(content, ct),
                "docx" => Docx(content),
                _ => null
            };
            text = text?.Trim();
            return Task.FromResult(string.IsNullOrWhiteSpace(text) ? null : text.Length > MaxChars ? text[..MaxChars] : text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Пошкоджений або захищений файл: агент отримає сам файл.
            return Task.FromResult<string?>(null);
        }
    }

    private static string Pdf(Stream content, CancellationToken ct)
    {
        using var document = PdfDocument.Open(content);
        var text = new StringBuilder();
        foreach (var page in document.GetPages().Take(MaxPdfPages))
        {
            ct.ThrowIfCancellationRequested();
            // page.Text склеює рядки без розділювачів («ПетрівнаБухгалтерEmail»): зберігаємо переноси рядків, щоб агент розрізняв поля.
            text.AppendLine(ContentOrderTextExtractor.GetText(page));
            if (text.Length > MaxChars) break;
        }
        return text.ToString();
    }

    private static string Docx(Stream content)
    {
        using var document = WordprocessingDocument.Open(content, false);
        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null) return "";
        var text = new StringBuilder();
        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            text.AppendLine(paragraph.InnerText);
            if (text.Length > MaxChars) break;
        }
        return text.ToString();
    }
}
