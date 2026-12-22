using System.Text.Json.Nodes;
using Hrm.Modules.CandidatePortal.Application;
using Hrm.Modules.CandidatePortal.Contracts;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Modules.CandidatePortal.Infrastructure;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Повний демо-набір стенду: щоб у тестувальників HR не було порожніх сторінок. Кандидати на кожному етапі воронки, офер (скасована версія й чернетка),
/// анкети кандидатів у всіх статусах (одна — з посиланням, лист із яким іде звичайним шляхом пошти в Mailpit), заявки на підбір на погодженні,
/// відхилена й чернетка, діапазони окладів і працівники нижче діапазону, вільні слоти й консультації психолога (без змісту), навчальне заняття.
/// Лише вигадані імена й контакти (<c>@example.test</c>, <c>+380000000NN</c>). Кожен блок — власна охорона й транзакція: лише додає, нічого наявного не змінює,
/// і стенд, де вже був старий демо-сід, добудовується.
/// </summary>
internal static partial class StandDemoSeed
{
    /// <summary>Вигаданий кандидат, якому сід надсилає справжнього листа з посиланням на анкету (Mailpit стенду).</summary>
    public const string PortalCandidate = "Анкетенко Олена Вигадана";
    public const string PortalCandidateEmail = "olena.anketenko@example.test";

    private const string PipelinePrefix = "Етапенко";
    private const string TrainingTitle = "Охорона праці: демо-заняття (вигадане)";
    private static readonly string[] FirstNames = ["Андрій", "Богдана", "Василь", "Галина", "Дмитро", "Євгенія", "Жанна", "Зіновій", "Ірина", "Костянтин", "Лариса", "Микола"];

    private static string Phone(int n) => $"+380000000{n:00}";

    private sealed record DemoVacancy(Vacancy Vacancy, Guid Manager);

    /// <summary>Вакансії демо-відділу: «Демо-агроном» (керівник А) і «Демо-механік» (керівник Б).</summary>
    private static async Task<List<DemoVacancy>> Vacancies(RecruitingDbContext db, Guid department, Actors who, CancellationToken ct)
    {
        var rows = await (from v in db.Vacancies.AsNoTracking()
                          join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                          where v.DepartmentId == department && v.Status == VacancyStatus.Open
                          orderby v.OpenedAt, v.Id
                          select new { Vacancy = v, r.CreatedBy }).ToListAsync(ct);
        return rows.Select(x => new DemoVacancy(x.Vacancy, x.CreatedBy == who.ManagerB ? who.ManagerB : who.ManagerA)).ToList();
    }

    private static async Task<JobApplication> AddCandidate(RecruitingDbContext db, DemoVacancy v, string name, string email, int phone, Guid recruiter,
        DateTimeOffset at, CancellationToken ct, bool quiet = false)
    {
        var source = await db.Sources.AsNoTracking().OrderBy(s => s.SortOrder).FirstAsync(ct);
        var candidate = Candidate.Create(name, email, [Phone(phone)], "Київ", source.Id, DateOnly.FromDateTime(at.UtcDateTime));
        db.Candidates.Add(candidate);
        await db.SaveChangesAsync(ct);
        var application = JobApplication.Start(candidate.Id, v.Vacancy, recruiter);
        db.Applications.Add(application);
        await db.SaveChangesAsync(ct);
        var received = await db.Stages.AsNoTracking().FirstAsync(s => s.Code == "received", ct);
        db.Transitions.Add(application.MoveTo(received, null, at, null, null, false, null, Context(v, true)));
        // quiet: без ApplicationStageChanged в outbox (сповіщення керівникам, автостворення адаптації, автонадсилання анкети) — для демо-рядків,
        // яким побічні дії не потрібні.
        if (quiet) application.ClearEvents();
        await db.SaveChangesAsync(ct);
        return application;
    }

    private static StageChangeContext Context(DemoVacancy v, bool hasEmail) => new(v.Vacancy.Title, v.Vacancy.DepartmentName, v.Manager, hasEmail);

