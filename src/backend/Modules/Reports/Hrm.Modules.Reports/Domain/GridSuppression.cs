using Hrm.Platform.Analytics;

namespace Hrm.Modules.Reports.Domain;

/// <summary>
/// Приховування сітки «клітинка × складова» чутливої метрики (TDD «Приховування»): поріг і віднімання підперіодів — <see cref="SmallCellSuppression.Hidden"/>;
/// додаткове приховування між клітинками кожної складової і (для адитивних складових) між складовими кожної клітинки, доки в жодній групі не лишається
/// рівно одна прихована непорожня клітинка. «Разом» (<see cref="Total"/>) рахується порогом і доповненням (область мінус фільтр).
/// <para>
/// Клітинка <see cref="Rest"/> — рядки, що не потрапили в жодну клітинку розрізу (особи, прикріплені прямо до підрозділу фільтра чи до вузлів вище глибини
/// клітинок, рядки без шляху в дереві місяця). Вона ніколи не показується, але бере участь у сітці як звичайна: мала — прихована, і рахується в правилі
/// «рівно одна прихована», інакше «разом − Σ клітинок» відкрив би її значення.
/// </para>
/// <para>
/// Квартал і рік: місяць (квартал) складової вважається прихованим, якщо його ховає відповідь за цей місяць (квартал) з тими самими розрізом і фільтрами
/// з будь-якої причини — поріг, додаткове приховування між клітинками чи між складовими. Тому сітка підперіоду рахується тим самим алгоритмом рекурсивно.
/// </para>
/// </summary>
public static class GridSuppression
{
    public const string Total = "__total";

    /// <summary>Ключ клітинки «решта» (рядки поза клітинками розрізу): у відповідь не потрапляє.</summary>
    public const string Rest = "__rest";

    /// <param name="grid">Клітинка → складова → лічильники різних осіб (без рядка «разом»; з <see cref="Rest"/>, якщо вона непорожня).</param>
    /// <param name="total">Складова → лічильники «разом».</param>
    /// <param name="complement">Складова → лічильники доповнення (null — фільтра немає).</param>
    /// <param name="additive">Складові клітинки в сумі відомі (види плинності при видимій загальній, причини при видимій частці відомих).</param>
    /// <param name="last">
    /// Останній місяць періоду з даними (для поточного періоду — поточний місяць). Складова без лічильників за місяцями (значення на дату, напр. довгі
    /// відсутності на кінець періоду) належить цьому місяцю. null — останній місяць періоду.
    /// </param>
    public static IReadOnlySet<(string Cell, string Comp)> Hide(
        string period, DateOnly start, int min,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SubjectCounts>> grid,
        IReadOnlyDictionary<string, SubjectCounts> total,
        IReadOnlyDictionary<string, SubjectCounts>? complement,
        bool additive,
        DateOnly? last = null)
    {
        var all = new Dictionary<string, IReadOnlyDictionary<string, SubjectCounts>>(grid, StringComparer.Ordinal) { [Total] = total };
        var comps = all.Values.SelectMany(v => v.Keys).Distinct(StringComparer.Ordinal).ToList();
        var hidden = new HashSet<(string, string)>();
        SubjectCounts Get(string cell, string comp) => all.TryGetValue(cell, out var c) && c.TryGetValue(comp, out var n) ? n : SubjectCounts.Empty;

        // Підперіоди: що ховають відповіді за кожен місяць (і для року — квартал) з тими самими клітинками й фільтром.
        var lastMonth = last ?? start.AddMonths(period switch { "quarter" => 2, "year" => 11, _ => 0 });
        var monthHidden = new Dictionary<DateOnly, IReadOnlySet<(string Cell, string Comp)>>();
        var quarterHidden = new Dictionary<DateOnly, IReadOnlySet<(string Cell, string Comp)>>();
        if (period is "quarter" or "year")
        {
            for (var i = 0; i < (period == "quarter" ? 3 : 12); i++)
            {
                var m = start.AddMonths(i);
                if (m > lastMonth) break;
                monthHidden[m] = Hide("month", m, min, Slice(grid, c => SliceMonth(c, m, lastMonth)), Slice(total, c => SliceMonth(c, m, lastMonth)),
                    complement is null ? null : Slice(complement, c => SliceMonth(c, m, lastMonth)), additive, m);
            }
            if (period == "year")
                for (var i = 0; i < 4; i++)
                {
                    var q = start.AddMonths(i * 3);
                    if (q > lastMonth) break;
                    var qLast = q.AddMonths(2) < lastMonth ? q.AddMonths(2) : lastMonth;
                    quarterHidden[q] = Hide("quarter", q, min, Slice(grid, c => SliceQuarter(c, q, lastMonth)), Slice(total, c => SliceQuarter(c, q, lastMonth)),
                        complement is null ? null : Slice(complement, c => SliceQuarter(c, q, lastMonth)), additive, qLast);
                }
        }
        bool Primary(string cell, string comp, SubjectCounts counts) =>
            SmallCellSuppression.Hidden(period, start, min, counts,
                m => monthHidden.TryGetValue(m, out var h) && h.Contains((cell, comp)),
                q => quarterHidden.TryGetValue(q, out var h) && h.Contains((cell, comp)));

        foreach (var comp in comps)
        {
            foreach (var cell in grid.Keys)
                if (Primary(cell, comp, Get(cell, comp))) hidden.Add((cell, comp));
            var t = Get(Total, comp);
            if (Primary(Total, comp, t)
                || (t.Period > 0 && complement is not null && complement.TryGetValue(comp, out var o) && SmallCellSuppression.Hidden(period, start, min, o)))
                hidden.Add((Total, comp));
        }

        // Додаткове приховування до стабільного стану: група з рівно однією прихованою непорожньою клітинкою відкриває її відніманням.
        bool changed;
        do
        {
            changed = false;
            foreach (var comp in comps)
                changed |= Secondary(grid.Keys.Select(cell => (cell, comp)).ToList(), hidden, Get);
            if (additive)
                foreach (var cell in all.Keys)
                    changed |= Secondary(comps.Select(comp => (cell, comp)).ToList(), hidden, Get);
        } while (changed);
        return hidden;
    }

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, SubjectCounts>> Slice(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SubjectCounts>> grid, Func<SubjectCounts, SubjectCounts> slice) =>
        grid.ToDictionary(g => g.Key, g => Slice(g.Value, slice), StringComparer.Ordinal);

