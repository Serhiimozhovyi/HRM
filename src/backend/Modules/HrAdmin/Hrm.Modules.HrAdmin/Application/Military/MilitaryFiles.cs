using System.IO.Compression;
using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Platform.Domain;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Ручний адаптер порту військового обліку: книга <c>.xlsx</c> (аркуш <c>military</c>) або <c>.json</c> (масив у camelCase). Звання, ВОС, номери
/// військових документів, підстава відстрочки й невідомі колонки ігноруються й не зберігаються (мінімізація, SDR-0001). Помилки файлу — 400 до першої зміни БД;
/// помилки значень рядка — у <see cref="MilitaryBatch.ParseErrors"/> (код і номер рядка, без значень).
/// </summary>
public static class MilitaryFiles
{
    public const string Sheet = "military";
    public const int MaxRows = 50_000;
    private static readonly string[] Required = ["ext_ref", "person_ext_ref", "registration_status", "service_status"];

    public static MilitaryBatch ReadXlsx(Stream stream)
    {
        Guard(stream);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception) { throw Bad("military_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx)."); }
        using var _ = wb;
        if (!wb.TryGetWorksheet(Sheet, out var ws)) throw Bad("military_import_missing_sheet", $"У файлі немає аркуша «{Sheet}».");
        if ((ws.LastRowUsed()?.RowNumber() ?? 0) > MaxRows + 1) throw Bad("military_import_too_many_rows", $"Аркуш «{Sheet}» містить понад {MaxRows} рядків.");
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in ws.Row(1).CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        var missing = Required.Where(c => !columns.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw Bad("military_import_missing_column", $"На аркуші «{Sheet}» немає колонок: {string.Join(", ", missing)}.");

        var rows = new List<MilitaryRow>();
        var errors = new List<MilitaryError>();
        foreach (var row in ws.RowsUsed().Where(r => r.RowNumber() > 1))
        {
            string Get(string name) => columns.TryGetValue(name, out var index) ? row.Cell(index).GetFormattedString().Trim() : "";
            Add(rows, errors, row.RowNumber(), Get("ext_ref"), Get("person_ext_ref"), Get("registration_status"), Get("service_status"), Get("reserved"),
                Get("reserved_from"), Get("reserved_until"), Get("mobilized_on"), Get("demobilized_on"), Get("tcc"), Get("reservation_ref"),
                columns.ContainsKey("deferred") ? Get("deferred") : null, Get("deferred_until"));
        }
        return Complete(rows, errors);
    }

    public static MilitaryBatch ReadJson(Stream stream)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(stream); }
        catch (JsonException) { throw Bad("military_import_bad_file", "Файл не вдалося прочитати: очікується JSON-масив записів."); }
        using var _ = doc;
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw Bad("military_import_bad_file", "Файл не вдалося прочитати: очікується JSON-масив записів.");
        if (doc.RootElement.GetArrayLength() > MaxRows) throw Bad("military_import_too_many_rows", $"У файлі понад {MaxRows} записів.");
        var rows = new List<MilitaryRow>();
        var errors = new List<MilitaryError>();
        var n = 0;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            n++;
            if (item.ValueKind != JsonValueKind.Object) { errors.Add(new MilitaryError(n, "", MilitaryErrorCodes.MissingExtRef)); continue; }
            string Get(string name)
            {
                foreach (var p in item.EnumerateObject())
                    if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                        return p.Value.ValueKind switch
                        {
                            JsonValueKind.String => p.Value.GetString()?.Trim() ?? "",
                            JsonValueKind.True => "true",
                            JsonValueKind.False => "false",
                            JsonValueKind.Null => "",
                            _ => p.Value.ToString()
                        };
                return "";
            }
            Add(rows, errors, n, Get("extRef"), Get("personExtRef"), Get("registrationStatus"), Get("serviceStatus"), Get("reserved"),
                Get("reservedFrom"), Get("reservedUntil"), Get("mobilizedOn"), Get("demobilizedOn"), Get("tcc"), Get("reservationRef"),
                item.EnumerateObject().Any(p => string.Equals(p.Name, "deferred", StringComparison.OrdinalIgnoreCase)) ? Get("deferred") : null, Get("deferredUntil"));
        }
        return Complete(rows, errors);
    }

    private static MilitaryBatch Complete(List<MilitaryRow> rows, List<MilitaryError> errors)
    {
        // Порожній файл — майже напевно помилка, а не «усіх знято з обліку»: знімок повний, і порожній стер би все.
        if (rows.Count == 0 && errors.Count == 0) throw Bad("military_import_empty", "Файл без жодного запису: його не застосовано (інакше було б знято всі записи).");
        return new MilitaryBatch(rows, errors);
    }

    private static void Add(
        List<MilitaryRow> rows, List<MilitaryError> errors, int rowNumber, string extRef, string personExtRef, string registration, string service, string reserved,
        string reservedFrom, string reservedUntil, string mobilizedOn, string demobilizedOn, string tcc, string reservationRef,
        string? deferred, string deferredUntil)
    {
        if (!MilitaryRowValidator.TryYesNo(reserved, out var isReserved)) { errors.Add(new MilitaryError(rowNumber, extRef, MilitaryErrorCodes.BadReserved)); return; }
        if (!MilitaryRowValidator.TryYesNo(deferred, out var isDeferred)) { errors.Add(new MilitaryError(rowNumber, extRef, MilitaryErrorCodes.BadDeferred)); return; }
        if (!MilitaryRowValidator.TryDate(reservedFrom, out var from) || !MilitaryRowValidator.TryDate(reservedUntil, out var until)
            || !MilitaryRowValidator.TryDate(mobilizedOn, out var mobilized) || !MilitaryRowValidator.TryDate(demobilizedOn, out var demobilized)
            || !MilitaryRowValidator.TryDate(deferredUntil, out var deferredTo))
        {
            errors.Add(new MilitaryError(rowNumber, extRef, MilitaryErrorCodes.BadDate));
            return;
        }
        rows.Add(new MilitaryRow(extRef, personExtRef, registration, service, isReserved, from, until, mobilized, demobilized,
            tcc.Length == 0 ? null : tcc, reservationRef.Length == 0 ? null : reservationRef, deferred is null ? null : isDeferred, isDeferred ? deferredTo : null) { Row = rowNumber });
    }

    private static AppException Bad(string code, string message) => new(code, message, 400);

    private static void Guard(Stream stream)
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
            throw Bad("military_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).");
        }
        finally
        {
            if (stream.CanSeek) stream.Position = 0;
        }
    }

    private static AppException Unsafe() => Bad("military_import_unsafe_file", "Файл виглядає як архів-бомба або перевищує дозволені розміри.");
}
