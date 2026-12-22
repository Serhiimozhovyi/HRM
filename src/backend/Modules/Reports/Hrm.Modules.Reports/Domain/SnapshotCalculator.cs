using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.Reports.Domain;

public static class ExitKinds
{
    public const string Voluntary = "voluntary";
    public const string Involuntary = "involuntary";
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All = [Voluntary, Involuntary, Unknown];
}

/// <summary>
/// Мапи виду звільнення (Settings <c>reports.exit-category-map</c>, <c>reports.exit-basis-map</c>, «припущення — підтвердити», Q-159): текст <c>код:вид,…</c>;
/// код підстави може закінчуватись на <c>*</c> (префікс). Некоректні пари пропускаються.
/// </summary>
public sealed class ExitKindMaps
{
    public const string DefaultCategoryMap = "voluntary:voluntary,mutual:voluntary,involuntary:involuntary,probation_failed:involuntary,fixed_term_end:involuntary,other:unknown";
    public const string DefaultBasisMap = "kzpp-38:voluntary,kzpp-39:voluntary,kzpp-36-1:voluntary,kzpp-36-2:involuntary,kzpp-40-*:involuntary,kzpp-41:involuntary,kzpp-28:involuntary";

    private readonly IReadOnlyDictionary<string, string> _categories;
    private readonly IReadOnlyList<(string Code, bool Prefix, string Kind)> _bases;

    public ExitKindMaps(string? categoryMap, string? basisMap)
    {
        _categories = Parse(categoryMap).ToDictionary(x => x.Code, x => x.Kind, StringComparer.Ordinal);
        _bases = Parse(basisMap).Select(x => x.Code.EndsWith('*') ? (x.Code[..^1], true, x.Kind) : (x.Code, false, x.Kind)).ToList();
    }

    public static ExitKindMaps Default { get; } = new(DefaultCategoryMap, DefaultBasisMap);

    /// <summary>Чи текст мапи коректний (кожна пара — <c>код:вид</c> з відомим видом).</summary>
    public static bool IsValid(string? map) =>
        map is not null && map.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(p => p.Split(':') is [var code, var kind] && code.Trim().Length > 0 && ExitKinds.All.Contains(kind.Trim()));

    private static IEnumerable<(string Code, string Kind)> Parse(string? map) =>
        (map ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Split(':'))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && ExitKinds.All.Contains(p[1].Trim()))
            .Select(p => (p[0].Trim().ToLowerInvariant(), p[1].Trim()));

    /// <summary>Пріоритет: (1) категорія справи Onboarding; (2) підстава справи або <c>exit_basis</c> 1С; (3) <c>unknown</c>.</summary>
    public string Kind(string? caseCategory, string? caseLegalBasis, string? orgExitBasis)
    {
        if (caseCategory is not null && _categories.TryGetValue(caseCategory.ToLowerInvariant(), out var byCategory) && byCategory != ExitKinds.Unknown)
            return byCategory;
        foreach (var basis in new[] { caseLegalBasis, orgExitBasis })
        {
            if (string.IsNullOrWhiteSpace(basis)) continue;
            var code = basis.Trim().ToLowerInvariant();
            foreach (var (b, prefix, kind) in _bases)
                if (prefix ? code.StartsWith(b, StringComparison.Ordinal) : code == b) return kind;
        }
        return caseCategory is not null && _categories.TryGetValue(caseCategory.ToLowerInvariant(), out var c) ? c : ExitKinds.Unknown;
    }
}

/// <summary>Заморожені колонки відносин закритого місяця.</summary>
public sealed record FrozenEmployment(Guid StaffingUnitId, decimal Fte, string? EmploymentType, decimal? OvertimeHours = null);

public sealed record StaffingRef(Guid DepartmentId, Guid PositionId, decimal Rate);

public sealed record DepartmentRef(Guid EnterpriseId);

public sealed record PositionRef(string? Category, string? Function);

/// <summary>Довідники місяця (заморожені для закритого, поточні для відкритого).</summary>
public sealed record MonthDictionaries(
    IReadOnlyDictionary<Guid, StaffingRef> Staffing,
    IReadOnlyDictionary<Guid, DepartmentRef> Departments,
    IReadOnlyDictionary<Guid, PositionRef> Positions,
    IReadOnlyDictionary<Guid, string?> Segments);

/// <summary>Звільнення зі справи Onboarding.</summary>
public sealed record Separation(Guid? EmploymentId, Guid? PersonId, DateOnly LastDay, string? Category, string? ReasonCode, string? LegalBasis);

