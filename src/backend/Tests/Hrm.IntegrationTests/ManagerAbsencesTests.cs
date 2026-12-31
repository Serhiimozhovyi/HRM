using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>Годинник тесту: фіксований момент (для меж доби за Києвом).</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>
/// Кабінет керівника, зріз 2: «Стан працівників», календар відсутностей із конфліктами графіка, «Найближчі строки», позначка «відсутній до»
/// в «Команді». Області, дозвіл manager.absence.read, access_log, порожній стан, давність за наборами, межі доби за Києвом. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class ManagerAbsencesTests(HrmFixture fx)
{
    private const string Api = "/api/v1/manager";

    private static DateOnly Today => CabinetExtensions.Today();
    private static DateOnly Day(int offset) => Today.AddDays(offset);
    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    /// <summary>Кластер (корінь) → «Центр» (5 агрономів) і «Схід» (3 водії); окремо чужий підрозділ.</summary>
    private sealed class Scn : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Root { get; init; }
        public required Department Center { get; init; }
        public required Department East { get; init; }
        public required Department Foreign { get; init; }
        public required List<Employment> Agronomists { get; init; }
        public required List<Employment> Drivers { get; init; }
        public required Employment Outsider { get; init; }
        public required Position AgroPosition { get; init; }

        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private async Task<Scn> Build(bool importRuns = true)
    {
        var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Абсент");
        var center = await org.Dept("Центр Абсент", root);
        var east = await org.Dept("Схід Абсент", root);
        var foreign = await org.Dept("Чужий Абсент");
        var agro = await org.Position("Агроном Абсент");
        var driver = await org.Position("Водій Абсент");
        var centerUnit = await org.Unit(center, agro, 5m, 31000m);
        var eastUnit = await org.Unit(east, driver, 3m, 22000m);
        var foreignUnit = await org.Unit(foreign, agro, 1m);
        var agronomists = new List<Employment>();
        for (var i = 1; i <= 5; i++)
            agronomists.Add(await org.Employ(await org.Person($"Агрономенко{i}", "Тест", $"agro{i}@example.test", $"30000000{i:D2}"), centerUnit, Day(-1000), null, 1m, 777.77m));
        var drivers = new List<Employment>();
        for (var i = 1; i <= 3; i++)
            drivers.Add(await org.Employ(await org.Person($"Водійко{i}", "Тест"), eastUnit, Day(-900)));
        var outsider = await org.Employ(await org.Person("Чужий", "Працівник"), foreignUnit, Day(-500));
        if (importRuns)
        {
            await org.ImportRun("structure", 100);
            await org.ImportRun("absences", 1);
        }
        return new Scn { Org = org, Root = root, Center = center, East = east, Foreign = foreign, Agronomists = agronomists, Drivers = drivers, Outsider = outsider, AgroPosition = agro };
    }

    private async Task<ApiClient> Manager(Scn s) => fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id));

    private static ApiClient ClientOn(WebApplicationFactory<Program> factory, TestUser user)
    {
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Sub", user.Subject);
        http.DefaultRequestHeaders.Add("X-Test-Name", user.Name);
        http.DefaultRequestHeaders.Add("X-Test-Email", user.Email);
        return new ApiClient(http);
    }

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    private async Task<int> AccessRows(string where = "") =>
        await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'ManagerAbsences' {where}");

    // ---- Картка працівника ----

    [Fact]
    public async Task Person_card_shows_work_and_absences_in_scope_and_logs_every_view()
    {
        await using var s = await Build();
        var person = s.Agronomists[0];
        await s.Org.Absence(person, AbsenceKinds.AnnualLeave, Day(-5), Day(2));
        await s.Org.Absence(person, AbsenceKinds.SickLeave, Day(-400), Day(-390));   // давніше за період картки
        await s.Org.Absence(s.Agronomists[1], AbsenceKinds.SickLeave, Day(-1), Day(1));
        await s.Org.Balance(person, 12m, Day(-1));
        var manager = await Manager(s);

        var card = await manager.GetJson($"{Api}/team/{person.PersonId}");

        card["fullName"]!.GetValue<string>().ShouldBe("Агрономенко1 Тест");
        card["departmentPath"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe([s.Root.Name, s.Center.Name]);
        card["placements"]!.AsArray().Count.ShouldBe(1);
        card["absence"]!["kind"]!.GetValue<string>().ShouldBe(AbsenceKinds.AnnualLeave);
        var interval = card["absences"]!["intervals"]!.AsArray().Single()!;
        interval["kind"]!.GetValue<string>().ShouldBe(AbsenceKinds.AnnualLeave);
        interval["end"]!.GetValue<string>().ShouldBe(Iso(Day(2)));
        card["absences"]!["annualDaysLeft"]!.GetValue<decimal>().ShouldBe(12m);
        card.ToJsonString().ShouldNotContain("777");                    // ні окладу, ні контактів
        card.ToJsonString().ShouldNotContain("agro1@example.test");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_type = 'ManagerPerson' and entity_id = '{person.PersonId}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Person_card_of_foreign_or_unknown_person_is_404_and_absences_need_their_own_permission()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.SickLeave, Day(-1), Day(1));
        var manager = await Manager(s);
        foreach (var id in new[] { s.Outsider.PersonId, Guid.NewGuid() })
            (await manager.Get($"{Api}/team/{id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.access_log where entity_type = 'ManagerPerson' and entity_id = '{s.Outsider.PersonId}'")).ShouldBe(0);

        var teamOnly = fx.ClientFor(await fx.CreateUser(await fx.CreateRole("manager.cabinet.read", "manager.team.read"), ScopeKind.Subtree, s.Root.Id));
        var card = await teamOnly.GetJson($"{Api}/team/{s.Agronomists[0].PersonId}");
        card["absences"].ShouldBeNull();
        card["absence"].ShouldBeNull();
        var cabinetOnly = fx.ClientFor(await fx.CreateUser(await fx.CreateRole("manager.cabinet.read"), ScopeKind.Subtree, s.Root.Id));
        (await cabinetOnly.Get($"{Api}/team/{s.Agronomists[0].PersonId}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // ---- «Стан працівників» ----

    [Fact]
    public async Task Presence_counts_only_confirmed_absences_by_priority_and_end_dates_are_inclusive()
    {
        await using var s = await Build();
        var a = s.Agronomists;
        await s.Org.Absence(a[0], AbsenceKinds.AnnualLeave, Day(-5), Day(0));                  // закінчується сьогодні — відсутній
        await s.Org.Absence(a[1], AbsenceKinds.SickLeave, Day(-3), Day(2));                    // лікарняний
        await s.Org.Absence(a[1], AbsenceKinds.AnnualLeave, Day(-3), Day(2));                  // той самий період: пріоритет у лікарняного
        await s.Org.Absence(a[2], AbsenceKinds.AnnualLeave, Day(1), Day(3));                   // починається завтра — ні
        await s.Org.Absence(a[3], AbsenceKinds.AnnualLeave, Day(-7), Day(-1));                 // закінчилась учора — ні
        await s.Org.Absence(a[4], AbsenceKinds.AnnualLeave, Day(-2), Day(2), planned: true);   // лише графік — ні
        await s.Org.Absence(s.Drivers[0], AbsenceKinds.MaternityLeave, Day(-100), Day(200));
        await s.Org.Absence(s.Drivers[1], AbsenceKinds.UnpaidLeave, Day(0), Day(0));
        await s.Org.Absence(s.Drivers[2], AbsenceKinds.Other, Day(-1), Day(4));
        await s.Org.Absence(s.Outsider, AbsenceKinds.SickLeave, Day(-1), Day(4));              // чужий підрозділ
        var manager = await Manager(s);

        var presence = (await manager.GetJson($"{Api}/summary"))["presence"]!;

        presence["headcount"]!.GetValue<int>().ShouldBe(8);
        presence["absent"]!.GetValue<int>().ShouldBe(5);
        presence["working"]!.GetValue<int>().ShouldBe(3);
        var kinds = presence["byKind"]!;
        kinds["annual"]!.GetValue<int>().ShouldBe(1);
        kinds["sick"]!.GetValue<int>().ShouldBe(1);
        kinds["maternity"]!.GetValue<int>().ShouldBe(1);
        kinds["unpaid"]!.GetValue<int>().ShouldBe(1);
        kinds["other"]!.GetValue<int>().ShouldBe(1);
        presence["freshness"]!["hasAnyImport"]!.GetValue<bool>().ShouldBeTrue();
        presence["freshness"]!["stale"]!.GetValue<bool>().ShouldBeFalse();

        // Область підрозділу «Схід»: лише його водії.
        var east = (await manager.GetJson($"{Api}/summary?departmentId={s.East.Id}"))["presence"]!;
        east["headcount"]!.GetValue<int>().ShouldBe(3);
        east["absent"]!.GetValue<int>().ShouldBe(3);
        east["working"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Without_any_absence_import_presence_and_calendar_are_empty_states_not_zeros()
    {
        await using var s = await Build(importRuns: false);
        await s.Org.ImportRun("structure", 5);
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.SickLeave, Day(-1), Day(1));   // записи без імпорту (напр. ручна вставка) не показуємо
        var manager = await Manager(s);

        var summary = await manager.GetJson($"{Api}/summary");
        summary["presence"].ShouldBeNull();
        summary["staffing"].ShouldNotBeNull();
        (await manager.GetJson($"{Api}/scope"))["sections"]!["absences"]!.GetValue<bool>().ShouldBeTrue();

        var before = await AccessRows();
        var calendar = await manager.GetJson($"{Api}/absences");
        calendar["hasData"]!.GetValue<bool>().ShouldBeFalse();
        calendar["emptyStateMessage"]!.GetValue<string>().ShouldBe("Відсутності ще не завантажено. Їх завантажує кадровик в «Оргструктура → Імпорт»");
        calendar["rows"]!.AsArray().ShouldBeEmpty();
        calendar["conflicts"]!.AsArray().ShouldBeEmpty();
        calendar["freshness"]!["hasAnyImport"]!.GetValue<bool>().ShouldBeFalse();
        calendar["freshness"]!["stale"]!.GetValue<bool>().ShouldBeFalse();
        (await AccessRows()).ShouldBe(before + 1);   // перегляд порожнього календаря теж лишає слід

        // Після імпорту (навіть порожнього) блок з'являється з нулями відсутніх: імпорт був.
        await s.Org.ImportRun("absences", 2);
        var after = (await manager.GetJson($"{Api}/summary"))["presence"]!;
        after["absent"]!.GetValue<int>().ShouldBe(1);
        after["headcount"]!.GetValue<int>().ShouldBe(8);
    }

    // ---- Календар ----

    [Fact]
    public async Task Calendar_returns_intervals_with_planned_flags_conflicts_balances_and_the_import_age()
    {
        await using var s = await Build();
        var a = s.Agronomists;
        // Двоє з п'яти плануть відпустку в одні дні (поріг групи з п'яти — max(2, ⌈1,5⌉) = 2).
        await s.Org.Absence(a[0], AbsenceKinds.AnnualLeave, Day(10), Day(16), planned: true);
        await s.Org.Absence(a[1], AbsenceKinds.AnnualLeave, Day(13), Day(20), planned: true);
        await s.Org.Absence(a[0], AbsenceKinds.SickLeave, Day(-2), Day(1));
        await s.Org.Absence(s.Drivers[0], AbsenceKinds.AnnualLeave, Day(5), Day(6), planned: true);   // група з трьох: один відсутній — не конфлікт
        await s.Org.Absence(a[2], AbsenceKinds.AnnualLeave, Day(60), Day(70), planned: true);          // поза діапазоном
        await s.Org.Balance(a[0], 30m, Day(-1));
        await s.Org.Balance(a[1], 10.5m, Day(-1));
        var manager = await Manager(s);

        var json = await manager.GetJson($"{Api}/absences?from={Iso(Day(-3))}&to={Iso(Day(40))}");

        json["hasData"]!.GetValue<bool>().ShouldBeTrue();
        json["from"]!.GetValue<string>().ShouldBe(Iso(Day(-3)));
        var rows = json["rows"]!.AsArray();
        // Рядки впорядковано за шляхом підрозділу (із UUIDv7, створені в одну мілісекунду можуть іти в будь-якому порядку), потім за ПІБ.
        var centerFirst = string.CompareOrdinal(s.Center.Path, s.East.Path) <= 0;
        string[] agro = ["Агрономенко1 Тест", "Агрономенко2 Тест"];
        rows.Select(r => r!["fullName"]!.GetValue<string>()).ShouldBe(centerFirst ? [.. agro, "Водійко1 Тест"] : ["Водійко1 Тест", .. agro]);
        json["peopleTotal"]!.GetValue<int>().ShouldBe(3);
        json["truncated"]!.GetValue<bool>().ShouldBeFalse();
        var a0 = centerFirst ? 0 : 1;
        var first = rows[a0]!;
        first["departmentName"]!.GetValue<string>().ShouldBe("Центр Абсент");
        first["positionName"]!.GetValue<string>().ShouldBe("Агроном Абсент");
        first["annualDaysLeft"]!.GetValue<decimal>().ShouldBe(30m);
        first["balanceWarn"]!.GetValue<bool>().ShouldBeTrue();
        var intervals = first["intervals"]!.AsArray().Select(i => (i!["kind"]!.GetValue<string>(), i["planned"]!.GetValue<bool>())).ToList();
        intervals.ShouldBe([("sick_leave", false), ("annual_leave", true)]);
        rows[a0 + 1]!["balanceWarn"]!.GetValue<bool>().ShouldBeFalse();
        rows[centerFirst ? 2 : 0]!["annualDaysLeft"].ShouldBeNull();
        json["balanceAsOf"]!.GetValue<string>().ShouldBe(Iso(Day(-1)));
        json["balanceWarnDays"]!.GetValue<int>().ShouldBe(28);

        var conflicts = json["conflicts"]!.AsArray();
        conflicts.Count.ShouldBe(1);
        conflicts[0]!["departmentName"]!.GetValue<string>().ShouldBe("Центр Абсент");
        conflicts[0]!["positionName"]!.GetValue<string>().ShouldBe("Агроном Абсент");
        conflicts[0]!["from"]!.GetValue<string>().ShouldBe(Iso(Day(13)));
        conflicts[0]!["to"]!.GetValue<string>().ShouldBe(Iso(Day(16)));
        conflicts[0]!["peakAbsent"]!.GetValue<int>().ShouldBe(2);
        conflicts[0]!["groupSize"]!.GetValue<int>().ShouldBe(5);
    }

    [Fact]
    public async Task Maternity_leave_removes_the_person_from_the_group_so_a_small_group_has_no_conflict()
    {
        await using var s = await Build();
        // «Схід»: троє водіїв, один у декреті — працівників не в декреті двоє (<3): збіг двох відпусток конфліктом не є.
        await s.Org.Absence(s.Drivers[0], AbsenceKinds.MaternityLeave, Day(-30), Day(300));
        await s.Org.Absence(s.Drivers[1], AbsenceKinds.AnnualLeave, Day(10), Day(14), planned: true);
        await s.Org.Absence(s.Drivers[2], AbsenceKinds.AnnualLeave, Day(10), Day(14), planned: true);
        var manager = await Manager(s);

        var json = await manager.GetJson($"{Api}/absences?from={Iso(Day(0))}&to={Iso(Day(30))}");

        json["rows"]!.AsArray().Count.ShouldBe(3);
        json["conflicts"]!.AsArray().ShouldBeEmpty();
    }

    [Fact]
    public async Task Import_older_than_48_hours_is_marked_stale_and_a_fresh_one_is_not()
    {
        await using var old = await Build(importRuns: false);
        await old.Org.ImportRun("structure", 100);
        await old.Org.ImportRun("absences", 49);
        var client = await Manager(old);
        var json = await client.GetJson($"{Api}/absences");
        json["freshness"]!["stale"]!.GetValue<bool>().ShouldBeTrue();
        json["freshness"]!["hasAnyImport"]!.GetValue<bool>().ShouldBeTrue();
        json["freshness"]!["importedAt"].ShouldNotBeNull();

        await using var fresh = await Build();
        (await (await Manager(fresh)).GetJson($"{Api}/absences"))["freshness"]!["stale"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public async Task Range_rules_default_month_max_93_days_and_bad_ranges_are_400()
    {
        await using var s = await Build();
        var manager = await Manager(s);
        var today = Today;

        var month = await manager.GetJson($"{Api}/absences");
        month["from"]!.GetValue<string>().ShouldBe(Iso(new DateOnly(today.Year, today.Month, 1)));
        month["to"]!.GetValue<string>().ShouldBe(Iso(new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(-1)));

        (await manager.Get($"{Api}/absences?from={Iso(Day(0))}&to={Iso(Day(92))}")).StatusCode.ShouldBe(HttpStatusCode.OK);   // рівно 93 дні
        var tooLong = await manager.Get($"{Api}/absences?from={Iso(Day(0))}&to={Iso(Day(93))}");                               // 94 дні
        tooLong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tooLong.Content.ReadAsStringAsync()).ShouldContain("absence_range_too_long");
        (await manager.Get($"{Api}/absences?from={Iso(Day(5))}&to={Iso(Day(4))}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await manager.Get($"{Api}/absences?from=не-дата")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Одна межа — решта місяця цієї дати.
        var onlyFrom = await manager.GetJson($"{Api}/absences?from=2027-02-10");
        onlyFrom["to"]!.GetValue<string>().ShouldBe("2027-02-28");
        var onlyTo = await manager.GetJson($"{Api}/absences?to=2027-03-15");
        onlyTo["from"]!.GetValue<string>().ShouldBe("2027-03-01");
    }

    // ---- Журнал доступу ----

    [Fact]
    public async Task Each_calendar_view_writes_exactly_one_access_log_row_and_nothing_else_does()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.SickLeave, Day(-1), Day(1));
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id);
        var manager = fx.ClientFor(user);
        var where = $"and user_id = '{user.Id}' and action = 'view'";

        (await AccessRows(where)).ShouldBe(0);
        (await manager.Get($"{Api}/absences?departmentId={s.Center.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccessRows($"{where} and entity_id = '{s.Center.Id}'")).ShouldBe(1);
        (await manager.Get($"{Api}/absences?departmentId={s.Center.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccessRows(where)).ShouldBe(2);
        (await manager.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccessRows($"{where} and entity_id = '{s.Root.Id}'")).ShouldBe(1);   // єдиний корінь області

        // Решта викликів кабінету, відмови й помилки діапазону слідів не лишають.
        var count = await AccessRows(where);
        foreach (var path in new[] { "summary", "team", "deadlines", "scope", "staffing" })
            (await manager.Get($"{Api}/{path}")).StatusCode.ShouldBe(HttpStatusCode.OK, path);
        (await manager.Get($"{Api}/absences?departmentId={s.Foreign.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await manager.Get($"{Api}/absences?from={Iso(Day(0))}&to={Iso(Day(200))}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await AccessRows(where)).ShouldBe(count);

        // У журналі лише підрозділ і дія: жодної особи й жодного виду відсутності.
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where user_id = '{user.Id}' and entity_id = '{s.Agronomists[0].PersonId}'")).ShouldBe(0);

        var noPermissionUser = await fx.CreateUser(await fx.CreateRole("manager.cabinet.read", "manager.team.read"), ScopeKind.Subtree, s.Root.Id);
        var noPermission = fx.ClientFor(noPermissionUser);
        (await noPermission.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await AccessRows($"and user_id = '{noPermissionUser.Id}'")).ShouldBe(0);
    }

    // ---- Права й області ----

    [Fact]
    public async Task Without_the_absence_permission_presence_is_null_the_calendar_is_403_and_team_and_deadlines_show_no_absences()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.AnnualLeave, Day(-30), Day(0));
        await s.Org.Absence(s.Agronomists[1], AbsenceKinds.AnnualLeave, Day(-60), Day(10));
        await s.Org.Deadlines(s.Agronomists[2], null, Day(7));
        var role = await fx.CreateRole("manager.cabinet.read", "manager.team.read");
        var client = fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, s.Root.Id));

        (await client.GetJson($"{Api}/summary"))["presence"].ShouldBeNull();
        (await client.GetJson($"{Api}/scope"))["sections"]!["absences"]!.GetValue<bool>().ShouldBeFalse();
        (await client.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var team = await client.GetJson($"{Api}/team");
        team["people"]!.AsArray().ShouldNotBeEmpty();
        team["people"]!.AsArray().ShouldAllBe(p => p!["absence"] == null);

        var deadlines = await client.GetJson($"{Api}/deadlines");
        deadlines["items"]!.AsArray().Select(i => i!["kind"]!.GetValue<string>()).ShouldBe(["contract_end"]);
    }

    [Fact]
    public async Task Manager_cabinet_alone_without_team_read_gets_403_on_deadlines()
    {
        await using var s = await Build();
        var client = fx.ClientFor(await fx.CreateUser(await fx.CreateRole("manager.cabinet.read", "manager.absence.read"), ScopeKind.Subtree, s.Root.Id));
        (await client.Get($"{Api}/deadlines")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await client.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Foreign_and_unknown_departments_are_404_and_the_absence_scope_intersects_with_the_cabinet_scope()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.SickLeave, Day(-1), Day(40));
        await s.Org.Absence(s.Drivers[0], AbsenceKinds.AnnualLeave, Day(-1), Day(40));
        await s.Org.Absence(s.Outsider, AbsenceKinds.AnnualLeave, Day(-1), Day(40));
        await s.Org.Deadlines(s.Drivers[1], Day(5), null);

        // Кабінет і команда — на весь кластер, а відсутності — лише на «Центр».
        var wide = await fx.CreateRole("manager.cabinet.read", "manager.team.read");
        var narrow = await fx.CreateRole("manager.absence.read");
        var user = await fx.CreateUser(wide, ScopeKind.Subtree, s.Root.Id);
        await fx.Grant(user, narrow, ScopeKind.Subtree, s.Center.Id);
        var client = fx.ClientFor(user);

        foreach (var department in new[] { s.Foreign.Id, Guid.NewGuid() })
        {
            (await client.Get($"{Api}/absences?departmentId={department}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.Get($"{Api}/deadlines?departmentId={department}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await client.Get($"{Api}/team?departmentId={department}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }
        // «Схід» у кабінеті є, а в області відсутностей — ні: порожній перетин для явно запитаного підрозділу — 404.
        (await client.Get($"{Api}/absences?departmentId={s.East.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.Get($"{Api}/absences?departmentId={s.Center.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.Get($"{Api}/team?departmentId={s.East.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var calendar = await client.GetJson($"{Api}/absences");
        calendar["rows"]!.AsArray().Select(r => r!["fullName"]!.GetValue<string>()).ShouldBe(["Агрономенко1 Тест"]);

        // «Стан працівників» рахує лише «Центр»: 5 людей, 1 відсутній.
        var presence = (await client.GetJson($"{Api}/summary"))["presence"]!;
        presence["headcount"]!.GetValue<int>().ShouldBe(5);
        presence["absent"]!.GetValue<int>().ShouldBe(1);
        (await client.GetJson($"{Api}/summary?departmentId={s.East.Id}"))["presence"].ShouldBeNull();

        // Позначки в «Команді»: лише в підрозділах області відсутностей, хоча команду видно на весь кластер.
        var marks = (await client.GetJson($"{Api}/team"))["people"]!.AsArray().ToDictionary(p => p!["fullName"]!.GetValue<string>(), p => p!["absence"]);
        marks["Агрономенко1 Тест"]!["kind"]!.GetValue<string>().ShouldBe("sick_leave");
        marks["Водійко1 Тест"].ShouldBeNull();

        // Строки «Сходу» (контракт/випробувальний) видно за областю команди; відсутностей там немає.
        var deadlines = await client.GetJson($"{Api}/deadlines");
        deadlines["items"]!.AsArray().Select(i => i!["fullName"]!.GetValue<string>()).ShouldBe(["Водійко2 Тест"]);
    }

    [Fact]
    public async Task Team_marks_show_the_current_confirmed_absence_kind_and_last_day()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.AnnualLeave, Day(-3), Day(9));
        await s.Org.Absence(s.Agronomists[1], AbsenceKinds.AnnualLeave, Day(2), Day(9));                 // ще не почалась
        await s.Org.Absence(s.Agronomists[2], AbsenceKinds.AnnualLeave, Day(-3), Day(9), planned: true); // лише графік
        await s.Org.Absence(s.Agronomists[3], AbsenceKinds.UnpaidLeave, Day(-3), Day(3));
        await s.Org.Absence(s.Agronomists[3], AbsenceKinds.SickLeave, Day(-1), Day(5));
        var manager = await Manager(s);

        var people = (await manager.GetJson($"{Api}/team"))["people"]!.AsArray().ToDictionary(p => p!["fullName"]!.GetValue<string>());

        people["Агрономенко1 Тест"]!["absence"]!["kind"]!.GetValue<string>().ShouldBe("annual_leave");
        people["Агрономенко1 Тест"]!["absence"]!["until"]!.GetValue<string>().ShouldBe(Iso(Day(9)));
        people["Агрономенко2 Тест"]!["absence"].ShouldBeNull();
        people["Агрономенко3 Тест"]!["absence"].ShouldBeNull();
        people["Агрономенко4 Тест"]!["absence"]!["kind"]!.GetValue<string>().ShouldBe("sick_leave");
        people["Агрономенко4 Тест"]!["absence"]!["until"]!.GetValue<string>().ShouldBe(Iso(Day(5)));
        people["Агрономенко5 Тест"]!["absence"].ShouldBeNull();
    }

    [Fact]
    public async Task The_absences_toggle_hides_every_section_of_the_slice()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.AnnualLeave, Day(-3), Day(9));
        var manager = await Manager(s);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'manager-cabinet.absences'");
        try
        {
            (await manager.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await manager.Get($"{Api}/deadlines")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
            (await manager.GetJson($"{Api}/summary"))["presence"].ShouldBeNull();
            (await manager.GetJson($"{Api}/scope"))["sections"]!["absences"]!.GetValue<bool>().ShouldBeFalse();
            (await manager.GetJson($"{Api}/team"))["people"]!.AsArray().ShouldAllBe(p => p!["absence"] == null);
            (await manager.Get($"{Api}/staffing")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'manager-cabinet.absences'"); }
        (await manager.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    // ---- Давність за наборами ----

    [Fact]
    public async Task Freshness_is_reported_per_dataset_and_an_absence_import_does_not_refresh_the_structure()
    {
        await using var s = await Build(importRuns: false);
        await s.Org.ImportRun("structure", 100);
        await s.Org.ImportRun("absences", 2);
        var manager = await Manager(s);

        var freshness = (await manager.GetJson($"{Api}/scope"))["dataFreshness"]!;
        var structure = freshness["structure"]!["importedAt"]!.GetValue<DateTimeOffset>();
        var absences = freshness["absences"]!["importedAt"]!.GetValue<DateTimeOffset>();
        (DateTimeOffset.UtcNow - structure).TotalHours.ShouldBeInRange(99, 101);
        (DateTimeOffset.UtcNow - absences).TotalHours.ShouldBeInRange(1, 3);

        // Новіший імпорт відсутностей давність структури не змінює, і навпаки.
        await s.Org.ImportRun("absences", 0.5);
        var again = (await manager.GetJson($"{Api}/scope"))["dataFreshness"]!;
        again["structure"]!["importedAt"]!.GetValue<DateTimeOffset>().ShouldBe(structure);
        (DateTimeOffset.UtcNow - again["absences"]!["importedAt"]!.GetValue<DateTimeOffset>()).TotalHours.ShouldBeLessThan(1);
        // /summary має ту саму форму dataFreshness, що й /scope: { structure, absences }.
        var summaryFreshness = (await manager.GetJson($"{Api}/summary"))["dataFreshness"]!;
        summaryFreshness["structure"]!["importedAt"]!.GetValue<DateTimeOffset>().ShouldBe(structure);
        summaryFreshness["absences"]!["importedAt"]!.GetValue<DateTimeOffset>().ShouldBe(again["absences"]!["importedAt"]!.GetValue<DateTimeOffset>());

        // Лише структура без відсутностей: структура відома, відсутності — порожній стан.
        await using var onlyStructure = await Build(importRuns: false);
        await onlyStructure.Org.ImportRun("structure", 3);
        var scope = await (await Manager(onlyStructure)).GetJson($"{Api}/scope");
        scope["dataFreshness"]!["structure"]!["importedAt"].ShouldNotBeNull();
        scope["dataFreshness"]!["absences"]!["importedAt"].ShouldBeNull();
        scope["dataFreshness"]!["absences"]!["hasAnyImport"]!.GetValue<bool>().ShouldBeFalse();

        // Контракт Org: ті самі джерела, різні набори.
        await using var services = fx.Factory.Services.CreateAsyncScope();
        var org = services.ServiceProvider.GetRequiredService<IOrgOverview>();
        var ids = new[] { s.Center.Id };
        (await org.GetDataFreshness(ids)).ImportedAt!.Value.ShouldBe(structure);
        (await org.GetDataFreshness(ids, OrgDataset.Absences)).ImportedAt!.Value.ShouldBeGreaterThan(absences);
    }

    // ---- Найближчі строки ----

    [Fact]
    public async Task Deadlines_cover_probation_contract_and_long_absence_returns_with_inclusive_window_edges()
    {
        await using var s = await Build();
        var a = s.Agronomists;
        await s.Org.Deadlines(a[0], Day(0), null);        // сьогодні — у вікні
        await s.Org.Deadlines(a[1], Day(30), Day(30));    // останній день вікна: обидва строки
        await s.Org.Deadlines(a[2], Day(31), Day(-1));    // поза вікном
        await s.Org.Deadlines(a[3], null, Day(12));
        // Виходи: [-35; +5] → вихід +6; рівно 30 днів [-24; +5]; 29 днів; вихід сьогодні; вихід +31 поза вікном; планова; ланцюжок.
        var d = s.Drivers;
        await s.Org.Absence(d[0], AbsenceKinds.SickLeave, Day(-35), Day(5));
        await s.Org.Absence(d[1], AbsenceKinds.AnnualLeave, Day(-24), Day(5));
        await s.Org.Absence(d[2], AbsenceKinds.AnnualLeave, Day(-23), Day(5));
        await s.Org.Absence(a[4], AbsenceKinds.MaternityLeave, Day(-300), Day(-1));
        await s.Org.Absence(s.Outsider, AbsenceKinds.AnnualLeave, Day(-300), Day(5));
        await s.Org.Absence(d[0], AbsenceKinds.AnnualLeave, Day(6), Day(8));    // ланцюжок: d[0] 6-го ще відсутній
        var manager = await Manager(s);

        var json = await manager.GetJson($"{Api}/deadlines");
        var items = json["items"]!.AsArray().Select(i => (Kind: i!["kind"]!.GetValue<string>(), Name: i["fullName"]!.GetValue<string>(), Date: i["date"]!.GetValue<string>())).ToList();

        json["days"]!.GetValue<int>().ShouldBe(30);
        json["from"]!.GetValue<string>().ShouldBe(Iso(Today));
        json["to"]!.GetValue<string>().ShouldBe(Iso(Day(30)));
        var expected = new List<(string, string, string)>
        {
            ("absence_return", "Агрономенко5 Тест", Iso(Day(0))),
            ("probation_end", "Агрономенко1 Тест", Iso(Day(0))),
            ("absence_return", "Водійко2 Тест", Iso(Day(6))),
            ("contract_end", "Агрономенко4 Тест", Iso(Day(12))),
            ("contract_end", "Агрономенко2 Тест", Iso(Day(30))),
            ("probation_end", "Агрономенко2 Тест", Iso(Day(30)))
        };
        items.ShouldBe(expected.OrderBy(x => x.Item3).ThenBy(x => x.Item1, StringComparer.Ordinal).ThenBy(x => x.Item2, StringComparer.Ordinal).ToList());
        // Лікарняний 35 днів із ланцюжком (інша відсутність 6-го) не дає виходу; чужий підрозділ не показується.
        items.Select(i => i.Name).ShouldNotContain("Водійко1 Тест");
        items.Select(i => i.Name).ShouldNotContain("Чужий Працівник");
        // Вид відсутності у відповіді про строки не віддається.
        (await (await manager.Get($"{Api}/deadlines")).Content.ReadAsStringAsync()).ShouldNotContain("sick_leave");

        // Горизонт: days=10 відсікає +12 і +30.
        var ten = (await manager.GetJson($"{Api}/deadlines?days=10"))["items"]!.AsArray();
        ten.Select(i => i!["date"]!.GetValue<string>()).ShouldBe([Iso(Day(0)), Iso(Day(0)), Iso(Day(6))]);
        (await manager.Get($"{Api}/deadlines?days=0")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await manager.Get($"{Api}/deadlines?days=400")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await manager.Get($"{Api}/deadlines?days=366")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Return_on_the_last_day_of_the_window_is_in_and_one_day_later_is_out()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Drivers[0], AbsenceKinds.AnnualLeave, Day(-40), Day(29));   // вихід +30 — у вікні
        await s.Org.Absence(s.Drivers[1], AbsenceKinds.AnnualLeave, Day(-40), Day(30));   // вихід +31 — поза вікном
        var manager = await Manager(s);

        var names = (await manager.GetJson($"{Api}/deadlines"))["items"]!.AsArray().Select(i => i!["fullName"]!.GetValue<string>()).ToList();

        names.ShouldBe(["Водійко1 Тест"]);
    }

    [Fact]
    public async Task Onboarding_probation_end_overrides_the_org_field_for_the_same_person_and_is_scoped_by_the_case_permission()
    {
        await using var s = await Build();
        var a = s.Agronomists;
        await s.Org.Deadlines(a[0], Day(10), null);   // Org: +10, справа: +20 → показуємо +20
        await s.Org.Deadlines(a[1], Day(10), null);   // Org: +10, справа: +50 (поза вікном) → випробувального немає взагалі
        await s.Org.Deadlines(a[2], Day(11), null);   // без справи: лишається Org
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OnboardingDbContext>();
            var template = new ChecklistTemplate($"Шаблон абсент {Guid.NewGuid():N}"[..30], null, null, s.Center.Id, false);
            db.Templates.Add(template);
            await db.SaveChangesAsync();
            OnboardingCase Case(string name, Guid? person, int probationEnd)
            {
                var c = OnboardingCase.Create(CaseSources.Manual, null, null, person, name, null, s.Center.Id, s.Center.Name, null, null, "Агроном Абсент",
                    null, template.Id, false);
                c.SetProbationEnd(Day(probationEnd));
                return c;
            }
            db.Cases.Add(Case("Агрономенко1 Тест", a[0].PersonId, 20));
            db.Cases.Add(Case("Агрономенко2 Тест", a[1].PersonId, 50));
            db.Cases.Add(Case("Новачок Без Особи", null, 15));
            await db.SaveChangesAsync();
        }
        var manager = await Manager(s);

        var items = (await manager.GetJson($"{Api}/deadlines"))["items"]!.AsArray()
            .Select(i => (Kind: i!["kind"]!.GetValue<string>(), Name: i["fullName"]!.GetValue<string>(), Date: i["date"]!.GetValue<string>(), Person: i["personId"])).ToList();

        items.Select(i => (i.Kind, i.Name, i.Date)).ShouldBe(
        [
            ("probation_end", "Агрономенко3 Тест", Iso(Day(11))),
            ("probation_end", "Новачок Без Особи", Iso(Day(15))),
            ("probation_end", "Агрономенко1 Тест", Iso(Day(20)))
        ]);
        items.Single(i => i.Name == "Новачок Без Особи").Person.ShouldBeNull();

        // Без права onboarding.case.read справ не видно: лишається поле Org.
        var role = await fx.CreateRole("manager.cabinet.read", "manager.team.read");
        var plain = fx.ClientFor(await fx.CreateUser(role, ScopeKind.Subtree, s.Root.Id));
        (await plain.GetJson($"{Api}/deadlines"))["items"]!.AsArray()
            .Select(i => (i!["fullName"]!.GetValue<string>(), i["date"]!.GetValue<string>())).ToList()
            .ShouldBe([("Агрономенко1 Тест", Iso(Day(10))), ("Агрономенко2 Тест", Iso(Day(10))), ("Агрономенко3 Тест", Iso(Day(11)))]);
    }

    // ---- Межі доби за Києвом ----

    [Fact]
    public async Task Kyiv_day_boundary_decides_who_is_absent_today_and_the_default_month()
    {
        await using var s = await Build();
        // 2026-12-09 21:59:59 UTC — ще 9 грудня (UTC+2); 22:00:00 UTC — уже 10 грудня за Києвом.
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.AnnualLeave, new DateOnly(2026, 12, 9), new DateOnly(2026, 12, 9));
        await s.Org.Absence(s.Agronomists[1], AbsenceKinds.AnnualLeave, new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 10));
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id);

        await using (var before = At(new DateTimeOffset(2026, 12, 9, 21, 59, 59, TimeSpan.Zero)))
        {
            var presence = (await ClientOn(before, user).GetJson($"{Api}/summary"))["presence"]!;
            presence["asOf"]!.GetValue<string>().ShouldBe("2026-12-09");
            presence["absent"]!.GetValue<int>().ShouldBe(1);
            presence["byKind"]!["annual"]!.GetValue<int>().ShouldBe(1);
        }
        await using (var after = At(new DateTimeOffset(2026, 12, 9, 22, 0, 0, TimeSpan.Zero)))
        {
            var client = ClientOn(after, user);
            var presence = (await client.GetJson($"{Api}/summary"))["presence"]!;
            presence["asOf"]!.GetValue<string>().ShouldBe("2026-12-10");
            presence["absent"]!.GetValue<int>().ShouldBe(1);
            var team = (await client.GetJson($"{Api}/team"))["people"]!.AsArray().ToDictionary(p => p!["fullName"]!.GetValue<string>());
            team["Агрономенко1 Тест"]!["absence"].ShouldBeNull();
            team["Агрономенко2 Тест"]!["absence"]!["until"]!.GetValue<string>().ShouldBe("2026-12-10");
        }

        // Літній час (UTC+3): 30 червня 21:30 UTC — уже 1 липня за Києвом; рік і місяць календаря за замовчуванням — за Києвом, а не UTC.
        await using (var summer = At(new DateTimeOffset(2027, 6, 30, 21, 30, 0, TimeSpan.Zero)))
        {
            var calendar = await ClientOn(summer, user).GetJson($"{Api}/absences");
            calendar["from"]!.GetValue<string>().ShouldBe("2027-07-01");
            calendar["to"]!.GetValue<string>().ShouldBe("2027-07-31");
        }
        await using (var newYear = At(new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero)))
        {
            var calendar = await ClientOn(newYear, user).GetJson($"{Api}/absences");
            calendar["from"]!.GetValue<string>().ShouldBe("2027-01-01");
            var deadlines = await ClientOn(newYear, user).GetJson($"{Api}/deadlines");
            deadlines["from"]!.GetValue<string>().ShouldBe("2027-01-01");
        }
    }

    // ---- Після рев'ю: кілька джерел, сумісництво, діапазон, журнал доступу ----

    [Fact]
    public async Task Presence_over_several_sources_counts_only_departments_with_an_absence_import_and_is_partial()
    {
        await using var s = await Build();
        // Другий підрозділ області — з іншого джерела (інша база 1С) і без імпорту відсутностей.
        await using var second = await OrgData.Create(fx);
        var dept = await second.Dept("Інша база Абсент", s.Root);
        var unit = await second.Unit(dept, await second.Position("Бухгалтер Абсент"), 2m);
        var accountants = new List<Employment>();
        for (var i = 1; i <= 2; i++) accountants.Add(await second.Employ(await second.Person($"Бухгалтеренко{i}", "Тест"), unit, Day(-400)));
        await second.ImportRun("structure", 10);
        await second.Absence(accountants[0], AbsenceKinds.SickLeave, Day(-1), Day(3));
        var manager = await Manager(s);

        var summary = await manager.GetJson($"{Api}/summary");
        var presence = summary["presence"]!;
        presence["partial"]!.GetValue<bool>().ShouldBeTrue();
        presence["coveredDepartments"]!.GetValue<int>().ShouldBe(3);   // Кластер, Центр, Схід
        presence["totalDepartments"]!.GetValue<int>().ShouldBe(4);
        presence["headcount"]!.GetValue<int>().ShouldBe(8);            // без працівників другої бази
        presence["absent"]!.GetValue<int>().ShouldBe(0);               // її лікарняний без імпорту не рахується
        summary["dataFreshness"]!["absences"]!["partial"]!.GetValue<bool>().ShouldBeTrue();
        var calendar = await manager.GetJson($"{Api}/absences");
        calendar["freshness"]!["partial"]!.GetValue<bool>().ShouldBeTrue();
        calendar["rows"]!.AsArray().ShouldBeEmpty();

        // Після імпорту відсутностей другої бази цифри повні.
        await second.ImportRun("absences", 1, processed: 1);
        var full = (await manager.GetJson($"{Api}/summary"))["presence"]!;
        full["partial"]!.GetValue<bool>().ShouldBeFalse();
        full["headcount"]!.GetValue<int>().ShouldBe(10);
        full["absent"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task An_import_where_nothing_was_processed_and_everything_failed_does_not_count_as_an_import()
    {
        await using var s = await Build(importRuns: false);
        await s.Org.ImportRun("structure", 5);
        await s.Org.ImportRun("absences", 1, processed: 0, failed: 4);
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.SickLeave, Day(-1), Day(1));
        var manager = await Manager(s);

        (await manager.GetJson($"{Api}/summary"))["presence"].ShouldBeNull();
        var calendar = await manager.GetJson($"{Api}/absences");
        calendar["hasData"]!.GetValue<bool>().ShouldBeFalse();
        calendar["freshness"]!["hasAnyImport"]!.GetValue<bool>().ShouldBeFalse();

        // Попередній успішний імпорт лишається чинним, а невдалий пізніший давність не псує.
        await s.Org.ImportRun("absences", 30, processed: 5);
        var summary = await manager.GetJson($"{Api}/summary");
        summary["presence"].ShouldNotBeNull();
        (DateTimeOffset.UtcNow - summary["dataFreshness"]!["absences"]!["importedAt"]!.GetValue<DateTimeOffset>()).TotalHours.ShouldBeInRange(29, 31);
    }

    [Fact]
    public async Task With_two_jobs_an_absence_in_one_does_not_mark_the_person_in_the_other_and_does_not_create_a_conflict_there()
    {
        await using var s = await Build();
        var centerTwo = await s.Org.Dept("Центр-2 Абсент", s.Root);
        var unitTwo = await s.Org.Unit(centerTwo, s.AgroPosition, 1m);
        var unitOneId = await fx.Sql<Guid>($"select staffing_unit_id from org.employment where id = '{s.Agronomists[0].Id}'");
        var twoJobs = await s.Org.Person("Сумісниченко", "Тест");
        var first = await s.Org.Employ(twoJobs, unitOneId, Day(-300));
        var second = await s.Org.Employ(twoJobs, unitTwo, Day(-300));
        // Відпустка лише за другими відносинами (Центр-2) і одна відпустка в Центрі в ті самі дні.
        await s.Org.Absence(second, AbsenceKinds.AnnualLeave, Day(-1), Day(2));
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.AnnualLeave, Day(5), Day(8), planned: true);
        await s.Org.Absence(second, AbsenceKinds.AnnualLeave, Day(5), Day(8), planned: true);

        await using var services = fx.Factory.Services.CreateAsyncScope();
        var absences = services.ServiceProvider.GetRequiredService<IAbsenceOverview>();
        (await absences.CurrentAbsences([twoJobs.Id], [s.Center.Id], Day(0))).ShouldBeEmpty();
        (await absences.CurrentAbsences([twoJobs.Id], [centerTwo.Id], Day(0))).Select(a => a.PersonId).ShouldBe([twoJobs.Id]);
        (await absences.CurrentAbsences([twoJobs.Id], [], Day(0))).ShouldBeEmpty();

        // Група «Центр» (6 відносин, поріг 2): відсутня лише одна людина — конфлікту немає, хоч та сама особа у відпустці за іншими відносинами.
        var rule = new AbsenceOverlapRule(3, 30);
        (await absences.GetOverlaps([s.Center.Id, centerTwo.Id], Day(0), Day(10), rule)).ShouldBeEmpty();

        // Для керівника, що бачить лише Центр, в «Команді» відпустку за відносинами Центр-2 не показано.
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Center.Id));
        var team = (await manager.GetJson($"{Api}/team"))["people"]!.AsArray()
            .Single(p => p!["personId"]!.GetValue<Guid>() == twoJobs.Id)!;
        team["absence"].ShouldBeNull();
        first.PersonId.ShouldBe(twoJobs.Id);
    }

    [Theory]
    [InlineData("from=9999-12-01")]
    [InlineData("to=0001-01-31")]
    [InlineData("from=1999-12-01&to=1999-12-31")]
    [InlineData("from=2100-12-01&to=2101-01-10")]
    [InlineData("from=0001-01-01&to=0001-01-31")]
    public async Task Extreme_dates_are_a_400_not_a_500_and_leave_no_access_log_row(string query)
    {
        await using var s = await Build();
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id);
        var manager = fx.ClientFor(user);

        var response = await manager.Get($"{Api}/absences?{query}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("absence_bad_range");
        (await AccessRows($"and user_id = '{user.Id}'")).ShouldBe(0);
        (await manager.Get($"{Api}/absences?from=2000-01-01&to=2000-01-31")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await manager.Get($"{Api}/absences?from=2100-12-01&to=2100-12-31")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_calendar_view_of_several_roots_writes_one_access_log_row_per_root()
    {
        await using var s = await Build();
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, s.Root.Id);
        await fx.Grant(user, "hiring_manager", ScopeKind.Subtree, s.Foreign.Id);
        var manager = fx.ClientFor(user);
        var where = $"and user_id = '{user.Id}' and action = 'view'";

        (await manager.Get($"{Api}/absences")).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await AccessRows(where)).ShouldBe(2);
        (await AccessRows($"{where} and entity_id = '{s.Root.Id}'")).ShouldBe(1);
        (await AccessRows($"{where} and entity_id = '{s.Foreign.Id}'")).ShouldBe(1);

        // Явно вибраний підрозділ — один запис.
        (await manager.Get($"{Api}/absences?departmentId={s.Center.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await AccessRows(where)).ShouldBe(3);
    }

    [Fact]
    public async Task Without_the_absence_permission_scope_and_summary_carry_no_absence_freshness()
    {
        await using var s = await Build();
        var client = fx.ClientFor(await fx.CreateUser(await fx.CreateRole("manager.cabinet.read", "manager.team.read"), ScopeKind.Subtree, s.Root.Id));

        foreach (var path in new[] { "scope", "summary", "deadlines" })
        {
            var freshness = (await client.GetJson($"{Api}/{path}"))["dataFreshness"]!;
            freshness["structure"]!["importedAt"].ShouldNotBeNull();
            freshness["absences"].ShouldBeNull();
        }
    }

    // ---- Персональні дані ----

    [Fact]
    public async Task Responses_never_carry_salary_contacts_reasons_or_military_data_even_for_a_caller_with_salary_access()
    {
        await using var s = await Build();
        await s.Org.Absence(s.Agronomists[0], AbsenceKinds.Other, Day(-2), Day(40));
        await s.Org.Absence(s.Agronomists[1], AbsenceKinds.SickLeave, Day(-2), Day(40));
        await s.Org.Deadlines(s.Agronomists[2], Day(3), Day(4));
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var wide = fx.ClientFor(await fx.CreateUser(await fx.CreateRole("manager.cabinet.read", "manager.team.read", "manager.absence.read", "org.salary.read"),
            ScopeKind.Subtree, s.Root.Id));

        var names = new HashSet<string>();
        foreach (var client in new[] { hr, wide })
            foreach (var path in new[] { "scope", "summary", "absences", "deadlines", "team", "staffing" })
            {
                var response = await client.Get($"{Api}/{path}?departmentId={s.Root.Id}");
                response.StatusCode.ShouldBe(HttpStatusCode.OK, path);
                var text = await response.Content.ReadAsStringAsync();
                CollectNames(JsonNode.Parse(text)!, names);
                text.ShouldNotContain("777.77");
                text.ShouldNotContain("agro1@example.test");
                text.ShouldNotContain("3000000001");
                text.ShouldNotContain("31000");
                text.ShouldNotContain("military", Case.Insensitive);
                text.ShouldNotContain("diagnos", Case.Insensitive);
            }
        names.ShouldNotBeEmpty();
        foreach (var forbidden in new[] { "salary", "email", "birth", "military", "reason", "diagnosis", "taxid", "phone", "passport", "code", "number" })
            names.Where(n => n.Contains(forbidden, StringComparison.OrdinalIgnoreCase)).ShouldBeEmpty(forbidden);
    }

    private static void CollectNames(JsonNode node, HashSet<string> names)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    names.Add(key);
                    if (value is not null) CollectNames(value, names);
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                    if (item is not null) CollectNames(item, names);
                break;
        }
    }
}