    private static IReadOnlyDictionary<string, SubjectCounts> Slice(IReadOnlyDictionary<string, SubjectCounts> values, Func<SubjectCounts, SubjectCounts> slice) =>
        values.ToDictionary(v => v.Key, v => slice(v.Value), StringComparer.Ordinal);

    /// <summary>Значення на дату (без лічильників за місяцями) належить останньому місяцю періоду.</summary>
    private static bool PointInTime(SubjectCounts c) => c.Months.Count == 0 && c.Period > 0;

    private static SubjectCounts SliceMonth(SubjectCounts c, DateOnly month, DateOnly last) =>
        PointInTime(c) ? (month == last ? SubjectCounts.Single(c.Period) : SubjectCounts.Empty)
            : SubjectCounts.Single(c.Months.TryGetValue(month, out var n) ? n : 0);

    private static SubjectCounts SliceQuarter(SubjectCounts c, DateOnly quarter, DateOnly last)
    {
        if (PointInTime(c)) return quarter <= last && last < quarter.AddMonths(3) ? SubjectCounts.Single(c.Period) : SubjectCounts.Empty;
        var months = c.Months.Where(m => m.Key >= quarter && m.Key < quarter.AddMonths(3)).ToDictionary(m => m.Key, m => m.Value);
        var period = c.Quarters.TryGetValue(quarter, out var q) ? q : months.Values.Sum();
        return new SubjectCounts(period, months, new Dictionary<DateOnly, int>());
    }

    private static bool Secondary(List<(string Cell, string Comp)> group, HashSet<(string, string)> hidden, Func<string, string, SubjectCounts> get)
    {
        var nonEmpty = group.Where(k => get(k.Cell, k.Comp).Period > 0).ToList();
        if (nonEmpty.Count(hidden.Contains) != 1) return false;
        var visible = nonEmpty.Where(k => !hidden.Contains(k)).ToList();
        if (visible.Count == 0) return false;
        var smallest = visible.Min(k => get(k.Cell, k.Comp).Period);
        foreach (var k in visible.Where(k => get(k.Cell, k.Comp).Period == smallest)) hidden.Add(k);
        return true;
    }

    /// <summary>
    /// Військова ієрархія (лише рівень підприємства): лічильник 1…(поріг − 1) прихований, 0 показується. Підприємства в межах сегмента, сегменти в межах
    /// «разом» і всі підприємства в межах «разом»: рівно одна прихована непорожня — ховається ще найменша видима. Повертає приховані ключі підприємств і сегментів
    /// (сегмент — <c>segment:код</c>) і <see cref="Total"/>.
    /// </summary>
    public static IReadOnlySet<string> HideMilitary(int min, IReadOnlyDictionary<Guid, (string Segment, int Count)> enterprises)
    {
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        var counts = enterprises.ToDictionary(e => e.Key.ToString(), e => e.Value.Count, StringComparer.Ordinal);
        var segments = enterprises.GroupBy(e => e.Value.Segment).ToDictionary(g => "segment:" + g.Key, g => g.Sum(e => e.Value.Count), StringComparer.Ordinal);
        foreach (var (k, n) in counts.Concat(segments)) if (n > 0 && n < min) hidden.Add(k);
        var total = counts.Values.Sum();
        if (total > 0 && total < min) hidden.Add(Total);

        var groups = enterprises.GroupBy(e => e.Value.Segment).Select(g => g.Select(e => e.Key.ToString()).ToList()).ToList();
        groups.Add(segments.Keys.ToList());
        groups.Add(counts.Keys.ToList());
        var all = counts.Concat(segments).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        bool changed;
        do
        {
            changed = false;
            foreach (var g in groups)
            {
                var nonEmpty = g.Where(k => all[k] > 0).ToList();
                if (nonEmpty.Count(hidden.Contains) != 1) continue;
                var visible = nonEmpty.Where(k => !hidden.Contains(k)).ToList();
                if (visible.Count == 0) continue;
                var smallest = visible.Min(k => all[k]);
                foreach (var k in visible.Where(k => all[k] == smallest)) hidden.Add(k);
                changed = true;
            }
        } while (changed);
        return hidden;
    }
}
