using Hrm.Modules.Recruiting.Domain;
using Hrm.Modules.Recruiting.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Application;

/// <summary>
/// Область видимості кандидатів, заявок і вакансій (TDD зрізу 1): кандидат видимий через підрозділ вакансії своїх заявок;
/// кандидата без заявок бачить лише область «все» і автор. Чужий запис не відрізняється від неіснуючого: 404.
/// </summary>
internal sealed class Visibility(RecruitingDbContext db, IDataScope scope, ICurrentUser user)
{
    public async Task<IQueryable<Candidate>> Candidates(string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        IQueryable<Candidate> query = db.Candidates;
        if (allowed.Unrestricted) return query;

        var ids = allowed.DepartmentIds.ToList();
        var me = user.UserId;
        var own = allowed.Own;
        return query.Where(c =>
            db.Applications.Any(a => a.CandidateId == c.Id && ids.Contains(a.DepartmentId))
            || (me != null && c.CreatedBy == me && (own || !db.Applications.Any(a => a.CandidateId == c.Id))));
    }

    /// <summary>
    /// Видимі заявки (найми): область підрозділів дозволу плюс власні заявки для області «своє» — як у <see cref="Application"/>.
    /// Підрозділ береться з самої заявки, тож чужі найми кандидата не потрапляють у лічильники, фасети й сортування.
    /// </summary>
    public async Task<IQueryable<JobApplication>> Applications(string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        IQueryable<JobApplication> query = db.Applications.AsNoTracking();
        if (allowed.Unrestricted) return query;

        var ids = allowed.DepartmentIds.ToList();
        var me = allowed.Own ? user.UserId : null;
        return query.Where(a => ids.Contains(a.DepartmentId) || (me != null && a.CreatedBy == me));
    }

    /// <summary>
    /// Вакансії, які пошук може назвати й прийняти у фільтрі <c>vacancyIds</c>: вакансії підрозділів дозволу плюс вакансії видимих
    /// наймів (<see cref="Applications"/>). Для області «своє» це вакансії власних наймів, навіть у чужому підрозділі: фільтр і
    /// фасет мусять бачити ті самі вакансії, що й список.
    /// </summary>
    public async Task<IQueryable<Vacancy>> Vacancies(string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        IQueryable<Vacancy> query = db.Vacancies.AsNoTracking();
        if (allowed.Unrestricted) return query;
        var ids = allowed.DepartmentIds.ToList();
        var me = allowed.Own ? user.UserId : null;
        return query.Where(v => ids.Contains(v.DepartmentId)
                                || (me != null && db.Applications.Any(a => a.VacancyId == v.Id && a.CreatedBy == me)));
    }

    public async Task<Candidate> Candidate(Guid id, string permission, CancellationToken ct) =>
        await (await Candidates(permission, ct)).FirstOrDefaultAsync(c => c.Id == id, ct)
        ?? throw new NotFoundException("candidate_not_found", "Кандидата не знайдено.");

    public async Task<JobApplication> Application(Guid id, string permission, CancellationToken ct)
    {
        var application = await db.Applications.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (application is null || !await Allows(application, permission, ct)) throw ApplicationNotFound();
        return application;
    }

    /// <summary>Заявка лежить в області саме цього дозволу (той самий розрахунок, що й <see cref="Application"/>), без винятку.</summary>
    public async Task<bool> Allows(JobApplication application, string permission, CancellationToken ct)
    {
        var allowed = await scope.DepartmentIds(permission, ct);
        return allowed.Allows(application.DepartmentId) || (allowed.Own && user.UserId is { } me && application.CreatedBy == me);
    }

    /// <summary>
    /// Рішення за кандидатом і висновок психолога (TDD зрізу 1: «керівник бачить кандидатів своїх вакансій і пише рішення»; керівник —
    /// автор заявки на підбір, як і в «Вхідних»). Тому, хто веде процес (<c>recruiting.application.move</c> в області заявки: рекрутер,
    /// HR-адміністратор), — без обмеження; керівнику — лише вакансії за його заявкою на підбір або де він керівник штатної одиниці
    /// (<c>ManagerPersonId</c> = особа Org його облікового запису, <see cref="ICurrentUser.EmployeeId"/>), а не всі вакансії підрозділу області.
    /// </summary>
    public async Task<bool> RunsOrManagesVacancy(JobApplication application, CancellationToken ct)
    {
        if (await Allows(application, RecruitingPermissions.ApplicationMove, ct)) return true;
        return await ManagesVacancy(application, ct);
    }

    /// <summary>Керівник саме цієї вакансії: автор заявки на підбір або керівник штатної одиниці. Ведення воронки права керівника не дає.</summary>
    public async Task<bool> ManagesVacancy(JobApplication application, CancellationToken ct)
    {
        if (user.UserId is not { } me) return false;
        var person = user.EmployeeId;
        return await (from v in db.Vacancies.AsNoTracking()
                      join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                      where v.Id == application.VacancyId
                            && (r.CreatedBy == me || (person != null && r.ManagerPersonId == person))
                      select v.Id).AnyAsync(ct);
    }

    public static AppException NotVacancyManager() =>
        new("not_vacancy_manager", "Рішення за кандидатом приймає керівник цієї вакансії або рекрутер.", 403);

    public static NotFoundException ApplicationNotFound() => new("application_not_found", "Заявку кандидата не знайдено.");

    public async Task<Vacancy> Vacancy(Guid id, string permission, CancellationToken ct)
    {
        var vacancy = await db.Vacancies.FirstOrDefaultAsync(v => v.Id == id, ct);
        var allowed = await scope.DepartmentIds(permission, ct);
        if (vacancy is null || !allowed.Allows(vacancy.DepartmentId))
            throw new NotFoundException("vacancy_not_found", "Вакансію не знайдено.");
        return vacancy;
    }
}
