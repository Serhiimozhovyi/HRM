using System.IO.Compression;
using System.Text;
using System.Xml;
using Hrm.Modules.Files.Contracts;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Hrm.Modules.Files.Application;

/// <summary>
/// PDF — PdfPig, DOCX — власний потоковий читач <c>word/document.xml</c>. Текст не зберігається: його віддають агентові з
/// пам'яті. Захист від шкідливих файлів: DOCX — межі кількості й розпакованого розміру записів ZIP і коефіцієнта стиснення
/// до відкриття, плюс жорстка межа фактично прочитаних байтів (заголовки ZIP можуть брехати); PDF — окремий потік із
/// жорстким таймаутом і обмеженою кількістю одночасних розборів. Таймаут чи перевищення меж = «тексту немає» (null).
/// </summary>
internal sealed class FileTextExtractor(IConfiguration configuration, ILogger<FileTextExtractor> log) : IFileTextExtractor
{
    public const int MaxChars = 200_000;
    private const int MaxPdfPages = 100;

    /// <summary>Розпакований розмір усіх записів DOCX.</summary>
    public const long MaxUncompressedBytes = 50L * 1024 * 1024;

    /// <summary>Розпакований / стиснений: звичайний DOCX — до ~20, ZIP-бомба — тисячі.</summary>
    public const double MaxCompressionRatio = 100;

    private const int MaxZipEntries = 1000;
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>Скільки PDF розбирається одночасно: «завислий» розбір після таймауту ще тримає місце, доки не завершиться.</summary>
    private static readonly SemaphoreSlim PdfSlots = new(2, 2);

    private TimeSpan Timeout => TimeSpan.FromMilliseconds(Math.Max(0, configuration.GetValue("Files:TextExtraction:TimeoutMs", 10_000)));

    public async Task<string?> Extract(Stream content, string fileName, string contentType, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        try
        {
            var text = extension switch
            {
                "pdf" => await Pdf(content, ct),
                "docx" => Docx(content, ct),
                _ => null
            };
            text = text?.Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text.Length > MaxChars ? text[..MaxChars] : text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Пошкоджений, захищений, завеликий файл чи таймаут: агент отримає сам файл. Текст винятку може містити вміст — лише тип.
            log.LogInformation("Текст файлу ({Extension}) не витягнуто: {Error}", extension, ex.GetType().Name);
            return null;
        }
    }

    private async Task<string?> Pdf(Stream content, CancellationToken ct)
    {
        var timeout = Timeout;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        if (!await PdfSlots.WaitAsync(timeout, ct)) throw new TimeoutException("Немає вільного місця для розбору PDF.");
        var buffer = new MemoryStream();
        try
        {
            await content.CopyToAsync(buffer, ct);
            buffer.Position = 0;
        }
        catch
        {
            PdfSlots.Release();
            throw;
        }
        // PdfPig синхронний і скасування між сторінками не перевіряє: розбір у пулі потоків, чекаємо не довше таймауту.
        // Після таймауту розбір доробляє в фоні й звільняє місце, а виклик одразу повертає «тексту немає».
        var work = Task.Run(() =>
        {
            try { return PdfText(buffer, cts.Token); }
            finally
            {
                buffer.Dispose();
                PdfSlots.Release();
            }
        }, CancellationToken.None);
        return await work.WaitAsync(timeout, ct);
    }

    private static string PdfText(Stream content, CancellationToken ct)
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

    private static string Docx(Stream content, CancellationToken ct)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        CheckArchive(zip);
        var entry = zip.GetEntry(MainDocumentPath(zip)) ?? zip.GetEntry("word/document.xml");
        if (entry is null) return "";

        using var stream = new BoundedReadStream(entry.Open(), MaxUncompressedBytes);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 0, IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        var text = new StringBuilder();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NamespaceURI != WordNamespace) continue;
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "t":
                        if (!reader.IsEmptyElement) text.Append(reader.ReadElementContentAsString());
                        break;
                    case "tab":
                        text.Append('\t');
                        break;
                    case "br" or "cr":
                        text.Append('\n');
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "p")
                text.Append('\n');
            if (text.Length > MaxChars) break;
        }
        return text.ToString();
    }

    /// <summary>Межі за центральним каталогом ZIP — до розпакування: кількість записів, сумарний розмір і стиснення.</summary>
    internal static void CheckArchive(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxZipEntries) throw new InvalidDataException("Забагато записів у DOCX.");
        long uncompressed = 0, compressed = 0;
        foreach (var entry in zip.Entries)
        {
            uncompressed += entry.Length;
            compressed += entry.CompressedLength;
        }
        if (uncompressed > MaxUncompressedBytes) throw new InvalidDataException("DOCX завеликий після розпакування.");
        if (uncompressed > 1024 * 1024 && uncompressed > MaxCompressionRatio * Math.Max(1, compressed))
            throw new InvalidDataException("Підозріло високий коефіцієнт стиснення DOCX.");
    }

    /// <summary>Шлях основного документа з <c>_rels/.rels</c> (зазвичай <c>word/document.xml</c>).</summary>
    private static string MainDocumentPath(ZipArchive zip)
    {
        const string fallback = "word/document.xml";
        var rels = zip.GetEntry("_rels/.rels");
        if (rels is null || rels.Length > 64 * 1024) return fallback;
        using var stream = new BoundedReadStream(rels.Open(), 64 * 1024);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        while (reader.Read())
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship"
                && reader.GetAttribute("Type")?.EndsWith("/officeDocument", StringComparison.Ordinal) == true
                && reader.GetAttribute("Target") is { Length: > 0 } target)
                return target.TrimStart('/');
        return fallback;
    }

    /// <summary>Потік, що обривається на межі фактично прочитаних байтів (розмір у заголовку ZIP може бути неправдивим).</summary>
    private sealed class BoundedReadStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            _read += n;
            if (_read > max) throw new InvalidDataException("Перевищено межу розпакованого розміру.");
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
