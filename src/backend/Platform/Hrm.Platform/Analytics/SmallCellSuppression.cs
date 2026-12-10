using Hrm.Platform.Domain;

namespace Hrm.Platform.Analytics;

/// <summary>Клітинка агрегату: значення або «&lt; N» (<see cref="Suppressed"/>), коли суб'єктів у групі менше за поріг.</summary>
public sealed record SuppressedCell(int? Value, bool Suppressed);

/// <summary>Поріг малих груп і календарні періоди агрегатів (чисті функції без залежностей від модулів).</summary>
public static class SmallCellSuppression
{
    /// <summary>Група з меншою за <paramref name="minGroup"/> кількістю різних суб'єктів не показується.</summary>
    public static bool Suppressed(int distinctSubjects, int minGroup) => distinctSubjects < minGroup;

    /// <summary>Початок періоду: місяць — 1-ше число, квартал — 1 січня/квітня/липня/жовтня, рік — 1 січня; кінець — виключно.</summary>
    public static (DateOnly From, DateOnly To) Period(string period, DateOnly anchor)
    {
        var from = period switch
        {
            "month" => new DateOnly(anchor.Year, anchor.Month, 1),
            "quarter" => new DateOnly(anchor.Year, (anchor.Month - 1) / 3 * 3 + 1, 1),
            "year" => new DateOnly(anchor.Year, 1, 1),
            _ => throw new AppException("validation", "Період: month, quarter або year.")
        };
        var to = period switch { "month" => from.AddMonths(1), "quarter" => from.AddMonths(3), _ => from.AddYears(1) };
        return (from, to);
    }
}

/// <summary>
/// Правила приховування малих груп для одного календарного періоду. Рядок належить суб'єктові (клієнт, справа): групи рахуються за
/// кількістю різних суб'єктів. Окрім порогу діють:
/// <list type="bullet">
/// <item>додаткове приховування: якщо в розрізі прихована рівно одна клітинка, ховається й наступна найменша, інакше її значення
/// виводиться відніманням із загальної кількості;</item>
/// <item>віднімання періодів: квартал чи рік (і кожна клітинка) не показується, якщо прихований підперіод (місяць, квартал) можна
/// отримати як «період мінус видимі підперіоди».</item>
/// </list>
/// Алгоритм перенесено з Psychology без змін поведінки.
/// </summary>
public sealed class SmallCellSuppression<TRow>(string period, DateOnly start, int min, Func<TRow, Guid> subject, Func<TRow, DateOnly> date)
{
    /// <summary>Група рядків (усе підприємство чи одна клітинка) прихована: суб'єктів менше за поріг або підперіод виводиться відніманням.</summary>
    public bool Hidden(IReadOnlyCollection<TRow> rows)
    {
        if (rows.Count == 0) return false;
        if (Small(rows)) return true;
        return LeaksSubPeriod(rows);
    }

    /// <summary>
    /// Те саме з доповненням: <paramref name="complement"/> — рядки тієї самої області поза показаним зрізом (напр. область мінус піддерево
    /// вибраного підрозділу). Якщо доповнення непорожнє й приховане, зріз теж ховається: інакше доповнення = «без фільтра» − «з фільтром».
    /// </summary>
    public bool Hidden(IReadOnlyCollection<TRow> rows, IReadOnlyCollection<TRow>? complement) =>
        Hidden(rows) || (rows.Count > 0 && complement is { Count: > 0 } && Hidden(complement));

    /// <summary>
    /// Клітинки розрізу з додатковим приховуванням: одна прихована клітинка тягне за собою наступну найменшу.
    /// <paramref name="complement"/> — рядки поза зрізом (див. <see cref="Hidden(IReadOnlyCollection{TRow}, IReadOnlyCollection{TRow}?)"/>):
    /// клітинка ховається й тоді, коли її пара в доповненні непорожня й прихована. <paramref name="undisclosed"/> — ключі, які ніколи не
    /// показуються (напр. «причину не вказано»): їх немає у відповіді, а непорожня така група вже є другою невідомою, тож додаткове приховування
    /// для однієї прихованої клітинки не потрібне.
    /// </summary>
    public Dictionary<string, SuppressedCell> Cells(
        IReadOnlyCollection<TRow> rows, Func<TRow, string> key, IReadOnlyCollection<TRow>? complement = null, IReadOnlySet<string>? undisclosed = null)
    {
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
        var outside = complement?.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList()) ?? [];
        bool Undisclosed(string k) => undisclosed?.Contains(k) == true;
        var hidden = groups.Where(g => !Undisclosed(g.Key) && (Hidden(g.Value) || (outside.TryGetValue(g.Key, out var o) && Hidden(o))))
            .Select(g => g.Key).ToHashSet();
        var concealed = hidden.Count + groups.Keys.Count(Undisclosed);
        var candidates = groups.Where(g => !hidden.Contains(g.Key) && !Undisclosed(g.Key)).ToList();
        if (hidden.Count == 1 && concealed == 1 && candidates.Count > 0)
        {
            var next = candidates.OrderBy(g => g.Value.Select(subject).Distinct().Count()).ThenBy(g => g.Value.Count).First();
            hidden.Add(next.Key);
        }
        return groups.Where(g => !Undisclosed(g.Key))
            .ToDictionary(g => g.Key, g => hidden.Contains(g.Key) ? new SuppressedCell(null, true) : new SuppressedCell(g.Value.Count, false));
    }

    private bool Small(IEnumerable<TRow> rows) => SmallCellSuppression.Suppressed(rows.Select(subject).Distinct().Count(), min);

    /// <summary>
    /// Підперіоди показаного періоду: місяці (у кварталі й році) і квартали (у році). Прихований непорожній підперіод X «витікає»,
    /// якщо решту періоду можна скласти з видимих підперіодів (тоді X = період − решта). Перевіряються кожен прихований
    /// підперіод окремо й об'єднання всіх прихованих місяців.
    /// </summary>
    private bool LeaksSubPeriod(IReadOnlyCollection<TRow> rows)
    {
        if (period == "month") return false;
        var monthCount = period == "quarter" ? 3 : 12;
        var months = Enumerable.Range(0, monthCount).Select(i => start.AddMonths(i)).ToList();
        var byMonth = months.ToDictionary(m => m, m => rows.Where(r => date(r) >= m && date(r) < m.AddMonths(1)).ToList());
        bool MonthVisible(DateOnly m) => byMonth[m].Count == 0 || !Small(byMonth[m]);
        var quarters = period == "year" ? Enumerable.Range(0, 4).Select(i => start.AddMonths(i * 3)).ToList() : [];
        List<TRow> QuarterRows(DateOnly q) => Enumerable.Range(0, 3).SelectMany(i => byMonth[q.AddMonths(i)]).ToList();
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
