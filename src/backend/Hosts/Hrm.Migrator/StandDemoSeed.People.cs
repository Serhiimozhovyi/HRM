using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Демо-набір для особистих сторінок і решти розділів: вигаданий працівник для тестового входу <c>employee</c>, річна потреба в навчанні,
/// справи звільнення на різних кроках, групові заходи й запис працівника до психолога, висновок психолога по другому кандидату.
/// Кожен блок — своя охорона й транзакція; лише додає.
/// </summary>
internal static partial class StandDemoSeed
{
    public const string EmployeePerson = "Працівенко";
    private const string NeedCourse = "Пожежна безпека (вигадане)";
    private const string GroupSuffix = "(демо стенду)";
    private const string ExitPrefix = "Звільнюк";

    /// <summary>
    /// Вигадане підприємство демо-набору й окремий відділ «Демо-аналітика (вигадане)» під коренем стенду. Новий демо-відділ створюється вже на цьому
    /// підприємстві; але стенд, де демо-відділ з'явився раніше (з реальним підприємством кореня), відділ не переносимо (лише додаємо), тож рядки для
    /// аналітики з порогом малих груп (звільнення, статистика психслужби) завжди йдуть у відділ аналітики на вигаданому підприємстві: віднімання від
    /// розрізу реальних даних тестувальників не відкриває малих груп. Охорона — за ExtRef.
    /// </summary>
    private static async Task<(Guid Enterprise, Department Stats)> SeedEnterprise(OrgDbContext db, Guid root, CancellationToken ct)
    {
        var enterprise = await db.Enterprises.FirstOrDefaultAsync(e => e.Source == Source && e.ExtRef == "E-DEMO", ct);
        var stats = await db.Departments.FirstOrDefaultAsync(d => d.Source == Source && d.ExtRef == "DEMO-STAT", ct);
        if (enterprise is not null && stats is not null) return (enterprise.Id, stats);
        var parent = await db.Departments.FirstAsync(d => d.Id == root, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (enterprise is null)
        {
            enterprise = new Enterprise(Source, "E-DEMO", "Вигадане підприємство (демо)");
            db.Enterprises.Add(enterprise);
            await db.SaveChangesAsync(ct);
        }
        if (stats is null)
        {
            stats = new Department(Source, "DEMO-STAT", enterprise.Id, "Демо-аналітика (вигадане)");
            stats.Update(enterprise.Id, stats.Name, parent.Id);
            stats.SetPath(Department.BuildPath(parent.Path, stats.Id));
            db.Departments.Add(stats);
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return (enterprise.Id, stats);
    }

    /// <summary>
    /// Вигадана особа «Працівенко Тест» у демо-відділі (з окладом) і прив'язка до неї тестового входу <c>employee</c> (лише якщо вхід ще ні з ким не
    /// зв'язаний; права не змінюються). Для неї — запит на навчання й ІПР, щоб особисті сторінки не були порожні. Повертає особу.
    /// </summary>
    private static async Task<(Guid Person, Guid Employment, bool Linked)?> SeedEmployee(IServiceProvider sp, OrgDbContext org, Department department, Actors who,
        TimeProvider time, CancellationToken ct)
    {
        var today = Today(time);
        var existing = await org.Employments.AsNoTracking().Where(e => e.Source == Source && e.ExtRef == "E-W01")
            .Select(e => new { e.PersonId, e.Id }).FirstOrDefaultAsync(ct);
        if (existing is null)
        {
            var unit = await org.StaffingUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Source == Source && u.ExtRef == "U-STAFF", ct);
            if (unit is null) return null;
            await using var transaction = await org.Database.BeginTransactionAsync(ct);
            var person = new Person(Source, "W01", EmployeePerson, "Тест", null, null, null);
            org.People.Add(person);
            await org.SaveChangesAsync(ct);
            var employment = new Employment(Source, "E-W01", person.Id, unit.Id, 1m, today.AddDays(-300), null, 30000m);
            org.Employments.Add(employment);
            await org.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            existing = new { PersonId = person.Id, employment.Id };
        }

        var linked = false;
        if (who.Employee is { } userId)
        {
            var access = sp.GetRequiredService<AccessDbContext>();
            var user = await access.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is { EmployeeId: null })
            {
                user.LinkEmployee(existing.PersonId);
                await access.SaveChangesAsync(ct);
            }
            // Вхід, уже прив'язаний до іншої (живої) особи, не чіпаємо — і далі не будуємо для нього план чи запис.
            linked = user?.EmployeeId == existing.PersonId;
        }

        var dev = sp.GetRequiredService<DevelopmentDbContext>();
        if (!await dev.Requests.AnyAsync(r => r.HrRequestNumber == "ДЕМО2-W01", ct))
        {
            dev.Requests.Add(new LearningRequest(Guid.CreateVersion7(), "ДЕМО2-W01", existing.PersonId, existing.Id, department.Id, who.ManagerA,
                "Вигаданий курс Excel для працівника (демо)", "Вигаданий навчальний центр", "external", today.AddDays(10), today.AddDays(12)));
            await dev.SaveChangesAsync(ct);
        }
        const string plan = "Демо-ІПР працівника";
        if (who.LearningAdmin is { } admin && !await dev.Idps.AnyAsync(p => p.Title == plan, ct))
        {
            var idp = new Idp(Guid.CreateVersion7(), existing.PersonId, department.Id, null, plan, today.AddDays(-60), today.AddMonths(10), admin);
            dev.Idps.Add(idp);
            idp.Activate(time.GetUtcNow().AddDays(-50), today.AddDays(30));
            await dev.SaveChangesAsync(ct);
        }
        return (existing.PersonId, existing.Id, linked);
    }

