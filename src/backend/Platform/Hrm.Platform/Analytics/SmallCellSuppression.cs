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

    /// <summary>
    /// Те саме правило, що й <see cref="SmallCellSuppression{TRow}.Cells"/>, але над готовими лічильниками різних суб'єктів (їх рахує SQL, рядки в пам'ять не
    /// читаються): поріг, віднімання підперіодів, доповнення, додаткове приховування й ключі <paramref name="undisclosed"/>. Повертає приховані ключі.
    /// <para>
    /// Відмінності на обережний бік: кількість суб'єктів в об'єднанні кількох прихованих місяців з лічильників невідома, тож таке об'єднання вважається
    /// малим; за однакової найменшої кількості додатково ховаються всі такі клітинки. Тому на тих самих даних перевантаження ховає не менше, ніж рядкова версія.
    /// </para>
    /// </summary>
    /// <param name="period">month, quarter або year.</param>
    /// <param name="start">Перше число періоду.</param>
    /// <param name="min">Поріг малих груп (не менше за <see cref="AnalyticsSettings.MinGroupFloor"/> має гарантувати викликач).</param>
    /// <param name="cells">Лічильники клітинок; клітинка з <see cref="SubjectCounts.Period"/> = 0 порожня й не ховається.</param>
    /// <param name="complement">Лічильники тих самих ключів поза зрізом (область мінус фільтр).</param>
    /// <param name="undisclosed">Ключі, які ніколи не показуються (напр. «причину не вказано»).</param>
    public static IReadOnlySet<string> HiddenCells(
        string period, DateOnly start, int min,
        IReadOnlyDictionary<string, SubjectCounts> cells,
        IReadOnlyDictionary<string, SubjectCounts>? complement = null,
        IReadOnlySet<string>? undisclosed = null)
    {
        bool Undisclosed(string k) => undisclosed?.Contains(k) == true;
        var hidden = cells.Where(c => !Undisclosed(c.Key) && (Hidden(period, start, min, c.Value)
                || (complement is not null && c.Value.Period > 0 && complement.TryGetValue(c.Key, out var o) && Hidden(period, start, min, o))))
            .Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var concealed = hidden.Count + cells.Count(c => Undisclosed(c.Key) && c.Value.Period > 0);
        var candidates = cells.Where(c => !hidden.Contains(c.Key) && !Undisclosed(c.Key) && c.Value.Period > 0).ToList();
        if (hidden.Count == 1 && concealed == 1 && candidates.Count > 0)
        {
            var smallest = candidates.Min(c => c.Value.Period);
            foreach (var c in candidates.Where(c => c.Value.Period == smallest)) hidden.Add(c.Key);
        }
        return hidden;
    }

    /// <summary>
    /// Група за лічильниками прихована: непорожня й менша за поріг або її прихований підперіод виводиться відніманням.
    /// <paramref name="monthHidden"/> і <paramref name="quarterHidden"/> — чи ховає підперіод відповідь за цей підперіод з тими самими розрізом і фільтрами
    /// з будь-якої причини (поріг, додаткове приховування між клітинками чи складовими): такий підперіод теж вважається прихованим, інакше
    /// «період мінус видимі підперіоди» відкриє його значення.
    /// </summary>
    public static bool Hidden(
        string period, DateOnly start, int min, SubjectCounts counts, Func<DateOnly, bool>? monthHidden = null, Func<DateOnly, bool>? quarterHidden = null)
    {
        if (counts.Period <= 0) return false;
        if (Suppressed(counts.Period, min)) return true;
        if (period == "month") return false;
        var months = Enumerable.Range(0, period == "quarter" ? 3 : 12).Select(i => start.AddMonths(i)).ToList();
        int Month(DateOnly m) => counts.Months.TryGetValue(m, out var n) ? n : 0;
        bool MonthVisible(DateOnly m) => Month(m) == 0 || (!Suppressed(Month(m), min) && monthHidden?.Invoke(m) != true);
        var quarters = period == "year" ? Enumerable.Range(0, 4).Select(i => start.AddMonths(i * 3)).ToList() : [];
        int Quarter(DateOnly q) => counts.Quarters.TryGetValue(q, out var n) ? n : Enumerable.Range(0, 3).Sum(i => Month(q.AddMonths(i)));
        bool QuarterVisible(DateOnly q) => Quarter(q) == 0 || (!Suppressed(Quarter(q), min) && quarterHidden?.Invoke(q) != true);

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

        var hiddenMonths = months.Where(m => Month(m) > 0 && !MonthVisible(m)).ToList();
        // Кандидат «витоку»: прихований місяць, прихований квартал (його кількість відома) або об'єднання прихованих місяців (кількість невідома — мала).
        foreach (var m in hiddenMonths)
            if (Tileable(months.Where(x => x != m).ToHashSet())) return true;
        foreach (var q in quarters.Where(q => Quarter(q) > 0 && !QuarterVisible(q)))
        {
            var qm = Enumerable.Range(0, 3).Select(i => q.AddMonths(i)).ToHashSet();
            if (Tileable(months.Where(x => !qm.Contains(x)).ToHashSet())) return true;
        }
        if (hiddenMonths.Count > 1)
        {
            var x = hiddenMonths.ToHashSet();
            if (Tileable(months.Where(m => !x.Contains(m)).ToHashSet())) return true;
        }
        return false;
    }
}

