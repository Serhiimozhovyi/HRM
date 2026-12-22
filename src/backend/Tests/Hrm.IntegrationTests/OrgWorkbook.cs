using ClosedXML.Excel;

namespace Hrm.IntegrationTests;

/// <summary>Збирає файл імпорту оргструктури. Лише вигадані дані.</summary>
public static class OrgWorkbook
{
    public sealed record Dept(string ExtRef, string Name, string? Parent = null, string? Head = null, string? Segment = null, string Enterprise = "ТОВ «Демо Агро»");
    public sealed record Pos(string ExtRef, string Name, string? Category = null, string? Function = null);
    public sealed record Unit(string ExtRef, string Dept, string Pos, string Rate, string? Salary);
    public sealed record Emp(string ExtRef, string Last, string First, string? Middle, string? Email, string Unit,
        string Fte, string? Hire, string? Salary, string? Manager = null, string? TaxId = null, string? ProbationEnd = null, string? ContractEnd = null,
        string? End = null, string? EmploymentType = null, string? ExitBasis = null);

    public sealed record Term(string ExtRef, string Employment, string Kind, string? Start, string End);

    /// <param name="metricColumns">
    /// Колонки вимірів HR-метрик (міграція Org <c>MetricDimensions</c>): <c>segment</c> (підрозділи), <c>function</c> (посади), <c>end_date</c>,
    /// <c>employment_type</c>, <c>exit_basis</c> (працівники). Без них файл — як до HR-метрик (колонок немає — поля не змінюються).
    /// </param>
    public static byte[] Build(IEnumerable<Dept> depts, IEnumerable<Pos> positions, IEnumerable<Unit> units, IEnumerable<Emp> employees, IEnumerable<Term>? terms = null,
        bool metricColumns = false)
    {
        using var wb = new XLWorkbook();
        if (metricColumns)
        {
            Sheet(wb, "departments", ["ext_ref", "name", "parent_ext_ref", "head_ext_ref", "enterprise", "segment"],
                depts.Select(d => new[] { d.ExtRef, d.Name, d.Parent, d.Head, d.Enterprise, d.Segment }));
            Sheet(wb, "positions", ["ext_ref", "name", "category", "function"], positions.Select(p => new[] { p.ExtRef, p.Name, p.Category, p.Function }));
        }
        else
        {
            Sheet(wb, "departments", ["ext_ref", "name", "parent_ext_ref", "head_ext_ref", "enterprise"],
                depts.Select(d => new[] { d.ExtRef, d.Name, d.Parent, d.Head, d.Enterprise }));
            Sheet(wb, "positions", ["ext_ref", "name", "category"], positions.Select(p => new[] { p.ExtRef, p.Name, p.Category }));
        }
        Sheet(wb, "staffing_units", ["ext_ref", "department_ext_ref", "position_ext_ref", "rate", "salary"],
            units.Select(u => new[] { u.ExtRef, u.Dept, u.Pos, u.Rate, u.Salary }));
        if (metricColumns)
            Sheet(wb, "employees",
                ["ext_ref", "last_name", "first_name", "middle_name", "email", "tax_id", "staffing_unit_ext_ref", "fte", "hire_date", "salary", "manager_ext_ref", "probation_end",
                    "contract_end", "end_date", "employment_type", "exit_basis"],
                employees.Select(e => new[]
                {
                    e.ExtRef, e.Last, e.First, e.Middle, e.Email, e.TaxId, e.Unit, e.Fte, e.Hire, e.Salary, e.Manager, e.ProbationEnd, e.ContractEnd, e.End, e.EmploymentType, e.ExitBasis
                }));
        else
            Sheet(wb, "employees",
                ["ext_ref", "last_name", "first_name", "middle_name", "email", "tax_id", "staffing_unit_ext_ref", "fte", "hire_date", "salary", "manager_ext_ref", "probation_end", "contract_end"],
                employees.Select(e => new[] { e.ExtRef, e.Last, e.First, e.Middle, e.Email, e.TaxId, e.Unit, e.Fte, e.Hire, e.Salary, e.Manager, e.ProbationEnd, e.ContractEnd }));
        if (terms is not null)
            Sheet(wb, "employment_terms", ["ext_ref", "employment_ext_ref", "kind", "start_date", "end_date"],
                terms.Select(t => new[] { t.ExtRef, t.Employment, t.Kind, t.Start, t.End }));
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void Sheet(XLWorkbook wb, string name, string[] headers, IEnumerable<string?[]> rows)
    {
        var ws = wb.AddWorksheet(name);
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++)
                if (row[c] is { } v) ws.Cell(r, c + 1).SetValue(v);
            r++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
    }

