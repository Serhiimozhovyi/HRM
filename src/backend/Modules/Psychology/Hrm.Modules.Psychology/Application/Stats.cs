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
    Guid EnterpriseId, string Enterprise, bool Suppressed, string? Display, int? Consultations, int? UniqueClients, StatCell? Repeat,
    IReadOnlyDictionary<string, StatCell>? ByFormat, IReadOnlyDictionary<string, StatCell>? ByCategory, IReadOnlyList<TopicShareDto>? Topics);

public sealed record StatsDto(string Period, DateOnly From, DateOnly To, int MinGroup, IReadOnlyList<EnterpriseStatsDto> Enterprises);

/// <summary>
/// Агрегати для HR і керівництва (БВ-9, БВ-10): підприємства в області <see cref="IDataScope"/>; без імен, підрозділів і психологів;
/// лише календарні періоди (місяць, квартал, рік від їхнього початку). Захист від малих груп (поріг <c>psych.stats.min-group</c>,
/// не менше 5):
/// <list type="bullet">
/// <item>підприємство з клієнтами менше за поріг не показується; клітинки (формат, категорія, тематика, повторні) — так само;</item>
/// <item>додаткове приховування: якщо в розрізі прихована рівно одна клітинка, ховається й наступна найменша — інакше її
/// значення виводиться відніманням з загальної кількості;</item>
/// <item>віднімання періодів: квартал/рік (і кожна клітинка) не показується, якщо прихований підперіод (місяць, квартал)
/// можна отримати як «період мінус видимі підперіоди».</item>
/// </list>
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
            .Select(c => new StatRow(c.EnterpriseId!.Value, c.ClientId, c.HeldOn, c.VisitType, c.Format, c.Category, c.TopicCode))
            .ToListAsync(ct);
        var topics = await db.Topics.AsNoTracking().ToDictionaryAsync(t => t.Code, t => t.Title, ct);

        var result = new List<EnterpriseStatsDto>();
        foreach (var e in visible.OrderBy(e => e.Name))
        {
            var mine = rows.Where(r => r.EnterpriseId == e.Id).ToList();
            var check = new StatsSuppression(period, start, min);
            if (mine.Count == 0 || check.Hidden(mine)) { result.Add(Hidden(e)); continue; }
            var clients = mine.Select(r => r.ClientId).Distinct().Count();
            var repeat = mine.Where(r => r.VisitType == VisitTypes.Repeat).ToList();
            var repeatClients = repeat.Select(r => r.ClientId).Distinct().Count();
            // Повторні: ховаються і мала група повторних, і мала група «лише первинних» (інакше вона = унікальні − повторні).
            var repeatCell = repeatClients > 0 && (check.Hidden(repeat) || AggregateThreshold.Suppressed(clients - repeatClients, min) && clients > repeatClients)
                ? new StatCell(null, true) : new StatCell(repeatClients, false);

            var topicCells = check.Cells(mine.Where(r => r.TopicCode != null).ToList(), r => r.TopicCode!);
            result.Add(new EnterpriseStatsDto(e.Id, e.Name, false, null, mine.Count, clients, repeatCell,
                check.Cells(mine, r => r.Format), check.Cells(mine, r => r.Category),
                topicCells.Select(t => new TopicShareDto(t.Key, topics.GetValueOrDefault(t.Key, t.Key),
                        t.Value.Suppressed ? -1 : Math.Round(t.Value.Value!.Value / (double)mine.Count, 3)))
                    .Where(t => t.Share >= 0).OrderByDescending(t => t.Share).ToList()));
        }
        return new StatsDto(period, start, end, min, result);
    }

    private static EnterpriseStatsDto Hidden(EnterpriseInfo e) =>
        new(e.Id, e.Name, true, "< порогу", null, null, null, null, null, null);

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

public sealed record StatRow(Guid EnterpriseId, Guid ClientId, DateOnly HeldOn, string VisitType, string Format, string Category, string? TopicCode);

