using Hrm.Modules.Org.Contracts;

namespace Hrm.Modules.Org.Domain;

/// <summary>
/// Трудові відносини в групі (підрозділ, посада) для розрахунку конфліктів. <see cref="MemberId"/> — id трудових відносин, а не особи:
/// у людини з двома відносинами (сумісництво) відсутність одних не робить відсутніми інші.
/// </summary>
public sealed record GroupMember(Guid MemberId, DateOnly Start, DateOnly? End);

/// <summary>Відсутність (планова чи підтверджена) для розрахунку; <see cref="MemberId"/> — id трудових відносин відсутності.</summary>
public sealed record AbsenceSpan(Guid MemberId, string Kind, bool Planned, DateOnly Start, DateOnly End);

/// <summary>Період конфлікту групи; <see cref="GroupSize"/> — працівників групи (не в декреті) в найгостріший день.</summary>
public sealed record OverlapRun(DateOnly From, DateOnly To, int PeakAbsent, int GroupSize);

/// <summary>Метрики відсутностей (TDD «Визначення метрик»): чисті функції без БД.</summary>
public static class AbsenceMetrics
{
    /// <summary>Відсутність покриває день (межі включно).</summary>
    public static bool Covers(AbsenceSpan a, DateOnly day) => a.Start <= day && a.End >= day;

    /// <summary>Вид особи за кількома відсутностями одного дня: найвищий пріоритет (декрет &gt; лікарняний &gt; відпустка &gt; без збереження &gt; інша).</summary>
    public static string? TopKind(IEnumerable<string> kinds) =>
        kinds.OrderByDescending(AbsenceKinds.Priority).FirstOrDefault();

    /// <summary>Кількість окремих відсутностей: інтервали, що перетинаються або йдуть день у день (продовження лікарняного), — одна.</summary>
    public static int Episodes(IEnumerable<(DateOnly Start, DateOnly End)> intervals)
    {
        var count = 0;
        DateOnly? end = null;
        foreach (var (start, stop) in intervals.OrderBy(i => i.Start))
        {
            if (end is not { } e || start > e.AddDays(1)) count++;
            if (end is not { } last || stop > last) end = stop;
        }
        return count;
    }

    public static PresenceByKind ByKind(IEnumerable<string> topKindPerPerson)
    {
        int annual = 0, unpaid = 0, sick = 0, maternity = 0, other = 0;
        foreach (var kind in topKindPerPerson)
            switch (kind)
            {
                case AbsenceKinds.AnnualLeave: annual++; break;
                case AbsenceKinds.UnpaidLeave: unpaid++; break;
                case AbsenceKinds.SickLeave: sick++; break;
                case AbsenceKinds.MaternityLeave: maternity++; break;
                default: other++; break;
            }
        return new PresenceByKind(annual, unpaid, sick, maternity, other);
    }

    /// <summary>
    /// Конфлікти графіка однієї групи (підрозділ + посада) у [from, to]. Щодня: учасники — особи з активними трудовими відносинами
    /// в групі, які не в декреті (декрет — підтверджений чи плановий запис <c>maternity_leave</c>); якщо їх менше
    /// <see cref="AbsenceOverlapRule.MinGroupSize"/>, день не конфліктний. Відсутні — учасники з відсутністю будь-якого виду, крім
    /// декрету, планової чи підтвердженої (особа рахується раз). День конфліктний, коли відсутніх не менше
    /// <see cref="AbsenceOverlapRule.Threshold"/>. Сусідні конфліктні дні зливаються в період (Q-60).
    /// </summary>
    public static IReadOnlyList<OverlapRun> Overlaps(
        IReadOnlyCollection<GroupMember> members, IReadOnlyCollection<AbsenceSpan> absences, DateOnly from, DateOnly to, AbsenceOverlapRule rule)
    {
        var runs = new List<OverlapRun>();
        if (members.Count < rule.MinGroupSize || to < from) return runs;
        var byPerson = absences.ToLookup(a => a.MemberId);
        var spans = members.ToLookup(m => m.MemberId);
        var persons = spans.Select(g => g.Key).ToList();

        DateOnly? runStart = null, last = null;
        var peak = 0;
        var peakSize = 0;
        void Close()
        {
            if (runStart is { } start && last is { } end) runs.Add(new OverlapRun(start, end, peak, peakSize));
            runStart = null;
            peak = 0;
            peakSize = 0;
        }

        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var size = 0;
            var absent = 0;
            foreach (var person in persons)
            {
                if (!spans[person].Any(m => m.Start <= day && (m.End is null || m.End >= day))) continue;
                var todays = byPerson[person].Where(a => Covers(a, day)).ToList();
                if (todays.Any(a => a.Kind == AbsenceKinds.MaternityLeave)) continue;
                size++;
                if (todays.Count > 0) absent++;
            }

            var conflict = size >= rule.MinGroupSize && absent >= rule.Threshold(size);
            if (!conflict) { Close(); continue; }
            if (runStart is null) runStart = day;
            last = day;
            if (absent > peak) { peak = absent; peakSize = size; }
        }
        Close();
        return runs;
    }
}
