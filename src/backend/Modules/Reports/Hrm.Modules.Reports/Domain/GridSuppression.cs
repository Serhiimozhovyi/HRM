using Hrm.Platform.Analytics;

namespace Hrm.Modules.Reports.Domain;

/// <summary>
/// Приховування сітки «клітинка × складова» чутливої метрики (TDD «Приховування»): поріг і віднімання підперіодів — <see cref="SmallCellSuppression.HiddenCells"/>;
/// додаткове приховування між клітинками кожної складової і (для адитивних складових) між складовими кожної клітинки, доки в жодній групі не лишається
/// рівно одна прихована непорожня клітинка. «Разом» (<see cref="Total"/>) рахується порогом і доповненням (область мінус фільтр).
/// </summary>
public static class GridSuppression
{
    public const string Total = "__total";

    /// <param name="grid">Клітинка → складова → лічильники різних осіб (без рядка «разом»).</param>
    /// <param name="total">Складова → лічильники «разом».</param>
    /// <param name="complement">Складова → лічильники доповнення (null — фільтра немає).</param>
    /// <param name="additive">Складові клітинки в сумі відомі (види плинності при видимій загальній, причини при видимій частці відомих).</param>
    public static IReadOnlySet<(string Cell, string Comp)> Hide(
        string period, DateOnly start, int min,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SubjectCounts>> grid,
        IReadOnlyDictionary<string, SubjectCounts> total,
        IReadOnlyDictionary<string, SubjectCounts>? complement,
        bool additive)
    {
        var all = new Dictionary<string, IReadOnlyDictionary<string, SubjectCounts>>(grid, StringComparer.Ordinal) { [Total] = total };
        var comps = all.Values.SelectMany(v => v.Keys).Distinct(StringComparer.Ordinal).ToList();
        var hidden = new HashSet<(string, string)>();
        SubjectCounts Get(string cell, string comp) => all.TryGetValue(cell, out var c) && c.TryGetValue(comp, out var n) ? n : SubjectCounts.Empty;

        foreach (var comp in comps)
        {
            var column = grid.ToDictionary(g => g.Key, g => Get(g.Key, comp), StringComparer.Ordinal);
            foreach (var cell in SmallCellSuppression.HiddenCells(period, start, min, column)) hidden.Add((cell, comp));
            var t = Get(Total, comp);
            if (SmallCellSuppression.Hidden(period, start, min, t)
                || (t.Period > 0 && complement is not null && complement.TryGetValue(comp, out var o) && SmallCellSuppression.Hidden(period, start, min, o)))
                hidden.Add((Total, comp));
        }
        if (additive)
            foreach (var (cell, values) in all)
                foreach (var comp in SmallCellSuppression.HiddenCells(period, start, min, values)) hidden.Add((cell, comp));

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
