using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Development.Application;

/// <summary>
/// Ручний адаптер порту LMS: книга <c>.xlsx</c> (аркуші <c>courses</c> і/або <c>completions</c>) або <c>.csv</c> з одним набором (<c>dataset</c>).
/// Невідомі колонки ігноруються й не зберігаються. Помилки файлу — 400 до першої зміни БД; помилки рядків — у <see cref="LmsBatch.Errors"/> (код і номер рядка).
/// </summary>
public static class LmsFiles
{
    public const string CoursesSheet = "courses";
    public const string CompletionsSheet = "completions";
    public const int MaxRows = 50_000;

    private static readonly string[] CourseRequired = ["ext_ref", "title"];
    private static readonly string[] CompletionRequired = ["course_ext_ref", "learner", "completed_on"];

    public static LmsBatch ReadXlsx(Stream stream, DateOnly today)
    {
        Guard(stream);
        XLWorkbook wb;
        try { wb = new XLWorkbook(stream); }
        catch (Exception) { throw Bad("lms_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx)."); }
        using var _ = wb;
        var hasCourses = wb.TryGetWorksheet(CoursesSheet, out var courses);
        var hasCompletions = wb.TryGetWorksheet(CompletionsSheet, out var completions);
        if (!hasCourses && !hasCompletions) throw Bad("lms_import_missing_sheet", $"У файлі немає аркушів «{CoursesSheet}» чи «{CompletionsSheet}».");

        var errors = new List<LmsRowError>();
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        List<LmsCourseRow>? courseRows = null;
        List<LmsCompletionRow>? completionRows = null;
        if (hasCourses) courseRows = ReadCourses(Table(courses!, CoursesSheet, CourseRequired), errors, rejected);
        if (hasCompletions) completionRows = ReadCompletions(Table(completions!, CompletionsSheet, CompletionRequired), errors, today);
        return Complete(courseRows, completionRows, errors, rejected);
    }

    public static LmsBatch ReadCsv(Stream stream, string dataset, DateOnly today)
    {
        dataset = dataset.Trim().ToLowerInvariant();
        if (dataset is not (CoursesSheet or CompletionsSheet)) throw Bad("lms_import_bad_dataset", "Для .csv вкажіть dataset=courses або dataset=completions.");
        string text;
        try
        {
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            text = reader.ReadToEnd();
        }
        catch (Exception) { throw Bad("lms_import_bad_file", "Файл не вдалося прочитати: очікується CSV у UTF-8."); }
        var lines = ParseCsv(text);
        if (lines.Count == 0) throw Bad("lms_import_empty", "Файл порожній.");
        if (lines.Count - 1 > MaxRows) throw Bad("lms_import_too_many_rows", $"У файлі понад {MaxRows} рядків.");
        var required = dataset == CoursesSheet ? CourseRequired : CompletionRequired;
        var columns = lines[0].Select((n, i) => (Name: n.Trim(), Index: i)).Where(x => x.Name.Length > 0).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Index, StringComparer.OrdinalIgnoreCase);
        var missing = required.Where(c => !columns.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw Bad("lms_import_missing_column", $"У файлі немає колонок: {string.Join(", ", missing)}.");
        var rows = lines.Skip(1).Select((cells, i) => (Row: i + 2, Get: (Func<string, string>)(name => columns.TryGetValue(name, out var idx) && idx < cells.Count ? cells[idx].Trim() : ""))).ToList();
        var errors = new List<LmsRowError>();
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        return dataset == CoursesSheet
            ? Complete(ReadCourses(rows, errors, rejected), null, errors, rejected)
            : Complete(null, ReadCompletions(rows, errors, today), errors, rejected);
    }

