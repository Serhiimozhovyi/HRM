using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Compensation.Domain;

namespace Hrm.Modules.Compensation.Application;

/// <summary>Пакет ФОП з адаптера: розібрані рядки й помилки розбору (аркуш, номер рядка, код — без сум).</summary>
public sealed record PayrollBatch(IReadOnlyList<PayrollRow> Rows, IReadOnlyList<PayrollRowError> Errors);

/// <summary>
/// Адаптер <c>file</c> порту ФОП: книга <c>.xlsx</c> з аркушами <c>budget</c> і <c>accruals</c> (одного може не бути) або <c>.json</c>
/// <c>{ "budget": […], "accruals": […] }</c> у camelCase. Нарахування — лише зведені: поіменних колонок немає, а кількість отримувачів обов'язкова.
/// Помилки файлу — 400 <c>comp_import_bad_file</c>; рядки й суми не логуються.
/// </summary>
public static class PayrollFiles
{
    public const string BudgetSheet = "budget";
    public const string AccrualSheet = "accruals";
    public const int MaxRows = 100_000;

    public static readonly string[] BudgetColumns = ["month", "department_ext_ref", "position_ext_ref", "article", "amount", "rate"];
    public static readonly string[] AccrualColumns = ["month", "department_ext_ref", "position_ext_ref", "article", "amount", "people"];

    private static readonly (string Sheet, string Kind, string[] Required)[] Sheets =
    [
        (BudgetSheet, PayrollKinds.Budget, ["month", "department_ext_ref", "article", "amount"]),
        (AccrualSheet, PayrollKinds.Accrual, ["month", "department_ext_ref", "article", "amount", "people"])
    ];

    public static PayrollBatch ReadXlsx(Stream stream, DateOnly current)
    {
        SalaryRangeFiles.Guard(stream);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception) { throw SalaryRangeFiles.Bad("Файл не вдалося прочитати: очікується книга Excel (.xlsx)."); }
        using var _ = wb;
        var rows = new List<PayrollRow>();
        var errors = new List<PayrollRowError>();
        var found = false;
        foreach (var (sheet, kind, required) in Sheets)
        {
            if (!wb.TryGetWorksheet(sheet, out var ws)) continue;
            found = true;
            if ((ws.LastRowUsed()?.RowNumber() ?? 0) > MaxRows + 1) throw SalaryRangeFiles.Bad($"Аркуш «{sheet}» містить понад {MaxRows} рядків.");
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cell in ws.Row(1).CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
            var missing = required.Where(c => !columns.ContainsKey(c)).ToList();
            if (missing.Count > 0) throw SalaryRangeFiles.Bad($"На аркуші «{sheet}» немає колонок: {string.Join(", ", missing)}.");
            foreach (var row in ws.RowsUsed().Where(r => r.RowNumber() > 1))
                Add(rows, errors, sheet, kind, row.RowNumber(), name => columns.TryGetValue(name, out var i) ? SalaryRangeFiles.Text(row.Cell(i)) : "", current);
        }
        if (!found) throw SalaryRangeFiles.Bad($"У файлі немає аркушів «{BudgetSheet}» і «{AccrualSheet}».");
        return Complete(rows, errors);
    }

    public static PayrollBatch ReadJson(Stream stream, DateOnly current)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException) { throw NotJson(); }
        using var _ = doc;
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw NotJson();
        var rows = new List<PayrollRow>();
        var errors = new List<PayrollRowError>();
        foreach (var (sheet, kind, _) in Sheets)
        {
            if (!doc.RootElement.TryGetProperty(sheet, out var list) || list.ValueKind == JsonValueKind.Null) continue;
            if (list.ValueKind != JsonValueKind.Array) throw NotJson();
            if (list.GetArrayLength() > MaxRows) throw SalaryRangeFiles.Bad($"У списку «{sheet}» понад {MaxRows} записів.");
            var n = 0;
            foreach (var item in list.EnumerateArray())
            {
                n++;
                if (item.ValueKind != JsonValueKind.Object) { errors.Add(new PayrollRowError(sheet, n, "", PayrollErrorCodes.MissingDepartment)); continue; }
                Add(rows, errors, sheet, kind, n, name => Value(item, name), current);
            }
        }
        return Complete(rows, errors);
    }

    /// <summary>Шаблон: аркуші <c>budget</c>, <c>accruals</c> з колонками й «довідка» з описом. Без сум і прикладів реальних даних.</summary>
    public static byte[] Template()
    {
        using var wb = new XLWorkbook();
        foreach (var (sheet, columns) in new[] { (BudgetSheet, BudgetColumns), (AccrualSheet, AccrualColumns) })
        {
            var ws = wb.AddWorksheet(sheet);
            for (var i = 0; i < columns.Length; i++) ws.Cell(1, i + 1).Value = columns[i];
        }
        var help = wb.AddWorksheet("довідка");
        string[][] lines =
        [
            ["поле", "опис"],
            ["month", "Місяць, РРРР-ММ"],
            ["department_ext_ref", "Код підрозділу в 1С (як у файлі оргструктури)"],
            ["position_ext_ref", "Код посади в 1С; порожньо — рядок на підрозділ загалом"],
            ["article", "Стаття: salary — оклад, bonus — премія, allowance — доплати й надбавки, overtime — понаднормові, vacation — відпускні, sick — лікарняні, other — інше"],
            ["amount", "Сума за місяць, грн. Бюджет — не від'ємна; нарахування можуть бути від'ємні (сторно)"],
            ["rate", "Лише budget, стаття salary: планова кількість ставок"],
            ["people", "Лише accruals: скільки різних людей отримали цю суму. ПІБ не додавайте"],
            ["", "Файл повністю замінює дані своїх місяців і підприємств (окремо бюджет, окремо нарахування). Якщо є хоч одна помилка, нічого не змінюється"]
        ];
        for (var r = 0; r < lines.Length; r++)
            for (var c = 0; c < lines[r].Length; c++) help.Cell(r + 1, c + 1).Value = lines[r][c];
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    internal static string Value(JsonElement item, string column)
    {
        var name = SalaryRangeFiles.Camel(column);
        foreach (var p in item.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, column, StringComparison.OrdinalIgnoreCase))
                return p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString()?.Trim() ?? "",
                    JsonValueKind.Null => "",
                    _ => p.Value.GetRawText()
                };
        return "";
    }

    private static void Add(List<PayrollRow> rows, List<PayrollRowError> errors, string sheet, string kind, int number, Func<string, string> get, DateOnly current)
    {
        var (row, error) = PayrollRowRules.Parse(kind, number, get("month"), get("department_ext_ref"), get("position_ext_ref"), get("article"), get("amount"), get("rate"),
            get("people"), current);
        if (row is null) errors.Add(new PayrollRowError(sheet, number, get("department_ext_ref"), error!));
        else rows.Add(row);
    }

    private static PayrollBatch Complete(List<PayrollRow> rows, List<PayrollRowError> errors)
    {
        if (rows.Count == 0 && errors.Count == 0) throw SalaryRangeFiles.Bad("Файл без жодного рядка бюджету чи нарахувань.");
        return new PayrollBatch(rows, errors);
    }

    private static Hrm.Platform.Domain.AppException NotJson() => SalaryRangeFiles.Bad("Файл не вдалося прочитати: очікується JSON {\"budget\": […], \"accruals\": […]}.");
}