    private static string At(int days) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(days).ToString("yyyy-MM-dd");

    /// <summary>
    /// Еталонний набір: два підприємства-гілки, керівник підрозділу й підпорядкування. <paramref name="forDeploy"/> — файл для
    /// <c>deploy/local/samples</c>: ще й строкові умови (7, 14, 30, 40 днів від дати генерації) і двоє працівників без дати прийому (відмови імпорту
    /// для правила «Немає дати прийому»); тести, що імпортують набір без помилок, його не беруть.
    /// </summary>
    public static byte[] Sample(string prefix = "", bool forDeploy = false)
    {
        string P(string s) => prefix + s;
        string N(string s) => prefix.Length == 0 ? s : $"{s} {prefix}";
        return Build(
            [
                new(P("D-HQ"), N("Центральний офіс"), Segment: forDeploy ? "agro" : null),
                new(P("D-SALES"), N("Комерційний департамент"), P("D-HQ"), P("E-001")),
                new(P("D-SALES-EAST"), N("Відділ продажів Схід"), P("D-SALES"), P("E-002")),
                new(P("D-SALES-WEST"), N("Відділ продажів Захід"), P("D-SALES"), P("E-003")),
                new(P("D-HR"), N("HR-департамент"), P("D-HQ"), P("E-004")),
                new(P("D-IT"), N("ІТ-департамент"), P("D-HQ"), P("E-005"))
            ],
            [
                new(P("P-DIR"), "Директор департаменту", "Керівники", "management"),
                new(P("P-HEAD"), "Начальник відділу", "Керівники", "management"),
                new(P("P-SALES"), "Менеджер з продажу", "Фахівці", "sales"),
                new(P("P-HR"), "HR-менеджер", "Фахівці", "hr"),
                new(P("P-DEV"), "Розробник", "Фахівці", "it")
            ],
            [
                new(P("U-001"), P("D-SALES"), P("P-DIR"), "1", "85000"),
                new(P("U-002"), P("D-SALES-EAST"), P("P-HEAD"), "1", "60000"),
                new(P("U-003"), P("D-SALES-WEST"), P("P-HEAD"), "1", "60000"),
                new(P("U-004"), P("D-HR"), P("P-DIR"), "1", "80000"),
                new(P("U-005"), P("D-IT"), P("P-DIR"), "1", "90000"),
                new(P("U-006"), P("D-SALES-EAST"), P("P-SALES"), "3", "32000"),
                new(P("U-007"), P("D-SALES-WEST"), P("P-SALES"), "2", "32000"),
                new(P("U-008"), P("D-HR"), P("P-HR"), "2", "38000"),
                new(P("U-009"), P("D-IT"), P("P-DEV"), "4", "70000")
            ],
            [
                new(P("E-001"), "Коваленко", "Олена", "Петрівна", "o.kovalenko@example.test", P("U-001"), "1", "2019-03-01", "85000", EmploymentType: forDeploy ? "main" : null),
                new(P("E-002"), "Шевченко", "Андрій", "Іванович", "a.shevchenko@example.test", P("U-002"), "1", "2020-06-15", "60000", P("E-001"), EmploymentType: forDeploy ? "main" : null),
                new(P("E-003"), "Бондаренко", "Марія", "Олегівна", "m.bondarenko@example.test", P("U-003"), "1", "2021-01-11", "60000", P("E-001"), EmploymentType: forDeploy ? "main" : null),
                new(P("E-004"), "Мельник", "Тетяна", "Василівна", "t.melnyk@example.test", P("U-004"), "1", "2018-09-03", "80000", EmploymentType: forDeploy ? "main" : null),
                new(P("E-005"), "Ткаченко", "Віктор", "Сергійович", "v.tkachenko@example.test", P("U-005"), "1", "2017-02-20", "90000", EmploymentType: forDeploy ? "main" : null),
                new(P("E-006"), "Кравченко", "Ірина", "Миколаївна", "i.kravchenko@example.test", P("U-006"), "1", "2022-04-04", "32000", P("E-002"), ProbationEnd: "2022-07-04", EmploymentType: forDeploy ? "main" : null),
                new(P("E-007"), "Олійник", "Дмитро", "Андрійович", "d.oliynyk@example.test", P("U-008"), "0.5", "2023-08-21", "19000", P("E-004"), ContractEnd: "2027-06-30",
                    EmploymentType: forDeploy ? "internal_part_time" : null),
                .. forDeploy
                    ? new Emp[]
                    {
                        // Звільнений працівник з підставою 1С (вид звільнення в HR-метриках, exit_basis лише разом з end_date).
                        new(P("E-010"), "Литвиненко", "Сергій", "Олексійович", "s.lytvynenko@example.test", P("U-007"), "1", "2024-02-01", "32000",
                            End: "2026-10-15", EmploymentType: "main", ExitBasis: "kzpp-38"),
                        new(P("E-008"), "Гнатюк", "Оксана", "Романівна", "o.hnatiuk@example.test", P("U-009"), "1", null, "70000"),
                        new(P("E-009"), "Мазур", "Богдан", "Ігорович", "b.mazur@example.test", P("U-009"), "1", null, "70000")
                    }
                    : []
            ],
            forDeploy
                ?
                [
                    new(P("T-001"), P("E-006"), "temporary_allowance", null, At(7)),
                    new(P("T-002"), P("E-002"), "combination", null, At(14)),
                    new(P("T-003"), P("E-003"), "acting", null, At(30)),
                    new(P("T-004"), P("E-007"), "temporary_transfer", null, At(40))
                ]
                : null);
    }
}

