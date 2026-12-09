using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Domain;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Psychology.Application;

/// <summary>Клітинка агрегату: значення або «< N» (<see cref="Suppressed"/>), коли клієнтів у групі менше за поріг.</summary>
public sealed record StatCell(int? Value, bool Suppressed);

public sealed record TopicShareDto(string Code, string Title, double Share);

public sealed record EnterpriseStatsDto(
    Guid EnterpriseId, string Enterprise, bool Suppressed, string? Display, int? Consultations, int? UniqueClients, int? Repeat,
    IReadOnlyDictionary<string, StatCell>? ByFormat, IReadOnlyDictionary<string, StatCell>? ByCategory, IReadOnlyList<TopicShareDto>? Topics);

public sealed record StatsDto(string Period, DateOnly From, DateOnly To, int MinGroup, IReadOnlyList<EnterpriseStatsDto> Enterprises);

/// <summary>
/// Агрегати для HR і керівництва (БВ-9, БВ-10): підприємства в області <see cref="IDataScope"/>; без імен, підрозділів і психологів;
/// група з менше ніж <c>psych.stats.min-group</c> клієнтів не показується; частки тематик — лише за достатньої групи.
/// </summary>
public sealed class StatsService(
    PsychDbContext db, PsychSettings settings, IDataScope scope, IEmployeeDirectory org, TimeProvider time)
{
    public async Task<StatsDto> Get(string? period, DateOnly? from, CancellationToken ct)
    {
        period ??= "month";
        var anchor = from ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), BookingRules.Kyiv).DateTime);
        var (start, end) = AggregateThreshold.Period(period, anchor);
        var min = await settings.MinGroup(ct);

        var visible = await VisibleEnterprises(ct);
        var ids = visible.Select(e => e.Id).ToList();
        var rows = await db.Consultations.AsNoTracking()
            .Where(c => c.Status == ConsultationStatuses.Final && c.HeldOn >= start && c.HeldOn < end && c.EnterpriseId != null && ids.Contains(c.EnterpriseId!.Value))
            .Select(c => new Row(c.EnterpriseId!.Value, c.ClientId, c.VisitType, c.Format, c.Category, c.TopicCode))
            .ToListAsync(ct);
        var topics = await db.Topics.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Title, ct);

        var result = new List<EnterpriseStatsDto>();
        foreach (var e in visible.OrderBy(e => e.Name))
        {
            var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
            var clients = mine.Select(r => r.ClientId).Distinct().Count();
            if (mine.Count == 0 && clients == 0) { result.Add(Hidden(e, true)); continue; }
            if (AggregateThreshold.Suppressed(clients, min)) { result.Add(Hidden(e, true)); continue; }
            result.Add(new EnterpriseStatsDto(e.Id, e.Name, false, null, mine.Count, clients,
                mine.Where(r => r.VisitType == VisitTypes.Repeat).Select(r => r.ClientId).Distinct().Count(),
                Cells(mine, r => r.Format, min), Cells(mine, r => r.Category, min),
                mine.Where(r => r.TopicCode != null).GroupBy(r => r.TopicCode!)
                    .Select(g => new TopicShareDto(g.Key, topics.GetValueOrDefault(g.Key, g.Key), Math.Round(g.Count() / (double)mine.Count, 3)))
                    .OrderByDescending(t => t.Share).ToList()));
        }
        return new StatsDto(period, start, end, min, result);
    }

    private sealed record Row(Guid EnterpriseId, Guid ClientId, string VisitType, string Format, string Category, string? TopicCode);

    private static EnterpriseStatsDto Hidden(EnterpriseInfo e, bool suppressed) =>
        new(e.Id, e.Name, suppressed, "< порогу", null, null, null, null, null, null);

    private static Dictionary<string, StatCell> Cells(List<Row> rows, Func<Row, string> key, int min) =>
        rows.GroupBy(key).ToDictionary(g => g.Key, g =>
            AggregateThreshold.Suppressed(g.Select(r => r.ClientId).Distinct().Count(), min)
                ? new StatCell(null, true)
                : new StatCell(g.Count(), false));

    /// <summary>
    /// Підприємство видиме, якщо область охоплює всі його підрозділи (<c>Enterprise</c>/<c>All</c>): агрегат стосується підприємства
    /// цілком, тож часткова область (піддерево) не дає права на цифри всього підприємства.
    /// </summary>
    private async Task<List<EnterpriseInfo>> VisibleEnterprises(CancellationToken ct)
    {
        var departments = await scope.DepartmentIds(PsychologyModule.StatsRead, ct);
        var all = await org.ListEnterprises(ct);
        if (departments.Unrestricted) return all.ToList();
        return all.Where(e => e.DepartmentIds.Count > 0 && e.DepartmentIds.All(departments.DepartmentIds.Contains)).ToList();
    }
}
