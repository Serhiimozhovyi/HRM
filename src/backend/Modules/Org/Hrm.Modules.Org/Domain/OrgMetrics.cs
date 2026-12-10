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

    public static decimal? Percent(decimal numerator, decimal denominator) =>
        denominator <= 0 ? null : Math.Round(numerator / denominator * 100m, 1, MidpointRounding.AwayFromZero);

    public static decimal Years(double days) => Math.Round((decimal)(days / 365.25), 1, MidpointRounding.AwayFromZero);
}
