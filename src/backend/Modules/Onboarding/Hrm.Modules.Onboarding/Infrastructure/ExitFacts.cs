using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Infrastructure;

/// <summary>Звільнення для знімків Reports: лише id, дата, категорія й коди причини та підстави (без ПІБ і коментарів).</summary>
internal sealed class ExitFacts(OnboardingDbContext db) : IExitFacts
{
    public async Task<IReadOnlyList<SeparationFact>> ListSeparations(DateOnly from, DateOnly to, CancellationToken ct = default) =>
        await db.ExitCases.AsNoTracking()
            .Where(c => c.Status != ExitStatuses.Cancelled && c.LastDay >= from && c.LastDay <= to)
            .OrderBy(c => c.LastDay).ThenBy(c => c.Id)
            .Select(c => new SeparationFact(c.EmploymentId, c.PersonId, c.LastDay, c.ReasonCategory, c.ReasonCode, c.LegalBasis))
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<string, string>> ListReasonLabels(CancellationToken ct = default) =>
        await db.Set<ReasonDefinition>().AsNoTracking().ToDictionaryAsync(r => r.Code, r => r.Title, ct);
}
