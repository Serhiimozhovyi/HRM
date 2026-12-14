using System.Text.Json.Nodes;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Modules.Veterans.Domain;
using Hrm.Modules.Veterans.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using VetCaseEvent = Hrm.Modules.Veterans.Domain.CaseEvent;
using VetStages = Hrm.Modules.Veterans.Domain.VeteranStages;

namespace Hrm.Migrator;

/// <summary>
/// Лише Local, тестовий стенд (deploy/stand): вигадані демо-дані для перевірки ролей. Відділ «Демо-відділ (вигадане)» під коренем стенду з 16 вигаданими
/// працівниками; дві заявки/вакансії двох керівників одного відділу (одна з окладом, одна без) з кандидатами й висновком психолога; черги навчання
/// й ветеранів більші за ліміт головної (12). Військові картки з'являються із заглушки (<c>HrAdmin:Military:Source</c> = <see cref="Source"/>).
/// Типово вимкнено (<see cref="Enabled"/>): без прапорця нічого не створюється. Лише додає: кожен блок пропускається цілком, якщо його дані вже є, і нічого наявного не змінює чи не видаляє — безпечно на живій базі стенду.
/// </summary>
internal static partial class StandDemoSeed
{
    public const string Source = "seed:stand-demo";
    private const int People = 16;
    private const int QueueSize = 14;
    private const decimal DemoSalary = 42000m;
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    /// <summary>Демо-набір вимкнено за замовчуванням: вмикається <c>StandSeed:Demo</c> = 1/true (змінна <c>STAND_DEMO</c> у deploy/stand).</summary>
    public static bool Enabled(IConfiguration config) => config["StandSeed:Demo"]?.Trim().ToLowerInvariant() is "1" or "true";

    public sealed record Actors(Guid Recruiter, Guid ManagerA, Guid ManagerB, Guid Hr, Guid? Psychologist, Guid? Coordinator, Guid? Lead, Guid? LearningAdmin, Guid? Employee = null, Guid? Cnb = null,
        Guid? PayApprover = null);

    /// <summary>Повертає демо-відділ (для блоків LocalSeeder, які на Local засіваються на зразку) або null, якщо демо-набір вимкнено.</summary>
    public static async Task<Guid?> Run(IServiceProvider sp, Guid root, Actors who, CancellationToken ct)
    {
        if (!Enabled(sp.GetRequiredService<IConfiguration>())) return null;
        var org = sp.GetRequiredService<OrgDbContext>();
        var time = sp.GetRequiredService<TimeProvider>();
        var (enterprise, statsDepartment) = await SeedEnterprise(org, root, ct);
        var department = await SeedOrg(org, root, enterprise, time, ct);
        await SeedRecruiting(sp, org, department, who, time, ct);
        // Повний набір (кожен блок — власна охорона й транзакція; стенд, де вже був старий демо-сід, добудовується).
        await SeedPipeline(sp, department.Id, who, time, ct);
        await SeedOffers(sp, department.Id, time, ct);
        await SeedQuestionnaires(sp, department.Id, who, time, ct);
        await SeedAi(sp, department.Id, who, time, ct);
        await SeedApprovals(sp, org, department, who, time, ct);
        await SeedCompensation(sp, org, department, time, ct);
        var employeeRow = await SeedEmployee(sp, org, department, who, time, ct);
        // План адаптації й запис до психолога для входу employee — лише якщо вхід справді прив'язано саме до вигаданої особи сіду.
        (Guid Person, Guid Employment)? employee = employeeRow is { Linked: true } e ? (e.Person, e.Employment) : null;
        if (who.LearningAdmin is { } needAdmin) await SeedNeeds(sp, department.Id, needAdmin, time, ct);
        await SeedExits(sp, org, department, who, time, ct);
        await SeedExitAnalytics(sp, statsDepartment, who.ManagerA, time, ct);
        await SeedExitReasons(sp, statsDepartment, who.ManagerA, time, ct);
        await SeedOnboardingPlans(sp, department, who, employee, time, ct);
        await SeedOwnRequests(sp, department, [who.ManagerB, who.Cnb, who.PayApprover], time, ct);
        await SeedPayRequest(sp, Source, who.ManagerA, time, ct);
        await SeedPayRequest(sp, PoltavaSeed.Source, who.ManagerA, time, ct);
        await SeedHeldRun(sp, time, ct);
        if (who.Psychologist is { } psychologistUser)
        {
            await SeedPipelineConclusion(sp, department.Id, psychologistUser, ct);
            await SeedPsychology(sp, psychologistUser, who, employee, enterprise, time, ct);
        }
        var people = await org.Employments.AsNoTracking().Where(e => e.Source == Source && e.ExtRef.StartsWith("M")).OrderBy(e => e.ExtRef)
            .Select(e => new Person_(e.PersonId, e.Id)).ToListAsync(ct);
        if (people.Count == 0) return department.Id;
        if (who.LearningAdmin is { } admin)
        {
            await SeedLearningRequests(sp.GetRequiredService<DevelopmentDbContext>(), department.Id, people, who.ManagerA, time, ct);
            await SeedPlans(sp.GetRequiredService<DevelopmentDbContext>(), department.Id, people, admin, time, ct);
        }
        if (who.Coordinator is { } coordinator) await SeedVeterans(sp, department.Id, people, coordinator, time, ct);
        await SeedVeteranWork(sp, department.Id, who.Lead, time, ct);
        // Військові картки: заглушка джерела «seed:stand-demo» (config HrAdmin__Military__Source у compose стенду); лише якщо записів ще немає.
        var jobs = sp.GetRequiredService<Hrm.Modules.HrAdmin.Contracts.IHrControlJobs>();
        if (!await sp.GetRequiredService<Hrm.Modules.HrAdmin.Infrastructure.HrAdminDbContext>().MilitaryRecords.AnyAsync(ct)
            && sp.GetRequiredService<IConfiguration>()["HrAdmin:Military:Source"] == Source)
            await jobs.RunMilitarySync(ct);
        return department.Id;
    }

