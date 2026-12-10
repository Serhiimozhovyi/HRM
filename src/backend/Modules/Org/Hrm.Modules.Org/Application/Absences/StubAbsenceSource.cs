using System.Text;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application.Absences;

/// <summary>Трудові відносини для генерації даних заглушки: лише ключі й дати, без імен.</summary>
public sealed record StubEmployment(string ExtRef, Guid DepartmentId, Guid PositionId, DateOnly Start, DateOnly? End);

/// <summary>
/// Детермінований генератор вигаданих відсутностей для Local і CI (TDD «Заглушка»): дві планові відпустки на рік, підтверджені відпустки
/// в минулому й поточному місяці, лікарняні, одна відпустка по догляду, збіги планових відпусток в одній посаді (щоб конфлікт було
/// видно) і залишки. Перемішування — хеш ext_ref (FNV-1a), не <c>string.GetHashCode</c>: результат однаковий між запусками.
/// </summary>
public static class StubAbsenceData
{
    public static uint Hash(string text)
    {
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(text)) hash = (hash ^ b) * 16777619u;
        return hash;
    }

    public static AbsenceBatch Generate(IReadOnlyCollection<StubEmployment> all, DateOnly today, DateOnly from, DateOnly to)
    {
        // Лише працівники, що ще працюють або звільнилися нещодавно.
        var employments = all.Where(e => e.End is null || e.End >= today.AddDays(-31)).OrderBy(e => e.ExtRef, StringComparer.Ordinal).ToList();
        var records = new List<AbsenceRecord>();
        var balances = new List<BalanceRecord>();
        void Add(string employment, string suffix, string kind, DateOnly start, int days, bool planned)
        {
            if (start < from || start > to) return;
            records.Add(new AbsenceRecord($"stub-{employment}-{suffix}", employment, kind, start, start.AddDays(days - 1), planned));
        }

        var maternity = employments.Count == 0 ? null : employments[(int)(Hash("maternity") % (uint)employments.Count)].ExtRef;
        foreach (var e in employments)
        {
            var h = Hash(e.ExtRef);
            Add(e.ExtRef, "p1", AbsenceKinds.AnnualLeave, today.AddDays(15 + (int)(h % 60)), 14, true);
            Add(e.ExtRef, "p2", AbsenceKinds.AnnualLeave, today.AddDays(190 + (int)(h / 7 % 90)), 14, true);
            if (h % 2 == 0) Add(e.ExtRef, "c1", AbsenceKinds.AnnualLeave, today.AddDays(-28 + (int)(h % 10)), 7 + (int)(h % 4), false);
            if (h % 5 == 0) Add(e.ExtRef, "c2", AbsenceKinds.AnnualLeave, today.AddDays(-(int)(h / 5 % 4)), 10, false);
            if (h % 7 == 1) Add(e.ExtRef, "s1", AbsenceKinds.SickLeave, today.AddDays(-1 - (int)(h / 7 % 3)), 6, false);
            if (h % 4 == 1) Add(e.ExtRef, "s2", AbsenceKinds.SickLeave, today.AddDays(-20), 5, false);
            if (e.ExtRef == maternity) Add(e.ExtRef, "m1", AbsenceKinds.MaternityLeave, today.AddDays(-25), 181, false);
            balances.Add(new BalanceRecord(e.ExtRef, 3m + h % 31 + (h % 2 == 0 ? 0.5m : 0m)));
        }

        // Збіги в групі (підрозділ, посада) з трьох і більше: частина групи одночасно планує відпустку (конфлікт за правилом 30 %, не менше 2).
        foreach (var group in employments.Where(e => e.ExtRef != maternity).GroupBy(e => (e.DepartmentId, e.PositionId)).Where(g => g.Count() >= 3))
        {
            var need = Math.Max(2, (group.Count() * 30 + 99) / 100);
            foreach (var e in group.Take(need)) Add(e.ExtRef, "x1", AbsenceKinds.AnnualLeave, today.AddDays(45), 14, true);
        }
        return new AbsenceBatch(from, to, records, today, balances);
    }
}

/// <summary>Заглушка порту: Local і CI. На інших середовищах її реєстрацію забороняє <see cref="AbsenceAdapterStartupCheck"/>.</summary>
internal sealed class StubAbsenceSource(OrgDbContext db, TimeProvider time, string source) : IAbsenceSource
{
    public string Name => AbsenceAdapters.Stub;
    public string Source => source;

    public async Task<AbsenceBatch> Fetch(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var employments = await (
            from e in db.Employments.AsNoTracking()
            join s in db.StaffingUnits on e.StaffingUnitId equals s.Id
            where e.Source == source
            select new StubEmployment(e.ExtRef, s.DepartmentId, s.PositionId, e.StartDate, e.EndDate)).ToListAsync(ct);
        return StubAbsenceData.Generate(employments, Kyiv.Today(time), from, to);
    }
}