    /// <summary>
    /// По одному вигаданому кандидату на кожному активному етапі воронки (у тому числі «Найм» і «Відмова»), навпереміну на вакансіях двох керівників.
    /// Охорона — кандидати з прізвищем <see cref="PipelinePrefix"/>.
    /// </summary>
    private static async Task SeedPipeline(IServiceProvider sp, Guid department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        if (await db.Candidates.AnyAsync(c => c.FullName.StartsWith(PipelinePrefix + " "), ct)) return;
        var vacancies = await Vacancies(db, department, who, ct);
        if (vacancies.Count < 2) return;
        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct);
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var v = vacancies[i % 2];
            var name = $"{PipelinePrefix} {FirstNames[i % FirstNames.Length]} Вигаданий-{i + 1:00}";
            var application = await AddCandidate(db, v, name, $"etap{i + 1:00}@example.test", 10 + i, who.Recruiter, now.AddDays(-(stages.Count - i) - 2), ct);
            if (stage.Code == "received") continue;
            var reason = stage.Code == RecruitingStages.Rejected ? "Вигадана причина відмови (демо стенду)" : null;
            db.Transitions.Add(application.MoveTo(stage, "received", now.AddDays(-(stages.Count - i)), who.Recruiter, "Демо стенду", false, reason, Context(v, true)));
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>Офер для кандидата на етапі «Офер» демо-відділу: версія 1 скасована, версія 2 — чернетка, що чекає окладу від C&amp;B. Охорона — будь-який офер демо-відділу.</summary>
    private static async Task SeedOffers(IServiceProvider sp, Guid department, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        if (await db.Offers.AnyAsync(o => o.DepartmentId == department, ct)) return;
        var row = await (from a in db.Applications.AsNoTracking()
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         where a.DepartmentId == department && a.StageCode == RecruitingStages.Offer && a.Status == ApplicationStatus.Active
                         orderby a.Id
                         select new { a.Id, v.Title, v.Salary }).FirstOrDefaultAsync(ct);
        if (row is null) return;
        var now = time.GetUtcNow();
        var today = Today(time);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var first = new Offer(row.Id, 1, department);
        first.SetTerms(row.Title, today.AddDays(14), 3, "Вигадані умови: графік 5/2, 8 годин (демо).", today.AddDays(5));
        first.SetSalary(row.Salary ?? DemoSalary, "UAH", null, now.AddDays(-2));
        db.Offers.Add(first);
        await db.SaveChangesAsync(ct);
        first.Cancel(now.AddDays(-1));
        await db.SaveChangesAsync(ct);
        var second = new Offer(row.Id, 2, department);
        second.CopyFrom(first);
        // Чернетка чекає окладу від C&B (Q-340): у «Вхідних» C&B стенду є що внести.
        second.SetSalary(null, "UAH", null, now);
        second.SetTerms(row.Title, today.AddDays(21), 2, "Вигадані умови після уточнення: графік 5/2 (демо).", today.AddDays(7));
        db.Offers.Add(second);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private sealed record QuestionnaireDemo(string Name, string Email, int Phone, string Status, string LastName, string FirstName, string Gender);

    private static readonly QuestionnaireDemo[] QuestionnaireDemos =
    [
        new(PortalCandidate, PortalCandidateEmail, 40, QuestionnaireStatuses.Sent, "Анкетенко", "Олена", "female"),
        new("Відкритенко Петро Вигаданий", "petro.vidkrytenko@example.test", 41, QuestionnaireStatuses.Opened, "Відкритенко", "Петро", "male"),
        new("Надісланенко Марія Вигадана", "mariia.nadyslanenko@example.test", 42, QuestionnaireStatuses.Submitted, "Надісланенко", "Марія", "female"),
        new("Перевіренко Андрій Вигаданий", "andrii.perevirenko@example.test", 43, QuestionnaireStatuses.Verified, "Перевіренко", "Андрій", "male"),
        new("Внесенко Ірина Вигадана", "iryna.vnesenko@example.test", 44, QuestionnaireStatuses.Transferred1C, "Внесенко", "Ірина", "female")
    ];

    /// <summary>
    /// Анкети кандидатів у кожному статусі на вакансії керівника А, заявки на «Перевірка СБ». Анкету створюємо до переходу на етап, тож
    /// автонадсилання (обробник події переходу) бачить готову анкету й нічого не дублює. Кандидат <see cref="PortalCandidate"/> отримує дійсне
    /// посилання: запис листа піднімає подію, яку застосунок стенду звичайним шляхом (outbox → Notifications → SMTP) доставляє в Mailpit.
    /// Охорона — для кожного кандидата окремо (за ПІБ, анкетою заявки й етапом), тож перерваний прогін добудовується.
    /// </summary>
    private static async Task SeedQuestionnaires(IServiceProvider sp, Guid department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        var portal = sp.GetRequiredService<PortalDbContext>();
        var vacancies = await Vacancies(db, department, who, ct);
        if (vacancies.Count == 0) return;
        var v = vacancies[0];
        var protector = sp.GetRequiredService<IFieldProtector>();
        var security = await db.Stages.AsNoTracking().FirstAsync(s => s.Code == RecruitingStages.SecurityCheck, ct);
        var now = time.GetUtcNow();
        foreach (var demo in QuestionnaireDemos)
        {
            var existing = await (from c in db.Candidates.AsNoTracking()
                                  join a in db.Applications.AsNoTracking() on c.Id equals a.CandidateId
                                  where c.FullName == demo.Name && a.DepartmentId == department
                                  select a.Id).FirstOrDefaultAsync(ct);
            Guid applicationId;
            if (existing == Guid.Empty)
            {
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                applicationId = (await AddCandidate(db, v, demo.Name, demo.Email, demo.Phone, who.Recruiter, now.AddDays(-6), ct)).Id;
                await transaction.CommitAsync(ct);
            }
            else applicationId = existing;
            var application = await db.Applications.FirstAsync(a => a.Id == applicationId, ct);

            if (!await portal.Questionnaires.AnyAsync(q => q.ApplicationId == applicationId, ct))
            {
                await using var transaction = await portal.Database.BeginTransactionAsync(ct);
                var data = new JsonObject
                {
                    ["header"] = new JsonObject { ["department"] = v.Vacancy.DepartmentName, ["vacancy"] = v.Vacancy.Title }
                };
                if (demo.Status is not (QuestionnaireStatuses.Sent or QuestionnaireStatuses.Opened))
                    data["personal"] = new JsonObject
                    {
                        ["last_name"] = demo.LastName, ["first_name"] = demo.FirstName, ["middle_name"] = "Вигаданович",
                        ["birth_place"] = "м. Вигаданськ", ["gender"] = demo.Gender, ["marital_status"] = "single",
                        ["citizenship"] = "Україна", ["criminal_record"] = "no"
                    };
                var q = Questionnaire.Create(application.CandidateId, application.Id, v.Vacancy.Id, department, v.Vacancy.Title, v.Vacancy.DepartmentName,
                    now.AddDays(-5), data.ToJsonString());
                portal.Questionnaires.Add(q);
                await portal.SaveChangesAsync(ct);
                var days = await sp.GetRequiredService<ISettings>().Get(PortalSettings.LinkTtlDays, PortalSettings.DefaultLinkTtlDays, ct);
                var token = PortalTokens.NewToken();
                var link = new FormLink(q.Id, PortalTokens.Hash(token), now.AddDays(Math.Max(1, days)));
                portal.FormLinks.Add(link);
                // Лист — лише кандидату з посиланням для тестувальників; інші анкети вже «пройшли» стадію листа.
                if (demo.Name == PortalCandidate)
                    portal.OutgoingEmails.Add(OutgoingEmail.Request(OutgoingEmailKinds.Link, link.Id, token, (value, context) => protector.Protect(value, context)));
                if (demo.Status != QuestionnaireStatuses.Sent) q.MarkOpened(now.AddDays(-4));
                if (demo.Status is QuestionnaireStatuses.Submitted or QuestionnaireStatuses.Verified or QuestionnaireStatuses.Transferred1C) q.Submit(now.AddDays(-3));
                if (demo.Status is QuestionnaireStatuses.Verified or QuestionnaireStatuses.Transferred1C) q.Verify(now.AddDays(-2), who.Hr);
                if (demo.Status == QuestionnaireStatuses.Transferred1C) q.MarkTransferred(now.AddDays(-1), who.Hr);
                await portal.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            if (application.StageCode != RecruitingStages.SecurityCheck && application.Status == ApplicationStatus.Active)
            {
                db.Transitions.Add(application.MoveTo(security, application.StageCode, now.AddDays(-5), who.Recruiter, "Демо стенду", false, null, Context(v, true)));
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <summary>
    /// Погодження заявок на підбір: подана (чекає кадровика), відхилена й чернетка. Охорона — будь-яка непогоджена заявка демо-відділу.
    /// </summary>
    private static async Task SeedApprovals(IServiceProvider sp, OrgDbContext org, Department department, Actors who, TimeProvider time, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        if (await db.Requisitions.AnyAsync(r => r.DepartmentId == department.Id && r.Status != RequisitionStatus.Approved, ct)) return;
        var units = await (from u in org.StaffingUnits.AsNoTracking()
                           join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                           where u.Source == Source && (u.ExtRef == "U-AGRO" || u.ExtRef == "U-MECH")
                           select new { u.ExtRef, u.Id, u.Rate, u.Salary, PositionId = p.Id, Position = p.Name }).ToListAsync(ct);
        if (units.Count != 2) return;
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (unitRef, author, state, note) in new[]
                 {
                     ("U-AGRO", who.ManagerA, RequisitionStatus.Submitted, "Вигадана заявка на погодженні (демо стенду)."),
                     ("U-MECH", who.ManagerB, RequisitionStatus.Rejected, "Вигадана відхилена заявка (демо стенду)."),
                     ("U-MECH", who.ManagerB, RequisitionStatus.Draft, "Вигадана чернетка заявки (демо стенду).")
                 })
        {
            var u = units.First(x => x.ExtRef == unitRef);
            var info = new StaffingUnitInfo(u.Id, department.Id, department.Name, u.Position, u.Salary, u.Rate, null, null) { PositionId = u.PositionId };
            var fields = new JsonObject
            {
                ["description"] = note, ["responsibilities"] = "Вигадані обов'язки.", ["requirements"] = "Вигадані вимоги.",
                ["conditions"] = "Вигадані умови.", ["vacancyType"] = "permanent"
            };
            var r = Requisition.Create(info, 1, fields.ToJsonString());
            db.Requisitions.Add(r);
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"update recruit.requisition set created_by = {author} where id = {r.Id}", ct);
            await db.Entry(r).ReloadAsync(ct);
            if (state != RequisitionStatus.Draft) r.Submit(author, now.AddDays(-3));
            if (state == RequisitionStatus.Rejected) r.Reject(who.Hr, now.AddDays(-2), "Вигадана причина: уточніть обов'язки (демо).");
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// C&amp;B: діапазони окладів демо-посад (джерело <see cref="Source"/>) і чотири вигадані працівники з окладом (двоє нижче мінімуму) — для
    /// статистики й списку «нижче діапазону» (знімок окладів будує LocalSeeder після сіду стенду). Охорона: діапазони джерела; люди — за ExtRef.
    /// </summary>
    private static async Task SeedCompensation(IServiceProvider sp, OrgDbContext org, Department department, TimeProvider time, CancellationToken ct)
    {
        var today = Today(time);
        var positions = await org.Positions.AsNoTracking().Where(p => p.Source == Source).ToDictionaryAsync(p => p.ExtRef, p => p.Id, ct);
        if (!positions.ContainsKey("P-STAFF")) return;
        if (!await org.People.AnyAsync(p => p.Source == Source && p.ExtRef == "C01", ct))
        {
            await using var transaction = await org.Database.BeginTransactionAsync(ct);
            var unit = new StaffingUnit(Source, "U-PAY", department.Id, positions["P-STAFF"], 4m, null);
            org.StaffingUnits.Add(unit);
            await org.SaveChangesAsync(ct);
            decimal[] salaries = [18000m, 22000m, 31000m, 39000m];
            for (var i = 0; i < salaries.Length; i++)
            {
                var person = new Person(Source, $"C{i + 1:00}", $"Окладенко-{i + 1:00}", "Тест", null, null, null);
                org.People.Add(person);
                await org.SaveChangesAsync(ct);
                org.Employments.Add(new Employment(Source, $"E-C{i + 1:00}", person.Id, unit.Id, 1m, today.AddDays(-400 + i * 40), null, salaries[i]));
                await org.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }

        var comp = sp.GetRequiredService<CompensationDbContext>();
        if (await comp.Ranges.AnyAsync(r => r.Source == Source, ct)) return;
        var now = time.GetUtcNow();
        await using (var transaction = await comp.Database.BeginTransactionAsync(ct))
        {
            var run = new Hrm.Modules.Compensation.Domain.ImportRun(Guid.CreateVersion7(), "seed", Source, now, null, false);
            comp.Imports.Add(run);
            var from = new DateOnly(today.Year - 1, 1, 1);
            (string Position, decimal Min, decimal Mid, decimal Max)[] ranges = [("P-STAFF", 25000m, 30000m, 40000m), ("P-AGRO", 35000m, 42000m, 50000m), ("P-MECH", 28000m, 32000m, 38000m)];
            foreach (var r in ranges.Where(r => positions.ContainsKey(r.Position)))
                comp.Ranges.Add(new SalaryRange(Source, positions[r.Position], null, null, from, r.Min, r.Mid, r.Max, run.Id));
            run.Finish(ranges.Length, 0, 0, "[]", "[]", now);
            await comp.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
    }

    /// <summary>
    /// Психологічна служба: вільні слоти психолога на найближчі робочі дні (якщо майбутніх немає) і три вигадані клієнти, заведені психологом, з
    /// консультаціями — дві завершені й одна чернетка, без нотаток і без змісту. Без ключів Psychology чи без складу служби — нічого.
    /// Охорона консультацій — будь-яка консультація цього психолога.
    /// </summary>
    private static async Task SeedPsychology(IServiceProvider sp, Guid psychologistUser, Actors who, (Guid Person, Guid Employment)? employee, Guid enterprise,
        TimeProvider time, CancellationToken ct)
    {
        if (FieldProtectionRegistration.TryCreateDomain(sp.GetRequiredService<IConfiguration>(), "Psychology:Encryption", "psych") is not null) return;
        var db = sp.GetRequiredService<PsychDbContext>();
        var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == psychologistUser, ct);
        if (staff is null) return;
        var now = time.GetUtcNow();
        // Слоти на сьогодні й 5 найближчих робочих днів від дати запуску: день без жодного слота психолога отримує вільні.
        var todayFrom = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Today(time).ToDateTime(TimeOnly.MinValue), Kyiv), TimeSpan.Zero);
        if (!await db.Slots.AnyAsync(s => s.StaffId == staff.Id && s.StartsAt >= todayFrom && s.StartsAt < todayFrom.AddDays(1), ct))
            foreach (var hour in new[] { 10, 13, 16, 18 })
            {
                var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(Today(time).ToDateTime(new TimeOnly(hour, 0)), Kyiv), TimeSpan.Zero);
                db.Slots.Add(new Slot(staff.Id, start, start.AddMinutes(50), Formats.All));
            }
        var day = Today(time).AddDays(1);
        for (var added = 0; added < 5; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            added++;
            var from = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), Kyiv), TimeSpan.Zero);
            var to = from.AddDays(1);
            if (await db.Slots.AnyAsync(s => s.StaffId == staff.Id && s.StartsAt >= from && s.StartsAt < to, ct)) continue;
            foreach (var hour in new[] { 10, 12, 15 })
            {
                var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(hour, 0)), Kyiv), TimeSpan.Zero);
                db.Slots.Add(new Slot(staff.Id, start, start.AddMinutes(50), Formats.All));
            }
        }
        await db.SaveChangesAsync(ct);
        var crypto = sp.GetRequiredService<PsychCrypto>();
        await SeedGroups(db, crypto, staff, enterprise, time, ct);
        await SeedPsychStats(db, crypto, staff, enterprise, time, ct);
        if (who.Employee is { } employeeUser && employee is { } e) await SeedEmployeeBooking(db, crypto, staff, employeeUser, e.Person, time, ct);
        // Консультації без підприємства (картки психолога); консультації статистики мають підприємство й власну охорону.
        if (await db.Consultations.AnyAsync(c => c.StaffId == staff.Id && c.EnterpriseId == null, ct)) return;
        var today = Today(time);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (name, category, daysAgo, final) in new[]
                 {
                     ("Клієнтенко Демо Вигаданий", ClientCategories.Employee, 10, true),
                     ("Ветеранко Демо Вигаданий", ClientCategories.Veteran, 6, true),
                     ("Підтримко Демо Вигадана", ClientCategories.Employee, 1, false)
                 })
        {
            var client = new Client(null, null, null, category, 1, now.AddDays(-daysAgo - 1), ConsentSources.Psychologist);
            client.SetProtected(
                crypto.ProtectJson("client", client.Id, "identity", new ClientIdentity(null, null)),
                crypto.Protect("client", client.Id, "name", name),
                crypto.ProtectJson("client", client.Id, "org", new OrgSnapshot(null, "Демо-відділ (вигадане)", "Демо-спеціаліст", "manual")));
            db.Clients.Add(client);
            var held = today.AddDays(-daysAgo);
            var startsAt = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(held.ToDateTime(new TimeOnly(11, 0)), Kyiv), TimeSpan.Zero);
            var consultation = new Consultation(null, client.Id, staff.Id, held, startsAt, Formats.InPerson, VisitTypes.Primary, category, null);
            consultation.UpdateMeta(held, startsAt, Formats.InPerson, VisitTypes.Primary, category, null, 50);
            consultation.SetTopics(category == ClientCategories.Veteran ? ["veteran_adaptation", "stress"] : ["stress"]);
            // Вигаданий зміст картки — тим самим захищеним шляхом, що й у застосунку (шифр із контекстом картки й поля).
            consultation.SetNotes(crypto.Protect("consultation", consultation.Id, "notes",
                $"Вигадані нотатки психолога (демо стенду): запит — адаптація до навантаження; висновок — {(final ? "рекомендовано повторну зустріч через 2 тижні" : "чернетка, уточнити після зустрічі")}."));
            if (final) consultation.Complete();
            db.Consultations.Add(consultation);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Навчальне заняття (запланований захід) з вигаданого курсу «Охорона праці (вигадане)» для 5 демо-працівників через тиждень. Викликає LocalSeeder після
    /// курсу. Охорона — за назвою заняття.
    /// </summary>
    public static async Task SeedTrainingEvent(IServiceProvider sp, Guid department, Guid admin, CancellationToken ct)
    {
        var db = sp.GetRequiredService<DevelopmentDbContext>();
        if (await db.TrainingEvents.AnyAsync(e => e.Title == TrainingTitle, ct)) return;
        var course = await db.Courses.AsNoTracking().Where(c => c.Title == "Охорона праці (вигадане)").Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (course is null) return;
        var org = sp.GetRequiredService<OrgDbContext>();
        var enterprise = await org.Departments.AsNoTracking().Where(d => d.Id == department).Select(d => d.EnterpriseId).FirstAsync(ct);
        var people = await org.Employments.AsNoTracking().Where(e => e.Source == Source && (e.ExtRef.StartsWith("M") || e.ExtRef == "E-W01"))
            .OrderBy(e => e.ExtRef).Select(e => e.PersonId).Take(6).ToListAsync(ct);
        if (people.Count == 0) return;
        var time = sp.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var day = Today(time).AddDays(7);
        var start = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(10, 0)), Kyiv), TimeSpan.Zero);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var e = TrainingEvent.Create(course.Value, new TrainingEventFields(TrainingTitle, start, start.AddHours(4), 4m, "Вигадана навчальна аудиторія", null,
            people[0], admin, 20, enterprise));
        db.TrainingEvents.Add(e);
        await db.SaveChangesAsync(ct);
        foreach (var person in people)
            db.TrainingParticipants.Add(new TrainingParticipant(e.Id, person, department, enterprise, null, admin, now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
