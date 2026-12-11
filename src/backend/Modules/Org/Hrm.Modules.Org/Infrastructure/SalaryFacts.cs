using Hrm.Modules.Org.Contracts.Salary;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Infrastructure;

/// <summary>
/// Оклади активних трудових відносин для знімка окладів Compensation (ADR-0021). Оклад за повну ставку — оклад відносин, інакше штатної одиниці (Q-155).
/// Прав не перевіряє; ПІБ не віддає. Сторінки — keyset за id відносин.
/// </summary>
internal sealed class SalaryFacts(OrgDbContext db) : ISalaryFacts
{
    public const int MaxPage = 5000;

    public async Task<IReadOnlyList<SalaryFact>> List(DateOnly asOf, Guid? afterEmploymentId, int take, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, MaxPage);
        var after = afterEmploymentId ?? Guid.Empty;
        return await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            join d in db.Departments on s.DepartmentId equals d.Id
            where e.StartDate <= asOf && (e.EndDate == null || e.EndDate >= asOf) && e.Id.CompareTo(after) > 0
            orderby e.Id
            select new SalaryFact(e.Id, e.PersonId, s.DepartmentId, d.EnterpriseId, s.PositionId, e.Fte, e.Salary ?? s.Salary))
            .Take(take).ToListAsync(ct);
    }
}
