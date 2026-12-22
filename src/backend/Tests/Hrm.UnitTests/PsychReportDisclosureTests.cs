using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Analytics;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Малу групу не можна обчислити з опублікованих чисел (TDD reporting-export §3). Невідомі — кількість звернень «підприємство × місяць × формат»,
/// відомі — усі видимі клітинки звітів HR і служби за три місяці та квартал. Клітинка розкрита, якщо вона — лінійна комбінація видимих. Дані випадкові.
/// </summary>
public class PsychReportDisclosureTests
{
    private const int Min = 5;
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly string[] Keys = ["in_person", "online", "phone"];
    private static readonly (string Period, DateOnly From)[] Periods =
        [("month", Start), ("month", Start.AddMonths(1)), ("month", Start.AddMonths(2)), ("quarter", Start)];

    /// <summary>Кількості зернами: чимало малих груп і чимало рівно на межі порогу.</summary>
    private static List<StatRow> Rows(Random random, IReadOnlyList<EnterpriseInfo> enterprises)
    {
        int[] sizes = [0, 1, 2, 3, 4, 5, 6, 10, 17];
        var rows = new List<StatRow>();
        foreach (var e in enterprises)
            for (var m = 0; m < 3; m++)
                foreach (var key in Keys)
                    for (var i = sizes[random.Next(sizes.Length)]; i > 0; i--)
                        rows.Add(new StatRow(e.Id, Guid.NewGuid(), Start.AddMonths(m).AddDays(3), "primary", key, "employee", null, Guid.NewGuid()));
        return rows;
    }

    private static List<StatRow> In(IEnumerable<StatRow> rows, string period, DateOnly from)
    {
        var to = SmallCellSuppression.Period(period, from).To;
        return rows.Where(r => r.HeldOn >= from && r.HeldOn < to).ToList();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void No_small_cell_is_a_combination_of_the_published_ones(int enterpriseCount)
    {
        var random = new Random(20261222 + enterpriseCount);
        for (var round = 0; round < 400; round++)
        {
            var enterprises = Enumerable.Range(0, enterpriseCount).Select(i => new EnterpriseInfo(Guid.NewGuid(), $"Вигадане {i}", [])).ToList();
            var rows = Rows(random, enterprises);
            int Atom(int e, int month, int key) => (e * 3 + month) * Keys.Length + key;
            var size = enterpriseCount * 3 * Keys.Length;
            double[] Vector(Func<int, int, int, bool> includes)
            {
                var v = new double[size];
                for (var e = 0; e < enterpriseCount; e++) for (var m = 0; m < 3; m++) for (var k = 0; k < Keys.Length; k++) if (includes(e, m, k)) v[Atom(e, m, k)] = 1;
                return v;
            }

            var published = new List<double[]>();
            var small = new List<(string Name, double[] Vector)>();
            foreach (var (period, from) in Periods)
            {
                bool Month(int m) => period == "quarter" || from == Start.AddMonths(m);
                var slice = In(rows, period, from);
                var cells = enterprises.Select(e => StatsService.Enterprise(e, period, from, Min, slice.Where(r => r.EnterpriseId == e.Id).ToList(), [], new Dictionary<string, string>())).ToList();
                for (var e = 0; e < enterpriseCount; e++)
                {
                    var (index, dto) = (e, cells[e]);
                    if (!dto.Suppressed) published.Add(Vector((x, m, _) => x == index && Month(m)));
                    for (var k = 0; k < Keys.Length; k++)
                    {
                        var key = k;
                        var vector = Vector((x, m, y) => x == index && Month(m) && y == key);
                        if (dto.ByFormat?.GetValueOrDefault(Keys[k]) is { Suppressed: false }) published.Add(vector);
                        if (slice.Count(r => r.EnterpriseId == enterprises[index].Id && r.Format == Keys[key]) is > 0 and < Min) small.Add(($"{period} {from} {dto.Enterprise} {Keys[k]}", vector));
                    }
                }
                // Служба: розріз за форматом. Загальна кількість звернень служби — навантаження, свідомо поза порогом (TDD §3), тож до відомих не входить.
                var hidden = new ReportTable<StatRow>(period, from, Min, r => r.ClientId, r => r.HeldOn).HiddenKeys(slice, r => r.Format,
                    slice.Where(r => cells.Single(c => c.EnterpriseId == r.EnterpriseId).ByFormat?.GetValueOrDefault(r.Format) is null or { Suppressed: true }).ToList());
                for (var k = 0; k < Keys.Length; k++)
                    if (slice.Any(r => r.Format == Keys[k]) && !hidden.Contains(Keys[k])) { var key = k; published.Add(Vector((_, m, y) => Month(m) && y == key)); }
            }

            var basis = Basis(published);
            foreach (var (name, vector) in small)
                Residual(vector, basis).ShouldBeGreaterThan(1e-6, $"раунд {round}: {name} обчислюється з опублікованих чисел; " +
                    string.Join("; ", rows.GroupBy(r => (r.EnterpriseId, r.HeldOn.Month, r.Format)).Select(g => $"{enterprises.FindIndex(e => e.Id == g.Key.EnterpriseId)}/{g.Key.Month}/{g.Key.Format}={g.Count()}")));
        }
    }

    [Fact]
    public void A_department_hidden_only_as_a_partner_in_a_month_is_not_revealed_by_the_quarter()
    {
        // Січень: А = 6, Б = 3, В = 10; лютий і березень: А = 20, Б = 5, В = 6. У січні А прихована лише поруч з Б.
        var rows = new List<StatRow>();
        void Add(string department, params int[] counts)
        {
            for (var m = 0; m < 3; m++)
                for (var i = 0; i < counts[m]; i++) rows.Add(new StatRow(Guid.Empty, Guid.NewGuid(), Start.AddMonths(m), "primary", department, "employee", null, Guid.NewGuid()));
        }
        Add("А", 6, 20, 20);
        Add("Б", 3, 5, 5);
        Add("В", 10, 6, 6);
        ReportTable<StatRow> Table(string period, DateOnly from) => new(period, from, Min, r => r.ClientId, r => r.HeldOn);

        Table("month", Start).HiddenKeys(In(rows, "month", Start), r => r.Format).ShouldBe(["Б", "А"], ignoreOrder: true);
        Table("quarter", Start).HiddenKeys(rows, r => r.Format).ShouldBe(["А", "Б"], ignoreOrder: true);
        // Власна діяльність: поріг 1 нічого не ховає.
        new ReportTable<StatRow>("quarter", Start, 1, r => r.ClientId, r => r.HeldOn).HiddenKeys(rows, r => r.Format).ShouldBeEmpty();
    }

    /// <summary>Ортонормований базис видимих рівнянь (Грам — Шмідт).</summary>
    private static List<double[]> Basis(List<double[]> vectors)
    {
        var basis = new List<double[]>();
        foreach (var v in vectors)
        {
            var rest = Reduce(v, basis);
            var norm = Math.Sqrt(rest.Sum(x => x * x));
            if (norm > 1e-6) basis.Add(rest.Select(x => x / norm).ToArray());
        }
        return basis;
    }

    private static double Residual(double[] v, List<double[]> basis) => Math.Sqrt(Reduce(v, basis).Sum(x => x * x));

    private static double[] Reduce(double[] v, List<double[]> basis)
    {
        var rest = (double[])v.Clone();
        foreach (var b in basis)
        {
            var dot = 0d;
            for (var i = 0; i < rest.Length; i++) dot += rest[i] * b[i];
            for (var i = 0; i < rest.Length; i++) rest[i] -= dot * b[i];
        }
        return rest;
    }
}