    private sealed record Person_(Guid PersonId, Guid EmploymentId);

    private static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Kyiv).DateTime);

    private static async Task<Department> SeedOrg(OrgDbContext db, Guid root, Guid enterprise, TimeProvider time, CancellationToken ct)
    {
        var existing = await db.Departments.FirstOrDefaultAsync(d => d.Source == Source && d.ExtRef == "DEMO", ct);
        if (existing is not null) return existing;
        var parent = await db.Departments.FirstAsync(d => d.Id == root, ct);
        // Усе або нічого: напівстворений відділ (відділ є, штату чи людей немає) зробив би сід неповним назавжди.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Власне вигадане підприємство (а не реальне підприємство кореня стенду): демо-рядки не змішуються з даними тестувальників у розрізах.
        var department = new Department(Source, "DEMO", enterprise, "Демо-відділ (вигадане)");
        department.Update(enterprise, department.Name, parent.Id);
        department.SetPath(Department.BuildPath(parent.Path, department.Id));
        db.Departments.Add(department);
        await db.SaveChangesAsync(ct);
        var staff = new Position(Source, "P-STAFF", "Демо-спеціаліст", null);
        db.Positions.Add(staff);
        db.Positions.Add(new Position(Source, "P-AGRO", "Демо-агроном", null));
        db.Positions.Add(new Position(Source, "P-MECH", "Демо-механік", null));
        await db.SaveChangesAsync(ct);
        var positions = await db.Positions.AsNoTracking().Where(p => p.Source == Source).ToDictionaryAsync(p => p.ExtRef, p => p.Id, ct);
        var unit = new StaffingUnit(Source, "U-STAFF", department.Id, positions["P-STAFF"], People, null);
        db.StaffingUnits.Add(unit);
        db.StaffingUnits.Add(new StaffingUnit(Source, "U-AGRO", department.Id, positions["P-AGRO"], 1m, DemoSalary));
        db.StaffingUnits.Add(new StaffingUnit(Source, "U-MECH", department.Id, positions["P-MECH"], 1m, null));
        await db.SaveChangesAsync(ct);
        var today = Today(time);
        for (var i = 1; i <= People; i++)
        {
            var person = new Person(Source, $"H{i:00}", $"Вигаданенко-{i:00}", "Тест", null, null, null);
            db.People.Add(person);
            await db.SaveChangesAsync(ct);
            db.Employments.Add(new Employment(Source, $"M{i:00}", person.Id, unit.Id, 1m, today.AddDays(-200 - i * 30), null, null));
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return department;
    }

    /// <summary>
    /// Два керівники одного відділу: заявка/вакансія «Демо-агроном» (автор А, з окладом) і «Демо-механік» (автор Б, без окладу), по 3 кандидати;
    /// на вакансії А один кандидат на «Перевірка психолога» з переданим висновком. Пропускається, якщо в демо-відділі вже є заявки.
    /// </summary>
    private static async Task SeedRecruiting(IServiceProvider sp, OrgDbContext org, Department department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        if (await db.Requisitions.AnyAsync(r => r.DepartmentId == department.Id, ct)) return;
        var now = time.GetUtcNow();
        var units = await (from u in org.StaffingUnits.AsNoTracking()
                           join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                           where u.Source == Source && (u.ExtRef == "U-AGRO" || u.ExtRef == "U-MECH")
                           select new { u.ExtRef, u.Id, u.Rate, u.Salary, PositionId = p.Id, Position = p.Name }).ToListAsync(ct);
        // Частковий штат (відділ без обох штатних одиниць) — не валимо мігратор, просто нічого не засіваємо.
        if (units.Count != 2) return;
        var source = await db.Sources.AsNoTracking().OrderBy(s => s.SortOrder).FirstAsync(ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        async Task<Vacancy> Open(string unitRef, Guid author, string description)
        {
            var u = units.First(x => x.ExtRef == unitRef);
            var info = new StaffingUnitInfo(u.Id, department.Id, department.Name, u.Position, u.Salary, u.Rate, null, null) { PositionId = u.PositionId };
            var fields = new JsonObject
            {
                ["description"] = description, ["responsibilities"] = "Вигадані обов'язки для демонстрації.", ["requirements"] = "Вигадані вимоги.",
                ["conditions"] = "Вигадані умови.", ["vacancyType"] = "permanent"
            };
            var r = Requisition.Create(info, 1, fields.ToJsonString());
            db.Requisitions.Add(r);
            await db.SaveChangesAsync(ct);
            // Автора штампує інтерсептор за поточним користувачем (у мігратора його немає): лише для щойно створеної заявки.
            await db.Database.ExecuteSqlInterpolatedAsync($"update recruit.requisition set created_by = {author} where id = {r.Id}", ct);
            await db.Entry(r).ReloadAsync(ct);
            r.Submit(author, now.AddDays(-12));
            await db.SaveChangesAsync(ct);
            var v = r.Approve(who.Hr, now.AddDays(-10), "Погоджено (демо стенду)");
            db.Vacancies.Add(v);
            await db.SaveChangesAsync(ct);
            return v;
        }

        async Task<JobApplication> Candidate_(string name, Vacancy v, Guid manager, string stage, int daysAgo)
        {
            var candidate = Candidate.Create(name, null, [], "Київ", source.Id, DateOnly.FromDateTime(now.UtcDateTime));
            db.Candidates.Add(candidate);
            await db.SaveChangesAsync(ct);
            var application = JobApplication.Start(candidate.Id, v, who.Recruiter);
            db.Applications.Add(application);
            await db.SaveChangesAsync(ct);
            var context = new StageChangeContext(v.Title, v.DepartmentName, manager, false);
            db.Transitions.Add(application.MoveTo(stages["received"], null, now.AddDays(-daysAgo - 2), null, null, false, null, context));
            if (stage != "received") db.Transitions.Add(application.MoveTo(stages[stage], "received", now.AddDays(-daysAgo), null, null, false, null, context));
            await db.SaveChangesAsync(ct);
            return application;
        }

        var a = await Open("U-AGRO", who.ManagerA, "Вигадана вакансія керівника А (оклад відомий).");
        var b = await Open("U-MECH", who.ManagerB, "Вигадана вакансія керівника Б (без окладу).");
        var psych = await Candidate_("Кандидат Демо А-1 Вигаданий", a, who.ManagerA, RecruitingStages.PsychCheck, 4);
        await Candidate_("Кандидат Демо А-2 Вигаданий", a, who.ManagerA, "manager_interview", 3);
        await Candidate_("Кандидат Демо А-3 Вигаданий", a, who.ManagerA, "received", 1);
        await Candidate_("Кандидат Демо Б-1 Вигаданий", b, who.ManagerB, "manager_interview", 3);
        await Candidate_("Кандидат Демо Б-2 Вигаданий", b, who.ManagerB, "hr_interview", 2);
        await Candidate_("Кандидат Демо Б-3 Вигаданий", b, who.ManagerB, "received", 1);
        await transaction.CommitAsync(ct);
        if (who.Psychologist is { } psychologist) await PsychCandidatesSeed.SeedConclusion(sp, db, psych.Id, psychologist, ct);
    }

    /// <summary>14 погоджених запитів на навчання (статус «нові») — більше за ліміт головної адміністратора навчання. Пропускається, якщо демо-запити вже є.</summary>
    private static async Task SeedLearningRequests(DevelopmentDbContext db, Guid department, List<Person_> people, Guid initiator, TimeProvider time, CancellationToken ct)
    {
        if (await db.Requests.AnyAsync(r => r.HrRequestNumber.StartsWith("ДЕМО-"), ct)) return;
        var today = Today(time);
        for (var i = 0; i < QueueSize; i++)
        {
            var p = people[i % people.Count];
            db.Requests.Add(new LearningRequest(Guid.CreateVersion7(), $"ДЕМО-{i + 1:000}", p.PersonId, p.EmploymentId, department, initiator,
                $"Вигаданий курс {i + 1} (демо)", "Вигаданий навчальний центр", "external", today.AddDays(5 + i), today.AddDays(7 + i)));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>14 активних ІПР із настав строком перегляду (черга «ІПР до перегляду»). Пропускається, якщо демо-плани вже є.</summary>
    private static async Task SeedPlans(DevelopmentDbContext db, Guid department, List<Person_> people, Guid admin, TimeProvider time, CancellationToken ct)
    {
        const string prefix = "ІПР (демо) ";
        if (await db.Idps.AnyAsync(p => p.Title.StartsWith(prefix), ct)) return;
        var now = time.GetUtcNow();
        var today = Today(time);
        for (var i = 0; i < QueueSize; i++)
        {
            var plan = new Idp(Guid.CreateVersion7(), people[i % people.Count].PersonId, department, null, $"{prefix}{i + 1}", today.AddDays(-120), today.AddMonths(8), admin);
            db.Idps.Add(plan);
            plan.Activate(now.AddDays(-100), today.AddDays(-(i % 5)));
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>14 справ ветеранів координатора (вигадані тексти) із запитами й наступними діями — черга «Мої справи» більша за ліміт. Пропускається, якщо демо-справи вже є.</summary>
    private static async Task SeedVeterans(IServiceProvider sp, Guid department, List<Person_> people, Guid coordinator, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<VeteransDbContext>();
        if (await db.Cases.AnyAsync(c => c.DepartmentId == department, ct)) return;
        var protector = sp.GetRequiredService<IFieldProtector>();
        var now = time.GetUtcNow();
        var today = Today(time);
        string Seal(string text, string context) => protector.Protect(text, context);
        string[] categories = [VeteranCategories.Veteran, VeteranCategories.Demobilized, VeteranCategories.Serving];
        string[] stages = [VetStages.Intake, VetStages.Active, VetStages.Adaptation];
        string[] topics = ["workplace", "schedule", "documents", "education", "other"];
        for (var i = 0; i < QueueSize; i++)
        {
            var caseId = Guid.CreateVersion7();
            var card = VeteranCase.Create(caseId, people[i % people.Count].PersonId, department, categories[i % categories.Length], stages[i % stages.Length], coordinator,
                today.AddDays(-30), today.AddDays(-30), VeteranContactChannels.Phone, today.AddDays(i % 4), false, "", VeteranCaseSources.Manual);
            db.Cases.Add(card);
            await db.SaveChangesAsync(ct);
            var requestId = Guid.CreateVersion7();
            var request = SupportRequest.Create(requestId, caseId, topics[i % topics.Length], Seal($"Вигадане: запит супроводу {i + 1}", $"veterans.support_request:{requestId}:title"), today.AddDays(-10), null);
            request.SetNextAction(Seal($"Вигадане: наступний крок {i + 1}", $"veterans.support_request:{requestId}:next_action_text"), coordinator, "", today.AddDays(i - 3));
            db.Requests.Add(request);
            var eventId = Guid.CreateVersion7();
            db.Events.Add(VetCaseEvent.Create(eventId, caseId, null, now.AddDays(-30), coordinator, CaseEventKinds.Opened,
                protector.Protect("{\"changes\":null,\"note\":null}", $"veterans.case_event:{eventId}:data")));
            await db.SaveChangesAsync(ct);
        }
    }
}
