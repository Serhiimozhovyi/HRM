namespace Hrm.Modules.Org.Domain;

/// <summary>Трудові відносини для розрахунків метрик: без імен, окладів і персональних даних.</summary>
public sealed record EmploymentSpan(Guid PersonId, Guid StaffingUnitId, Guid DepartmentId, decimal Fte, DateOnly Start, DateOnly? End);

/// <summary>
/// Метрики кабінету керівника (TDD, «Визначення метрик»): чисті функції над трудовими відносинами, без БД. Активні трудові
/// відносини на дату <c>D</c>: <c>start ≤ D</c> і (<c>end</c> порожня або <c>end ≥ D</c>).
/// </summary>
public static class OrgMetrics
{
    public static bool IsActive(EmploymentSpan e, DateOnly date) => e.Start <= date && (e.End is null || e.End >= date);

    /// <summary>Зайняті ставки одиниці: Σ FTE активних відносин, обмежена ставкою одиниці.</summary>
    public static decimal FilledFte(decimal rate, IEnumerable<decimal> activeFte) => Math.Min(rate, activeFte.Sum());

    public static int Headcount(IEnumerable<EmploymentSpan> spans, DateOnly date) =>
        spans.Where(e => IsActive(e, date)).Select(e => e.PersonId).Distinct().Count();

    /// <summary>Кінці календарних місяців, що потрапляють у [from, to].</summary>
    public static IReadOnlyList<DateOnly> MonthEnds(DateOnly from, DateOnly to)
    {
        var ends = new List<DateOnly>();
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            var end = new DateOnly(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
            if (end >= from && end <= to) ends.Add(end);
        }
        return ends;
    }

    /// <summary>Середня чисельність: середнє з кількості працівників на кінець кожного місяця періоду (припущення Q-56); без кінців місяців — чисельність на <paramref name="to"/>.</summary>
    public static decimal AverageHeadcount(IReadOnlyCollection<EmploymentSpan> spans, DateOnly from, DateOnly to)
    {
        var ends = MonthEnds(from, to);
        if (ends.Count == 0) return Headcount(spans, to);
        return (decimal)ends.Sum(d => Headcount(spans, d)) / ends.Count;
    }

    /// <summary>
    /// Звільнення: відносини закінчились (<c>end</c>), а наступного дня в особи немає активних відносин у жодному підрозділі
    /// (<paramref name="personSpans"/> — усі відносини особи). Переведення (нові відносини з наступного дня) звільненням не є.
    /// </summary>
    public static bool IsLeaving(EmploymentSpan ended, IEnumerable<EmploymentSpan> personSpans)
    {
        if (ended.End is not { } end) return false;
        var next = end.AddDays(1);
        return !personSpans.Any(e => e.PersonId == ended.PersonId && IsActive(e, next));
    }

    /// <summary>Допустимий поріг «ранньої» плинності, днів (Settings <c>manager-cabinet.early-leave-days</c>).</summary>
    public const int MinEarlyLeaveDays = Contracts.TurnoverLimits.MinEarlyLeaveDays;
    public const int MaxEarlyLeaveDays = Contracts.TurnoverLimits.MaxEarlyLeaveDays;

    /// <summary>Ширина вікна когорти ранньої плинності, місяців (TDD: «вікно, де кожна когорта має повне спостереження»).</summary>
    public const int CohortWindowMonths = 12;

    public static bool IsValidEarlyLeaveDays(int days) => days is >= MinEarlyLeaveDays and <= MaxEarlyLeaveDays;

    /// <summary>
    /// Вікно когорти ранньої плинності: починається не пізніше <c>D − earlyLeaveDays</c> (кожен член когорти вже мав повні
    /// <paramref name="earlyLeaveDays"/> днів спостереження) і триває <see cref="CohortWindowMonths"/> місяців назад.
    /// </summary>
    public static (DateOnly From, DateOnly To) CohortWindow(DateOnly to, int earlyLeaveDays)
    {
        var cohortTo = to.AddDays(-earlyLeaveDays);
        return (cohortTo.AddMonths(-CohortWindowMonths), cohortTo);
    }

    /// <summary>
    /// Справжній прийом: початок відносин у <paramref name="scoped"/> у вікні, коли в особи немає активних відносин (у жодному
    /// підрозділі) напередодні. Переведення в підрозділ (відносини в іншому підрозділі активні напередодні) і друге сумісництво
    /// не є прийомом. Одна особа — один запис: найраніший такий початок у вікні.
    /// </summary>
    public static IReadOnlyDictionary<Guid, DateOnly> RealHires(
        IEnumerable<EmploymentSpan> scoped, ILookup<Guid, EmploymentSpan> allByPerson, DateOnly cohortFrom, DateOnly cohortTo) =>
        scoped.Where(e => e.Start >= cohortFrom && e.Start <= cohortTo)
            .Where(e => !allByPerson[e.PersonId].Any(o => IsActive(o, e.Start.AddDays(-1))))
            .GroupBy(e => e.PersonId)
            .ToDictionary(g => g.Key, g => g.Min(e => e.Start));

    /// <summary>
    /// Рання плинність: когорта — особи зі справжнім прийомом у вікні (<see cref="RealHires"/>), а не відносини; «рано звільнилась»
    /// особа, у якої відносини в підрозділах закінчились не пізніше ніж за <paramref name="earlyLeaveDays"/> від прийому, і вона
    /// справді вибула (<see cref="IsLeaving"/>), а не перейшла чи має інше сумісництво.
    /// </summary>
    public static (int Cohort, int EarlyLeft) EarlyTurnover(
        IReadOnlyCollection<EmploymentSpan> scoped, ILookup<Guid, EmploymentSpan> allByPerson, DateOnly cohortFrom, DateOnly cohortTo, int earlyLeaveDays)
    {
        var hires = RealHires(scoped, allByPerson, cohortFrom, cohortTo);
        var byPerson = scoped.ToLookup(e => e.PersonId);
        var early = hires.Count(h => byPerson[h.Key].Any(e =>
            e.End is { } end && end >= h.Value && end.DayNumber - h.Value.DayNumber <= earlyLeaveDays && IsLeaving(e, allByPerson[e.PersonId])));
        return (hires.Count, early);
    }

    /// <summary>
    /// Єдине визначення стажу (на особу, не на трудові відносини): стаж у компанії — від найранішого початку відносин особи
    /// (<paramref name="earliestStart"/>, без розривів, Q-56); стаж на посаді — від початку її поточних відносин, а за кількох
    /// активних (сумісництво) — найпізніше почалися. Так само «Команда» вибирає рядок особи. Обидва середні рахуються по особах.
    /// </summary>
    public static (double CompanyDays, double PositionDays, int People)? TenureDays(
        IReadOnlyCollection<EmploymentSpan> active, IReadOnlyDictionary<Guid, DateOnly> earliestStart, DateOnly asOf)
    {
        var people = active.GroupBy(e => e.PersonId).ToList();
        if (people.Count == 0) return null;
        var company = people.Average(g => (double)(asOf.DayNumber - earliestStart[g.Key].DayNumber));
        var position = people.Average(g => (double)(asOf.DayNumber - g.Max(e => e.Start).DayNumber));
        return (company, position, people.Count);
    }

    public static decimal? Percent(decimal numerator, decimal denominator) =>
        denominator <= 0 ? null : Math.Round(numerator / denominator * 100m, 1, MidpointRounding.AwayFromZero);

    public static decimal Years(double days) => Math.Round((decimal)(days / 365.25), 1, MidpointRounding.AwayFromZero);
}
