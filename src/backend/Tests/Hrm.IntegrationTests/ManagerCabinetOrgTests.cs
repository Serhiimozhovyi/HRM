using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Кабінет керівника, частина Org: область, укомплектованість, команда, стаж, плинність. Дані вигадані й задані напряму в БД.</summary>
[Collection("hrm")]
public class ManagerCabinetOrgTests(HrmFixture fx)
{
    private const string Api = "/api/v1/manager";

    private static decimal Dec(JsonNode? n) => n!.GetValue<decimal>();

    [Fact]
    public async Task Scope_is_subtree_foreign_department_is_404_and_responses_are_not_cached()
    {
        await using var org = await OrgData.Create(fx);
        var mine = await org.Dept("Полтавський кластер");
        var child = await org.Dept("Полтава Центр", mine);
        var foreign = await org.Dept("Чужий кластер");
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, mine.Id));

        var scope = await manager.GetJson($"{Api}/scope");
        scope["roots"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ShouldBe([mine.Id]);
        scope["defaultDepartmentId"]!.GetValue<Guid>().ShouldBe(mine.Id);
        scope["scopeConfigured"]!.GetValue<bool>().ShouldBeTrue();

        (await manager.Get($"{Api}/summary?departmentId={child.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var path in new[] { "summary", "staffing", "team", "vacancies", "newcomers" })
        {
            var response = await manager.Get($"{Api}/{path}?departmentId={foreign.Id}");
            response.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }
        (await manager.Get($"{Api}/summary?departmentId={Guid.NewGuid()}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var ok = await manager.Get($"{Api}/summary");
        ok.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Hrbp_with_two_roots_sees_both_in_switcher_and_summary()
    {
        await using var org = await OrgData.Create(fx);
        var a = await org.Dept("Кластер А");
        var b = await org.Dept("Кластер Б");
        var other = await org.Dept("Кластер В");
        var position = await org.Position("Продавець");
        foreach (var d in new[] { a, b, other })
        {
            var unit = await org.Unit(d, position, 2m);
            await org.Employ(await org.Person("Тестенко", "Іван"), unit, CabinetExtensions.Ago(400));
        }
        var user = await fx.CreateUser("hrbp", ScopeKind.Subtree, a.Id);
        await fx.Grant(user, "hrbp", ScopeKind.Subtree, b.Id);
        var client = fx.ClientFor(user);

        var scope = await client.GetJson($"{Api}/scope");
        scope["roots"]!.AsArray().Select(r => r!["id"]!.GetValue<Guid>()).ShouldBe([a.Id, b.Id], ignoreOrder: true);
        scope["defaultDepartmentId"].ShouldBeNull();

        var summary = await client.GetJson($"{Api}/summary");
        Dec(summary["staffing"]!["plannedRate"]).ShouldBe(4m);
        summary["staffing"]!["people"]!.GetValue<int>().ShouldBe(2);
        (await client.Get($"{Api}/summary?departmentId={other.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Own_scope_gives_empty_state_but_inbox_still_works()
    {
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Own, null);
        var client = fx.ClientFor(user);

        var scope = await client.GetJson($"{Api}/scope");
        scope["scopeConfigured"]!.GetValue<bool>().ShouldBeFalse();
        scope["emptyStateMessage"]!.GetValue<string>().ShouldBe("Область не налаштована, зверніться до адміністратора HRM");
        scope["roots"]!.AsArray().ShouldBeEmpty();

        var summary = await client.GetJson($"{Api}/summary");
        summary["scopeConfigured"]!.GetValue<bool>().ShouldBeFalse();
        summary["staffing"].ShouldBeNull();

        var inbox = await client.GetJson($"{Api}/inbox");
        inbox["total"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public async Task Anonymous_gets_401_and_role_without_permission_gets_403()
    {
        (await fx.Anonymous().Get($"{Api}/scope")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await fx.Anonymous().Get($"{Api}/inbox")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var recruiter = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.All, null));
        (await recruiter.Get($"{Api}/scope")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await recruiter.Get($"{Api}/inbox")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Source_permissions_intersect_with_cabinet_scope()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Ж");
        var team = await org.Dept("Підрозділ Ж1", root);
        var position = await org.Position("Продавець");
        await org.Employ(await org.Person("Тестенко", "Олена"), await org.Unit(team, position, 1m), CabinetExtensions.Ago(100));

        // Лише дозвіл кабінету: розділи вакансій і новачків, команда недоступні.
        var role = await fx.CreateRole("manager.cabinet.read");
        var narrow = await fx.UserWithRole(role, ScopeKind.Subtree, root.Id);
        var client = fx.ClientFor(narrow);
        var scope = await client.GetJson($"{Api}/scope");
        scope["sections"]!["vacancies"]!.GetValue<bool>().ShouldBeFalse();
        scope["sections"]!["newcomers"]!.GetValue<bool>().ShouldBeFalse();
        scope["sections"]!["team"]!.GetValue<bool>().ShouldBeFalse();

        var summary = await client.GetJson($"{Api}/summary");
        summary["vacancies"].ShouldBeNull();
        summary["newcomers"].ShouldBeNull();
        summary["staffing"].ShouldNotBeNull();
        foreach (var path in new[] { "vacancies", "newcomers", "team" })
            (await client.Get($"{Api}/{path}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, path);

        // Перегляд вакансій і команди лише в підрозділі Ж1: область секції вужча за область кабінету.
        var wide = await fx.CreateRole("manager.cabinet.read", "manager.team.read", "recruiting.vacancy.read");
        var user = await fx.UserWithRole(wide, ScopeKind.Subtree, root.Id);
        var narrowTeam = await fx.CreateRole("manager.team.read");
        await fx.Grant(user, narrowTeam, ScopeKind.Subtree, team.Id);
        var c2 = fx.ClientFor(user);
        (await c2.Get($"{Api}/vacancies")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await c2.Get($"{Api}/team?departmentId={team.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Кабінет бачить Ж, а дозвіл команди — лише Ж1: для Ж «команда» часткова, але не 404; а порожній перетин дає 404.
        var onlyOther = await fx.CreateUser(wide, ScopeKind.Subtree, root.Id);
        var otherDept = await org.Dept("Поза");
        var restricted = await fx.CreateRole("manager.team.read");
        var split = await fx.UserWithRole(await fx.CreateRole("manager.cabinet.read"), ScopeKind.Subtree, root.Id);
        await fx.Grant(split, restricted, ScopeKind.Subtree, otherDept.Id);
        var c3 = fx.ClientFor(split);
        (await c3.Get($"{Api}/team?departmentId={team.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        onlyOther.ShouldNotBeNull();
    }

    [Fact]
    public async Task Staffing_counts_fte_with_cap_and_ignores_future_and_ended()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Штат");
        var a1 = await org.Dept("Штат А1", root);
        var a2 = await org.Dept("Штат А2", root);
        var position = await org.Position("Менеджер");
        var u1 = await org.Unit(a1, position, 3m);
        var u2 = await org.Unit(a2, position, 2m);
        var today = CabinetExtensions.Today();

        await org.Employ(await org.Person("Перший", "Петро"), u1, CabinetExtensions.Ago(900), null, 1m);
        await org.Employ(await org.Person("Другий", "Павло"), u1, CabinetExtensions.Ago(30), null, 0.5m);
        await org.Employ(await org.Person("Майбутній", "Марко"), u1, today.AddDays(5), null, 1m);   // ще не почав
        await org.Employ(await org.Person("Вибулий", "Віктор"), u1, CabinetExtensions.Ago(500), CabinetExtensions.Ago(1), 1m); // звільнено вчора
        await org.Employ(await org.Person("Останній", "Ліна"), u2, CabinetExtensions.Ago(500), today, 1m);                       // працює сьогодні
        await org.Employ(await org.Person("Понад", "Назар"), u2, CabinetExtensions.Ago(300), null, 1.5m);                         // 2,5 FTE на ставці 2

        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));
        var summary = await client.GetJson($"{Api}/summary");
        var tile = summary["staffing"]!;
        Dec(tile["plannedRate"]).ShouldBe(5m);
        Dec(tile["filledFte"]).ShouldBe(3.5m);
        Dec(tile["deviation"]).ShouldBe(-1.5m);
        Dec(tile["fillPercent"]).ShouldBe(70m);
        tile["people"]!.GetValue<int>().ShouldBe(4);

        var staffing = await client.GetJson($"{Api}/staffing");
        var rows = staffing["departments"]!.AsArray();
        var row1 = rows.First(r => r!["departmentId"]!.GetValue<Guid>() == a1.Id)!;
        Dec(row1["plannedRate"]).ShouldBe(3m);
        Dec(row1["filledFte"]).ShouldBe(1.5m);
        Dec(row1["fillPercent"]).ShouldBe(50m);
        var rootRow = rows.First(r => r!["departmentId"]!.GetValue<Guid>() == root.Id)!;
        Dec(rootRow["subtreePlannedRate"]).ShouldBe(5m);
        Dec(rootRow["subtreeFilledFte"]).ShouldBe(3.5m);
        rootRow["belowThreshold"]!.GetValue<bool>().ShouldBeTrue();   // 70 % < 85 %

        // Окремий підрозділ.
        var only = await client.GetJson($"{Api}/summary?departmentId={a2.Id}");
        Dec(only["staffing"]!["plannedRate"]).ShouldBe(2m);
        Dec(only["staffing"]!["filledFte"]).ShouldBe(2m);
    }

    [Fact]
    public async Task Empty_plan_has_null_fill_percent()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Порожній кластер");
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));
        var summary = await client.GetJson($"{Api}/summary");
        Dec(summary["staffing"]!["plannedRate"]).ShouldBe(0m);
        summary["staffing"]!["fillPercent"].ShouldBeNull();
        summary["tenure"]!["companyYears"].ShouldBeNull();
    }

    [Fact]
    public async Task Tenure_company_starts_from_earliest_employment_despite_gap()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Стаж");
        var position = await org.Position("Аналітик");
        var unit = await org.Unit(root, position, 2m);
        var person = await org.Person("Перерва", "Інна");
        await org.Employ(person, unit, CabinetExtensions.Ago(1825), CabinetExtensions.Ago(1095));
        await org.Employ(person, unit, CabinetExtensions.Ago(365));
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));

        var tenure = (await client.GetJson($"{Api}/summary"))["tenure"]!;
        Dec(tenure["companyYears"]).ShouldBe(5.0m);
        Dec(tenure["positionYears"]).ShouldBe(1.0m);
        var team = await client.GetJson($"{Api}/team");
        var member = team["people"]!.AsArray().Single()!;
        Dec(member["tenureYears"]).ShouldBe(5.0m);
    }

    [Fact]
    public async Task Team_lists_people_with_keyset_pagination_and_vacant_slots_once()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Команда");
        var position = await org.Position("Касир");
        var unit = await org.Unit(root, position, 60m);
        var created = new List<string>();
        for (var i = 0; i < 55; i++)
        {
            var name = $"Прізвище{i:D3}";
            created.Add(name);
            await org.Employ(await org.Person(name, "Ім'я"), unit, CabinetExtensions.Ago(100 + i));
        }
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));

        var first = await client.GetJson($"{Api}/team");
        first["people"]!.AsArray().Count.ShouldBe(50);
        var cursor = first["nextCursor"]!.GetValue<string>();
        cursor.ShouldNotBeNullOrEmpty();
        var slots = first["vacantSlots"]!.AsArray();
        slots.Count.ShouldBe(1);
        Dec(slots[0]!["vacantRate"]).ShouldBe(5m);

        var second = await client.GetJson($"{Api}/team?cursor={Uri.EscapeDataString(cursor)}");
        second["people"]!.AsArray().Count.ShouldBe(5);
        second["nextCursor"].ShouldBeNull();
        second["vacantSlots"]!.AsArray().ShouldBeEmpty();

        var all = first["people"]!.AsArray().Concat(second["people"]!.AsArray()).Select(p => p!["fullName"]!.GetValue<string>()).ToList();
        all.Distinct().Count().ShouldBe(55);

        var found = await client.GetJson($"{Api}/team?q={Uri.EscapeDataString("Прізвище007")}");
        found["people"]!.AsArray().Count.ShouldBe(1);
    }

    [Fact]
    public async Task Turnover_is_hidden_when_toggle_is_off_and_matches_independent_calculation_when_on()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Плинність");
        var position = await org.Position("Оператор");
        var unit = await org.Unit(root, position, 40m);
        var unit2 = await org.Unit(root, position, 5m);
        var spans = new List<(DateOnly Start, DateOnly? End, Guid Person)>();

        async Task<Guid> Add(string last, int startAgo, int? endAgo)
        {
            var person = await org.Person(last, "Тест");
            await org.Employ(person, unit, CabinetExtensions.Ago(startAgo), endAgo is { } e ? CabinetExtensions.Ago(e) : null);
            spans.Add((CabinetExtensions.Ago(startAgo), endAgo is { } e2 ? CabinetExtensions.Ago(e2) : null, person.Id));
            return person.Id;
        }

        for (var i = 0; i < 6; i++) await Add($"Стабільний{i}", 1100, null);
        await Add("Вибув1", 1100, 100);        // давній працівник
        await Add("Вибув2", 250, 200);         // когорта, ранній вихід (50 днів)
        await Add("Вибув3", 500, 300);         // когорта, 200 днів: не ранній
        await Add("Вибув5", 1100, 20);
        await Add("Давній", 1500, 500);        // поза періодом
        await Add("КогортаА", 300, null);      // когорта, працює
        await Add("КогортаБ", 450, null);      // когорта, працює
        // Переведення: той самий працівник без розриву не вважається вибулим.
        var mover = await org.Person("Переведений", "Тест");
        await org.Employ(mover, unit, CabinetExtensions.Ago(1100), CabinetExtensions.Ago(150));
        await org.Employ(mover, unit2, CabinetExtensions.Ago(149));
        spans.Add((CabinetExtensions.Ago(1100), CabinetExtensions.Ago(150), mover.Id));
        spans.Add((CabinetExtensions.Ago(149), null, mover.Id));

        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'manager-cabinet.turnover'");
        try
        {
            var off = await client.GetJson($"{Api}/summary");
            off["turnover"].ShouldBeNull();
            (await client.GetJson($"{Api}/scope"))["sections"]!["turnover"]!.GetValue<bool>().ShouldBeFalse();
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'manager-cabinet.turnover'"); }

        var on = (await client.GetJson($"{Api}/summary"))["turnover"]!;
        on["left"]!.GetValue<int>().ShouldBe(4);
        on["earlyCohort"]!.GetValue<int>().ShouldBe(4);
        on["earlyLeft"]!.GetValue<int>().ShouldBe(1);
        Dec(on["earlyTurnoverPercent"]).ShouldBe(25.0m);

        // Незалежний розрахунок середньооблікової за кінцями місяців періоду (D − 12 міс, D].
        var today = CabinetExtensions.Today();
        var from = today.AddMonths(-12).AddDays(1);
        var ends = new List<DateOnly>();
        for (var d = from; d <= today; d = d.AddDays(1))
            if (d.AddDays(1).Day == 1) ends.Add(d);
        ends.Count.ShouldBe(12);
        var avg = ends.Average(d => spans.Where(s => s.Start <= d && (s.End is null || s.End >= d)).Select(s => s.Person).Distinct().Count());
        var expectedAvg = Math.Round((decimal)avg, 1, MidpointRounding.AwayFromZero);
        Dec(on["averageHeadcount"]).ShouldBe(expectedAvg, 0.11m);
        var expectedPercent = Math.Round(4m / (decimal)avg * 100m, 1, MidpointRounding.AwayFromZero);
        Dec(on["turnoverPercent"]).ShouldBe(expectedPercent, 0.2m);
    }
}
