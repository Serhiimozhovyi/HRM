using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Migrator;

/// <summary>
/// Local: психодіагностика кандидатів (TDD «Психологія, зріз 2», PR 1). Дві вигадані вакансії «Полтавського кластера», три заявки
/// вигаданих кандидатів на етапі «Перевірка психолога», одна чернетка картки й одна передана картка «умовно рекомендовано». Усі імена
/// й тексти вигадані. Ідемпотентно: заявки — за ПІБ першого кандидата, картки — окремо (за <c>application_hash</c> заявок сіду), тож
/// перший прогін без ключів Psychology чи без складу служби добудовується наступним. Без ключів Psychology картки не створюються.
/// </summary>
internal static class PsychCandidatesSeed
{
    private const string Marker = "Кандидат Психодіагностики Вигаданий-1";
    private static readonly string[] Names = [Marker, "Кандидат Психодіагностики Вигаданий-2", "Кандидат Психодіагностики Вигаданий-3"];

    /// <summary>
    /// Кандидат на «Співбесіді HR», ще не на психперевірці: J-7 крок 1 (рекрутер переводить на «Перевірка психолога» звичайним переходом).
    /// Без нього всі заявки сіду вже стоять на <c>psych_check</c>, а діалог «Перемістити» не пропонує поточний етап — етап здавався відсутнім.
    /// </summary>
    private const string BeforePsychMarker = "Кандидат Психодіагностики Вигаданий-4";

    public static async Task Run(IServiceProvider sp, Guid manager, Guid hr, Guid? recruiter, Guid psychologistUserId, CancellationToken ct)
    {
        var db = sp.GetRequiredService<RecruitingDbContext>();
        if (!await db.Candidates.AnyAsync(c => c.FullName == Marker, ct)) await SeedRecruiting(sp, db, manager, hr, recruiter, ct);
        if (!await db.Candidates.AnyAsync(c => c.FullName == BeforePsychMarker, ct)) await SeedBeforePsych(sp, db, manager, recruiter, ct);
        await SeedCards(sp, db, psychologistUserId, ct);
    }

    /// <summary>
    /// Стенд: переданий висновок «умовно рекомендовано» для однієї заявки демо-вакансії (картка Psychology, без змісту консультацій). Лише додає: пропускається без
    /// ключів Psychology, без складу служби чи якщо картка для заявки вже є.
    /// </summary>
    public static async Task SeedConclusion(IServiceProvider sp, RecruitingDbContext db, Guid applicationId, Guid psychologistUserId, CancellationToken ct)
    {
        if (FieldProtectionRegistration.TryCreateDomain(sp.GetRequiredService<IConfiguration>(), "Psychology:Encryption", "psych") is not null) return;
        var psych = sp.GetRequiredService<PsychDbContext>();
        var crypto = sp.GetRequiredService<PsychCrypto>();
        var staff = await psych.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == psychologistUserId, ct);
        if (staff is null) return;
        var row = await (from a in db.Applications.AsNoTracking()
                         join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                         join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                         where a.Id == applicationId
                         select new { Application = a, c.FullName, Vacancy = v }).FirstOrDefaultAsync(ct);
        if (row is null) return;
        var hash = crypto.ApplicationHash(row.Application.Id);
        if (await psych.Assessments.AnyAsync(x => x.ApplicationHash == hash, ct)) return;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var enterprises = await sp.GetRequiredService<IEmployeeDirectory>().ListEnterprises(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var enterprise = enterprises.FirstOrDefault(e => e.DepartmentIds.Contains(row.Application.DepartmentId));
        var card = new Assessment(hash, crypto.CandidateHash(row.Application.CandidateId), enterprise?.Id, ActivityTypes.Diagnostics, staff.Id, today.AddDays(-1), 1, now,
            CandidateConsentSources.Written);
        card.SetProtected(
            crypto.ProtectJson("assessment", card.Id, "identity", new AssessmentIdentity(row.Application.Id, row.Application.CandidateId, row.Vacancy.Id)),
            crypto.Protect("assessment", card.Id, "candidate_name", row.FullName),
            crypto.ProtectJson("assessment", card.Id, "snapshot", new AssessmentSnapshot(enterprise?.Name, row.Vacancy.DepartmentName, row.Vacancy.Title, "Рекрутер Тестовий", "recruiting")));
        psych.Assessments.Add(card);
        card.UpdateMeta(card.Procedures[0], ActivityTypes.Diagnostics, card.HeldOn, AssessmentConclusions.Conditional);
        card.Procedures[0].SetComment(crypto.Protect("assessment", card.Id, "comment", "Вигаданий коментар психолога для демо стенду."),
            crypto.Protect("assessment", card.Id, "adaptation_notes", "Вигадані рекомендації: наставник на перший місяць."));
        card.Finalize(card.Procedures[0], now);
        await psych.SaveChangesAsync(ct);
    }

