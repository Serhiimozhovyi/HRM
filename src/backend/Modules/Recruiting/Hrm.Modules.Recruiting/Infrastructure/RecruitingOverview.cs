using Hrm.Modules.Recruiting.Application;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Modules.Recruiting.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>Огляд вакансій для кабінету керівника: прав не перевіряє (їх перевіряє викликач), ПІБ кандидатів і зарплату не віддає.</summary>
internal sealed class RecruitingOverview(RecruitingDbContext db, ISettings settings, TimeProvider time) : IRecruitingOverview
{
    /// <summary>Етап, з якого заявка вважається «фінальною»: співбесіда з керівником (TDD кабінету).</summary>
    internal const string FinalistFromStage = StageCodes.ManagerInterview;

    public async Task<IReadOnlyList<VacancyOverview>> ListVacancies(
        IReadOnlyCollection<Guid> departmentIds, Guid? requestedBy, Guid? managerPersonId = null, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var now = time.GetUtcNow();
        var vacancies = from v in db.Vacancies.AsNoTracking()
                        join r in db.Requisitions.AsNoTracking() on v.RequisitionId equals r.Id
                        where v.Status == VacancyStatus.Open && ids.Contains(v.DepartmentId)
                        select new { v.Id, v.Title, v.DepartmentId, v.DepartmentName, v.Openings, v.HiredCount, v.OpenedAt, Author = r.CreatedBy, r.ManagerPersonId };
        if (requestedBy is { } me) vacancies = vacancies.Where(v => v.Author == me || (managerPersonId != null && v.ManagerPersonId == managerPersonId));
        var rows = await vacancies.OrderBy(v => v.OpenedAt).ThenBy(v => v.Id).ToListAsync(ct);
        if (rows.Count == 0) return [];

        var vacancyIds = rows.Select(v => v.Id).ToList();
        var stages = await db.Stages.AsNoTracking().Where(s => s.IsActive).OrderBy(s => s.SortOrder).ToListAsync(ct);
        var finalFrom = stages.FirstOrDefault(s => s.Code == FinalistFromStage)?.SortOrder ?? int.MaxValue;
        var finalCodes = stages.Where(s => s.SortOrder >= finalFrom && !s.IsTerminal).Select(s => s.Code).ToHashSet();

        var apps = await db.Applications.AsNoTracking().Where(a => vacancyIds.Contains(a.VacancyId))
            .GroupBy(a => new { a.VacancyId, a.StageCode, a.Status })
            .Select(g => new
            {
                g.Key.VacancyId, g.Key.StageCode, g.Key.Status, Count = g.Count(),
                Overdue = g.Count(a => a.Status == ApplicationStatus.Active && a.SlaDueAt != null && a.SlaDueAt < now)
            })
            .ToListAsync(ct);
        var byVacancy = apps.ToLookup(a => a.VacancyId);

        return rows.Select(v =>
        {
            var own = byVacancy[v.Id].ToList();
            var funnel = stages.Select(s => new VacancyStageCount(s.Code, s.Name, s.SortOrder,
                own.Where(a => a.StageCode == s.Code && a.Status != ApplicationStatus.Withdrawn).Sum(a => a.Count))).ToList();
            return new VacancyOverview(v.Id, v.Title, v.DepartmentId, v.DepartmentName, v.Openings, v.HiredCount, v.OpenedAt, v.Author,
                funnel, own.Sum(a => a.Count),
                own.Where(a => a.Status == ApplicationStatus.Active && finalCodes.Contains(a.StageCode)).Sum(a => a.Count),
                own.Sum(a => a.Overdue), v.ManagerPersonId);
        }).ToList();
    }

    public async Task<VacancyStats> GetVacancyStats(IReadOnlyCollection<Guid> departmentIds, DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        var ids = departmentIds.ToList();
        var closed = await db.Vacancies.AsNoTracking()
            .Where(v => v.Status == VacancyStatus.Closed && v.ClosedAt != null && v.ClosedAt >= from && v.ClosedAt <= to && ids.Contains(v.DepartmentId))
            .Select(v => new { v.OpenedAt, ClosedAt = v.ClosedAt!.Value }).ToListAsync(ct);
        if (closed.Count == 0) return new VacancyStats(0, null);
        // Київські календарні дні, як вік вакансії (D − opened_at): закрита в день відкриття = 0, а не частка доби.
        var average = closed.Average(v => (double)(KyivCalendar.DateOf(v.ClosedAt).DayNumber - KyivCalendar.DateOf(v.OpenedAt).DayNumber));
        return new VacancyStats(closed.Count, Math.Round((decimal)average, 1, MidpointRounding.AwayFromZero));
    }

    public async Task<IReadOnlyList<int>> VacancyAgeThresholds(CancellationToken ct = default) =>
        RecruitingJobs.ParseThresholds(await settings.Get(RecruitingSettings.VacancyAgeDays, RecruitingSettings.DefaultVacancyAgeDays, ct));
}
