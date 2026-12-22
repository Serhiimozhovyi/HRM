using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Лише Local: «Полтавський кластер» для кабінету керівника. Вигадані підрозділи, люди (без пошти й РНОКПП), дві відкриті вакансії
/// з кандидатом на співбесіді керівника, заявка на погодженні й дві справи адаптації. Дати відносні до сьогодні, тож вхідні
/// «Керівника Тестового» містять рішення по кандидату, пункт на погодження, задачу, анкету точки й рішення по ВТ, а «Кадровика
/// Тестового» — заявку на погодження. Ідемпотентно (за джерелом <see cref="Source"/>).
/// </summary>
internal static class PoltavaSeed
{
    public const string Source = "seed:poltava";
    private const string Template = "Агроном (Полтавський кластер)";
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    internal static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv).DateTime);

    /// <summary>Підрозділи, штат і люди. Повертає корінь кластера (для області ролі «Керівника Тестового»).</summary>
    public static async Task<Guid?> SeedOrg(OrgDbContext db, TimeProvider time, CancellationToken ct)
    {
        var existing = await db.Departments.AsNoTracking().Where(d => d.Source == Source && d.ExtRef == "ROOT").Select(d => (Guid?)d.Id).FirstOrDefaultAsync(ct);
        if (existing is not null) return existing;
        var today = Today(time);
        var enterprise = new Enterprise(Source, "E", "ТОВ «Полтавський кластер» (вигадане)");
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
        var root = await Dept("ROOT", "Полтавський кластер", null);
        var center = await Dept("CENTER", "Полтава Центр", root);
        var east = await Dept("EAST", "Полтава Схід", root);
        var field = await Dept("FIELD", "Решетилівська дільниця", east);

        var positions = new Dictionary<string, Position>();
        foreach (var name in new[] { "Агроном", "Комірник", "Водій-експедитор", "Менеджер з продажу" })
        {
            var p = new Position(Source, $"P-{name}", name, null);
            db.Positions.Add(p);
            positions[name] = p;
        }
        await db.SaveChangesAsync(ct);

        var seq = 0;
        async Task<StaffingUnit> Unit(Department d, string position, decimal rate)
        {
            var u = new StaffingUnit(Source, $"U{++seq}", d.Id, positions[position].Id, rate, null);
            db.StaffingUnits.Add(u);
            await db.SaveChangesAsync(ct);
            return u;
        }
        async Task Employ(string last, string first, StaffingUnit unit, int startedDaysAgo, int? endedDaysAgo = null, decimal fte = 1m,
            int? contractEndInDays = null, int? probationEndInDays = null)
        {
            var person = new Person(Source, $"H{++seq}", last, first, null, null, null);
            db.People.Add(person);
            await db.SaveChangesAsync(ct);
            var employment = new Employment(Source, $"M{seq}", person.Id, unit.Id, fte, today.AddDays(-startedDaysAgo),
                endedDaysAgo is { } e ? today.AddDays(-e) : null, null);
            // Строки для блоку «Найближчі строки» (вигадані, відносні до сьогодні).
            employment.SetDeadlines(probationEndInDays is { } p ? today.AddDays(p) : null, contractEndInDays is { } c ? today.AddDays(c) : null);
            db.Employments.Add(employment);
            await db.SaveChangesAsync(ct);
        }

        var agro = await Unit(center, "Агроном", 4m);
        var store = await Unit(center, "Комірник", 2m);
        var drivers = await Unit(east, "Водій-експедитор", 3m);
        var sales = await Unit(east, "Менеджер з продажу", 2m);
        var fieldAgro = await Unit(field, "Агроном", 3m);

        await Employ("Мельник", "Олена", agro, 2100);
        await Employ("Коваль", "Андрій", agro, 1400);
        await Employ("Бондар", "Ірина", agro, 300, null, 0.5m);
        await Employ("Ткач", "Василь", store, 900);
        await Employ("Шевчук", "Марко", drivers, 1700);
        await Employ("Лисенко", "Петро", drivers, 800);
        await Employ("Савчук", "Надія", sales, 450, contractEndInDays: 40);
        await Employ("Гриценко", "Тарас", fieldAgro, 600, contractEndInDays: 12);
        await Employ("Остапенко", "Юлія", fieldAgro, 250, probationEndInDays: 20);
        // Вибулі: один у когорті раннього відтоку, двоє давніших (для плитки плинності).
        await Employ("Кравець", "Денис", drivers, 320, 200);
        await Employ("Руденко", "Світлана", sales, 1200, 90);
        await Employ("Поліщук", "Богдан", store, 1500, 40);
        return root.Id;
    }

    /// <summary>Вакансії, кандидат, заявка на погодженні й справи адаптації; потрібні користувачі «Керівник Тестовий» і «Кадровик Тестовий».</summary>
    public static async Task SeedWork(IServiceProvider sp, Guid manager, Guid hr, Guid? mentor, bool recruiting, CancellationToken ct)
    {
        var org = sp.GetRequiredService<OrgDbContext>();
        var time = sp.GetRequiredService<TimeProvider>();
        var departments = await org.Departments.AsNoTracking().Where(d => d.Source == Source).ToListAsync(ct);
        if (departments.Count == 0) return;
        var center = departments.First(d => d.ExtRef == "CENTER");
        var east = departments.First(d => d.ExtRef == "EAST");
        // На тестовому стенді (StandSeed) у підборі лише реальні вакансії й кандидати: вигадані вакансії кластера не сідимо.
        if (recruiting) await SeedRecruiting(sp.GetRequiredService<RecruitingDbContext>(), org, manager, hr, center, east, time, ct);
        await SeedOnboarding(sp.GetRequiredService<OnboardingDbContext>(), sp.GetRequiredService<AccessDbContext>(), manager, mentor, center, time, ct);
    }

    private static async Task SeedRecruiting(
        RecruitingDbContext db, OrgDbContext org, Guid manager, Guid hr, Department center, Department east, TimeProvider time, CancellationToken ct)
    {
        var ids = new[] { center.Id, east.Id };
        if (await db.Requisitions.AnyAsync(r => ids.Contains(r.DepartmentId), ct)) return;
        var now = time.GetUtcNow();
        // Усе або нічого: напіврозсіяні заявки зробили б сід неідемпотентним.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        async Task<StaffingUnitInfo?> Info(Department d, string position)
        {
            var row = await (from u in org.StaffingUnits.AsNoTracking()
                             join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                             where u.DepartmentId == d.Id && p.Name == position
                             select new { u.Id, u.Rate, PositionId = p.Id }).FirstOrDefaultAsync(ct);
            // Штатної одиниці немає (кластер змінено вручну) — не валимо мігратор: заявку не створюємо.
            if (row is null) return null;
            return new StaffingUnitInfo(row.Id, d.Id, d.Name, position, null, row.Rate, null, null) { PositionId = row.PositionId };
        }
        async Task<Requisition?> Requisition(Department d, string position, int headcount)
        {
            if (await Info(d, position) is not { } info) return null;
            var r = Hrm.Modules.Recruiting.Domain.Requisition.Create(info, headcount, "{\"reason\":\"Розширення команди (вигадано)\"}");
            db.Requisitions.Add(r);
            await db.SaveChangesAsync(ct);
            // Автора штампує інтерсептор за поточним користувачем (у мігратора його немає): ставимо керівника напряму.
            await db.Database.ExecuteSqlInterpolatedAsync($"update recruit.requisition set created_by = {manager} where id = {r.Id}", ct);
            await db.Entry(r).ReloadAsync(ct);
            r.Submit(manager, now.AddDays(-3));
            await db.SaveChangesAsync(ct);
            return r;
        }
        async Task<Vacancy> Open(Requisition r, int openedDaysAgo)
        {
            var v = r.Approve(hr, now.AddDays(-openedDaysAgo), null);
            db.Vacancies.Add(v);
            await db.SaveChangesAsync(ct);
            return v;
        }

        if (await Requisition(center, "Агроном", 1) is not { } r1 || await Requisition(east, "Водій-експедитор", 2) is not { } r2) return;
        var v1 = await Open(r1, 75);
        var v2 = await Open(r2, 20);
        await Requisition(east, "Менеджер з продажу", 1);   // лишається на погодженні: вхідна дія кадровика

        // Кандидат (вигаданий, без контактів) на співбесіді керівника: рішення очікується від «Керівника Тестового».
        var source = await db.Sources.AsNoTracking().OrderBy(s => s.SortOrder).FirstAsync(ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, ct);
        var candidate = Candidate.Create("Кандидат Вигаданий Полтавський", null, [], "Полтава", source.Id, DateOnly.FromDateTime(now.UtcDateTime));
        db.Candidates.Add(candidate);
        await db.SaveChangesAsync(ct);
        var context = new StageChangeContext(v1.Title, v1.DepartmentName, manager, false);
        var application = JobApplication.Start(candidate.Id, v1, null);
        db.Applications.Add(application);
        await db.SaveChangesAsync(ct);
        db.Transitions.Add(application.MoveTo(stages["received"], null, now.AddDays(-9), null, null, false, null, context));
        foreach (var (from, to, daysAgo) in new[] { ("received", "screening", 8), ("screening", "hr_interview", 5), ("hr_interview", "manager_interview", 2) })
            db.Transitions.Add(application.MoveTo(stages[to], from, now.AddDays(-daysAgo), null, null, false, null, context));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        _ = v2;
    }

    private static async Task SeedOnboarding(
        OnboardingDbContext db, AccessDbContext access, Guid manager, Guid? mentor, Department center, TimeProvider time, CancellationToken ct)
    {
        if (await db.Templates.AnyAsync(t => t.Name == Template, ct)) return;
        var today = Today(time);
        var template = new ChecklistTemplate(Template, null, null, center.Id, false);
        db.Templates.Add(template);
        (string Phase, string Category, string Title, string Kind, string? Role, int? Offset, bool Approval)[] items =
        [
            (Phases.Preboarding, Categories.Access, "Доступ до карт полів (потребує погодження)", AssigneeKinds.Role, "it_admin", -1, true),
            (Phases.Preboarding, Categories.Workplace, "Спецодяг і взуття", AssigneeKinds.Role, "facilities", -1, false),
            (Phases.Probation, Categories.Other, "План задач на випробувальний термін: 3–5 цілей", AssigneeKinds.Manager, null, 3, false)
        ];
        for (var i = 0; i < items.Length; i++)
        {
            var it = items[i];
            db.Items.Add(new ChecklistItem(template.Id, it.Phase, it.Category, it.Title, null, it.Kind, it.Role, it.Offset, it.Approval, i + 1, null));
        }
        await db.SaveChangesAsync(ct);

        var definitions = await db.CheckpointDefinitions.AsNoTracking().OrderBy(d => d.Day).ToListAsync(ct);
        foreach (var (fullName, start, probation) in new[]
                 {
                     ("Кириленко Тест Вигаданий", today.AddDays(12), false),
                     ("Сидоренко Тест Вигаданий", today.AddDays(-82), true)   // ВТ завершується за 7 днів
                 })
        {
            var c = OnboardingCase.Create(CaseSources.Manual, null, null, null, fullName, null, center.Id, center.Name, null, null,
                "Агроном", manager, template.Id, false);
            c.SetMentor(mentor);
            c.SetSchedule(start, new TimeOnly(9, 0), "м. Полтава, вул. Тестова, 1 (вигадана адреса)", "Наставник Тестовий");
            c.SetProbationEnd(Deadlines.ProbationEnd(start, 90));
            db.Cases.Add(c);
            foreach (var (item, order) in items.Select((x, i) => (x, i + 1)))
                db.Tasks.Add(CaseTask.Create(c, null, item.Phase, item.Category, item.Title, null, item.Kind, item.Role, item.Offset, null, false, item.Approval, order, null, today));
            foreach (var d in definitions)
            {
                var due = Deadlines.CheckpointDue(start, d.Day);
                db.Checkpoints.Add(new Checkpoint(c.Id, d, d.Day, due, due <= today ? CheckpointStatuses.Due : CheckpointStatuses.Scheduled));
            }
            if (probation) c.StartProbation();
        }
        await db.SaveChangesAsync(ct);
        _ = access;
    }
}
