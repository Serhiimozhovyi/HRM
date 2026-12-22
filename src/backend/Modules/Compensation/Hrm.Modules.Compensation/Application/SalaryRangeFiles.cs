using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Application;

/// <summary>Пакет діапазонів з адаптера: розібрані рядки й помилки розбору (номер рядка, ключ і код — без сум).</summary>
public sealed record SalaryRangeBatch(IReadOnlyList<SalaryRangeRow> Rows, IReadOnlyList<SalaryRangeError> Errors);

/// <summary>
/// Адаптер <c>file</c> порту діапазонів: книга <c>.xlsx</c> (аркуш <c>ranges</c>) або <c>.json</c> (масив у camelCase) від C&amp;B. Колонки:
/// <c>position_ext_ref</c> або <c>grade</c>, <c>enterprise_ext_ref</c> (необов'язкова), <c>valid_from</c>, <c>min</c>, <c>mid</c> (необов'язкова), <c>max</c>.
/// Невідомі колонки ігноруються. Помилки файлу — 400 <c>comp_import_bad_file</c> до першої зміни БД; помилки значень рядка — у пакеті (без сум). Рядки
/// файлу й суми не логуються.
/// </summary>
public static class SalaryRangeFiles
{
    public const string Sheet = "ranges";
    public const int MaxRows = 50_000;
    public const string BadFile = "comp_import_bad_file";

    public static readonly string[] Columns = ["position_ext_ref", "grade", "enterprise_ext_ref", "valid_from", "min", "mid", "max"];
    private static readonly string[] Required = ["valid_from", "min", "max"];

    public static SalaryRangeBatch ReadXlsx(Stream stream)
    {
        Guard(stream);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception) { throw Bad("Файл не вдалося прочитати: очікується книга Excel (.xlsx)."); }
        using var _ = wb;
        if (!wb.TryGetWorksheet(Sheet, out var ws)) throw Bad($"У файлі немає аркуша «{Sheet}».");
        if ((ws.LastRowUsed()?.RowNumber() ?? 0) > MaxRows + 1) throw Bad($"Аркуш «{Sheet}» містить понад {MaxRows} рядків.");
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in ws.Row(1).CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        var missing = Required.Where(c => !columns.ContainsKey(c)).ToList();
        if (!columns.ContainsKey("position_ext_ref") && !columns.ContainsKey("grade")) missing.Add("position_ext_ref або grade");
        if (missing.Count > 0) throw Bad($"На аркуші «{Sheet}» немає колонок: {string.Join(", ", missing)}.");

