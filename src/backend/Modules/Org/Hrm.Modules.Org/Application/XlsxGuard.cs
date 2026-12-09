using System.IO.Compression;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Application;

/// <summary>Перевірка xlsx (zip) до розбору ClosedXML: захист від zip-бомб і надто великих книг.</summary>
public static class XlsxGuard
{
    public const int MaxEntries = 200;
    public const long MaxUncompressedBytes = 100L * 1024 * 1024;
    public const long MaxEntryRatio = 100;
    public const int MaxRowsPerSheet = 50_000;

    public static void Check(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > MaxEntries) throw TooBig();
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > MaxUncompressedBytes) throw TooBig();
                if (entry.Length > 1024 && entry.Length / Math.Max(entry.CompressedLength, 1) > MaxEntryRatio) throw TooBig();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or NotSupportedException)
        {
            throw new AppException("org_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).", 400);
        }
        finally
        {
            if (stream.CanSeek) stream.Position = 0;
        }
    }

    private static AppException TooBig() =>
        new("org_import_unsafe_file", "Файл виглядає як архів-бомба або перевищує дозволені розміри.", 400);
}