    private static async Task SeedRecruiting(IServiceProvider sp, RecruitingDbContext db, Guid manager, Guid hr, Guid? recruiter, CancellationToken ct)
    {
        var org = sp.GetRequiredService<OrgDbContext>();
        var departments = await org.Departments.AsNoTracking().Where(d => d.Source == PoltavaSeed.Source).ToListAsync(ct);
        if (departments.Count == 0) return;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();

        async Task<Vacancy> Open(string departmentExt, string position, int openedDaysAgo)
        {
            var d = departments.First(x => x.ExtRef == departmentExt);
            var unit = await (from u in org.StaffingUnits.AsNoTracking()
                              join p in org.Positions.AsNoTracking() on u.PositionId equals p.Id
                              where u.DepartmentId == d.Id && p.Name == position
                              select new { u.Id, u.Rate, PositionId = p.Id }).FirstAsync(ct);
            var r = Requisition.Create(new StaffingUnitInfo(unit.Id, d.Id, d.Name, position, null, unit.Rate, null, null) { PositionId = unit.PositionId }, 2,
                "{\"reason\":\"Сезонне розширення (вигадано)\"}");
            db.Requisitions.Add(r);
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"update recruit.requisition set created_by = {manager} where id = {r.Id}", ct);
            await db.Entry(r).ReloadAsync(ct);
            r.Submit(manager, now.AddDays(-openedDaysAgo - 2));
            var v = r.Approve(hr, now.AddDays(-openedDaysAgo), null);
            db.Vacancies.Add(v);
            await db.SaveChangesAsync(ct);
            return v;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var storekeeper = await Open("CENTER", "Комірник", 30);
        var agronomist = await Open("FIELD", "Агроном", 25);
        var source = await db.Sources.AsNoTracking().OrderBy(s => s.SortOrder).FirstAsync(ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, ct);
        foreach (var (name, vacancy, daysAgo) in new[] { (Names[0], storekeeper, 6), (Names[1], storekeeper, 3), (Names[2], agronomist, 1) })
        {
            var candidate = Candidate.Create(name, null, [], "Полтава", source.Id, DateOnly.FromDateTime(now.UtcDateTime));
            db.Candidates.Add(candidate);
            await db.SaveChangesAsync(ct);
            var application = JobApplication.Start(candidate.Id, vacancy, recruiter);
            db.Applications.Add(application);
            await db.SaveChangesAsync(ct);
            var context = new StageChangeContext(vacancy.Title, vacancy.DepartmentName, manager, false);
            db.Transitions.Add(application.MoveTo(stages["received"], null, now.AddDays(-daysAgo - 3), null, null, false, null, context));
            db.Transitions.Add(application.MoveTo(stages[RecruitingStages.PsychCheck], "received", now.AddDays(-daysAgo), null, null, false, null, context));
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    /// <summary>Заявка на вакансії «Комірник» сіду (створеній <see cref="SeedRecruiting"/>), рекрутер сіду, етап <c>hr_interview</c>.</summary>
    private static async Task SeedBeforePsych(IServiceProvider sp, RecruitingDbContext db, Guid manager, Guid? recruiter, CancellationToken ct)
    {
        var seeded = await db.Candidates.AsNoTracking().Where(c => c.FullName == Marker).Select(c => c.Id).FirstOrDefaultAsync(ct);
        if (seeded == Guid.Empty) return;
        var vacancyId = await db.Applications.AsNoTracking().Where(a => a.CandidateId == seeded).Select(a => a.VacancyId).FirstAsync(ct);
        var vacancy = await db.Vacancies.FirstAsync(v => v.Id == vacancyId, ct);
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var source = await db.Sources.AsNoTracking().OrderBy(s => s.SortOrder).FirstAsync(ct);
        var stages = await db.Stages.AsNoTracking().ToDictionaryAsync(s => s.Code, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var candidate = Candidate.Create(BeforePsychMarker, null, [], "Полтава", source.Id, DateOnly.FromDateTime(now.UtcDateTime));
        db.Candidates.Add(candidate);
        await db.SaveChangesAsync(ct);
        var application = JobApplication.Start(candidate.Id, vacancy, recruiter);
        db.Applications.Add(application);
        await db.SaveChangesAsync(ct);
        var context = new StageChangeContext(vacancy.Title, vacancy.DepartmentName, manager, false);
        db.Transitions.Add(application.MoveTo(stages["received"], null, now.AddDays(-4), null, null, false, null, context));
        db.Transitions.Add(application.MoveTo(stages["hr_interview"], "received", now.AddDays(-1), null, null, false, null, context));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task SeedCards(IServiceProvider sp, RecruitingDbContext db, Guid psychologistUserId, CancellationToken ct)
    {
        if (FieldProtectionRegistration.TryCreateDomain(sp.GetRequiredService<IConfiguration>(), "Psychology:Encryption", "psych") is not null) return;
        var psych = sp.GetRequiredService<PsychDbContext>();
        var crypto = sp.GetRequiredService<PsychCrypto>();
        var staff = await psych.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == psychologistUserId, ct);
        if (staff is null) return;
        // Заявки сіду за ПІБ вигаданих кандидатів, у порядку Names.
        var rows = await (from a in db.Applications.AsNoTracking()
                          join c in db.Candidates.AsNoTracking() on a.CandidateId equals c.Id
                          join v in db.Vacancies.AsNoTracking() on a.VacancyId equals v.Id
                          where Names.Contains(c.FullName)
                          select new { Application = a, c.FullName, Vacancy = v }).ToListAsync(ct);
        var applications = Names.Select(n => rows.FirstOrDefault(r => r.FullName == n)).ToList();
        if (applications[0] is null || applications[1] is null) return;
        var hashes = new[] { crypto.ApplicationHash(applications[0]!.Application.Id), crypto.ApplicationHash(applications[1]!.Application.Id) };
        if (await psych.Assessments.AnyAsync(x => x.ApplicationHash != null && hashes.Contains(x.ApplicationHash), ct)) return;
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var enterprises = await sp.GetRequiredService<IEmployeeDirectory>().ListEnterprises(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

        Assessment Card((JobApplication Application, string Name, Vacancy Vacancy) a, int heldDaysAgo)
        {
            var enterprise = enterprises.FirstOrDefault(e => e.DepartmentIds.Contains(a.Application.DepartmentId));
            var card = new Assessment(crypto.ApplicationHash(a.Application.Id), crypto.CandidateHash(a.Application.CandidateId), enterprise?.Id,
                ActivityTypes.Diagnostics, staff.Id, today.AddDays(-heldDaysAgo), 1, now, CandidateConsentSources.Written);
            card.SetProtected(
                crypto.ProtectJson("assessment", card.Id, "identity", new AssessmentIdentity(a.Application.Id, a.Application.CandidateId, a.Vacancy.Id)),
                crypto.Protect("assessment", card.Id, "candidate_name", a.Name),
                crypto.ProtectJson("assessment", card.Id, "snapshot", new AssessmentSnapshot(enterprise?.Name, a.Vacancy.DepartmentName, a.Vacancy.Title, "Рекрутер Тестовий", "recruiting")));
            psych.Assessments.Add(card);
            return card;
        }

        Card((applications[1]!.Application, applications[1]!.FullName, applications[1]!.Vacancy), 1);
        var final = Card((applications[0]!.Application, applications[0]!.FullName, applications[0]!.Vacancy), 2);
        final.UpdateMeta(final.Procedures[0], ActivityTypes.Diagnostics, final.HeldOn, AssessmentConclusions.Conditional);
        final.Procedures[0].SetComment(crypto.Protect("assessment", final.Id, "comment", "Вигаданий коментар психолога для тестового стенду."),
            crypto.Protect("assessment", final.Id, "adaptation_notes", "Вигадані рекомендації: наставник на перший місяць."));
        final.Finalize(final.Procedures[0], now);
        await psych.SaveChangesAsync(ct);
    }
}
