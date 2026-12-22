using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// HR-ризики кабінету (БВ-7): числа зі знімків і відсутностей, малі групи, області й дозволи джерел, відсутні дані, тогл, жодних імен. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class ManagerRisksTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/manager/risks";
    private const string MonthsKey = "manager-cabinet.risk.understaffed-months";
    private string? _months;
    private static DateOnly Day(int offset) => CabinetExtensions.Today().AddDays(offset);

    public async ValueTask InitializeAsync()
    {
        // Історії в тестовій БД немає: «постійно» — це один місяць.
        _months = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{MonthsKey}'");
        await Set(MonthsKey, "1");
    }

    public async ValueTask DisposeAsync() => await Set(MonthsKey, _months ?? "3");

    private Task Set(string key, string value) =>
        fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");

    private async Task Snapshot()
    {
        for (var i = 0; i < 120; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot(CancellationToken.None) >= 0) return;
            await Task.Delay(500);
        }
        throw new TimeoutException("Замок побудови знімків не звільнився");
    }

    private sealed class Scn : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Root { get; init; }
        public required Department Big { get; init; }
        public required Department Small { get; init; }
        public required Department Foreign { get; init; }
        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    /// <summary>«Великий»: 10 працівників із 20 ставок, троє звільнені вчора, 6 із залишком 40 днів, 5 із трьома лікарняними. «Малий»: 3 працівники з тим самим.</summary>
    private async Task<Scn> Build(bool absences = true)
    {
        var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Ризик");
        var big = await org.Dept("Великий Ризик", root);
        var small = await org.Dept("Малий Ризик", root);
        var foreign = await org.Dept("Чужий Ризик");
        var position = await org.Position("Оператор Ризик");
        var unit = await org.Unit(big, position, 20m);
        for (var i = 0; i < 10; i++)
        {
            var e = await org.Employ(await org.Person($"Прихованенко{i}", "Тест"), unit, Day(-800));
            await org.Balance(e, i < 6 ? 40m : 5m, Day(-1));
            if (i < 5) for (var n = 0; n < 3; n++) await org.Absence(e, AbsenceKinds.SickLeave, Day(-200 + n * 40), Day(-196 + n * 40));
        }
        for (var i = 0; i < 3; i++) await org.Employ(await org.Person($"Вибулий{i}", "Тест"), unit, Day(-800), Day(-1));
        var smallUnit = await org.Unit(small, position, 3m);
        for (var i = 0; i < 3; i++)
        {
            var e = await org.Employ(await org.Person($"Малюченко{i}", "Тест"), smallUnit, Day(-800));
            await org.Balance(e, 40m, Day(-1));
            for (var n = 0; n < 3; n++) await org.Absence(e, AbsenceKinds.SickLeave, Day(-200 + n * 40), Day(-196 + n * 40));
        }
        await org.Unit(foreign, position, 5m);
        await org.ImportRun("structure", 2);
        if (absences) await org.ImportRun("absences", 1);
        await Snapshot();
        return new Scn { Org = org, Root = root, Big = big, Small = small, Foreign = foreign };
    }

    private static JsonNode Row(JsonNode r, Department d) => r["departments"]!.AsArray().Single(x => x!["departmentId"]!.GetValue<Guid>() == d.Id)!;
    private static JsonNode Risk(JsonNode row, string kind) => row["risks"]!.AsArray().Single(x => x!["kind"]!.GetValue<string>() == kind)!;
    private static JsonNode Signal(JsonNode risk, string code) => risk["signals"]!.AsArray().Single(x => x!["code"]!.GetValue<string>() == code)!;
    private static string State(JsonNode n) => n["state"]!.GetValue<string>();
    private static List<string> Notes(JsonNode r) => r["notes"]!.AsArray().Select(x => x!["code"]!.GetValue<string>()).ToList();

    [Fact]
    public async Task Risks_show_numbers_for_a_big_department_and_hide_a_small_one_without_naming_anyone()
    {
        await using var s = await Build();
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id));

        var raw = await (await manager.Get(Api)).Content.ReadAsStringAsync();
        var r = JsonNode.Parse(raw)!;

        var big = Row(r, s.Big);
        State(Risk(big, "turnover")).ShouldBe("fired");
        Signal(Risk(big, "turnover"), "turnover_recent")["count"]!.GetValue<decimal>().ShouldBe(3m);
        State(Risk(big, "understaffing")).ShouldBe("fired");
        State(Risk(big, "burnout")).ShouldBe("fired");
        var balance = Signal(Risk(big, "burnout"), "vacation_balance");
        balance["count"]!.GetValue<decimal>().ShouldBe(6m);
        balance["of"]!.GetValue<decimal>().ShouldBe(10m);
        Signal(Risk(big, "burnout"), "sick_leaves")["value"]!.GetValue<decimal>().ShouldBe(50m);
        Signal(Risk(big, "burnout"), "vacancy_level")["value"]!.GetValue<decimal>().ShouldBe(50m);
        State(Signal(Risk(big, "burnout"), "overtime")).ShouldBe("no_data");

        var small = Row(r, s.Small);
        State(Risk(small, "turnover")).ShouldBe("hidden");
        State(Risk(small, "burnout")).ShouldBe("hidden");
        Signal(Risk(small, "burnout"), "sick_leaves")["count"].ShouldBeNull();
        Signal(Risk(small, "burnout"), "vacation_balance")["value"].ShouldBeNull();

        Notes(r).ShouldContain("overtime_missing");
        r["departments"]!.AsArray().Any(x => x!["departmentId"]!.GetValue<Guid>() == s.Foreign.Id).ShouldBeFalse();
        raw.ShouldNotContain("Прихованенко");
        raw.ShouldNotContain("Малюченко");
        (await manager.Get($"{Api}?departmentId={s.Foreign.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Without_absence_import_burnout_has_no_data_instead_of_no_risk()
    {
        await using var s = await Build(absences: false);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id));
        var r = await manager.GetJson(Api);
        Notes(r).ShouldContain("absences_missing");
        State(Risk(Row(r, s.Big), "burnout")).ShouldBe("no_data");
    }

    [Fact]
    public async Task Cabinet_right_alone_does_not_open_absences_metrics_or_vacancies()
    {
        await using var s = await Build();
        var role = await fx.CreateRole("manager.cabinet.read");
        var r = await fx.ClientFor(await fx.UserWithRole(role, ScopeKind.Subtree, s.Root.Id)).GetJson(Api);
        Notes(r).ShouldContain("metrics_unavailable");
        Notes(r).ShouldContain("absences_unavailable");
        var big = Row(r, s.Big);
        big["openVacancies"].ShouldBeNull();
        State(Risk(big, "turnover")).ShouldBe("no_data");
        State(Signal(Risk(big, "burnout"), "sick_leaves")).ShouldBe("no_data");
    }

    [Fact]
    public async Task Toggle_off_and_missing_permission_close_the_page()
    {
        await using var s = await Build();
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id));
        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'manager-cabinet.risks'");
        try { (await manager.Get(Api)).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'manager-cabinet.risks'"); }
        (await fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null)).Get(Api)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}
