using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Compensation.Domain;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Compensation.Application;

public sealed record RewardBatch(IReadOnlyList<RewardRow> Rows, IReadOnlyList<SalaryRangeError> Errors);

/// <summary>
/// Файл C&amp;B з преміями, страхуванням і пільгами по людині: <c>.xlsx</c> (аркуш <c>rewards</c>) або <c>.json</c> (масив у camelCase). Помилки файлу — 400
/// <c>comp_import_bad_file</c>; рядки, назви й суми не логуються.
/// </summary>
public static class RewardFiles
{
    public const string Sheet = "rewards";
    public static readonly string[] Columns = ["person_ext_ref", "year", "article", "name", "amount"];

    public static RewardBatch Read(Stream stream, string fileName, int currentYear) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".xlsx" => ReadXlsx(stream, currentYear),
        ".json" => ReadJson(stream, currentYear),
        _ => throw new AppException(SalaryRangeFiles.BadFile, "Очікується файл .xlsx чи .json.", StatusCodes.Status400BadRequest)
    };

    private static RewardBatch ReadXlsx(Stream stream, int currentYear)
    {
        SalaryRangeFiles.Guard(stream);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception) { throw SalaryRangeFiles.Bad("Файл не вдалося прочитати: очікується книга Excel (.xlsx)."); }
        using var _ = wb;
        if (!wb.TryGetWorksheet(Sheet, out var ws)) throw SalaryRangeFiles.Bad($"У файлі немає аркуша «{Sheet}».");
        if ((ws.LastRowUsed()?.RowNumber() ?? 0) > SalaryRangeFiles.MaxRows + 1) throw SalaryRangeFiles.Bad($"Аркуш «{Sheet}» містить понад {SalaryRangeFiles.MaxRows} рядків.");
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in ws.Row(1).CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        var missing = Columns.Where(c => !columns.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw SalaryRangeFiles.Bad($"На аркуші «{Sheet}» немає колонок: {string.Join(", ", missing)}.");
        return Parse(ws.RowsUsed().Where(r => r.RowNumber() > 1).Select(r => (r.RowNumber(), (Func<string, string>)(name => SalaryRangeFiles.Text(r.Cell(columns[name]))))), currentYear);
    }

    private static RewardBatch ReadJson(Stream stream, int currentYear)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException) { throw NotJson(); }
        using var _ = doc;
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.EnumerateArray().Any(i => i.ValueKind != JsonValueKind.Object)) throw NotJson();
        if (doc.RootElement.GetArrayLength() > SalaryRangeFiles.MaxRows) throw SalaryRangeFiles.Bad($"У файлі понад {SalaryRangeFiles.MaxRows} записів.");
        return Parse(doc.RootElement.EnumerateArray().Select((item, i) => (i + 1, (Func<string, string>)(name => PayrollFiles.Value(item, name)))), currentYear);
    }

    private static RewardBatch Parse(IEnumerable<(int Number, Func<string, string> Get)> source, int currentYear)
    {
        var rows = new List<RewardRow>();
        var errors = new List<SalaryRangeError>();
        foreach (var (number, get) in source)
        {
            var (row, error) = RewardRowRules.Parse(number, get("person_ext_ref"), get("year"), get("article"), get("name"), get("amount"), currentYear);
            if (row is null) errors.Add(new SalaryRangeError(number, get("person_ext_ref"), error!));
            else rows.Add(row);
        }
        if (rows.Count == 0 && errors.Count == 0) throw SalaryRangeFiles.Bad("Файл без жодного рядка.");
        return new RewardBatch(rows, errors);
    }

    /// <summary>Порожній шаблон з аркушем «довідка». Без сум і прикладів реальних даних.</summary>
    public static byte[] Template()
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet(Sheet);
        for (var i = 0; i < Columns.Length; i++) ws.Cell(1, i + 1).Value = Columns[i];
        var help = wb.AddWorksheet("довідка");
        string[][] lines =
        [
            ["поле", "опис"],
            ["person_ext_ref", "Код особи в 1С (як ext_ref працівника у файлі оргструктури). ПІБ не додавайте"],
            ["year", "Рік, РРРР"],
            ["article", "Стаття: bonus — премія, insurance — медичне страхування (ДМС), benefit — інша пільга"],
            ["name", "Назва для працівника, до 100 символів. Не пишіть діагнозів, видів лікування й родинних обставин"],
            ["amount", "Сума за рік, грн, до вирахування податків; більша за нуль"],
            ["", "Файл повністю замінює премії, страхування й пільги своїх років і підприємств. Якщо є хоч одна помилка, нічого не змінюється"],
            ["", "Уже надіслані повідомлення не змінюються, поки їх не надіслати ще раз"]
        ];
        for (var r = 0; r < lines.Length; r++)
            for (var c = 0; c < lines[r].Length; c++) help.Cell(r + 1, c + 1).Value = lines[r][c];
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static AppException NotJson() => SalaryRangeFiles.Bad("Файл не вдалося прочитати: очікується JSON-масив рядків.");
}