/// <summary>
/// Кількість різних суб'єктів групи за весь період (<see cref="Period"/>), за місяцями й (для року) за кварталами; ключ — перше число місяця чи кварталу.
/// Об'єднання прихованих місяців з лічильників не виводиться, тому вважається малим (<see cref="SmallCellSuppression.HiddenCells"/>).
/// </summary>
public sealed record SubjectCounts(int Period, IReadOnlyDictionary<DateOnly, int> Months, IReadOnlyDictionary<DateOnly, int> Quarters)
{
    public static readonly SubjectCounts Empty = new(0, new Dictionary<DateOnly, int>(), new Dictionary<DateOnly, int>());

    /// <summary>Лічильник без підперіодів (період «місяць» чи значення на дату).</summary>
    public static SubjectCounts Single(int count) => new(count, new Dictionary<DateOnly, int>(), new Dictionary<DateOnly, int>());
}

/// <summary>
/// Спільні налаштування аналітики платформи (Settings, ADR-0006): поріг малих груп для Reports, Compensation і аналітики звільнень і день закриття місяця
/// знімків. Значення за замовчуванням є і в коді, і в міграції Settings; нижня межа порогу діє за будь-якого значення в БД.
/// </summary>
public static class AnalyticsSettings
{
    public const string MinGroup = "platform.analytics-min-group";
    public const int DefaultMinGroup = 5;

    /// <summary>Нижня межа порогу малих груп: менше 5 не можна, що б не лежало в Settings.</summary>
    public const int MinGroupFloor = 5;

    public const string MonthCloseDay = "platform.analytics-month-close-day";
    public const int DefaultMonthCloseDay = 5;
    public const int MinMonthCloseDay = 1;
    public const int MaxMonthCloseDay = 28;

    public static async Task<int> ReadMinGroup(Hrm.Platform.Features.ISettings settings, CancellationToken ct) =>
        Math.Max(MinGroupFloor, await settings.Get(MinGroup, DefaultMinGroup, ct));

    /// <summary>Некоректне значення (поза 1…28) — значення за замовчуванням.</summary>
    public static async Task<int> ReadMonthCloseDay(Hrm.Platform.Features.ISettings settings, CancellationToken ct)
    {
        var day = await settings.Get(MonthCloseDay, DefaultMonthCloseDay, ct);
        return day is >= MinMonthCloseDay and <= MaxMonthCloseDay ? day : DefaultMonthCloseDay;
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
    public bool Hidden(IReadOnlyCollection<TRow> rows) => Hidden(rows, (Func<string, DateOnly, bool>?)null);

    /// <summary>
    /// Те саме, коли відомо, що ховає відповідь за підперіод: <paramref name="subHidden"/>(<c>month</c> чи <c>quarter</c>, початок) — чи прихована ця
    /// сама клітинка там з будь-якої причини (зокрема додатково, щоб не вивести сусідню). Без нього прихованими вважаються лише малі підперіоди.
    /// </summary>
    public bool Hidden(IReadOnlyCollection<TRow> rows, Func<string, DateOnly, bool>? subHidden)
    {
        if (rows.Count == 0) return false;
        if (Small(rows)) return true;
        return LeaksSubPeriod(rows, subHidden);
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
        IReadOnlyCollection<TRow> rows, Func<TRow, string> key, IReadOnlyCollection<TRow>? complement = null, IReadOnlySet<string>? undisclosed = null,
        Func<string, DateOnly, string, bool>? subHidden = null)
    {
        var groups = rows.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList());
        var outside = complement?.GroupBy(key).ToDictionary(g => g.Key, g => g.ToList()) ?? [];
        bool Undisclosed(string k) => undisclosed?.Contains(k) == true;
        var hidden = groups.Where(g => !Undisclosed(g.Key) && (Hidden(g.Value, subHidden is null ? null : (sub, from) => subHidden(sub, from, g.Key)) || (outside.TryGetValue(g.Key, out var o) && Hidden(o))))
            .Select(g => g.Key).ToHashSet();
        var concealed = hidden.Count + groups.Keys.Count(Undisclosed);
        var candidates = groups.Where(g => !hidden.Contains(g.Key) && !Undisclosed(g.Key)).ToList();
        // З відомою відповіддю за підперіоди (subHidden) приховані разом теж не мають бути малою групою: «усі − видимі» відкриває їхню суму.
        while (candidates.Count > 0 && (hidden.Count == 1 && concealed == 1
                                        || subHidden is not null && hidden.Count > 0 && Hidden(groups.Where(g => hidden.Contains(g.Key)).SelectMany(g => g.Value).ToList())))
        {
            // Клітинка, яку складають видимі підперіоди, нічого не прикриває: краща та, що десь прихована.
            var next = candidates.OrderBy(g => subHidden is not null && Composable(g.Value, (sub, from) => subHidden(sub, from, g.Key))).ThenBy(g => g.Value.Select(subject).Distinct().Count()).ThenBy(g => g.Value.Count).First();
            hidden.Add(next.Key);
            candidates.Remove(next);
            concealed++;
        }
        return groups.Where(g => !Undisclosed(g.Key))
            .ToDictionary(g => g.Key, g => hidden.Contains(g.Key) ? new SuppressedCell(null, true) : new SuppressedCell(g.Value.Count, false));
    }

