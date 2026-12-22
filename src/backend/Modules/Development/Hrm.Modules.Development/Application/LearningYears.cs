using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Навчання за рік для «Вашої загальної винагороди» (ADR-0034): кількість пройдених курсів і хвилини, без назв, оцінок і приміток.</summary>
internal sealed class LearningYears(DevelopmentDbContext db, IFeatureToggles toggles) : ILearningYearSource
{
    public async Task<IReadOnlyList<LearningYear>?> ForYear(IReadOnlyCollection<Guid> personIds, int year, CancellationToken ct = default)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct)) return null;
        var ids = personIds.ToList();
        DateOnly from = new(year, 1, 1), to = new(year, 12, 31);
        var rows = await (from c in db.Completions.AsNoTracking()
                          join k in db.Courses.AsNoTracking() on c.CourseId equals k.Id
                          where ids.Contains(c.PersonId) && c.CompletedOn >= @from && c.CompletedOn <= to
                          select new { c.PersonId, Hours = c.Hours ?? k.Hours ?? 0 }).ToListAsync(ct);
        return rows.GroupBy(r => r.PersonId).Select(g => new LearningYear(g.Key, g.Count(), (int)Math.Round(g.Sum(r => r.Hours) * 60))).ToList();
    }
}