/// <summary>Збирає файл імпорту відсутностей (аркуші meta, absences, vacation_balances). Лише вигадані дані.</summary>
public static class AbsenceWorkbook
{
    public sealed record Row(string ExtRef, string Employee, string Kind, string Start, string End, string Planned = "ні");

    public static byte[] Build(string from, string to, IEnumerable<Row> absences, string? asOf = null,
        IEnumerable<(string Employee, string Days)>? balances = null, bool withHelp = false)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        Fill(wb.AddWorksheet("meta"), ["period_from", "period_to", "as_of"], [[from, to, asOf]]);
        Fill(wb.AddWorksheet("absences"), ["ext_ref", "employee_ext_ref", "kind", "start_date", "end_date", "planned"],
            absences.Select(a => new string?[] { a.ExtRef, a.Employee, a.Kind, a.Start, a.End, a.Planned }));
        if (balances is not null)
            Fill(wb.AddWorksheet("vacation_balances"), ["employee_ext_ref", "days_left"], balances.Select(b => new string?[] { b.Employee, b.Days }));
        if (withHelp)
            Fill(wb.AddWorksheet("kind_map_help"), ["kind_in_1c", "kind_in_hrm"],
            [
                ["Щорічна відпустка", "annual_leave"], ["Відпустка без збереження заробітної плати", "unpaid_leave"], ["Лікарняний", "sick_leave"],
                ["Відпустка по вагітності та пологах", "maternity_leave"], ["Відпустка по догляду за дитиною", "maternity_leave"],
                ["Навчальна відпустка", "other"], ["Інша відпустка", "other"]
            ]);
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static void Fill(ClosedXML.Excel.IXLWorksheet ws, string[] headers, IEnumerable<string?[]> rows)
    {
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Length; c++)
                if (row[c] is { } v) ws.Cell(r, c + 1).SetValue(v);
            r++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
    }

    /// <summary>Зразок для <c>deploy/local/samples/absence-import.xlsx</c>: працівники зразка оргструктури (E-001…E-007, джерело file:org).</summary>
    public static byte[] Sample() => Build("2026-09-01", "2027-12-31",
        [
            new("A-001", "E-006", "Щорічна відпустка", "2026-12-14", "2026-12-27"),
            new("A-002", "E-002", "Лікарняний", "2026-12-07", "2026-12-11"),
            new("A-003", "E-003", "Щорічна відпустка", "2027-07-05", "2027-07-18", "так"),
            new("A-004", "E-007", "Відпустка по догляду за дитиною", "2026-09-01", "2027-02-28"),
            new("A-005", "E-004", "Навчальна відпустка", "2026-12-21", "2026-12-23"),
            new("A-006", "E-005", "Відпустка без збереження заробітної плати", "2026-12-28", "2026-12-30"),
            new("A-007", "E-001", "Щорічна відпустка", "2027-08-02", "2027-08-15", "так")
        ],
        asOf: "2026-12-10",
        balances: [("E-001", "12"), ("E-002", "28"), ("E-003", "9.5"), ("E-004", "30"), ("E-005", "3"), ("E-006", "18"), ("E-007", "21")],
        withHelp: true);
}

