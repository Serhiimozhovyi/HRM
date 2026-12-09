using ClosedXML.Excel;

namespace Hrm.IntegrationTests;

/// <summary>Збирає файл імпорту оргструктури. Лише вигадані дані.</summary>
public static class OrgWorkbook
{
    public sealed record Dept(string ExtRef, string Name, string? Parent = null, string? Head = null);
    public sealed record Pos(string ExtRef, string Name, string? Category = null);
    public sealed record Unit(string ExtRef, string Dept, string Pos, string Rate, string? Salary);
    public sealed record Emp(string ExtRef, string Last, string First, string? Middle, string? Email, string Unit,
        string Fte, string Hire, string? Salary, string? Manager = null, string? TaxId = null);

    public static byte[] Build(IEnumerable<Dept> depts, IEnumerable<Pos> positions, IEnumerable<Unit> units, IEnumerable<Emp> employees)
    {
        using var wb = new XLWorkbook();
        Sheet(wb, "departments", ["ext_ref", "name", "parent_ext_ref", "head_ext_ref", "enterprise"],
            depts.Select(d => new[] { d.ExtRef, d.Name, d.Parent, d.Head, "ТОВ «Демо Агро»" }));
        Sheet(wb, "positions", ["ext_ref", "name", "category"], positions.Select(p => new[] { p.ExtRef, p.Name, p.Category }));
        Sheet(wb, "staffing_units", ["ext_ref", "department_ext_ref", "position_ext_ref", "rate", "salary"],
            units.Select(u => new[] { u.ExtRef, u.Dept, u.Pos, u.Rate, u.Salary }));
        Sheet(wb, "employees",
            ["ext_ref", "last_name", "first_name", "middle_name", "email", "tax_id", "staffing_unit_ext_ref", "fte", "hire_date", "salary", "manager_ext_ref"],
            employees.Select(e => new[] { e.ExtRef, e.Last, e.First, e.Middle, e.Email, e.TaxId, e.Unit, e.Fte, e.Hire, e.Salary, e.Manager }));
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

    /// <summary>Еталонний набір: два підприємства-гілки, керівник підрозділу й підпорядкування.</summary>
    public static byte[] Sample(string prefix = "")
    {
        string P(string s) => prefix + s;
        string N(string s) => prefix.Length == 0 ? s : $"{s} {prefix}";
        return Build(
            [
                new(P("D-HQ"), N("Центральний офіс")),
                new(P("D-SALES"), N("Комерційний департамент"), P("D-HQ"), P("E-001")),
                new(P("D-SALES-EAST"), N("Відділ продажів Схід"), P("D-SALES"), P("E-002")),
                new(P("D-SALES-WEST"), N("Відділ продажів Захід"), P("D-SALES"), P("E-003")),
                new(P("D-HR"), N("HR-департамент"), P("D-HQ"), P("E-004")),
                new(P("D-IT"), N("ІТ-департамент"), P("D-HQ"), P("E-005"))
            ],
            [
                new(P("P-DIR"), "Директор департаменту", "Керівники"),
                new(P("P-HEAD"), "Начальник відділу", "Керівники"),
                new(P("P-SALES"), "Менеджер з продажу", "Фахівці"),
                new(P("P-HR"), "HR-менеджер", "Фахівці"),
                new(P("P-DEV"), "Розробник", "Фахівці")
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
                new(P("E-001"), "Коваленко", "Олена", "Петрівна", "o.kovalenko@example.test", P("U-001"), "1", "2019-03-01", "85000"),
                new(P("E-002"), "Шевченко", "Андрій", "Іванович", "a.shevchenko@example.test", P("U-002"), "1", "2020-06-15", "60000", P("E-001")),
                new(P("E-003"), "Бондаренко", "Марія", "Олегівна", "m.bondarenko@example.test", P("U-003"), "1", "2021-01-11", "60000", P("E-001")),
                new(P("E-004"), "Мельник", "Тетяна", "Василівна", "t.melnyk@example.test", P("U-004"), "1", "2018-09-03", "80000"),
                new(P("E-005"), "Ткаченко", "Віктор", "Сергійович", "v.tkachenko@example.test", P("U-005"), "1", "2017-02-20", "90000"),
                new(P("E-006"), "Кравченко", "Ірина", "Миколаївна", "i.kravchenko@example.test", P("U-006"), "1", "2022-04-04", "32000", P("E-002")),
                new(P("E-007"), "Олійник", "Дмитро", "Андрійович", "d.oliynyk@example.test", P("U-008"), "0.5", "2023-08-21", "19000", P("E-004"))
            ]);
    }
}