    /// <summary>Чи складається група з видимих підперіодів цілком (тоді приховати її лише в цьому періоді — не приховати нічого).</summary>
    public bool Composable(IReadOnlyCollection<TRow> rows, Func<string, DateOnly, bool> subHidden)
    {
        if (period == "month") return false;
        bool Visible(string sub, DateOnly from)
        {
            var to = SmallCellSuppression.Period(sub, from).To;
            var part = rows.Where(r => date(r) >= from && date(r) < to).ToList();
            return part.Count == 0 || (!Small(part) && !subHidden(sub, from));
        }
        bool Months(DateOnly quarter) => Enumerable.Range(0, 3).All(i => Visible("month", quarter.AddMonths(i)));
        return period == "quarter" ? Months(start) : Enumerable.Range(0, 4).Select(i => start.AddMonths(i * 3)).All(q => Visible("quarter", q) || Months(q));
    }

    private bool Small(IEnumerable<TRow> rows) => SmallCellSuppression.Suppressed(rows.Select(subject).Distinct().Count(), min);

    /// <summary>
    /// Підперіоди показаного періоду: місяці (у кварталі й році) і квартали (у році). Прихований непорожній підперіод X «витікає»,
    /// якщо решту періоду можна скласти з видимих підперіодів (тоді X = період − решта). Перевіряються кожен прихований
    /// підперіод окремо, об'єднання всіх прихованих місяців і об'єднання прихованих місяців поза видимими кварталами.
    /// </summary>
    private bool LeaksSubPeriod(IReadOnlyCollection<TRow> rows, Func<string, DateOnly, bool>? subHidden)
    {
        if (period == "month") return false;
        var monthCount = period == "quarter" ? 3 : 12;
        var months = Enumerable.Range(0, monthCount).Select(i => start.AddMonths(i)).ToList();
        var byMonth = months.ToDictionary(m => m, m => rows.Where(r => date(r) >= m && date(r) < m.AddMonths(1)).ToList());
        bool MonthVisible(DateOnly m) => byMonth[m].Count == 0 || (!Small(byMonth[m]) && subHidden?.Invoke("month", m) != true);
        var quarters = period == "year" ? Enumerable.Range(0, 4).Select(i => start.AddMonths(i * 3)).ToList() : [];
        List<TRow> QuarterRows(DateOnly q) => Enumerable.Range(0, 3).SelectMany(i => byMonth[q.AddMonths(i)]).ToList();
        bool QuarterVisible(DateOnly q) => QuarterRows(q) is var qr && (qr.Count == 0 || (!Small(qr) && subHidden?.Invoke("quarter", q) != true));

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

        var hiddenMonths = months.Where(m => !MonthVisible(m)).ToList();
        var candidates = hiddenMonths.Select(m => new HashSet<DateOnly> { m }).ToList();
        candidates.AddRange(quarters.Where(q => QuarterRows(q).Count > 0 && !QuarterVisible(q))
            .Select(q => Enumerable.Range(0, 3).Select(i => q.AddMonths(i)).ToHashSet()));
        // Окремий прихований підперіод не можна відкривати ніколи, а об'єднання прихованих місяців — лише коли воно саме мале.
        var union = hiddenMonths.Count > 1 ? hiddenMonths.ToHashSet() : null;
        if (union is not null) candidates.Add(union);
        // Видимий квартал віднімається цілком разом зі своїми прихованими місяцями: тоді лишаються приховані місяці інших кварталів.
        var outside = hiddenMonths.Where(m => !quarters.Any(q => m >= q && m < q.AddMonths(3) && QuarterVisible(q))).ToHashSet();
        if (outside.Count > 1 && outside.Count < hiddenMonths.Count) candidates.Add(outside);

        foreach (var x in candidates)
        {
            var xRows = x.SelectMany(m => byMonth[m]).ToList();
            if (xRows.Count == 0 || ((ReferenceEquals(x, union) || ReferenceEquals(x, outside)) && !Small(xRows))) continue;
            if (Tileable(months.Where(m => !x.Contains(m)).ToHashSet())) return true;
        }
        return false;
    }
}
