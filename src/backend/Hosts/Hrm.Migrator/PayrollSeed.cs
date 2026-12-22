using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Лише Local: вигадане підприємство для сторінки «Контроль ФОП». В інших демонстраційних підрозділах по одній-дві особи, тож їхній ФОП майже весь
/// прихований як малі групи; тут групи від п'яти осіб, незайняті ставки, люди понад план, довгі відсутності й одна справді мала група. Люди вигадані, без
/// пошти й РНОКПП. Ідемпотентно (за джерелом <see cref="Source"/>).
/// </summary>
internal static class PayrollSeed
{
    public const string Source = "seed:payroll";

    /// <summary>Підрозділ, посада, планові ставки, осіб, з них довго відсутні, оклад.</summary>
    private static readonly (string Department, string Position, decimal Rate, int People, int Absent, decimal Salary)[] Plan =
    [
        ("Автопарк", "Водій", 12, 14, 0, 24_000m),
        ("Автопарк", "Автомеханік", 6, 6, 0, 27_000m),
        ("Рільництво", "Тракторист", 14, 12, 5, 26_000m),
        ("Рільництво", "Агроном дільниці", 7, 7, 0, 32_000m),
        ("Елеватор", "Апаратник сушіння", 9, 6, 0, 23_000m),
        ("Елеватор", "Комірник елеватора", 6, 6, 0, 20_000m),
        ("Адміністрація", "Бухгалтер", 7, 7, 0, 30_000m),
        ("Охорона", "Охоронець", 8, 8, 0, 17_000m),
        ("Лабораторія", "Лаборант", 3, 2, 0, 21_000m)
    ];

    private static readonly string[] LastNames =
        ["Вигаданий", "Прикладний", "Зразковий", "Умовний", "Пробний", "Навчальний", "Демонстраційний", "Показовий", "Макетний", "Тестовий"];

    private static readonly string[] FirstNames = ["Олекса", "Марта", "Степан", "Дарина", "Гнат", "Соломія", "Лука"];

    public static async Task SeedOrg(OrgDbContext db, DateOnly today, CancellationToken ct)
    {
        if (await db.Enterprises.AsNoTracking().AnyAsync(e => e.Source == Source, ct)) return;
        // Усе або нічого: напіврозсіяне підприємство зробило б сід неідемпотентним.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var enterprise = new Enterprise(Source, "E", "ТОВ «Демо Зерно» (вигадане)");
        db.Enterprises.Add(enterprise);
        await db.SaveChangesAsync(ct);

        async Task<Department> Dept(string ext, string name, Department? parent)
        {
            var d = new Department(Source, ext, enterprise.Id, name);
            d.Update(enterprise.Id, name, parent?.Id);
            d.SetPath(Department.BuildPath(parent?.Path ?? "/", d.Id));
            db.Departments.Add(d);
            await db.SaveChangesAsync(ct);
            return d;
        }
        var root = await Dept("ROOT", "Демо Зерно", null);
        var departments = new Dictionary<string, Department>();
        foreach (var name in Plan.Select(p => p.Department).Distinct()) departments[name] = await Dept($"D{departments.Count + 1}", name, root);

        var seq = 0;
        foreach (var p in Plan)
        {
            var position = new Position(Source, $"P{++seq}", p.Position, null);
            db.Positions.Add(position);
            await db.SaveChangesAsync(ct);
            var unit = new StaffingUnit(Source, $"U{seq}", departments[p.Department].Id, position.Id, p.Rate, null);
            db.StaffingUnits.Add(unit);
            await db.SaveChangesAsync(ct);
            for (var i = 0; i < p.People; i++)
            {
                var n = ++seq;
                var person = new Person(Source, $"H{n}", LastNames[n % LastNames.Length], FirstNames[n % FirstNames.Length], null, null, null);
                db.People.Add(person);
                await db.SaveChangesAsync(ct);
                var employment = new Employment(Source, $"M{n}", person.Id, unit.Id, 1m, today.AddDays(-400 - n * 7), null, p.Salary + n % 4 * 500m);
                db.Employments.Add(employment);
                await db.SaveChangesAsync(ct);
                if (i < p.Absent)
                    db.Absences.Add(new Absence(Source, $"A{n}", employment.Id, person.Id, "maternity", false, today.AddDays(-150), today.AddDays(200), Guid.CreateVersion7()));
            }
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }
}
