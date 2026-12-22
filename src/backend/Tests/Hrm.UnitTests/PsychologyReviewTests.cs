using Hrm.Modules.Psychology.Application;
using Hrm.Platform.Analytics;
using Hrm.Platform.Configuration;
using Microsoft.Extensions.Configuration;
using Shouldly;

namespace Hrm.UnitTests;

/// <summary>Зміни після рев'ю зрізу психології: конфігурація лише з JSON, захист агрегатів від малих груп і віднімання.</summary>
public class PsychologyReviewTests
{
    [Fact]
    public void Bootstrap_leads_are_read_only_from_json_files_not_from_environment_or_key_vault()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "appsettings.json"), """{"Psychology":{"BootstrapLeads":["json-sub-1"]}}""");
            File.WriteAllText(Path.Combine(dir.FullName, "appsettings.Env.json"), """{"Psychology":{"BootstrapLeads":["json-sub-1","json-sub-2"]}}""");
            var config = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(dir.FullName, "appsettings.json"))
                .AddJsonFile(Path.Combine(dir.FullName, "appsettings.Env.json"))
                // Як змінні середовища Psychology__BootstrapLeads__2 чи секрет Key Vault hrm--Psychology--BootstrapLeads--0.
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Psychology:BootstrapLeads:0"] = "attacker-sub",
                    ["Psychology:BootstrapLeads:2"] = "attacker-sub-2"
                })
                .Build();

            ReviewedConfiguration.GetArray(config, PsychBootstrap.Section).ShouldBe(["json-sub-1", "json-sub-2"]);
            config.GetSection(PsychBootstrap.Section).Get<string[]>()!.ShouldContain("attacker-sub");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Without_json_files_there_are_no_bootstrap_leads()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Psychology:BootstrapLeads:0"] = "attacker-sub" }).Build();
        ReviewedConfiguration.GetArray(config, PsychBootstrap.Section).ShouldBeEmpty();
    }

    private static readonly DateOnly Q1 = new(2027, 1, 1);
    private static readonly Guid Enterprise = Guid.NewGuid();

    private static IEnumerable<StatRow> Clients(int count, DateOnly day, string format = "online", string visit = "primary", string category = "employee") =>
        Enumerable.Range(0, count).Select(_ => new StatRow(Enterprise, Guid.NewGuid(), day, visit, format, category, "stress", Guid.NewGuid()));

    /// <summary>Приховування агрегатів Psychology — платформний алгоритм із тими самими параметрами, що й у <see cref="StatsService"/>.</summary>
    private static SmallCellSuppression<StatRow> Suppression(string period, DateOnly start) => new(period, start, 5, r => r.ClientId, r => r.HeldOn);

    [Fact]
    public void A_single_hidden_cell_hides_the_next_smallest_one_too()
    {
        var rows = Clients(8, Q1.AddDays(3), "online").Concat(Clients(6, Q1.AddDays(4), "in_person")).Concat(Clients(2, Q1.AddDays(5), "phone")).ToList();
        var cells = Suppression("month", Q1).Cells(rows, r => r.Format);

        cells["phone"].Suppressed.ShouldBeTrue();
        // Інакше phone = 16 − 8 − 6: додатково ховається найменша з видимих.
        cells["in_person"].Suppressed.ShouldBeTrue();
        cells["online"].Value.ShouldBe(8);
    }

    [Fact]
    public void Two_hidden_cells_need_no_extra_suppression()
    {
        var rows = Clients(8, Q1.AddDays(3), "online").Concat(Clients(2, Q1.AddDays(4), "in_person")).Concat(Clients(1, Q1.AddDays(5), "phone")).ToList();
        var cells = Suppression("month", Q1).Cells(rows, r => r.Format);
        cells["online"].Value.ShouldBe(8);
        cells["in_person"].Suppressed.ShouldBeTrue();
        cells["phone"].Suppressed.ShouldBeTrue();
    }

    [Fact]
    public void A_quarter_is_hidden_when_a_small_month_is_quarter_minus_visible_months()
    {
        // Січень 6, лютий 2 (прихований), березень 6: квартал − січень − березень = лютий.
        var rows = Clients(6, Q1.AddDays(2)).Concat(Clients(2, Q1.AddMonths(1).AddDays(2))).Concat(Clients(6, Q1.AddMonths(2).AddDays(2))).ToList();
        var check = Suppression("quarter", Q1);
        check.Hidden(rows).ShouldBeTrue();

        // Усі місяці видимі (або порожні) — квартал видимий.
        var safe = Clients(6, Q1.AddDays(2)).Concat(Clients(7, Q1.AddMonths(2).AddDays(2))).ToList();
        check.Hidden(safe).ShouldBeFalse();
    }

    [Fact]
    public void A_year_is_hidden_when_a_small_quarter_is_year_minus_visible_quarters()
    {
        var year = new DateOnly(2027, 1, 1);
        // Q1: два місяці по 2 клієнти (квартал 4 < 5, прихований); Q2–Q4 видимі.
        var rows = Clients(2, year.AddDays(1)).Concat(Clients(2, year.AddMonths(1).AddDays(1)))
            .Concat(Clients(6, year.AddMonths(3).AddDays(1))).Concat(Clients(6, year.AddMonths(6).AddDays(1))).Concat(Clients(6, year.AddMonths(9).AddDays(1)))
            .ToList();
        Suppression("year", year).Hidden(rows).ShouldBeTrue();
    }

    [Fact]
    public void Hidden_months_that_together_reach_the_threshold_do_not_hide_the_quarter_when_they_cannot_be_isolated()
    {
        // Лютий 3 і березень 3 приховані, січень 6: квартал − січень = лютий+березень (6 клієнтів ≥ 5) — розкриття малої групи немає.
        var rows = Clients(6, Q1.AddDays(2)).Concat(Clients(3, Q1.AddMonths(1).AddDays(2))).Concat(Clients(3, Q1.AddMonths(2).AddDays(2))).ToList();
        Suppression("quarter", Q1).Hidden(rows).ShouldBeFalse();
    }

    [Fact]
    public void Periods_are_aligned_calendar_periods_whatever_from_is_passed()
    {
        SmallCellSuppression.Period("quarter", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 4, 1), new DateOnly(2027, 7, 1)));
        SmallCellSuppression.Period("month", new DateOnly(2027, 5, 17)).ShouldBe((new DateOnly(2027, 5, 1), new DateOnly(2027, 6, 1)));
    }
}