        var rows = new List<SalaryRangeRow>();
        var errors = new List<SalaryRangeError>();
        foreach (var row in ws.RowsUsed().Where(r => r.RowNumber() > 1))
        {
            string Get(string name) => columns.TryGetValue(name, out var index) ? Text(row.Cell(index)) : "";
            Add(rows, errors, row.RowNumber(), Get);
        }
        return Complete(rows, errors);
    }

    public static SalaryRangeBatch ReadJson(Stream stream)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException) { throw Bad("Файл не вдалося прочитати: очікується JSON-масив діапазонів."); }
        using var _ = doc;
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw Bad("Файл не вдалося прочитати: очікується JSON-масив діапазонів.");
        if (doc.RootElement.GetArrayLength() > MaxRows) throw Bad($"У файлі понад {MaxRows} записів.");
        var rows = new List<SalaryRangeRow>();
        var errors = new List<SalaryRangeError>();
        var n = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            n++;
            if (item.ValueKind != JsonValueKind.Object) { errors.Add(new SalaryRangeError(n, "", SalaryRangeErrorCodes.MissingKey)); continue; }
            string Get(string column)
            {
                var name = Camel(column);
                foreach (var p in item.EnumerateObject())
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, column, StringComparison.OrdinalIgnoreCase))
                        return p.Value.ValueKind switch
                        {
                            JsonValueKind.String => p.Value.GetString()?.Trim() ?? "",
                            JsonValueKind.Number => p.Value.GetRawText(),
                            JsonValueKind.Null => "",
                            _ => p.Value.ToString()
                        };
                return "";
            }
            Add(rows, errors, n, Get);
        }
        return Complete(rows, errors);
    }

    /// <summary>Шаблон для C&amp;B: аркуш <c>ranges</c> з колонками й аркуш <c>довідка</c> з описом полів. Без сум і прикладів реальних даних.</summary>
    public static byte[] Template()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(Sheet);
        for (var i = 0; i < Columns.Length; i++) ws.Cell(1, i + 1).Value = Columns[i];
        var help = wb.AddWorksheet("довідка");
        string[][] lines =
        [
            ["поле", "опис"],
            ["position_ext_ref", "Код посади в 1С (як у файлі оргструктури). Або grade — не обидва"],
            ["grade", "Грейд (замість посади). Діє для посад цього грейду, якщо діапазону самої посади немає"],
            ["enterprise_ext_ref", "Код підприємства в 1С; порожньо — загальний діапазон посади"],
            ["valid_from", "Дата початку дії, РРРР-ММ-ДД"],
            ["min", "Мінімум окладу за повну ставку, грн (більше 0)"],
            ["mid", "Середина (необов'язково): min ≤ mid ≤ max"],
            ["max", "Максимум, грн (менше 1 000 000 000)"],
            ["", "Файл повністю замінює діапазони джерела; спершу перевірте з dryRun=true"]
        ];
        for (var r = 0; r < lines.Length; r++)
            for (var c = 0; c < lines[r].Length; c++) help.Cell(r + 1, c + 1).Value = lines[r][c];
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    internal static string Camel(string column)
    {
        var parts = column.Split('_');
        return parts[0] + string.Concat(parts.Skip(1).Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private static void Add(List<SalaryRangeRow> rows, List<SalaryRangeError> errors, int rowNumber, Func<string, string> get)
    {
        var (parsed, error) = SalaryRangeRules.Parse(rowNumber, get("position_ext_ref"), get("grade"), get("enterprise_ext_ref"), get("valid_from"),
            get("min"), get("mid"), get("max"));
        if (parsed is null)
        {
            var key = get("position_ext_ref").Length > 0 ? get("position_ext_ref") : get("grade");
            errors.Add(new SalaryRangeError(rowNumber, key.Length > SalaryRangeRules.MaxKeyLength ? key[..SalaryRangeRules.MaxKeyLength] : key, error!));
            return;
        }
        rows.Add(parsed);
    }

    private static SalaryRangeBatch Complete(List<SalaryRangeRow> rows, List<SalaryRangeError> errors)
    {
        // Порожній файл — майже напевно помилка, а не «усі діапазони скасовано»: файл повністю замінює діапазони джерела.
        if (rows.Count == 0 && errors.Count == 0) throw Bad("Файл без жодного діапазону: його не застосовано (інакше було б видалено всі діапазони джерела).");
        return new SalaryRangeBatch(rows, errors);
    }

    internal static string Text(IXLCell cell)
    {
        if (cell.IsEmpty()) return "";
        return cell.DataType switch
        {
            XLDataType.DateTime => cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            XLDataType.Number => cell.GetDouble().ToString("0.##", CultureInfo.InvariantCulture),
            _ => cell.GetString().Trim()
        };
    }

    internal static AppException Bad(string message) => new(BadFile, message, StatusCodes.Status400BadRequest);

    internal static void Guard(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > 200) throw Unsafe();
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                total += entry.Length;
                if (total > 100L * 1024 * 1024) throw Unsafe();
                if (entry.Length > 1024 && entry.Length / Math.Max(entry.CompressedLength, 1) > 100) throw Unsafe();
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or NotSupportedException)
        {
            throw Bad("Файл не вдалося прочитати: очікується книга Excel (.xlsx).");
        }
        finally
        {
            if (stream.CanSeek) stream.Position = 0;
        }
    }

    private static AppException Unsafe() => Bad("Файл виглядає як архів-бомба або перевищує дозволені розміри.");
}
