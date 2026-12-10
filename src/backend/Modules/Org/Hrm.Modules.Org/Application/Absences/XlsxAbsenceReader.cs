using ClosedXML.Excel;
using Hrm.Platform.Domain;

namespace Hrm.Modules.Org.Application.Absences;

/// <summary>Результат розбору файлу: пакет, помилки рядків (некоректні дати, значення) і ext_ref рядків з помилками.</summary>
internal sealed record ParsedAbsenceFile(AbsenceBatch Batch, IReadOnlyList<ImportError> Errors, IReadOnlySet<string> ProtectedRefs);

/// <summary>
/// Ручний адаптер порту (усі середовища): книга xlsx з аркушами <c>meta</c> (<c>period_from</c>, <c>period_to</c>, <c>as_of</c>),
/// <c>absences</c> (<c>ext_ref</c>, <c>employee_ext_ref</c>, <c>kind</c>, <c>start_date</c>, <c>end_date</c>, <c>planned</c> так/ні) і необов'язковим
/// <c>vacation_balances</c> (<c>employee_ext_ref</c>, <c>days_left</c>). Структуру перевіряє до першої зміни БД: помилка файлу — 400.
/// </summary>
internal static class XlsxAbsenceReader
{
    /// <summary>Вікно заміни не ширше за це (дні): запобігає випадковому видаленню всієї історії неправильним періодом.</summary>
    public const int MaxWindowDays = 1100;

    public static ParsedAbsenceFile Read(XLWorkbook wb)
    {
        var meta = XlsxSheets.Rows(wb, "meta", ["period_from", "period_to"]).FirstOrDefault()
            ?? throw new AppException("org_absence_bad_meta", "Аркуш «meta»: потрібен рядок із period_from і period_to.", 400);
        if (!XlsxSheets.TryDate(meta["period_from"], out var from) || from is null || !XlsxSheets.TryDate(meta["period_to"], out var to) || to is null)
            throw new AppException("org_absence_bad_meta", "Аркуш «meta»: period_from і period_to мають бути датами РРРР-ММ-ДД.", 400);
        if (to < from)
            throw new AppException("org_absence_bad_meta", "Аркуш «meta»: period_to раніше за period_from.", 400);
        if (to.Value.DayNumber - from.Value.DayNumber + 1 > MaxWindowDays)
            throw new AppException("org_absence_bad_meta", $"Аркуш «meta»: період довший за {MaxWindowDays} днів.", 400);

        var errors = new List<ImportError>();
        var protectedRefs = new HashSet<string>(StringComparer.Ordinal);
        var absences = new List<AbsenceRecord>();
        var dataRows = 0;
        foreach (var row in XlsxSheets.Rows(wb, "absences", ["ext_ref", "employee_ext_ref", "kind", "start_date", "end_date", "planned"]))
        {
            dataRows++;
            var extRef = row["ext_ref"];
            if (extRef.Length > 0) protectedRefs.Add(extRef);
            if (!XlsxSheets.TryDate(row["start_date"], out var start) || start is null
                || !XlsxSheets.TryDate(row["end_date"], out var end) || end is null)
            {
                errors.Add(new ImportError("absences", row.RowNumber, $"Відсутність {Label(extRef)}: start_date і end_date обов'язкові, формат РРРР-ММ-ДД або ДД.ММ.РРРР."));
                continue;
            }
            if (!TryYesNo(row["planned"], out var planned))
            {
                errors.Add(new ImportError("absences", row.RowNumber, $"Відсутність {Label(extRef)}: planned має бути «так» або «ні»."));
                continue;
            }
            absences.Add(new AbsenceRecord(extRef, row["employee_ext_ref"], row["kind"], start.Value, end.Value, planned) { Row = row.RowNumber });
        }

        IReadOnlyList<BalanceRecord>? balances = null;
        DateOnly? asOf = null;
        if (wb.TryGetWorksheet("vacation_balances", out var balanceSheet))
        {
            var list = new List<BalanceRecord>();
            foreach (var row in XlsxSheets.Rows(balanceSheet, "vacation_balances", ["employee_ext_ref", "days_left"]))
            {
                if (!XlsxSheets.TryDecimal(row["days_left"], null, out var days) || days is null)
                {
                    protectedRefs.Add(BalanceKey(row["employee_ext_ref"]));
                    errors.Add(new ImportError("vacation_balances", row.RowNumber, $"Залишок {Label(row["employee_ext_ref"])}: days_left має бути числом."));
                    continue;
                }
                list.Add(new BalanceRecord(row["employee_ext_ref"], days.Value) { Row = row.RowNumber });
            }
            // Аркуш без рядків не стирає залишки: порожній знімок не відрізнити від помилки в файлі.
            if (list.Count > 0)
            {
                if (!XlsxSheets.TryDate(meta["as_of"], out asOf) || asOf is null)
                    throw new AppException("org_absence_bad_meta", "Аркуш «meta»: для залишків потрібна дата as_of (РРРР-ММ-ДД).", 400);
                balances = list;
            }
        }

        // Порожній аркуш — це майже напевно помилка файлу, а не «усі відпустки скасовано»: інакше вікно заміни стерло б їх усі.
        if (dataRows == 0)
            throw new AppException("org_absence_empty",
                "Аркуш «absences» без жодного рядка даних: файл не застосовано (інакше було б видалено всі відсутності періоду).", 400);

        return new ParsedAbsenceFile(new AbsenceBatch(from.Value, to.Value, absences, asOf, balances),
            errors, protectedRefs);
    }

    /// <summary>Ключ у <see cref="ParsedAbsenceFile.ProtectedRefs"/> для залишку: рядок із помилкою не повинен стерти наявний залишок.</summary>
    public static string BalanceKey(string employmentExtRef) => "bal:" + employmentExtRef;

    private static string Label(string extRef) => extRef.Length == 0 ? "(без ext_ref)" : extRef;

    private static bool TryYesNo(string text, out bool value)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "так" or "yes" or "true" or "1" or "y": value = true; return true;
            case "ні" or "no" or "false" or "0" or "n": value = false; return true;
            default: value = false; return false;
        }
    }
}