/// <summary>Відсутності відносин у місяці (дні й довга на кінець).</summary>
public sealed record AbsenceDays(int Days, bool LongAtEnd);

/// <summary>Вакансія з Recruiting.</summary>
public sealed record VacancySpan(Guid VacancyId, Guid DepartmentId, int Openings, int Hired, DateOnly OpenedOn, DateOnly? ClosedOn);

public sealed record MonthFacts(
    IReadOnlyList<EmploymentMonth> Employments, IReadOnlyList<StaffingMonth> Staffing, IReadOnlyList<VacancyMonth> Vacancies, int LateMapped, string FactsHash);

/// <summary>
/// Розрахунок знімка місяця (TDD «HR-метрики й ФОП», «Побудова знімка»): чиста функція без БД. Активність, переведення (<see cref="IsLeaving"/>) і справжній
/// прийом — ті самі правила, що в кабінеті керівника (<c>OrgMetrics</c>): активні на дату D — початок ≤ D і (кінець порожній або ≥ D); звільнення — наступного
/// дня в особи немає активних відносин; прийом — напередодні їх немає. Для поточного місяця кінцем вважається сьогодні.
/// </summary>
public static class SnapshotCalculator
{
    public static bool IsActive(MetricSpan e, DateOnly date) => e.Start <= date && (e.End is null || e.End >= date);

    public static bool IsLeaving(MetricSpan ended, IEnumerable<MetricSpan> personSpans)
    {
        if (ended.End is not { } end) return false;
        var next = end.AddDays(1);
        return !personSpans.Any(e => e.PersonId == ended.PersonId && IsActive(e, next));
    }

    public static bool IsRealHire(MetricSpan started, IEnumerable<MetricSpan> personSpans)
    {
        var before = started.Start.AddDays(-1);
        return !personSpans.Any(e => e.PersonId == started.PersonId && e.EmploymentId != started.EmploymentId && IsActive(e, before));
    }

    /// <summary>Кінець місяця для розрахунку: останній день або сьогодні, якщо місяць поточний.</summary>
    public static DateOnly EffectiveEnd(DateOnly month, DateOnly today)
    {
        var end = month.AddMonths(1).AddDays(-1);
        return end > today ? today : end;
    }

    /// <summary>
    /// Рядки місяця. <paramref name="frozen"/> — заморожені колонки відносин закритого місяця (null — місяць будується повністю з поточного Org);
    /// <paramref name="current"/> — поточні довідники Org для пізньої прив'язки.
    /// </summary>
    public static MonthFacts Compute(
        DateOnly month, DateOnly today,
        IReadOnlyList<MetricSpan> spans,
        IReadOnlyDictionary<Guid, FrozenEmployment>? frozen,
        MonthDictionaries dictionaries,
        MonthDictionaries current,
        IReadOnlyList<Separation> separations,
        IReadOnlyDictionary<(Guid EmploymentId, DateOnly Month), AbsenceDays> absences,
        IReadOnlyList<VacancySpan> vacancies,
        ExitKindMaps maps,
        IReadOnlyDictionary<Guid, decimal>? overtime = null)
    {
        var end = EffectiveEnd(month, today);
        var byPerson = spans.ToLookup(s => s.PersonId);
        // Стаж — від найранішого початку відносин особи за всю історію Org (FirstStart), а не лише серед відносин вікна: інакше вужче вікно (ретенція,
        // перебудова одного місяця) змінювало б tenure_start і хеш фактів закритих місяців.
        var tenure = spans.GroupBy(s => s.PersonId).ToDictionary(g => g.Key, g => g.Min(s => s.FirstStart is { } f && f < s.Start ? f : s.Start));
        var sepByEmployment = separations.Where(s => s.EmploymentId is not null).GroupBy(s => s.EmploymentId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.LastDay).First());
        var sepByPerson = separations.Where(s => s.PersonId is not null).GroupBy(s => (s.PersonId!.Value, s.LastDay)).ToDictionary(g => g.Key, g => g.First());