/// <summary>Збирає файли імпорту військового обліку (аркуш military і JSON-масив). Лише вигадані дані.</summary>
public static class MilitaryWorkbook
{
    public sealed record Row(
        string ExtRef, string Person, string Registration, string Service, bool Reserved = false, string? ReservedFrom = null, string? ReservedUntil = null,
        string? MobilizedOn = null, string? DemobilizedOn = null, string? Tcc = null, string? ReservationRef = null,
        bool? Deferred = null, string? DeferredUntil = null);

    public static byte[] Build(IEnumerable<Row> rows)
    {
        using var wb = new ClosedXML.Excel.XLWorkbook();
        var ws = wb.AddWorksheet("military");
        string[] headers = ["ext_ref", "person_ext_ref", "registration_status", "service_status", "reserved", "reserved_from", "reserved_until", "mobilized_on", "demobilized_on", "tcc", "reservation_ref"];
        // Колонки відстрочки необов'язкові: є лише тоді, коли їх заповнено.
        rows = rows.ToList();
        if (rows.Any(x => x.Deferred is not null)) headers = [.. headers, "deferred", "deferred_until"];
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];
        var r = 2;
        foreach (var x in rows)
        {
            string?[] cells = [x.ExtRef, x.Person, x.Registration, x.Service, x.Reserved ? "так" : "ні", x.ReservedFrom, x.ReservedUntil, x.MobilizedOn, x.DemobilizedOn, x.Tcc, x.ReservationRef, x.Deferred is { } d ? d ? "так" : "ні" : null, x.DeferredUntil];
            for (var c = 0; c < headers.Length; c++)
                if (cells[c] is { } v) ws.Cell(r, c + 1).SetValue(v);
            r++;
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Columns().AdjustToContents();
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public static byte[] BuildJson(IEnumerable<Row> rows) =>
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(rows.Select(x => new
        {
            extRef = x.ExtRef, personExtRef = x.Person, registrationStatus = x.Registration, serviceStatus = x.Service, reserved = x.Reserved,
            reservedFrom = x.ReservedFrom, reservedUntil = x.ReservedUntil, mobilizedOn = x.MobilizedOn, demobilizedOn = x.DemobilizedOn, tcc = x.Tcc, reservationRef = x.ReservationRef,
            deferred = x.Deferred == true, deferredUntil = x.DeferredUntil
        }), new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static string At(int days) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(days).ToString("yyyy-MM-dd");

    /// <summary>Зразок для <c>deploy/local/samples/military.xlsx|json</c>: особи зразка оргструктури (E-001…E-007, джерело file:org), бронювання зі строками 60, 30, 14 і 7 днів.</summary>
    public static IReadOnlyList<Row> SampleRows() =>
    [
        new("M-001", "E-001", "liable", "none", true, At(-200), At(60), Tcc: "Вигаданий ТЦК № 1", ReservationRef: "БР-0001"),
        new("M-002", "E-002", "liable", "none", true, At(-150), At(30), Tcc: "Вигаданий ТЦК № 1", ReservationRef: "БР-0002"),
        new("M-003", "E-003", "reservist", "none", true, At(-100), At(14), Tcc: "Вигаданий ТЦК № 2", ReservationRef: "БР-0003"),
        new("M-004", "E-004", "liable", "none", true, At(-90), At(7), Tcc: "Вигаданий ТЦК № 2", ReservationRef: "БР-0004"),
        new("M-005", "E-005", "conscript", "none", Tcc: "Вигаданий ТЦК № 3"),
        new("M-006", "E-006", "liable", "mobilized", MobilizedOn: At(-20), Tcc: "Вигаданий ТЦК № 3"),
        new("M-007", "E-007", "not_registered", "none")
    ];

    public static byte[] Sample() => Build(SampleRows());

    public static byte[] SampleJson() => BuildJson(SampleRows());
}
