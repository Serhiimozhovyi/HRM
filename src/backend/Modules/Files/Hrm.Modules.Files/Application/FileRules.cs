using System.IO.Compression;
using System.Text;

namespace Hrm.Modules.Files.Application;

/// <summary>Правила типів файлів: розширення з Settings, канонічний content type, перевірка сигнатури вмісту.</summary>
public static class FileRules
{
    public const long DefaultMaxBytes = 20L * 1024 * 1024;
    public const string DefaultAllowedExtensions = "pdf,doc,docx,rtf,odt,jpg,png";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = "application/pdf",
        ["doc"] = "application/msword",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["rtf"] = "application/rtf",
        ["odt"] = "application/vnd.oasis.opendocument.text",
        ["jpg"] = "image/jpeg",
        ["jpeg"] = "image/jpeg",
        ["png"] = "image/png"
    };

    private static readonly Dictionary<string, byte[][]> Signatures = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = [Encoding.ASCII.GetBytes("%PDF")],
        ["doc"] = [[0xD0, 0xCF, 0x11, 0xE0]],
        ["docx"] = [[0x50, 0x4B, 0x03, 0x04]],
        ["odt"] = [[0x50, 0x4B, 0x03, 0x04]],
        ["rtf"] = [Encoding.ASCII.GetBytes("{\\rtf")],
        ["jpg"] = [[0xFF, 0xD8, 0xFF]],
        ["jpeg"] = [[0xFF, 0xD8, 0xFF]],
        ["png"] = [[0x89, 0x50, 0x4E, 0x47]]
    };

    public static string ExtensionOf(string name) =>
        Path.GetExtension(name).TrimStart('.').ToLowerInvariant();

    public static ISet<string> ParseAllowed(string setting)
    {
        var set = setting.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.TrimStart('.').ToLowerInvariant()).ToHashSet();
        if (set.Contains("jpg")) set.Add("jpeg");
        return set;
    }

    /// <summary>Тип, який віддаємо клієнту: за розширенням, а не за заявленим клієнтом (захист від підміни).</summary>
    public static string? ContentTypeFor(string extension) => ContentTypes.GetValueOrDefault(extension);

    /// <summary>Перші байти мають відповідати розширенню: файл «.pdf» без %PDF відхиляється.</summary>
    public static bool MatchesSignature(string extension, ReadOnlySpan<byte> head)
    {
        if (!Signatures.TryGetValue(extension, out var options)) return false;
        foreach (var signature in options)
            if (head.Length >= signature.Length && head[..signature.Length].SequenceEqual(signature)) return true;
        return false;
    }

    /// <summary>Обов'язковий запис усередині zip-контейнера: docx — <c>[Content_Types].xml</c>, odt — <c>mimetype</c>.</summary>
    public static string? RequiredZipEntry(string extension) => extension switch
    {
        "docx" => "[Content_Types].xml",
        "odt" => "mimetype",
        _ => null
    };

    /// <summary>
    /// true, якщо вміст — справжній zip із потрібним записом (читається лише центральний каталог, без розпакування).
    /// Для розширень без вимоги завжди true.
    /// </summary>
    public static bool ContainerIsValid(string extension, Stream content)
    {
        if (RequiredZipEntry(extension) is not { } entry) return true;
        try
        {
            content.Position = 0;
            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            return zip.Entries.Any(e => string.Equals(e.FullName, entry, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
        {
            return false;
        }
        finally
        {
            content.Position = 0;
        }
    }

    /// <summary>Лише ім'я без каталогів і керівних символів, не довше 255.</summary>
    public static string SafeName(string name)
    {
        var onlyName = name.Replace('\\', '/').Split('/').Last();
        var cleaned = new string(onlyName.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "file";
        return cleaned.Length > 255 ? cleaned[^255..] : cleaned;
    }
}