        var rows = new List<EmploymentMonth>();
        var late = 0;
        foreach (var s in spans.Where(s => s.Start <= end && (s.End is null || s.End >= month)).OrderBy(s => s.EmploymentId))
        {
            var unit = s.StaffingUnitId;
            var fte = s.Fte;
            var type = s.EmploymentType;
            if (frozen is not null && frozen.TryGetValue(s.EmploymentId, out var f))
            {
                unit = f.StaffingUnitId;
                fte = f.Fte;
                type = f.EmploymentType;
            }
            Guid department, position;
            var lateMapped = false;
            if (dictionaries.Staffing.TryGetValue(unit, out var su))
            {
                department = su.DepartmentId;
                position = su.PositionId;
            }
            else
            {
                department = s.DepartmentId;
                position = s.PositionId;
                lateMapped = true;
                late++;
            }
            var enterprise = dictionaries.Departments.TryGetValue(department, out var d) ? d.EnterpriseId
                : current.Departments.TryGetValue(department, out var cd) ? cd.EnterpriseId : s.EnterpriseId;
            var pos = dictionaries.Positions.TryGetValue(position, out var p) ? p : current.Positions.GetValueOrDefault(position);
            var segment = dictionaries.Segments.TryGetValue(enterprise, out var seg) ? seg : current.Segments.GetValueOrDefault(enterprise);

            var personSpans = byPerson[s.PersonId].ToList();
            DateOnly? hired = s.Start >= month && s.Start <= end && IsRealHire(s, personSpans) ? s.Start : null;
            DateOnly? left = s.End is { } e && e >= month && e <= end && IsLeaving(s, personSpans) ? e : null;
            string? kind = null, reason = null;
            if (left is { } leftOn)
            {
                var sep = sepByEmployment.GetValueOrDefault(s.EmploymentId) ?? sepByPerson.GetValueOrDefault((s.PersonId, leftOn));
                kind = maps.Kind(sep?.Category, sep?.LegalBasis, s.ExitBasis);
                reason = sep?.ReasonCode;
            }
            var from = s.Start > month ? s.Start : month;
            var to = s.End is { } x && x < end ? x : end;
            var activeEnd = IsActive(s, end);
            var activeDays = to.DayNumber - from.DayNumber + 1;
            var absence = absences.GetValueOrDefault((s.EmploymentId, month));
            // Табель місяця видалено за строком зберігання: години закритого місяця лишаються замороженими.
            var hours = overtime is { Count: > 0 } ? overtime.TryGetValue(s.EmploymentId, out var h) ? h : null : frozen?.GetValueOrDefault(s.EmploymentId)?.OvertimeHours;
            rows.Add(new EmploymentMonth
            {
                Month = month, EmploymentId = s.EmploymentId, StaffingUnitId = unit, Fte = fte, EmploymentType = type,
                DepartmentId = department, EnterpriseId = enterprise, PositionId = position, Segment = segment, Function = pos?.Function, Category = pos?.Category,
                PersonId = s.PersonId, ActiveFrom = from, ActiveTo = to, ActiveEnd = activeEnd, HiredOn = hired, TenureStart = tenure[s.PersonId],
                LeftOn = left, ExitKind = kind, ExitReason = reason,
                AbsentDays = Math.Clamp(absence?.Days ?? 0, 0, activeDays), LongAbsenceEnd = activeEnd && absence?.LongAtEnd == true, LateMapped = lateMapped,
                OvertimeHours = hours
            });
        }

        var fteByUnit = rows.Where(r => r.ActiveEnd).GroupBy(r => r.StaffingUnitId).ToDictionary(g => g.Key, g => (Active: g.Sum(r => r.Fte), Held: g.Where(r => r.LongAbsenceEnd).Sum(r => r.Fte)));
        var staffing = dictionaries.Staffing.OrderBy(x => x.Key).Select(x => new StaffingMonth
        {
            Month = month, StaffingUnitId = x.Key, DepartmentId = x.Value.DepartmentId, PositionId = x.Value.PositionId, Rate = x.Value.Rate,
            FilledFte = Math.Min(x.Value.Rate, fteByUnit.GetValueOrDefault(x.Key).Active), ActiveFte = fteByUnit.GetValueOrDefault(x.Key).Active,
            HeldFte = fteByUnit.GetValueOrDefault(x.Key).Held
        }).ToList();

        var vacancyRows = vacancies.Where(v => v.OpenedOn <= end && (v.ClosedOn is null || v.ClosedOn >= month)).OrderBy(v => v.VacancyId).Select(v =>
        {
            var open = v.ClosedOn is null || v.ClosedOn > end;
            var enterprise = dictionaries.Departments.TryGetValue(v.DepartmentId, out var d) ? d.EnterpriseId
                : current.Departments.TryGetValue(v.DepartmentId, out var cd) ? cd.EnterpriseId : Guid.Empty;
            return new VacancyMonth
            {
                Month = month, VacancyId = v.VacancyId, DepartmentId = v.DepartmentId, EnterpriseId = enterprise, Openings = v.Openings, Hired = v.Hired,
                OpenedOn = v.OpenedOn, ClosedOn = v.ClosedOn, OpenEnd = open, AgeDaysEnd = open ? end.DayNumber - v.OpenedOn.DayNumber : null
            };
        }).ToList();

