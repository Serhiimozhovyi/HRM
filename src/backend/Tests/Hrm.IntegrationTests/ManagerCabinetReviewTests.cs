using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Кабінет керівника після рев'ю зрізу 1: когорта ранньої плинності, давність даних, курсор «Команди», стаж, продуктивність. Дані вигадані.</summary>
[Collection("hrm")]
public class ManagerCabinetReviewTests(HrmFixture fx)
{
    private const string Api = "/api/v1/manager";

    private static decimal Dec(JsonNode? n) => n!.GetValue<decimal>();

    private static DateOnly Ago(int days) => CabinetExtensions.Ago(days);

    private async Task WithEarlyLeaveDays(string value, Func<Task> act)
    {
        await fx.Exec($"update settings.setting set value = '{value}' where key = 'manager-cabinet.early-leave-days'");
        try { await act(); }
        finally { await fx.Exec("update settings.setting set value = '183' where key = 'manager-cabinet.early-leave-days'"); }
    }

    [Fact]
    public async Task Early_turnover_cohort_counts_real_hires_by_person_not_transfers_or_concurrent_employments()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Когорта");
        var outside = await org.Dept("Інший кластер Когорта");
        var position = await org.Position("Оператор");
        var unit = await org.Unit(root, position, 10m);
        var unit2 = await org.Unit(root, position, 10m);
        var outsideUnit = await org.Unit(outside, position, 10m);
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'manager-cabinet.turnover'");

