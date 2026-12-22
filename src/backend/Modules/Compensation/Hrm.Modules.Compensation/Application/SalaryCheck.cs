using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Compensation.Application;

/// <summary>
/// Новий оклад проти діапазону посади й бюджету ФОП підрозділу (БВ-3). Діапазон обирається так само, як у перерахунку «нижче діапазону»: посади — раніше за
/// діапазон її грейду (Q-173), свій для підприємства — раніше за загальний, найпізніший початок дії. Бюджет: останній місяць з бюджетом і нарахуваннями; до факту додається різниця окладів × ставка.
/// Приховані малі групи лишаються прихованими (<c>unknown</c>).
/// </summary>
internal sealed class SalaryCheck(CompensationDbContext db, PayrollReader payroll, IEmployeeDirectory employees, IMetricFacts org, IFeatureToggles toggles, TimeProvider time) : ISalaryCheck
{
    public async Task<SalaryCheckResult> Check(Guid employmentId, decimal newSalary, DateOnly effectiveOn, CancellationToken ct = default)
    {
        var none = new SalaryCheckResult(SalaryRangePlaces.Unknown, SalaryBudgetPlaces.Unknown, null, false);
        if (await employees.GetEmployment(employmentId, ct) is not { } employment) return none;
        if ((await employees.ListEnterprises(ct)).FirstOrDefault(e => e.DepartmentIds.Contains(employment.DepartmentId)) is not { } enterprise) return none;

        var range = none.Range;
        if (await CompGate.IsOn(toggles, ct) && employment.PositionId is { } position)
        {
            var found = await db.Ranges.AsNoTracking()
                .Where(r => r.ReplacedAt == null && r.PositionId == position && (r.EnterpriseId == enterprise.Id || r.EnterpriseId == null) && r.ValidFrom <= effectiveOn)
                .OrderBy(r => r.EnterpriseId == null).ThenByDescending(r => r.ValidFrom).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
            if (found is null && (await org.ListPositions(ct)).FirstOrDefault(p => p.Id == position) is { Grade.Length: > 0 } graded)
            {
                var grade = graded.Grade.Trim().ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862 // порівняння виконує PostgreSQL (lower)
                found = await db.Ranges.AsNoTracking()
                    .Where(r => r.ReplacedAt == null && r.PositionId == null && r.Source == graded.Source && r.Grade!.ToLower() == grade
                        && (r.EnterpriseId == enterprise.Id || r.EnterpriseId == null) && r.ValidFrom <= effectiveOn)
                    .OrderBy(r => r.EnterpriseId == null).ThenByDescending(r => r.ValidFrom).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
#pragma warning restore CA1304, CA1311, CA1862
            }
            if (found is not null) range = SalaryCheckRules.Range(newSalary, found.Min, found.Max);
        }
        if (!await CompGate.PayrollIsOn(toggles, ct)) return none with { Range = range };

        var today = Kyiv.MonthOf(Kyiv.Today(time));
        if (!(await payroll.LatestComplete(today, ct)).TryGetValue(enterprise.Id, out var month)) return none with { Range = range };
        var view = await payroll.Load(month, ct);
        var row = view.Row(PayrollNodes.Department(employment.DepartmentId));
        var now = await db.SalaryMonths.AsNoTracking().Where(s => s.EmploymentId == employmentId && s.Month <= today)
            .OrderByDescending(s => s.Month).FirstOrDefaultAsync(ct);
        var budget = row is { Suppressed: false } ? SalaryCheckRules.Budget(row.Budget, row.Fact, now?.SalaryFullRate, newSalary, now?.Fte ?? 0) : SalaryBudgetPlaces.Unknown;
        return budget == SalaryBudgetPlaces.Unknown ? none with { Range = range } : new SalaryCheckResult(range, budget, month, view.TestData.Contains(enterprise.Id));
    }
}