        return new MonthFacts(rows, staffing, vacancyRows, late, Hash(rows, staffing, vacancyRows));
    }

    /// <summary>
    /// Хеш рядків місяця (SHA-256 канонічного тексту): закритий місяць без змін не перезаписується. Текст подається в <see cref="IncrementalHash"/> рядок за
    /// рядком (без одного великого рядка на весь місяць); результат той самий, що й від SHA-256 усього тексту.
    /// </summary>
    public static string Hash(IEnumerable<EmploymentMonth> employments, IEnumerable<StaffingMonth> staffing, IEnumerable<VacancyMonth> vacancies)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var sb = new StringBuilder();
        void Flush()
        {
            hash.AppendData(Encoding.UTF8.GetBytes(sb.ToString()));
            sb.Clear();
        }
        static string D(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
        static string N(decimal v) => v.ToString("0.####", CultureInfo.InvariantCulture);
        foreach (var r in employments.OrderBy(r => r.EmploymentId))
        {
            sb.Append('E').Append(r.EmploymentId).Append('|').Append(r.StaffingUnitId).Append('|').Append(N(r.Fte)).Append('|').Append(r.EmploymentType).Append('|')
                .Append(r.DepartmentId).Append('|').Append(r.EnterpriseId).Append('|').Append(r.PositionId).Append('|').Append(r.Segment).Append('|').Append(r.Function).Append('|')
                .Append(r.Category).Append('|').Append(r.PersonId).Append('|').Append(D(r.ActiveFrom)).Append('|').Append(D(r.ActiveTo)).Append('|').Append(r.ActiveEnd).Append('|')
                .Append(D(r.HiredOn)).Append('|').Append(D(r.TenureStart)).Append('|').Append(D(r.LeftOn)).Append('|').Append(r.ExitKind).Append('|').Append(r.ExitReason).Append('|')
                .Append(r.AbsentDays).Append('|').Append(r.LongAbsenceEnd).Append('|').Append(r.LateMapped);
            // Лише коли є: хеші місяців без табеля не змінюються.
            if (r.OvertimeHours is { } o) sb.Append("|O").Append(N(o));
            sb.Append('\n');
            Flush();
        }
        foreach (var s in staffing.OrderBy(s => s.StaffingUnitId))
        {
            sb.Append('S').Append(s.StaffingUnitId).Append('|').Append(s.DepartmentId).Append('|').Append(s.PositionId).Append('|').Append(N(s.Rate)).Append('|').Append(N(s.FilledFte)).Append('|')
                .Append(N(s.ActiveFte)).Append('|').Append(N(s.HeldFte)).Append('\n');
            Flush();
        }
        foreach (var v in vacancies.OrderBy(v => v.VacancyId))
        {
            sb.Append('V').Append(v.VacancyId).Append('|').Append(v.DepartmentId).Append('|').Append(v.EnterpriseId).Append('|').Append(v.Openings).Append('|').Append(v.Hired).Append('|')
                .Append(D(v.OpenedOn)).Append('|').Append(D(v.ClosedOn)).Append('|').Append(v.OpenEnd).Append('|').Append(v.AgeDaysEnd).Append('\n');
            Flush();
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Глибина підрозділу від кореня підприємства за матеріалізованим шляхом <c>/id/id/</c> (корінь = 0).</summary>
    public static int Depth(string path) => Math.Max(0, path.Count(c => c == '/') - 2);
}

/// <summary>Ставки одиниць у розрізі: див. <see cref="MetricFormulas.Breakdown"/>.</summary>
public sealed record StaffingBreakdown(decimal Vacant, decimal OverPlan, decimal Held);

/// <summary>
/// Формули метрик над рядками знімка (ті самі, що рахує SQL API): для юніт-тестів на таблицях-прикладах і перевірки збігу з кабінетом.
/// </summary>
public static class MetricFormulas
{
    /// <summary>Середня чисельність: Σ_осіб |∪ днів активності особи| / днів періоду. Сумісництво в тій самій клітинці не подвоює дні.</summary>
    public static decimal AverageHeadcount(IEnumerable<EmploymentMonth> rows, int periodDays)
    {
        if (periodDays <= 0) return 0;
        var days = rows.GroupBy(r => r.PersonId).Sum(g => UnionDays(g.Select(r => (r.ActiveFrom, r.ActiveTo))));
        return (decimal)days / periodDays;
    }

    /// <summary>Кількість днів в об'єднанні закритих інтервалів (як <c>range_agg</c>).</summary>
    public static int UnionDays(IEnumerable<(DateOnly From, DateOnly To)> intervals)
    {
        var total = 0;
        DateOnly? curFrom = null, curTo = null;
        foreach (var (from, to) in intervals.Where(i => i.To >= i.From).OrderBy(i => i.From))
        {
            if (curTo is { } t && from <= t.AddDays(1))
            {
                if (to > t) curTo = to;
                continue;
            }
            if (curFrom is { } f && curTo is { } e) total += e.DayNumber - f.DayNumber + 1;
            curFrom = from;
            curTo = to;
        }
        if (curFrom is { } lf && curTo is { } le) total += le.DayNumber - lf.DayNumber + 1;
        return total;
    }

    /// <summary>Звільнення періоду: різні пари (особа, день звільнення); за видом — <paramref name="kind"/>, null — усі.</summary>
    public static int Exits(IEnumerable<EmploymentMonth> rows, string? kind = null) =>
        rows.Where(r => r.LeftOn is not null && (kind is null || (r.ExitKind ?? ExitKinds.Unknown) == kind)).Select(r => (r.PersonId, r.LeftOn)).Distinct().Count();

    /// <summary>Укомплектованість, %: Σ зайнятих / Σ ставок × 100, один знак; план 0 — null.</summary>
    public static decimal? StaffingRate(IEnumerable<StaffingMonth> units)
    {
        var list = units.ToList();
        var planned = list.Sum(u => u.Rate);
        return Percent(list.Sum(u => u.FilledFte), planned);
    }

    /// <summary>
    /// Розклад ставок (TDD hr-metrics-gaps): незаповнені, понад план і в тривалій відсутності. Рахується за кожною одиницею: надлишок однієї не закриває
    /// нестачу іншої.
    /// </summary>
    public static StaffingBreakdown Breakdown(IEnumerable<StaffingMonth> units)
    {
        var list = units as IReadOnlyCollection<StaffingMonth> ?? units.ToList();
        return new StaffingBreakdown(list.Sum(u => Math.Max(0, u.Rate - u.ActiveFte)), list.Sum(u => Math.Max(0, u.ActiveFte - u.Rate)), list.Sum(u => u.HeldFte));
    }

    /// <summary>
    /// Недоукомплектування: скільки місяців укомплектованість нижча за поріг і скільки з них поспіль на кінець. <paramref name="months"/> — від найстаршого
    /// до останнього; null — знімка або плану немає (не рахується й перериває серію).
    /// </summary>
    public static (int Below, int Streak) Deficit(IReadOnlyList<decimal?> months, int thresholdPct)
    {
        var streak = 0;
        for (var i = months.Count - 1; i >= 0 && months[i] < thresholdPct; i--) streak++;
        return (months.Count(m => m < thresholdPct), streak);
    }

    /// <summary>
    /// Рання плинність: когорта — особи зі справжнім прийомом у [A − E − 12 міс, A − E] (найраніший прийом особи; клітинка — відносин прийому), «рано
    /// вибули» — є звільнення особи не пізніше E днів від прийому.
    /// </summary>
    public static (int Cohort, int Early) EarlyTurnover(IEnumerable<EmploymentMonth> cellRows, IEnumerable<EmploymentMonth> allRows, DateOnly asOf, int earlyLeaveDays)
    {
        var cohortTo = asOf.AddDays(-earlyLeaveDays);
        var cohortFrom = cohortTo.AddMonths(-12);
        var hires = cellRows.Where(r => r.HiredOn is { } h && h >= cohortFrom && h <= cohortTo)
            .GroupBy(r => r.PersonId).ToDictionary(g => g.Key, g => g.Min(r => r.HiredOn!.Value));
        var leaves = allRows.Where(r => r.LeftOn is not null && r.LeftOn <= asOf).ToLookup(r => r.PersonId, r => r.LeftOn!.Value);
        var early = hires.Count(h => leaves[h.Key].Any(l => l >= h.Value && l.DayNumber - h.Value.DayNumber <= earlyLeaveDays));
        return (hires.Count, early);
    }

    public static decimal? Percent(decimal numerator, decimal denominator) =>
        denominator <= 0 ? null : Math.Round(numerator / denominator * 100m, 1, MidpointRounding.AwayFromZero);
}
