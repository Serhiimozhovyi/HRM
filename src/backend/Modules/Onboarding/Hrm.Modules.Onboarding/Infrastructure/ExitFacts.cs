using Hrm.Modules.Onboarding.Application;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Recruiting.Contracts;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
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

/// <summary>Ті самі права й область, що й у картки справи (<see cref="ExitAccess"/>).</summary>
internal sealed class ExitCaseLinks(ExitAccess access, ICurrentUser user, IFeatureToggles toggles) : IExitCaseLinks
{
    public string ReaderPermission => OffboardingPermissions.ReasonRead;

    public async Task<Guid?> FindReadable(IReadOnlyCollection<Guid> personIds, CancellationToken ct = default)
    {
        if (personIds.Count == 0 || !user.Has(OffboardingPermissions.CaseRead) || !await toggles.IsEnabled(OnboardingFeatureKeys.Module, ct)
            || !await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct)) return null;
        return await (await access.Visible(ct)).AsNoTracking()
            .Where(c => c.PersonId != null && personIds.Contains(c.PersonId.Value) && c.Status != ExitStatuses.Cancelled)
            .OrderByDescending(c => c.LastDay).ThenByDescending(c => c.Id).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
    }
}