    /// <summary>
    /// Річна потреба в навчанні: вигаданий курс <see cref="NeedCourse"/> і вже завершений розрахунок на поточний рік (рядок підприємства, 6 осіб).
    /// Кнопка запуску розрахунку лишається робочою. Охорона — курс за назвою.
    /// </summary>
    private static async Task SeedNeeds(IServiceProvider sp, Guid department, Guid admin, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        if (await db.Courses.AnyAsync(c => c.Title == NeedCourse, ct)) return;
        var org = sp.GetRequiredService<OrgDbContext>();
        var enterprise = await org.Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.EnterpriseId).FirstAsync(ct);
        var people = await org.Employments.AsNoTracking().Where(e => e.Source == Source && e.ExtRef.StartsWith("M")).OrderBy(e => e.ExtRef)
            .Select(e => e.PersonId).Take(8).ToListAsync(ct);
        if (people.Count < 8) return;
        var now = time.GetUtcNow();
        var today = Today(time);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var course = Course.NewHrm(NeedCourse, "Вигаданий навчальний центр", CourseDirections.Safety, CourseFormats.Classroom, 2m, null,
            "Вигаданий обов'язковий курс для демонстрації річної потреби.", 365);
        db.Courses.Add(course);
        await db.SaveChangesAsync(ct);
        // Розрахунок лише по демо-курсу (а не «усі обов'язкові види»): не підміняє останній загальний розрахунок тестувальника.
        var calc = NeedCalc.Request(today.Year, course.Id, admin);
        calc.Begin(now.AddMinutes(-5));
        calc.Finish(now.AddMinutes(-4));
        db.NeedCalcs.Add(calc);
        await db.SaveChangesAsync(ct);
        // Охоплено 8: двоє з чинним строком, шестеро потребують навчання.
        db.NeedRows.Add(new NeedRow(calc.Id, course.Id, enterprise, 6, 8, 2));
        for (var i = 0; i < people.Count; i++)
            db.NeedPeople.Add(new NeedPerson(calc.Id, course.Id, people[i], enterprise, department, i < 2 ? new DateOnly(today.Year + 1, 3, 1) : i % 2 == 0 ? null : today.AddMonths(-2)));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Справи звільнення демо-працівників на різних кроках: щойно відкрита, підтверджена керівником, наказ і розрахунок оформлено, закрита й скасована.
    /// Охорона — справи з ПІБ на <see cref="ExitPrefix"/>.
    /// </summary>
    private static async Task SeedExits(IServiceProvider sp, OrgDbContext org, Department department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<OnboardingDbContext>();
        if (await db.ExitCases.AnyAsync(c => c.LeaverName.StartsWith(ExitPrefix + " "), ct)) return;
        var templateId = await db.Templates.AsNoTracking().Where(t => t.IsDefault && t.Active && t.Process == TemplateProcesses.Offboarding)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (templateId is null) return;
        var items = await db.Items.AsNoTracking().Where(i => i.TemplateId == templateId && i.Process == TemplateProcesses.Offboarding)
            .OrderBy(i => i.SortOrder).ToListAsync(ct);
        var people = await org.Employments.AsNoTracking().Where(e => e.Source == Source && e.ExtRef.StartsWith("M")).OrderByDescending(e => e.ExtRef)
            .Select(e => new { e.PersonId, e.Id }).Take(5).ToListAsync(ct);
        if (people.Count < 5) return;
        var now = time.GetUtcNow();
        var today = Today(time);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        string[] names = ["Олег", "Тетяна", "Роман", "Світлана", "Юрій"];
        int[] lastDays = [21, 10, 3, -10, 14];
        for (var i = 0; i < 5; i++)
        {
            var lastDay = today.AddDays(lastDays[i]);
            var c = ExitCase.Create(ExitSources.Manual, null, people[i].PersonId, people[i].Id, $"{ExitPrefix} {names[i]} Вигаданий", null, department.Id, department.Name,
                null, "Демо-спеціаліст", who.ManagerA, templateId.Value, lastDay, lastDay.AddDays(-14), ExitReasonCategories.Voluntary);
            db.ExitCases.Add(c);
            foreach (var item in items)
                db.ExitTasks.Add(ExitTask.Create(c, item.Id, item.Phase, item.Category, item.Title, item.Description, item.AssigneeKind, item.AssigneeRole,
                    item.OffsetDays, null, false, item.RequiresApproval, item.SortOrder, item.ProcessStep, today));
            if (i >= 1 && i <= 3) c.ConfirmByManager(who.ManagerA, ExitRehire.Yes, "Вигаданий коментар (демо)", now.AddDays(-5), false);
            if (i >= 2 && i <= 3)
            {
                c.AckOrder(who.Hr, now.AddDays(-3));
                c.AckSettlement(who.Hr, now.AddDays(-2));
            }
            if (i == 4) c.Cancel("Вигадана причина: працівник передумав (демо)", now.AddDays(-1));
            await db.SaveChangesAsync(ct);
            if (i == 3)
            {
                c.Separate(0);
                await db.SaveChangesAsync(ct);
                c.Close(now.AddDays(-1));
                await db.SaveChangesAsync(ct);
            }
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>Висновок психолога (картка Psychology) для кандидата <c>Етапенко</c> на «Перевірка психолога»; охорона — у <see cref="PsychCandidatesSeed.SeedConclusion"/>.</summary>
    private static async Task SeedPipelineConclusion(IServiceProvider sp, Guid department, Guid psychologist, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        var application = await (from a in db.Applications.AsNoTracking()
                                 join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                                 where a.DepartmentId == department && a.StageCode == RecruitingStages.PsychCheck && c.FullName.StartsWith(PipelinePrefix + " ")
                                 select a.Id).FirstOrDefaultAsync(ct);
        if (application != Guid.Empty) await PsychCandidatesSeed.SeedConclusion(sp, db, application, psychologist, ct);
    }

    /// <summary>
    /// Групові заходи психолога: оголошений із самозаписом (через тиждень), проведений із підсумком і чернетка. Охорона — назви з <see cref="GroupSuffix"/>.
    /// </summary>
    private static async Task SeedGroups(PsychDbContext db, PsychCrypto crypto, Staff staff, Guid? enterprise, TimeProvider time, CancellationToken ct)
    {
        if (await db.GroupEvents.AnyAsync(g => g.Title.EndsWith(GroupSuffix), ct)) return;
        var today = Today(time);
        DateTimeOffset At(DateOnly day, int hour) => new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, 0)), Kyiv), TimeSpan.Zero);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (kind, title, day, state) in new[]
                 {
                     (GroupKinds.Training, $"Тренінг «Стрес-менеджмент» {GroupSuffix}", today.AddDays(7), GroupStatuses.Announced),
                     (GroupKinds.Lecture, $"Лекція «Сон і відновлення» {GroupSuffix}", today.AddDays(-7), GroupStatuses.Held),
                     (GroupKinds.SupportGroup, $"Група підтримки {GroupSuffix}", today.AddDays(14), GroupStatuses.Draft)
                 })
        {
            var e = new GroupEvent(kind, title);
            e.SetCard(kind, title, "Вигаданий опис заходу для демо стенду.", "Вигадана мета.", staff.Id, null, At(day, 15), At(day, 17), Formats.InPerson,
                "Вигадана зала, 2 поверх", 20, enterprise is { } id ? [id] : [], true, At(day, 12));
            db.GroupEvents.Add(e);
            if (state != GroupStatuses.Draft) e.Announce();
            if (state == GroupStatuses.Held) e.MarkHeld(12, crypto.Protect("group_event", e.Id, "summary", "Вигаданий підсумок: захід пройшов за планом (демо)."));
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Запис тестового входу <c>employee</c> до психолога на найближчий вільний слот (клієнт-самозапис). Охорона — клієнт за хешем користувача.</summary>
    private static async Task SeedEmployeeBooking(PsychDbContext db, PsychCrypto crypto, Staff staff, Guid userId, Guid personId, TimeProvider time, CancellationToken ct)
    {
        var hash = crypto.UserHash(userId);
        if (await db.Clients.AnyAsync(c => c.UserHash == hash, ct)) return;
        var now = time.GetUtcNow();
        // Власний слот сіду (через 2 дні о 17:00), а не вільний слот, який міг створити психолог.
        var day = Today(time).AddDays(2);
        var startsAt = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(17, 0)), Kyiv), TimeSpan.Zero);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var slot = new Slot(staff.Id, startsAt, startsAt.AddMinutes(50), Formats.All);
        db.Slots.Add(slot);
        await db.SaveChangesAsync(ct);
        var client = new Client(hash, crypto.PersonHash(personId), null, ClientCategories.Employee, 1, now, ConsentSources.SelfService);
        client.SetProtected(
            crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(userId, personId)),
            crypto.Protect("client", client.Id, "name", $"{EmployeePerson} Тест"),
            crypto.ProtectJson("client", client.Id, "org", new OrgSnapshot(null, "Демо-відділ (вигадане)", "Демо-спеціаліст", "self")));
        db.Clients.Add(client);
        var id = Guid.CreateVersion7();
        var booking = Booking.Create(slot, client.Id, Formats.Online, null, id);
        booking.SetRequest(crypto.Protect("booking", id, "request", "Вигаданий запит: хочу обговорити робоче навантаження (демо)."));
        db.Bookings.Add(booking);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
