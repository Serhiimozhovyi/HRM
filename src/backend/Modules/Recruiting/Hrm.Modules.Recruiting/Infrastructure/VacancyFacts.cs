using Hrm.Modules.Recruiting.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Recruiting.Infrastructure;

/// <summary>Вакансії для знімків Reports: без окладу й назви; дати — за Києвом.</summary>
internal sealed class VacancyFacts(RecruitingDbContext db) : IVacancyFacts
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Kyiv.GetUtcOffset(local)).ToUniversalTime();
    }

    private static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, Kyiv).DateTime);

    public async Task<IReadOnlyList<VacancyFact>> List(DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        var lo = StartOf(from);
        var hi = StartOf(to.AddDays(1));
        var rows = await db.Vacancies.AsNoTracking()
            .Where(v => v.OpenedAt < hi && (v.ClosedAt == null || v.ClosedAt >= lo))
            .OrderBy(v => v.Id)
            .Select(v => new { v.Id, v.DepartmentId, v.Openings, v.HiredCount, v.OpenedAt, v.ClosedAt })
            .ToListAsync(ct);
        return rows.Select(v => new VacancyFact(v.Id, v.DepartmentId, v.Openings, v.HiredCount, DayOf(v.OpenedAt), v.ClosedAt is { } c ? DayOf(c) : null)).ToList();
    }
}