    private static List<LmsCourseRow> ReadCourses(List<(int Row, Func<string, string> Get)> rows, List<LmsRowError> errors, HashSet<string> rejected)
    {
        var result = new List<LmsCourseRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (row, get) in rows)
        {
            var (parsed, error) = LmsRowValidator.ParseCourse(row, get("ext_ref"), get("title"), get("direction"), get("format"), get("hours"), get("url"), get("active"));
            if (parsed is null)
            {
                // Курс із помилкою в рядку в знімку є: його код рахується присутнім, щоб курс не заархівувався як «зниклий».
                var extRef = get("ext_ref").Trim();
                if (extRef.Length is > 0 and <= 200) rejected.Add(extRef);
                errors.Add(new LmsRowError(CoursesSheet, row, error!));
                continue;
            }
            if (!seen.Add(parsed.ExtRef)) { errors.Add(new LmsRowError(CoursesSheet, row, LmsErrorCodes.Duplicate)); continue; }
            result.Add(parsed);
        }
        return result;
    }

    private static List<LmsCompletionRow> ReadCompletions(List<(int Row, Func<string, string> Get)> rows, List<LmsRowError> errors, DateOnly today)
    {
        var result = new List<LmsCompletionRow>();
        var seen = new HashSet<(string, string, DateOnly)>();
        foreach (var (row, get) in rows)
        {
            var (parsed, error) = LmsRowValidator.ParseCompletion(row, get("course_ext_ref"), get("learner"), get("completed_on"), get("score"), get("hours"), today);
            if (parsed is null) { errors.Add(new LmsRowError(CompletionsSheet, row, error!)); continue; }
            if (!seen.Add((parsed.CourseExtRef, parsed.Learner.ToLowerInvariant(), parsed.CompletedOn))) { errors.Add(new LmsRowError(CompletionsSheet, row, LmsErrorCodes.Duplicate)); continue; }
            result.Add(parsed);
        }
        return result;
    }

    private static LmsBatch Complete(List<LmsCourseRow>? courses, List<LmsCompletionRow>? completions, List<LmsRowError> errors, HashSet<string> rejected)
    {
        if ((courses?.Count ?? 0) == 0 && (completions?.Count ?? 0) == 0 && errors.Count == 0)
            throw Bad("lms_import_empty", "Файл без жодного запису: його не застосовано (інакше було б заархівовано весь каталог).");
        // Аркуш курсів — повний знімок: без жодного правильного рядка він заархівував би весь каталог. Такий файл не застосовуємо (400 до змін БД).
        if (courses is { Count: 0 })
            throw Bad("lms_import_no_valid_courses", $"На аркуші «{CoursesSheet}» немає жодного правильного рядка: файл не застосовано (інакше було б заархівовано весь каталог).");
        return new LmsBatch(courses, completions, errors, rejected);
    }

    private static List<(int Row, Func<string, string> Get)> Table(IXLWorksheet ws, string name, string[] required)
    {
        if ((ws.LastRowUsed()?.RowNumber() ?? 0) > MaxRows + 1) throw Bad("lms_import_too_many_rows", $"Аркуш «{name}» містить понад {MaxRows} рядків.");
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in ws.Row(1).CellsUsed()) columns[cell.GetString().Trim()] = cell.Address.ColumnNumber;
        var missing = required.Where(c => !columns.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw Bad("lms_import_missing_column", $"На аркуші «{name}» немає колонок: {string.Join(", ", missing)}.");
        return ws.RowsUsed().Where(r => r.RowNumber() > 1)
            .Select(r => (Row: r.RowNumber(), Get: (Func<string, string>)(col => columns.TryGetValue(col, out var i) ? Text(r.Cell(i)) : ""))).ToList();
    }

    private static string Text(IXLCell cell)
    {
        if (cell.IsEmpty()) return "";
        return cell.DataType switch
        {
            XLDataType.DateTime => cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            XLDataType.Number => cell.GetDouble().ToString("0.##", CultureInfo.InvariantCulture),
            XLDataType.Boolean => cell.GetBoolean() ? "true" : "false",
            _ => cell.GetString().Trim()
        };
    }

    /// <summary>Мінімальний розбір CSV: роздільник «,» або «;» (за заголовком), лапки з подвоєнням.</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        text = text.TrimStart('﻿');
        var firstLine = text.Split('\n', 2)[0];
        var delimiter = firstLine.Count(c => c == ';') > firstLine.Count(c => c == ',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == delimiter) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString());
                cell.Clear();
                if (row.Any(x => x.Trim().Length > 0)) rows.Add(row);
                row = [];
            }
            else cell.Append(c);
        }
        row.Add(cell.ToString());
        if (row.Any(x => x.Trim().Length > 0)) rows.Add(row);
        return rows;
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
            throw Bad("lms_import_bad_file", "Файл не вдалося прочитати: очікується книга Excel (.xlsx).");
        }
        finally
        {
            if (stream.CanSeek) stream.Position = 0;
        }
    }

    private static AppException Unsafe() => Bad("lms_import_unsafe_file", "Файл виглядає як архів-бомба або перевищує дозволені розміри.");
}
