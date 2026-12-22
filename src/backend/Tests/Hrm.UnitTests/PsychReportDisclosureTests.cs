using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Analytics;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>
/// Малу групу не можна обчислити з опублікованих чисел (TDD reporting-export §3). Невідомі — кількість звернень «підприємство × місяць × формат»,
/// відомі — усі видимі клітинки звітів HR і служби за місяці, квартали й рік. Група розкрита, якщо вона — лінійна комбінація видимих. Дані випадкові.
/// </summary>
public class PsychReportDisclosureTests
{
    private const int Min = 5;
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly string[] Keys = ["in_person", "online", "phone"];

    /// <summary>Кількості зернами: чимало малих груп і чимало рівно на межі порогу.</summary>
    private static List<StatRow> Rows(Random random, IReadOnlyList<EnterpriseInfo> enterprises, int months, string[] keys, int[] sizes)
    {
        var rows = new List<StatRow>();
        foreach (var e in enterprises)
            for (var m = 0; m < months; m++)
                foreach (var key in keys)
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
    [InlineData(1, 3)]
    [InlineData(2, 3)]
    [InlineData(3, 3)]
    [InlineData(1, 12)]
    public void No_small_group_is_a_combination_of_the_published_cells(int enterpriseCount, int monthCount)
    {
        var random = new Random(20261222 + enterpriseCount * 100 + monthCount);
        var year = monthCount == 12;
        var keys = year ? Keys[..2] : Keys;
        int[] sizes = year ? [0, 1, 3, 6, 10, 10, 10] : [0, 1, 2, 3, 4, 5, 6, 10, 17];
        var periods = Enumerable.Range(0, monthCount).Select(m => (Period: "month", From: m, Months: 1))
            .Concat(Enumerable.Range(0, monthCount / 3).Select(q => (Period: "quarter", From: q * 3, Months: 3)));
        if (year) periods = periods.Append((Period: "year", From: 0, Months: 12));
        for (var round = 0; round < (year ? 150 : 400); round++)
        {
            var enterprises = Enumerable.Range(0, enterpriseCount).Select(i => new EnterpriseInfo(Guid.NewGuid(), $"Вигадане {i}", [])).ToList();
            var rows = Rows(random, enterprises, monthCount, keys, sizes);
            var counts = rows.GroupBy(r => (E: enterprises.FindIndex(e => e.Id == r.EnterpriseId), M: r.HeldOn.Month - 1, K: Array.IndexOf(keys, r.Format))).ToDictionary(g => g.Key, g => g.Count());
            double[] Vector(Func<int, int, int, bool> includes)
            {
                var v = new double[enterpriseCount * monthCount * keys.Length];
                for (var e = 0; e < enterpriseCount; e++) for (var m = 0; m < monthCount; m++) for (var k = 0; k < keys.Length; k++) if (includes(e, m, k)) v[(e * monthCount + m) * keys.Length + k] = 1;
                return v;
            }

            var published = new List<double[]>();
            foreach (var (period, first, months) in periods)
            {
                var from = Start.AddMonths(first);
                bool Month(int m) => m >= first && m < first + months;
                var slice = In(rows, period, from);
                var cells = enterprises.Select(e => StatsService.Enterprise(e, period, from, Min, slice.Where(r => r.EnterpriseId == e.Id).ToList(), [], new Dictionary<string, string>())).ToList();
                for (var e = 0; e < enterpriseCount; e++)
                {
                    var (index, dto) = (e, cells[e]);
                    if (!dto.Suppressed) published.Add(Vector((x, m, _) => x == index && Month(m)));
                    for (var k = 0; k < keys.Length; k++)
                    {
                        var key = k;
                        if (dto.ByFormat?.GetValueOrDefault(keys[k]) is { Suppressed: false }) published.Add(Vector((x, m, y) => x == index && Month(m) && y == key));
                    }
                }
                // Служба: розрізи за підприємством і форматом. Загальна кількість звернень служби — навантаження, свідомо поза порогом (TDD §3), тож до відомих не входить.
                var table = new ReportTable<StatRow>(period, from, Min, r => r.ClientId, r => r.HeldOn);
                EnterpriseStatsDto View(StatRow r) => cells.Single(c => c.EnterpriseId == r.EnterpriseId);
                var hiddenEnterprises = table.HiddenKeys(slice, r => r.EnterpriseId.ToString(), slice.Where(r => View(r).Suppressed).ToList());
                for (var e = 0; e < enterpriseCount; e++)
                    if (slice.Any(r => r.EnterpriseId == enterprises[e].Id) && !hiddenEnterprises.Contains(enterprises[e].Id.ToString())) { var index = e; published.Add(Vector((x, m, _) => x == index && Month(m))); }
                var hidden = table.HiddenKeys(slice, r => r.Format, slice.Where(r => View(r).ByFormat?.GetValueOrDefault(r.Format) is null or { Suppressed: true }).ToList());
                for (var k = 0; k < keys.Length; k++)
                    if (slice.Any(r => r.Format == keys[k]) && !hidden.Contains(keys[k])) { var key = k; published.Add(Vector((_, m, y) => Month(m) && y == key)); }
            }

            // Малі групи: будь-які формати разом за місяць і квартал; для року — ще й за два будь-які місяці. Група з кількох місяців, яку відкриває лише
            // ланцюжок віднімань і за форматами, і за місяцями, — записаний залишок (TDD §3, Q-328).
            var monthSets = year
                ? Enumerable.Range(0, 12).SelectMany(a => Enumerable.Range(a, 12 - a).Select(b => 1 << a | 1 << b)).ToList()
                : [0b001, 0b010, 0b100, 0b111];
            var basis = Basis(published);
            for (var e = 0; e < enterpriseCount; e++)
                foreach (var monthSet in monthSets)
                    for (var keySet = 1; keySet < 1 << keys.Length; keySet++)
                    {
                        var (index, ks) = (e, keySet);
                        bool Includes(int x, int m, int k) => x == index && (monthSet >> m & 1) == 1 && (ks >> k & 1) == 1;
                        if (counts.Where(c => Includes(c.Key.E, c.Key.M, c.Key.K)).Sum(c => c.Value) is 0 or >= Min) continue;
                        Residual(Vector(Includes), basis).ShouldBeGreaterThan(1e-6,
                            $"раунд {round}: підприємство {e}, місяці {Convert.ToString(monthSet, 2)}, формати {Convert.ToString(keySet, 2)} обчислюється з опублікованих чисел; " +
                            string.Join("; ", counts.OrderBy(c => c.Key).Select(c => $"{c.Key.E}/{c.Key.M + 1}/{keys[c.Key.K]}={c.Value}")));
                    }
        }
    }

    [Fact]
    public void Two_formats_with_one_person_each_are_not_revealed_by_the_total()
    {
        var enterprise = new EnterpriseInfo(Guid.NewGuid(), "Вигадане", []);
        var rows = new[] { ("in_person", 20), ("online", 1), ("phone", 1) }.SelectMany(f => Enumerable.Range(0, f.Item2)
            .Select(_ => new StatRow(enterprise.Id, Guid.NewGuid(), Start, "primary", f.Item1, "employee", null, Guid.NewGuid()))).ToList();
        var stats = StatsService.Enterprise(enterprise, "month", Start, Min, rows, [], new Dictionary<string, string>());
        stats.Consultations.ShouldBe(22);
        stats.ByFormat!.Values.ShouldAllBe(c => c.Suppressed);
    }

    [Fact]
    public void Participants_of_an_enterprise_are_counted_per_kind()
    {
        // Тренінг — 10 людей, лекція — 10, разом різних 12: «12 − 10» відкрило б двох, що були лише на одному заході.
        var enterprise = new EnterpriseInfo(Guid.NewGuid(), "Вигадане", []);
        var people = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToList();
        var (training, lecture) = (Guid.NewGuid(), Guid.NewGuid());
        var rows = people.Take(10).Select(p => new GroupStatRow(enterprise.Id, p, training, "training", Start))
            .Concat(people.Skip(2).Select(p => new GroupStatRow(enterprise.Id, p, lecture, "lecture", Start))).ToList();
        StatsService.GroupStats([enterprise], rows, "month", Start, Min).Single().Participants.ShouldBe(20);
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
