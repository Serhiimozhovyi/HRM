using System.Globalization;
using ClosedXML.Excel;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Application;

/// <summary>Рядок аркуша: значення за назвою колонки (без урахування регістру); <see cref="Has"/> — чи є колонка в заголовку.</summary>
internal sealed class SheetRow(int rowNumber, Dictionary<string, string> values)
{
    public int RowNumber { get; } = rowNumber;
    public string this[string column] => values.GetValueOrDefault(column, "");
    public bool Has(string column) => values.ContainsKey(column);
}

/// <summary>Читання аркушів xlsx для імпортів Org (оргструктура, відсутності): однакові ліміти й повідомлення про помилки файлу.</summary>
internal static class XlsxSheets
{
    /// <summary>Рядки аркуша як словник «заголовок → текст». Немає аркуша або обов'язкової колонки — помилка файлу (400).</summary>
    public static IEnumerable<SheetRow> Rows(XLWorkbook wb, string sheet, string[] required)
    {
        if (!wb.TryGetWorksheet(sheet, out var ws))
            throw new AppException("org_import_missing_sheet", $"У файлі немає аркуша «{sheet}».", 400);
        return Rows(ws, sheet, required);
    }

    public static IEnumerable<SheetRow> Rows(IXLWorksheet ws, string sheet, string[] required)
    {
        if ((ws.LastRowUsed()?.RowNumber() ?? 0) > XlsxGuard.MaxRowsPerSheet + 1)
            throw new AppException("org_import_too_many_rows",
                $"Аркуш «{sheet}» містить понад {XlsxGuard.MaxRowsPerSheet:N0} рядків.".Replace(',', ' '), 400);
        var headerRow = ws.Row(1);
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in headerRow.CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        var missing = required.Where(r => !columns.ContainsKey(r)).ToList();
        if (missing.Count > 0)
            throw new AppException("org_import_missing_column",
                $"На аркуші «{sheet}» немає колонок: {string.Join(", ", missing)}.", 400);

        foreach (var row in ws.RowsUsed().Where(r => r.RowNumber() > 1))
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, index) in columns) values[name] = row.Cell(index).GetFormattedString().Trim();
            yield return new SheetRow(row.RowNumber(), values);
        }
    }

    public static bool TryDecimal(string text, decimal? whenEmpty, out decimal? value)
    {
        if (text.Length == 0) { value = whenEmpty; return true; }
        var ok = decimal.TryParse(text.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed);
        value = ok ? parsed : null;
        return ok;
    }

    /// <summary>Дата РРРР-ММ-ДД, ДД.ММ.РРРР чи ISO з часом; порожній текст — <c>null</c> без помилки.</summary>
    public static bool TryDate(string text, out DateOnly? value)
    {
        value = null;
        if (text.Length == 0) return true;
        string[] formats = ["yyyy-MM-dd", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ss"];
        if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        value = DateOnly.FromDateTime(parsed);
        return true;
    }
}