        await org.Employ(await org.Person("Вибулий", "Раннь"), unit, Ago(300), Ago(250));    // справжній прийом, вибув за 50 днів
        await org.Employ(await org.Person("Стабільний", "Тарас"), unit, Ago(400));            // справжній прийом, працює
        var concurrent = await org.Person("Сумісник", "Квітка");                              // два сумісництва: одна особа, не дві
        await org.Employ(concurrent, unit, Ago(350), null, 0.5m);
        await org.Employ(concurrent, unit2, Ago(340), Ago(330), 0.5m);
        var mover = await org.Person("Переведений", "Павло");                                 // прийшов з іншого підрозділу: не прийом
        await org.Employ(mover, outsideUnit, Ago(1000), Ago(301));
        await org.Employ(mover, unit, Ago(300), Ago(260));

        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));
        var turnover = (await client.GetJson($"{Api}/summary"))["turnover"]!;
        turnover["earlyCohort"]!.GetValue<int>().ShouldBe(3);      // Вибулий, Стабільний, Сумісник (було б 5: переведений і друге сумісництво)
        turnover["earlyLeft"]!.GetValue<int>().ShouldBe(1);        // переведений вибув з компанії, але прийому не було
        Dec(turnover["earlyTurnoverPercent"]).ShouldBe(33.3m);
        turnover["left"]!.GetValue<int>().ShouldBe(2);             // загальна плинність: Вибулий і Переведений (Сумісник ще працює)
    }

    [Fact]
    public async Task Early_leave_days_set_the_cohort_window_and_out_of_range_values_fall_back_to_the_default()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Вікно");
        var unit = await org.Unit(root, await org.Position("Оператор"), 10m);
        await fx.Exec("update settings.feature_toggle set enabled = true where key = 'manager-cabinet.turnover'");
        await org.Employ(await org.Person("Ранній", "Роман"), unit, Ago(150), Ago(120));      // прийом 150 днів тому, вибув за 30 днів
        await org.Employ(await org.Person("Давній", "Дмитро"), unit, Ago(250));
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));

        // 183 днів: вікно закінчується 183 дні тому, «Ранній» (150) ще не мав повного спостереження.
        var byDefault = (await client.GetJson($"{Api}/summary"))["turnover"]!;
        byDefault["earlyLeaveDays"]!.GetValue<int>().ShouldBe(183);
        byDefault["earlyCohort"]!.GetValue<int>().ShouldBe(1);
        byDefault["earlyLeft"]!.GetValue<int>().ShouldBe(0);

        await WithEarlyLeaveDays("100", async () =>
        {
            var t = (await client.GetJson($"{Api}/summary"))["turnover"]!;
            t["earlyLeaveDays"]!.GetValue<int>().ShouldBe(100);
            t["earlyCohort"]!.GetValue<int>().ShouldBe(2);
            t["earlyLeft"]!.GetValue<int>().ShouldBe(1);
            Dec(t["earlyTurnoverPercent"]).ShouldBe(50.0m);
        });
        foreach (var bad in new[] { "0", "-5", "9999", "abc" })
            await WithEarlyLeaveDays(bad, async () =>
            {
                var t = (await client.GetJson($"{Api}/summary"))["turnover"]!;
                t["earlyLeaveDays"]!.GetValue<int>().ShouldBe(183, bad);
                t["earlyCohort"]!.GetValue<int>().ShouldBe(1, bad);
            });
    }

    [Fact]
    public async Task Data_freshness_is_the_oldest_latest_import_among_sources_in_scope_and_has_no_source_name()
    {
        await using var fresh = await OrgData.Create(fx);
        await using var stale = await OrgData.Create(fx);
        await using var never = await OrgData.Create(fx);
        var a = await fresh.Dept("Кластер Свіжий");
        var b = await stale.Dept("Кластер Старий");
        var c = await never.Dept("Кластер Без імпорту");
        async Task Run(OrgData data, string interval, string? olderInterval = null)
        {
            if (olderInterval is not null)
                await fx.Exec($"insert into org.import_run (id, source, started_at, finished_at, processed, failed, created_at) values (gen_random_uuid(), '{data.Source}', now() - interval '{olderInterval}', now() - interval '{olderInterval}', 1, 0, now())");
            await fx.Exec($"insert into org.import_run (id, source, started_at, finished_at, processed, failed, created_at) values (gen_random_uuid(), '{data.Source}', now() - interval '{interval}', now() - interval '{interval}', 1, 0, now())");
        }
        await Run(fresh, "1 hour");
        await Run(stale, "3 days", "9 days");     // останній імпорт — 3 дні тому (давніший 9 днів не береться)

        static DateTimeOffset At(JsonNode scope) => (scope["dataFreshness"]!["structure"] ?? scope["dataFreshness"])!["importedAt"]!.GetValue<DateTimeOffset>();
        static void Near(DateTimeOffset actual, TimeSpan ago) => (DateTimeOffset.UtcNow - ago - actual).Duration().ShouldBeLessThan(TimeSpan.FromMinutes(5));

        var onlyFresh = await fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, a.Id)).GetJson($"{Api}/scope");
        Near(At(onlyFresh), TimeSpan.FromHours(1));
        onlyFresh["dataFreshness"]!["structure"]!.AsObject().ContainsKey("source").ShouldBeFalse();

        var both = await fx.CreateUser("hrbp", ScopeKind.Subtree, a.Id);
        await fx.Grant(both, "hrbp", ScopeKind.Subtree, b.Id);
        var bothClient = fx.ClientFor(both);
        Near(At(await bothClient.GetJson($"{Api}/scope")), TimeSpan.FromDays(3));            // MIN: давність визначає найстаріше джерело
        Near(At(await bothClient.GetJson($"{Api}/summary")), TimeSpan.FromDays(3));
        Near(At(await bothClient.GetJson($"{Api}/summary?departmentId={a.Id}")), TimeSpan.FromHours(1));   // у вибраному підрозділі — лише його джерело

        await fx.Grant(both, "hrbp", ScopeKind.Subtree, c.Id);
        (await bothClient.GetJson($"{Api}/scope"))["dataFreshness"]!["structure"]!["importedAt"].ShouldBeNull();   // джерело без імпорту: дати немає, а не вигадана
    }

    [Fact]
    public async Task Team_cursor_is_opaque_bound_to_the_user_and_a_tampered_one_is_rejected_with_400()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Курсор");
        var unit = await org.Unit(root, await org.Position("Касир"), 60m);
        for (var i = 0; i < 55; i++) await org.Employ(await org.Person($"Прізвище{i:D3}", "Ім'я"), unit, Ago(100 + i));
        var user = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id);
        var client = fx.ClientFor(user);

        var first = await client.GetJson($"{Api}/team");
        var cursor = first["nextCursor"]!.GetValue<string>();

        // Курсор не містить ні ПІБ, ні шляху підрозділу, навіть після base64-розкодування.
        var raw = cursor.Replace('-', '+').Replace('_', '/');
        raw = raw.PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=');
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(raw));
        cursor.ShouldNotContain("Прізвище");
        decoded.ShouldNotContain("Прізвище");
        decoded.ShouldNotContain(root.Id.ToString("N"));

        (await client.Get($"{Api}/team?cursor={Uri.EscapeDataString(cursor)}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var chars = cursor.ToCharArray();
        chars[chars.Length / 2] = chars[chars.Length / 2] == 'A' ? 'B' : 'A';
        var tampered = await client.Get($"{Api}/team?cursor={Uri.EscapeDataString(new string(chars))}");
        tampered.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await tampered.Code()).ShouldBe("invalid_cursor");
        (await client.Get($"{Api}/team?cursor=garbage")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Старий формат (base64 з ПІБ) відхиляється.
        var legacy = Convert.ToBase64String(Encoding.UTF8.GetBytes($"/x/\nПрізвище001\n{Guid.NewGuid()}")).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        (await client.Get($"{Api}/team?cursor={legacy}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // Чужий користувач із такою ж областю курсор не використає.
        var other = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));
        (await other.Get($"{Api}/team?cursor={Uri.EscapeDataString(cursor)}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Tenure_is_averaged_per_person_and_a_person_with_two_employments_is_one_team_row_with_the_latest_start()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Кластер Стаж Особа");
        var position = await org.Position("Аналітик");
        var u1 = await org.Unit(root, position, 2m);
        var u2 = await org.Unit(root, position, 2m);
        var twoJobs = await org.Person("Двоїстий", "Данило");
        await org.Employ(twoJobs, u1, Ago(1000), null, 0.5m);
        await org.Employ(twoJobs, u2, Ago(100), null, 0.5m);
        await org.Employ(await org.Person("Одинокий", "Олег"), u1, Ago(400));
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));

        var tenure = (await client.GetJson($"{Api}/summary"))["tenure"]!;
        Dec(tenure["companyYears"]).ShouldBe(Math.Round((decimal)((1000 + 400) / 2.0 / 365.25), 1, MidpointRounding.AwayFromZero));   // 1,9
        // На особу: поточні відносини «Двоїстого» — від 100 днів тому; середнє з двох осіб, а не з трьох відносин (було б 1,4).
        Dec(tenure["positionYears"]).ShouldBe(Math.Round((decimal)((100 + 400) / 2.0 / 365.25), 1, MidpointRounding.AwayFromZero));     // 0,7

        var people = (await client.GetJson($"{Api}/team"))["people"]!.AsArray();
        people.Count.ShouldBe(2);
        var row = people.Single(p => p!["fullName"]!.GetValue<string>().StartsWith("Двоїстий"))!;
        row["startDate"]!.GetValue<string>().ShouldBe(Ago(100).ToString("yyyy-MM-dd"));
        Dec(row["tenureYears"]).ShouldBe(Math.Round((decimal)(1000 / 365.25), 1, MidpointRounding.AwayFromZero));   // стаж у компанії — від найранішого
    }

    /// <summary>
    /// Продуктивність (грубий захист від регресії, не бенчмарк): 1 000 підрозділів, 10 000 трудових відносин. Межа 3 с щедра для CI;
    /// TDD ставить ціль p95 ≤ 1 с на Local, перевищення — тригер Reports. Дані вставляються SQL-ом (EF на 10 тис. рядків був би повільним).
    /// </summary>
    [Fact]
    public async Task Summary_and_team_respond_within_a_generous_bound_on_a_large_org()
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var source = $"test-perf-{tag}";
        await fx.Exec($"""
            create temp table _m as select gen_random_uuid() as id, g from generate_series(1, 30) g;
            create temp table _l as select gen_random_uuid() as id, g, (g % 30) + 1 as m from generate_series(1, 969) g;
            create temp table _p as select gen_random_uuid() as id, g from generate_series(1, 6) g;
            create temp table _root as select gen_random_uuid() as id, gen_random_uuid() as ent;
            insert into org.enterprise (id, name, created_at, source, ext_ref) select ent, 'ТОВ «Перф» (вигадане)', now(), '{source}', 'E' from _root;
            insert into org.department (id, enterprise_id, parent_id, name, path, created_at, source, ext_ref)
                select id, ent, null, 'Корінь Перф', '/' || replace(id::text, '-', '') || '/', now(), '{source}', 'ROOT' from _root;
            insert into org.department (id, enterprise_id, parent_id, name, path, created_at, source, ext_ref)
                select m.id, r.ent, r.id, 'Група ' || m.g, '/' || replace(r.id::text, '-', '') || '/' || replace(m.id::text, '-', '') || '/', now(), '{source}', 'M' || m.g
                from _m m cross join _root r;
            insert into org.department (id, enterprise_id, parent_id, name, path, created_at, source, ext_ref)
                select l.id, r.ent, m.id, 'Відділ ' || l.g, '/' || replace(r.id::text, '-', '') || '/' || replace(m.id::text, '-', '') || '/' || replace(l.id::text, '-', '') || '/',
                       now(), '{source}', 'L' || l.g
                from _l l join _m m on m.g = l.m cross join _root r;
            insert into org.position (id, name, created_at, source, ext_ref) select id, 'Посада ' || g, now(), '{source}', 'P' || g from _p;
            create temp table _u as
                select gen_random_uuid() as id, d.id as dept, p.id as pos, row_number() over () as n
                from org.department d cross join (select id from _p limit 2) p where d.source = '{source}';
            insert into org.staffing_unit (id, department_id, position_id, rate, created_at, source, ext_ref)
                select id, dept, pos, 10, now(), '{source}', 'U' || n from _u;
            create temp table _h as select gen_random_uuid() as id, g from generate_series(1, 10000) g;
            insert into org.person (id, last_name, first_name, created_at, source, ext_ref)
                select id, 'Перф' || lpad(g::text, 5, '0'), 'Особа', now(), '{source}', 'H' || g from _h;
            insert into org.employment (id, person_id, staffing_unit_id, fte, start_date, end_date, created_at, source, ext_ref)
                select gen_random_uuid(), h.id, u.id, 1,
                       current_date - (100 + h.g % 1500), case when h.g % 9 = 0 then current_date - (h.g % 90) end, now(), '{source}', 'M' || h.g
                from _h h join _u u on u.n = (h.g % (select count(*) from _u)) + 1;
            """);
        var rootId = await fx.Sql<Guid>($"select id as \"Value\" from org.department where source = '{source}' and ext_ref = 'ROOT'");
        var client = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, rootId));

        // Прогрів (JIT, з'єднання) на малому підрозділі, щоб міряти запити, а не холодний старт.
        var leaf = await fx.Sql<Guid>($"select id as \"Value\" from org.department where source = '{source}' and ext_ref = 'L1'");
        (await client.Get($"{Api}/summary?departmentId={leaf}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.Get($"{Api}/team?departmentId={leaf}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var bound = TimeSpan.FromSeconds(3);   // щедра межа CI; ціль TDD — 1 с
        var clock = Stopwatch.StartNew();
        var summary = await client.Get($"{Api}/summary");
        clock.Elapsed.ShouldBeLessThan(bound, "GET /summary на 1 000 підрозділів і 10 000 відносин");
        summary.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await summary.Content.ReadAsStringAsync()).ShouldContain("\"plannedRate\"");

        clock.Restart();
        var team = await client.Get($"{Api}/team");
        clock.Elapsed.ShouldBeLessThan(bound, "GET /team на 1 000 підрозділів і 10 000 відносин");
        var page = await client.Read<JsonNode>(team);
        page["people"]!.AsArray().Count.ShouldBe(50);
        page["nextCursor"]!.GetValue<string>().ShouldNotBeNullOrEmpty();

        clock.Restart();
        var next = await client.Get($"{Api}/team?cursor={Uri.EscapeDataString(page["nextCursor"]!.GetValue<string>())}");
        clock.Elapsed.ShouldBeLessThan(bound, "друга сторінка /team");
        next.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