/// <summary>Правила приховування малих груп для одного періоду (чисті функції, перевіряються юніт-тестами).</summary>
public sealed class StatsSuppression(string period, DateOnly start, int min)
{
    /// <summary>
    /// Група рядків (усе підприємство чи одна клітинка) прихована: клієнтів менше за поріг або прихований підперіод цієї групи
    /// виводиться відніманням видимих підперіодів з показаного періоду.
    /// </summary>
    public bool Hidden(IReadOnlyCollection<StatRow> rows)
    {
        if (rows.Count == 0) return false;
        if (Small(rows)) return true;
        return LeaksSubPeriod(rows);
    }

    /// <summary>Клітинки розрізу з додатковим приховуванням: одна прихована клітинка тягне за собою наступну найменшу.</summary>
    public Dictionary<string, StatCell> Cells(IReadOnlyCollection<StatRow> rows, Func<StatRow, string> key)
    {
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
        var hidden = groups.Where(g => Hidden(g.Value)).Select(g => g.Key).ToHashSet();
        if (hidden.Count == 1 && groups.Count > 1)
        {
            var next = groups.Where(g => !hidden.Contains(g.Key)).OrderBy(g => g.Value.Select(r => r.ClientId).Distinct().Count()).ThenBy(g => g.Value.Count).First();
            hidden.Add(next.Key);
        }
        return groups.ToDictionary(g => g.Key, g => hidden.Contains(g.Key) ? new StatCell(null, true) : new StatCell(g.Value.Count, false));
    }

    private bool Small(IEnumerable<StatRow> rows) => AggregateThreshold.Suppressed(rows.Select(r => r.ClientId).Distinct().Count(), min);

    /// <summary>
    /// Підперіоди показаного періоду: місяці (у кварталі й році) і квартали (у році). Прихований непорожній підперіод X «витікає»,
    /// якщо решту періоду можна скласти з видимих підперіодів (тоді X = період − решта). Перевіряються кожен прихований
    /// підперіод окремо й об'єднання всіх прихованих місяців.
    /// </summary>
    private bool LeaksSubPeriod(IReadOnlyCollection<StatRow> rows)
    {
        if (period == "month") return false;
        var monthCount = period == "quarter" ? 3 : 12;
        var months = Enumerable.Range(0, monthCount).Select(i => start.AddMonths(i)).ToList();
        var byMonth = months.ToDictionary(m => m, m => rows.Where(r => r.HeldOn >= m && r.HeldOn < m.AddMonths(1)).ToList());
        bool MonthVisible(DateOnly m) => byMonth[m].Count == 0 || !Small(byMonth[m]);
        var quarters = period == "year" ? Enumerable.Range(0, 4).Select(i => start.AddMonths(i * 3)).ToList() : [];
        List<StatRow> QuarterRows(DateOnly q) => Enumerable.Range(0, 3).SelectMany(i => byMonth[q.AddMonths(i)]).ToList();
        bool QuarterVisible(DateOnly q) => QuarterRows(q) is var qr && (qr.Count == 0 || !Small(qr));

        // Чи можна скласти множину місяців із видимих частин: видимий квартал цілком або видимі місяці.
        bool Tileable(HashSet<DateOnly> rest)
        {
            var left = new HashSet<DateOnly>(rest);
            foreach (var q in quarters)
            {
                var qm = Enumerable.Range(0, 3).Select(i => q.AddMonths(i)).ToList();
                if (qm.All(left.Contains) && QuarterVisible(q)) foreach (var m in qm) left.Remove(m);
            }
            return left.All(MonthVisible);
        }

        var hiddenMonths = months.Where(m => byMonth[m].Count > 0 && Small(byMonth[m])).ToList();
        var candidates = hiddenMonths.Select(m => new HashSet<DateOnly> { m }).ToList();
        candidates.AddRange(quarters.Where(q => QuarterRows(q).Count > 0 && !QuarterVisible(q))
            .Select(q => Enumerable.Range(0, 3).Select(i => q.AddMonths(i)).ToHashSet()));
        if (hiddenMonths.Count > 1) candidates.Add(hiddenMonths.ToHashSet());

        foreach (var x in candidates)
        {
            var xRows = x.SelectMany(m => byMonth[m]).ToList();
            if (xRows.Count == 0 || !Small(xRows)) continue;
            if (Tileable(months.Where(m => !x.Contains(m)).ToHashSet())) return true;
        }
        return false;
    }
}
