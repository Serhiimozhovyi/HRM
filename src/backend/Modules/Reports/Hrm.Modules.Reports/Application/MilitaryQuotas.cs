using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Reports.Application;

/// <summary>Квота підприємства: <c>percent</c> — своя, <c>null</c> — діє спільна <c>reports.military-quota-pct</c>.</summary>
public sealed record MilitaryQuotaDto(Guid EnterpriseId, string EnterpriseName, int? Percent);

public sealed record MilitaryQuotasDto(int CommonPercent, IReadOnlyList<MilitaryQuotaDto> Items);

/// <summary><c>percent</c>: 1…100 або <c>null</c> — повернути спільну.</summary>
public sealed record MilitaryQuotaRequest(int? Percent);

/// <summary>
/// Довідник квот бронювання за підприємствами (Q-323). Редагує той, хто змінює спільну квоту (<see cref="SettingDefinition.HrPolicyPermission"/>), у межах
/// підприємств своєї області. Лічильників військового обліку тут немає — лише назви підприємств і відсотки; зміни — у журналі змін.
/// </summary>
internal sealed class MilitaryQuotaService(ReportsDbContext db, ReportsSettings settings, ICurrentUser user, IMetricFacts metricFacts)
{
    public async Task<MilitaryQuotasDto> List(CancellationToken ct)
    {
        var enterprises = await Enterprises(ct);
        var own = await db.MilitaryQuotas.AsNoTracking().ToDictionaryAsync(q => q.EnterpriseId, q => q.Percent, ct);
        return new MilitaryQuotasDto((await settings.Read(ct)).MilitaryQuotaPct,
            enterprises.OrderBy(e => e.Name, StringComparer.CurrentCulture).Select(e => new MilitaryQuotaDto(e.Id, e.Name, own.TryGetValue(e.Id, out var p) ? p : null)).ToList());
    }

    public async Task<MilitaryQuotaDto> Set(Guid enterpriseId, MilitaryQuotaRequest? body, CancellationToken ct)
    {
        var enterprise = (await Enterprises(ct)).FirstOrDefault(e => e.Id == enterpriseId)
            ?? throw new NotFoundException(HrMetricErrors.EnterpriseNotFound, "Підприємство не знайдено.");
        var percent = body?.Percent;
        if (percent is < 1 or > 100) throw new AppException(HrMetricErrors.QuotaInvalid, "Квота: ціле число від 1 до 100 або порожньо.", StatusCodes.Status400BadRequest);
        var row = await db.MilitaryQuotas.FirstOrDefaultAsync(q => q.EnterpriseId == enterpriseId, ct);
        if (percent is not { } value) { if (row is not null) db.MilitaryQuotas.Remove(row); }
        else if (row is null) db.MilitaryQuotas.Add(new MilitaryQuota(enterpriseId, value));
        else row.Set(value);
        await db.SaveChangesAsync(ct);
        return new MilitaryQuotaDto(enterprise.Id, enterprise.Name, percent);
    }

    /// <summary>Область «все» — усі підприємства, «підприємство» — підприємства призначень; піддерево цього не дає (як і військові лічильники).</summary>
    private async Task<IReadOnlyList<MetricEnterprise>> Enterprises(CancellationToken ct)
    {
        var all = await metricFacts.ListEnterprises(ct);
        var grants = user.Grants.Where(g => g.Permissions.Contains(SettingDefinition.HrPolicyPermission)).ToList();
        if (grants.Any(g => g.Scope == ScopeKind.All)) return all;
        var roots = grants.Where(g => g.Scope == ScopeKind.Enterprise && g.RootDepartmentId is not null).Select(g => g.RootDepartmentId!.Value).ToHashSet();
        if (roots.Count == 0) return [];
        var allowed = (await metricFacts.ListDepartments(ct)).Where(d => roots.Contains(d.Id)).Select(d => d.EnterpriseId).ToHashSet();
        return all.Where(e => allowed.Contains(e.Id)).ToList();
    }
}
