using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts.Metrics;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Військові лічильники за підприємствами для Reports (ADR-0017): рахуються в SQL над живими записами <c>military_record</c>, назовні — лише кількості.
/// Подвійний замок <see cref="MilitaryGate"/>: вимкнено — <c>null</c>. Fail-closed: рядок журналу доступу (id підприємств) до повернення лічильників.
/// </summary>
internal sealed class MilitaryAggregates(HrAdminDbContext db, MilitaryGate gate, IEmployeeDirectory directory, IAccessLog accessLog) : IMilitaryAggregates
{
    public const string EntityType = "military_enterprise";
    public const int ReservationHorizonDays = 60;

    public async Task<IReadOnlyList<MilitaryEnterpriseCounts>?> CountsByEnterprise(DateOnly asOf, CancellationToken ct = default)
    {
        if (!await gate.IsOn(ct)) return null;
        string[] registered = [RegistrationStatuses.Conscript, RegistrationStatuses.Liable, RegistrationStatuses.Reservist];
        var horizon = asOf.AddDays(ReservationHorizonDays);
        var byDepartment = await db.MilitaryRecords.AsNoTracking()
            .Where(r => r.RemovedFromSourceAt == null && r.DepartmentId != null)
            .GroupBy(r => r.DepartmentId!.Value)
            .Select(g => new
            {
                DepartmentId = g.Key,
                Liable = g.Count(r => registered.Contains(r.RegistrationStatus)),
                Reserved = g.Count(r => r.Reserved && (r.ReservedFrom == null || r.ReservedFrom <= asOf) && (r.ReservedUntil == null || r.ReservedUntil >= asOf)),
                Ending = g.Count(r => r.Reserved && (r.ReservedFrom == null || r.ReservedFrom <= asOf) && r.ReservedUntil >= asOf && r.ReservedUntil <= horizon),
                Deferred = g.Count(r => r.Deferred && (r.DeferredUntil == null || r.DeferredUntil >= asOf)),
                Mobilized = g.Count(r => r.ServiceStatus == ServiceStatuses.Mobilized),
                Demobilized = g.Count(r => r.ServiceStatus == ServiceStatuses.Demobilized)
            }).ToListAsync(ct);
        var enterpriseOf = (await directory.ListEnterprises(ct)).SelectMany(e => e.DepartmentIds.Select(d => (d, e.Id))).ToDictionary(x => x.d, x => x.Id);
        var result = byDepartment.Where(r => enterpriseOf.ContainsKey(r.DepartmentId))
            .GroupBy(r => enterpriseOf[r.DepartmentId])
            .Select(g => new MilitaryEnterpriseCounts(g.Key, g.Sum(x => x.Liable), g.Sum(x => x.Reserved), g.Sum(x => x.Ending), g.Sum(x => x.Mobilized), g.Sum(x => x.Demobilized), g.Sum(x => x.Deferred)))
            .OrderBy(x => x.EnterpriseId).ToList();
        await accessLog.RecordMany(EntityType, result.Count == 0 ? [Guid.Empty] : result.Select(r => r.EnterpriseId).ToList(), AccessActions.MilitaryAggregateRead,
            $"consumer=reports;asOf={asOf:yyyy-MM-dd};enterprises={result.Count}", ct);
        return result;
    }
}
