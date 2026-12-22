extern alias worker;

using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>
/// HR-метрики, PR 1 (TDD hr-metrics-payroll, «Перевірка → Інтеграційні»): знімки (закриття, пізні виправлення, імпорт Org, ручна перебудова з причиною,
/// замок побудови) і API метрик (приховування, обмеження чутливих метрик, області, військові лічильники, дозволи й тогли). Тести ділять БД: перевірки — лише
/// на власних підрозділах і підприємствах; змінені налаштування й тогли повертаються в попередній стан (відсутній рядок — видаляється). Тести з «машиною
/// часу» будують власні місяці далеко в минулому, шукають свої рядки журналу за часом запуску й прибирають ці місяці. Дані вигадані.
/// </summary>
[Collection("hrm")]
public class HrMetricsTests(HrmFixture fx) : IAsyncLifetime
{
    private const string Api = "/api/v1/reports/hr-metrics";
    private static readonly string[] Settings =
        ["reports.backfill-months", "platform.analytics-month-close-day", "platform.analytics-min-group", "reports.max-cells", "reports.sensitive-depths"];
    private static readonly string[] Toggles = ["reports", "reports.hr-metrics", "reports.military"];
    private readonly Dictionary<string, string?> _settingsWas = [];
    private readonly Dictionary<string, string?> _togglesWas = [];

    public async ValueTask InitializeAsync()
    {
        foreach (var key in Settings) _settingsWas[key] = await fx.Sql<string?>($"select value as \"Value\" from settings.setting where key = '{key}'");
        foreach (var key in Toggles) _togglesWas[key] = await fx.Sql<string?>($"select enabled::text as \"Value\" from settings.feature_toggle where key = '{key}'");
        // Не покладаємось на засіяні міграцією значення: короткий бекфіл, закриття 5-го, поріг 5, глибини чутливих метрик 1 і 2.
        await Set("reports.backfill-months", "2");
        await Set("platform.analytics-month-close-day", "5");
        await Set("platform.analytics-min-group", "5");
        await Set("reports.max-cells", "300");
        await Set("reports.sensitive-depths", "1,2");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (key, value) in _settingsWas)
            if (value is null) await fx.Exec($"delete from settings.setting where key = '{key}'");
            else await Set(key, value);
        foreach (var (key, value) in _togglesWas)
            if (value is null) await fx.Exec($"delete from settings.feature_toggle where key = '{key}'");
            else await fx.Exec($"update settings.feature_toggle set enabled = {value} where key = '{key}'");
    }

    /// <summary>Прибрати власні місяці «машини часу» (далеко в минулому): інакше наступні нічні проходи вважали б їх історією.</summary>
    private Task DropMonths(DateOnly from, DateOnly to)
    {
        var range = $"month between '{from:yyyy-MM-dd}' and '{to:yyyy-MM-dd}'";
        return fx.Exec(string.Join("; ", new[] { "employment_month", "staffing_month", "vacancy_month", "military_month", "department_month", "position_month", "enterprise_month", "snapshot_run" }
            .Select(t => $"delete from reports.{t} where {range}")));
    }

    /// <summary>Статус рядка журналу місяця, записаного запуском «машини часу» в момент <paramref name="startedAt"/>.</summary>
    private Task<string> RunStatus(DateOnly month, DateTimeOffset startedAt) =>
        fx.Sql<string>($"select status from reports.snapshot_run where month = '{month:yyyy-MM-dd}' and started_at = '{startedAt:O}' and status in ('open','closed')");

    private Task Set(string key, string value) =>
        fx.Exec($"insert into settings.setting (id, key, value, created_at) values (gen_random_uuid(), '{key}', '{value}', now()) on conflict (key) do update set value = excluded.value");

    private static DateOnly Today() => CabinetExtensions.Today();
    private static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);
    private static string Ym(DateOnly d) => d.ToString("yyyy-MM");

    /// <summary>Нічний прохід; триває інша побудова (обробник імпорту іншого тесту) — повтор.</summary>
    private static async Task<int> RunSnapshot(IServiceProvider services)
    {
        for (var i = 0; i < 120; i++)
        {
            await using var scope = services.CreateAsyncScope();
            var written = await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot(CancellationToken.None);
            if (written >= 0) return written;
            await Task.Delay(500);
        }
        throw new TimeoutException("Замок побудови знімків не звільнився");
    }

    private WebApplicationFactory<Program> At(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    /// <summary>10:00 за Києвом указаного дня (UTC+2 узимку, UTC+3 улітку — 07:00–08:00 UTC, той самий день).</summary>
    private static DateTimeOffset KyivMorning(DateOnly day) => new(day.Year, day.Month, day.Day, 7, 30, 0, TimeSpan.Zero);

    private static JsonNode Cell(JsonNode result, Guid key) => result["cells"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == key.ToString())!;

    // ---------------- Знімки ----------------

    /// <summary>
    /// Критерії 1 і 5, сценарій B1: місяць P відкритий до дня закриття, у день закриття заморожується. Потім імпорт змінює штат і вносить звільнення з датою в P:
    /// наступна ніч враховує звільнення (датований факт), а ставки штатного розпису P лишаються замороженими. Місяці — власні, далеко в минулому.
    /// </summary>
    [Fact]
    public async Task Closed_month_keeps_frozen_staffing_but_counts_a_backdated_dismissal()
    {
        var p = new DateOnly(2019, 3, 1);
        var m = p.AddMonths(1);
        try
        {
            await using var org = await OrgData.Create(fx);
            var d1 = await org.Dept("Метрики Відділ 1");
            var d2 = await org.Dept("Метрики Відділ 2");
            var pos = await org.Position("Оператор");
            var u1 = await org.Unit(d1, pos, 10);
            var u2 = await org.Unit(d2, pos, 5);
            var since = p.AddMonths(-12);
            for (var i = 0; i < 8; i++) await org.Employ(await org.Person($"Перший{i}", "Тест"), u1, since);
            await org.Employ(await org.Person("Половинний", "Тест"), u1, since, fte: 0.5m);
            var d2People = new List<Employment>();
            for (var i = 0; i < 5; i++) d2People.Add(await org.Employ(await org.Person($"Другий{i}", "Тест"), u2, since));

            // День 3: P ще відкритий.
            var day3 = KyivMorning(m.AddDays(2));
            await using (var f = At(day3)) await RunSnapshot(f.Services);
            (await RunStatus(p, day3)).ShouldBe("open");
            (await fx.Sql<decimal>($"select filled_fte from reports.staffing_month where month = '{p:yyyy-MM-dd}' and staffing_unit_id = '{u1.Id}'")).ShouldBe(8.5m);

            // День 6: P закрито й заморожено.
            var day6 = KyivMorning(m.AddDays(5));
            await using (var f = At(day6)) await RunSnapshot(f.Services);
            (await RunStatus(p, day6)).ShouldBe("closed");

            // Пізні виправлення 1С: ставка змінилась, звільнення з датою в P.
            var leftOn = p.AddDays(19);
            await fx.Exec($"update org.staffing_unit set rate = 20 where id = '{u1.Id}'");
            await fx.Exec($"update org.employment set end_date = '{leftOn:yyyy-MM-dd}', exit_basis = 'kzpp-38' where id = '{d2People[0].Id}'");
            var day8 = KyivMorning(m.AddDays(7));
            await using (var f = At(day8)) await RunSnapshot(f.Services);

            (await fx.Sql<decimal>($"select rate from reports.staffing_month where month = '{p:yyyy-MM-dd}' and staffing_unit_id = '{u1.Id}'")).ShouldBe(10m, "ставки закритого місяця заморожені");
            (await fx.Sql<decimal>($"select rate from reports.staffing_month where month = '{m:yyyy-MM-dd}' and staffing_unit_id = '{u1.Id}'")).ShouldBe(20m, "відкритий місяць — з поточного Org");
            (await fx.Sql<string>($"select to_char(left_on, 'YYYY-MM-DD') from reports.employment_month where month = '{p:yyyy-MM-dd}' and employment_id = '{d2People[0].Id}'"))
                .ShouldBe(leftOn.ToString("yyyy-MM-dd"));
            (await fx.Sql<string>($"select exit_kind from reports.employment_month where month = '{p:yyyy-MM-dd}' and employment_id = '{d2People[0].Id}'")).ShouldBe("voluntary");
            (await RunStatus(p, day8)).ShouldBe("closed");

            var admin = await fx.CreateUser("hr_admin", ScopeKind.All, null);
            await using var at = At(day8);
            var hr = HrmFixture.ClientOn(at, admin);
            var staffing = await hr.GetJson($"{Api}/values?metric=staffing_rate&anchor={Ym(p)}&cut=department&departmentId={d1.Id}");
            staffing["monthStatus"]!.GetValue<string>().ShouldBe("closed");
            staffing["total"]!["values"]!["value"]!["value"]!.GetValue<decimal>().ShouldBe(85.0m, "критерій 1: 8,5 FTE з 10 ставок");
            var turnover = await hr.GetJson($"{Api}/values?metric=turnover&anchor={Ym(p)}&departmentId={d2.Id}");
            turnover["total"]!["values"]!["total"]!["value"]!.GetValue<decimal>().ShouldBeGreaterThan(0m, "звільнення з датою в закритому місяці враховано");

            // Повтор ночі без змін фактів — закритий місяць не перезаписується (хеш).
            var runs = await fx.Sql<long>($"select count(*) from reports.snapshot_run where month = '{p:yyyy-MM-dd}'");
            await using (var f = At(KyivMorning(m.AddDays(8)))) await RunSnapshot(f.Services);
            (await fx.Sql<long>($"select count(*) from reports.snapshot_run where month = '{p:yyyy-MM-dd}'")).ShouldBe(runs);
        }
        finally { await DropMonths(p.AddMonths(-3), m); }
    }

    /// <summary>
    /// Збережений закритий місяць лишається закритим, якщо день закриття пізніше перенесли на пізніше число: ніч лише перераховує датовані факти, ставки
    /// заморожені, ручна перебудова — лише з причиною.
    /// </summary>
    [Fact]
    public async Task A_stored_closed_month_stays_closed_when_the_close_day_moves_later()
    {
        var p = new DateOnly(2018, 3, 1);
        var m = p.AddMonths(1);
        try
        {
            await using var org = await OrgData.Create(fx);
            var d = await org.Dept("Метрики Закриття");
            var pos = await org.Position("Оператор");
            var u = await org.Unit(d, pos, 10);
            for (var i = 0; i < 6; i++) await org.Employ(await org.Person($"Закриття{i}", "Тест"), u, p.AddMonths(-12));

            var day6 = KyivMorning(m.AddDays(5));
            await using (var f = At(day6)) await RunSnapshot(f.Services);
            (await RunStatus(p, day6)).ShouldBe("closed");

            await Set("platform.analytics-month-close-day", "10");
            await fx.Exec($"update org.staffing_unit set rate = 30 where id = '{u.Id}'");
            var day7 = KyivMorning(m.AddDays(6));
            await using (var f = At(day7))
            {
                await RunSnapshot(f.Services);
                (await fx.Sql<string?>($"select status from reports.snapshot_run where month = '{p:yyyy-MM-dd}' and started_at = '{day7:O}' and status = 'open'"))
                    .ShouldBeNull("збережений закритий місяць не відкривається знову");
                (await fx.Sql<string>($"select status from reports.snapshot_run where month = '{p:yyyy-MM-dd}' and status in ('open','closed') order by finished_at desc limit 1"))
                    .ShouldBe("closed");
                (await fx.Sql<decimal>($"select rate from reports.staffing_month where month = '{p:yyyy-MM-dd}' and staffing_unit_id = '{u.Id}'")).ShouldBe(10m);

                var hr = HrmFixture.ClientOn(f, await fx.CreateUser("hr_admin", ScopeKind.All, null));
                var noReason = await hr.Post($"{Api}/snapshots/{Ym(p)}/rebuild", new { });
                noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
                (await noReason.Code()).ShouldBe("hr_snapshot_reason_required");
            }
        }
        finally
        {
            await Set("platform.analytics-month-close-day", "5");
            await DropMonths(p.AddMonths(-3), m);
        }
    }

    /// <summary>Сценарій 4: імпорт Org перебудовує лише відкриті місяці; поки триває побудова, ручна перебудова — 409, нічна — пропуск.</summary>
    [Fact]
    public async Task Org_import_rebuilds_only_open_months_and_a_concurrent_manual_rebuild_gets_409()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        await RunSnapshot(fx.Factory.Services);
        var before = await fx.Sql<DateTime>("select coalesce(max(started_at), now() - interval '1 day') from reports.snapshot_run");

        await fx.ImportSample(hr, Guid.NewGuid().ToString("N")[..6]);
        await fx.Dispatch();

        var today = Today();
        var open = new List<DateOnly> { MonthOf(today) };
        if (today.Day < 5) open.Add(MonthOf(today).AddMonths(-1));
        var rebuilt = await fx.Sql<string>($"select coalesce(string_agg(distinct to_char(month, 'YYYY-MM'), ','), '') from reports.snapshot_run where trigger = 'org_imported' and started_at > '{before:O}'");
        rebuilt.Split(',', StringSplitOptions.RemoveEmptyEntries).ShouldAllBe(x => open.Select(Ym).Contains(x));

        // Інша побудова тримає замок.
        await using var holder = new NpgsqlConnection(fx.AdminConnectionString);
        await holder.OpenAsync();
        await using (var cmd = new NpgsqlCommand("select pg_advisory_lock(hashtext('reports.snapshot'))", holder)) await cmd.ExecuteNonQueryAsync();
        try
        {
            var busy = await hr.Post($"{Api}/snapshots/{Ym(MonthOf(today))}/rebuild", new { });
            busy.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await busy.Code()).ShouldBe("hr_snapshot_running");
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot(CancellationToken.None)).ShouldBe(-1);
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("select pg_advisory_unlock(hashtext('reports.snapshot'))", holder);
            await unlock.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Ручна перебудова закритого місяця: лише з причиною, рядок журналу побудов з виконавцем і причиною — у журналі змін; майбутній місяць — 400.</summary>
    [Fact]
    public async Task Manual_rebuild_of_a_closed_month_needs_a_reason_and_is_audited()
    {
        var admin = await fx.CreateUser("hr_admin", ScopeKind.All, null);
        var hr = fx.ClientFor(admin);
        var closed = MonthOf(Today()).AddMonths(-2);

        var noReason = await hr.Post($"{Api}/snapshots/{Ym(closed)}/rebuild", new { });
        noReason.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await noReason.Code()).ShouldBe("hr_snapshot_reason_required");
        var future = await hr.Post($"{Api}/snapshots/{Ym(MonthOf(Today()).AddMonths(1))}/rebuild", new { reason = "перевірка" });
        future.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await future.Code()).ShouldBe("hr_snapshot_month_invalid");
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
        (await hrbp.Post($"{Api}/snapshots/{Ym(closed)}/rebuild", new { reason = "перевірка" })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        HttpResponseMessage accepted = null!;
        for (var i = 0; i < 60; i++)
        {
            accepted = await hr.Post($"{Api}/snapshots/{Ym(closed)}/rebuild", new { reason = "Виправлення 1С за минулий місяць" });
            if (accepted.StatusCode != HttpStatusCode.Conflict) break;
            await Task.Delay(500);
        }
        accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        var runId = (await hr.Read<JsonNode>(accepted))["runId"]!.GetValue<Guid>();
        (await fx.Sql<int>($"select count(*)::int from audit.change_log where entity_id = '{runId}' and changes::text like '%Виправлення 1С%'")).ShouldBe(1);

        string? status = null;
        for (var i = 0; i < 60 && status is null or "building"; i++)
        {
            await fx.Dispatch();
            status = await fx.Sql<string>($"select status from reports.snapshot_run where id = '{runId}'");
            if (status == "building") await Task.Delay(1000);
        }
        status.ShouldBe("closed");
        (await fx.Sql<string>($"select array_to_string(approximate, ',') from reports.snapshot_run where id = '{runId}'")).ShouldContain("structure");
        (await fx.Sql<Guid>($"select by_user_id from reports.snapshot_run where id = '{runId}'")).ShouldBe(admin.Id);

        var page = await hr.GetJson($"{Api}/snapshots?limit=200");
        page["items"]!.AsArray().ShouldContain(r => r!["id"]!.GetValue<Guid>() == runId);
    }

    /// <summary>Сценарій 1: колонки вимірів метрик в імпорті Org; конфлікт сегмента — помилка рядка; exit_basis — лише разом з датою звільнення.</summary>
    [Fact]
    public async Task Org_import_reads_metric_dimension_columns_and_reports_a_segment_conflict()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var tag = Guid.NewGuid().ToString("N")[..6];
        var file = OrgWorkbook.Build(
            [
                new($"{tag}-D1", $"Вимір Корінь {tag}", Segment: "Agro"),
                new($"{tag}-D2", $"Вимір Відділ {tag}", $"{tag}-D1", Segment: "retail"),
                new($"{tag}-D3", $"Вимір Склад {tag}", $"{tag}-D1")
            ],
            [new($"{tag}-P1", "Комірник", "Робітники", "Logistics")],
            [new($"{tag}-U1", $"{tag}-D3", $"{tag}-P1", "3", null)],
            [
                new($"{tag}-E1", "Вимірний", "Петро", null, null, $"{tag}-U1", "1", "2024-01-10", null, EmploymentType: "seasonal"),
                new($"{tag}-E2", "Вимірна", "Ганна", null, null, $"{tag}-U1", "1", "2024-01-10", null, End: "2026-10-01", EmploymentType: "main", ExitBasis: "KZPP-38"),
                new($"{tag}-E3", "Вимірний", "Олег", null, null, $"{tag}-U1", "1", "2024-01-10", null, ExitBasis: "kzpp-38"),
                new($"{tag}-E4", "Вимірний", "Іван", null, null, $"{tag}-U1", "1", "2024-01-10", null, EmploymentType: "freelance")
            ],
            metricColumns: true);
        var report = await hr.Read<JsonNode>(await hr.PostFile($"/api/v1/org/import?source=file:{tag}", file, "org.xlsx"));
        var errors = report["errors"]!.AsArray();
        errors.ShouldContain(e => e!["code"] != null && e["code"]!.GetValue<string>() == "segment_conflict" && e["sheet"]!.GetValue<string>() == "departments");
        errors.ShouldContain(e => e!["sheet"]!.GetValue<string>() == "employees" && e["message"]!.GetValue<string>().Contains("employment_type"));

        var source = $"file:{tag}";
        (await fx.Sql<string>($"select segment from org.enterprise where source = '{source}'")).ShouldBe("agro");
        (await fx.Sql<string>($"select function from org.position where source = '{source}'")).ShouldBe("logistics");
        (await fx.Sql<string>($"select employment_type from org.employment where source = '{source}' and ext_ref = '{tag}-E1'")).ShouldBe("seasonal");
        (await fx.Sql<string>($"select exit_basis from org.employment where source = '{source}' and ext_ref = '{tag}-E2'")).ShouldBe("kzpp-38");
        (await fx.Sql<string?>($"select exit_basis from org.employment where source = '{source}' and ext_ref = '{tag}-E3'")).ShouldBeNull("підстава без дати звільнення не зберігається");
        (await fx.Sql<int>($"select count(*)::int from org.employment where source = '{source}' and ext_ref = '{tag}-E4'")).ShouldBe(0);

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var facts = scope.ServiceProvider.GetRequiredService<Hrm.Modules.Org.Contracts.IMetricFacts>();
        var enterpriseId = await fx.Sql<Guid>($"select id from org.enterprise where source = '{source}'");
        (await facts.ListEnterprises()).Single(e => e.Id == enterpriseId).Segment.ShouldBe("agro");
        var personId = await fx.Sql<Guid>($"select person_id from org.employment where source = '{source}' and ext_ref = '{tag}-E2'");
        Guid? after = null;
        Hrm.Modules.Org.Contracts.MetricSpan? span = null;
        do
        {
            var page = await facts.ListSpans(new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 31), after, 2000);
            span ??= page.Items.FirstOrDefault(x => x.PersonId == personId);
            after = page.NextAfterPersonId;
        } while (after is not null && span is null);
        span.ShouldNotBeNull();
        span.EmploymentType.ShouldBe("main");
        span.ExitBasis.ShouldBe("kzpp-38");
        span.End.ShouldBe(new DateOnly(2026, 10, 1));
    }

    // ---------------- API метрик ----------------

    private sealed record Tree(OrgData Org, Department Root, Department A, Department B, Department A1);

    /// <summary>
    /// Власне підприємство: R → A (→ A1), B. Звільнення першого числа поточного місяця (не в майбутньому): в A 3 за власним бажанням і 7 за ініціативою
    /// роботодавця, у B — 8 і 6. Плюс по 15 працівників в A і B, 6 в A1 (ставок 10).
    /// </summary>
    private async Task<Tree> Build()
    {
        var org = await OrgData.Create(fx);
        var r = await org.Dept("Метрики Корінь");
        var a = await org.Dept("Метрики A", r);
        var b = await org.Dept("Метрики B", r);
        var a1 = await org.Dept("Метрики A1", a);
        var pos = await org.Position("Фахівець");
        var ua = await org.Unit(a, pos, 40);
        var ub = await org.Unit(b, pos, 40);
        var ua1 = await org.Unit(a1, pos, 10);
        var since = new DateOnly(2024, 1, 1);
        var exitDay = MonthOf(Today());
        async Task Exits(StaffingUnit unit, int count, string basis)
        {
            for (var i = 0; i < count; i++)
            {
                var e = await org.Employ(await org.Person($"Вибув{basis}{i}", "Тест"), unit, since, exitDay);
                await fx.Exec($"update org.employment set exit_basis = '{basis}' where id = '{e.Id}'");
            }
        }
        await Exits(ua, 3, "kzpp-38");
        await Exits(ua, 7, "kzpp-40-1");
        await Exits(ub, 8, "kzpp-38");
        await Exits(ub, 6, "kzpp-40-1");
        for (var i = 0; i < 15; i++) await org.Employ(await org.Person($"ПрацюєА{i}", "Тест"), ua, since);
        for (var i = 0; i < 15; i++) await org.Employ(await org.Person($"ПрацюєБ{i}", "Тест"), ub, since);
        for (var i = 0; i < 6; i++)
        {
            var e = await org.Employ(await org.Person($"ПрацюєА1{i}", "Тест"), ua1, since);
            // Підтверджена відсутність першого числа (не в майбутньому) у двох працівників A1.
            if (i < 2) await org.Absence(e, "sick_leave", exitDay, exitDay);
        }
        await RunSnapshot(fx.Factory.Services);
        return new Tree(org, r, a, b, a1);
    }

    [Fact]
    public async Task Metric_values_hide_small_cells_and_restrict_sensitive_cuts()
    {
        var t = await Build();
        await using var _ = t.Org;
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, t.Root.Id));

        var response = await hrbp.Get($"{Api}/values?metric=headcount&cut=department&departmentId={t.A.Id}");
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var headcount = await hrbp.Read<JsonNode>(response);
        Cell(headcount, t.A1.Id)["values"]!["value"]!["value"]!.GetValue<decimal>().ShouldBe(6m);
        var staffing = await hrbp.GetJson($"{Api}/values?metric=staffing_rate&cut=department&departmentId={t.A.Id}");
        Cell(staffing, t.A1.Id)["values"]!["value"]!["value"]!.GetValue<decimal>().ShouldBe(60.0m);

        // Критерій 4: у клітинці A 3 звільнення за власним бажанням — прихована, і ще найменша складова теж.
        var turnover = await hrbp.GetJson($"{Api}/values?metric=turnover&cut=department");
        var a = Cell(turnover, t.A.Id)["values"]!;
        a["voluntary"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        a["voluntary"]!["value"].ShouldBeNull();
        a["involuntary"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        a["total"]!["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        turnover["total"]!["values"]!["voluntary"]!["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        turnover["total"]!["values"]!["voluntary"]!["value"]!.GetValue<decimal>().ShouldBeGreaterThan(0m);

        // Критерій 13 і обмеження чутливих метрик.
        var position = await hrbp.Get($"{Api}/values?metric=exit_reasons&cut=position");
        position.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await position.Code()).ShouldBe("hr_metric_filter_not_allowed");
        (await (await hrbp.Get($"{Api}/values?metric=early_turnover&departmentId={t.Root.Id}")).Code()).ShouldBe("hr_metric_filter_not_allowed");
        (await (await hrbp.Get($"{Api}/values?metric=absence&departmentId={t.A.Id}&function=sales")).Code()).ShouldBe("hr_metric_filter_not_allowed");
        var absence = await hrbp.GetJson($"{Api}/values?metric=absence&departmentId={t.A.Id}");
        absence["total"]!["values"]!["rate"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue("відсутні лише двоє — менше порогу");
        absence["total"]!["values"]!["long"]!["value"]!.GetValue<decimal>().ShouldBe(0m);
        (await fx.Sql<int>($"select coalesce(sum(absent_days), 0)::int from reports.employment_month where month = '{MonthOf(Today()):yyyy-MM-dd}' and department_id = '{t.A1.Id}'")).ShouldBe(2);
        (await hrbp.Get($"{Api}/values?metric=exit_reasons&cut=department")).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Розріз за функцією для нечутливої метрики — без видів плинності.
        var byFunction = await hrbp.GetJson($"{Api}/values?metric=turnover&cut=function");
        byFunction["total"]!["values"]!.AsObject().Select(x => x.Key).Order().ShouldBe(["avg_headcount", "exits", "total"]);

        (await (await hrbp.Get($"{Api}/values?metric=nope")).Code()).ShouldBe("hr_metric_unknown");
        (await (await hrbp.Get($"{Api}/values?metric=headcount&cut=colour")).Code()).ShouldBe("hr_metric_cut_invalid");
        (await (await hrbp.Get($"{Api}/values?metric=headcount&period=week")).Code()).ShouldBe("hr_metric_period_invalid");
        (await (await hrbp.Get($"{Api}/values?metric=headcount&anchor={Ym(MonthOf(Today()).AddMonths(2))}")).Code()).ShouldBe("hr_metric_period_invalid");

        await Set("reports.max-cells", "1");
        (await (await hrbp.Get($"{Api}/values?metric=headcount&cut=department&departmentId={t.Root.Id}")).Code()).ShouldBe("hr_metric_too_many_cells");
        await Set("reports.max-cells", "300");
    }

    [Fact]
    public async Task Scope_permissions_and_toggles_are_enforced()
    {
        var t = await Build();
        await using var _ = t.Org;
        await using var other = await OrgData.Create(fx);
        var foreign = await other.Dept("Метрики Чужий");

        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, t.Root.Id));
        var outside = await hrbp.Get($"{Api}/values?metric=headcount&departmentId={foreign.Id}");
        outside.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await outside.Code()).ShouldBe("hr_metric_department_not_found");

        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, t.Root.Id));
        var turnover = await manager.GetJson($"{Api}/values?metric=turnover&cut=department&departmentId={t.Root.Id}");
        Cell(turnover, t.A.Id)["values"]!.AsObject().Select(x => x.Key).Order().AsEnumerable().ShouldBe(["avg_headcount", "exits", "total"], "без reports.metrics.exits видів плинності немає");
        var reasons = await manager.Get($"{Api}/values?metric=exit_reasons");
        reasons.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await reasons.Code()).ShouldBe("hr_metric_forbidden");
        (await manager.Get($"{Api}/snapshots")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var catalog = await manager.GetJson($"{Api}/catalog");
        catalog["metrics"]!.AsArray().Single(m => m!["code"]!.GetValue<string>() == "exit_reasons")!["available"]!.GetValue<bool>().ShouldBeFalse();
        catalog["metrics"]!.AsArray().Single(m => m!["code"]!.GetValue<string>() == "headcount")!["available"]!.GetValue<bool>().ShouldBeTrue();

        var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        (await employee.Get($"{Api}/catalog")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Огляд: секції за дозволами; hrbp без військового дозволу — military: null (критерій 12).
        var summary = await hrbp.GetJson($"{Api}/summary?departmentId={t.A.Id}");
        summary["workforce"].ShouldNotBeNull();
        summary["exits"].ShouldNotBeNull();
        summary["absence"].ShouldNotBeNull();
        summary["military"].ShouldBeNull();
        (await manager.GetJson($"{Api}/summary"))["exits"].ShouldBeNull();

        var dims = await hrbp.GetJson($"{Api}/dimensions?kind=department&q=Метрики");
        dims.AsArray().Select(d => d!["key"]!.GetValue<string>()).ShouldNotContain(foreign.Id.ToString());

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'reports.hr-metrics'");
        try
        {
            var off = await hrbp.Get($"{Api}/catalog");
            off.StatusCode.ShouldBe(HttpStatusCode.NotFound);
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            (await scope.ServiceProvider.GetRequiredService<IReportsJobs>().RunSnapshot(CancellationToken.None)).ShouldBe(0);
        }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'reports.hr-metrics'"); }
    }

    /// <summary>Критерій 12 і сценарій 7: військові лічильники — лише область «все» чи «підприємство», перегляд — у журнал доступу до відповіді.</summary>
    [Fact]
    public async Task Military_counters_are_enterprise_level_only_and_logged()
    {
        var t = await Build();
        await using var _ = t.Org;
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.All, null));
        var forbidden = await hrbp.Get($"{Api}/values?metric=military");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await hrbp.GetJson($"{Api}/summary"))["military"].ShouldBeNull();

        var lead = await fx.CreateUser("military_lead", ScopeKind.Enterprise, t.Root.Id);
        var client = fx.ClientFor(lead);
        var values = await client.GetJson($"{Api}/values?metric=military&cut=enterprise");
        values["total"]!["values"]!.AsObject().Select(x => x.Key).Order().ShouldBe(["deferred", "demobilized_active", "liable", "mobilized", "quota_left", "quota_pct", "quota_used", "reserved", "reserved_ending_60"]);
        (await fx.Sql<int>($"select count(*)::int from audit.access_log where entity_type = 'reports_military' and user_id = '{lead.Id}' and entity_id = '{t.Root.EnterpriseId}'"))
            .ShouldBeGreaterThanOrEqualTo(1);
        (await client.Get($"{Api}/values?metric=military&departmentId={t.A.Id}")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        // Сегмент із фільтром підприємства — частина сегмента, що відкриває інші підприємства відніманням.
        var segmentOfEnterprise = await client.Get($"{Api}/values?metric=military&cut=segment&enterpriseId={t.Root.EnterpriseId}");
        segmentOfEnterprise.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await segmentOfEnterprise.Code()).ShouldBe("hr_metric_filter_not_allowed");
        (await client.Get($"{Api}/values?metric=military&cut=enterprise&enterpriseId={t.Root.EnterpriseId}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var subtree = fx.ClientFor(await fx.CreateUser("military_lead", ScopeKind.Subtree, t.Root.Id));
        var notFound = await subtree.Get($"{Api}/values?metric=military");
        notFound.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await notFound.Code()).ShouldBe("hr_metric_enterprise_not_found");

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'reports.military'");
        try { (await client.Get($"{Api}/values?metric=military")).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'reports.military'"); }
    }

    /// <summary>Сценарій 6: аналітика звільнень Onboarding і HR-метрики читають один поріг платформи.</summary>
    [Fact]
    public async Task Offboarding_analytics_and_reports_share_one_small_group_threshold()
    {
        await Set("platform.analytics-min-group", "7");
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        (await hr.GetJson($"{Api}/catalog"))["minGroup"]!.GetValue<int>().ShouldBe(7);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<Hrm.Platform.Features.ISettings>();
        (await Hrm.Modules.Onboarding.Application.OffboardingSettings.ReadMinGroup(settings, CancellationToken.None)).ShouldBe(7);
        (await fx.Sql<int>("select count(*)::int from settings.setting where key = 'offboarding.analytics-min-group'")).ShouldBe(0, "старий ключ видалено міграцією");
        await Set("platform.analytics-min-group", "3");
        (await hr.GetJson($"{Api}/catalog"))["minGroup"]!.GetValue<int>().ShouldBe(5, "нижня межа порогу — 5");
        await Set("platform.analytics-min-group", "5");
    }

    // ---------------- Після рев'ю PR 1 ----------------

    private sealed record RestTree(OrgData Org, Department Root, Department A, Department B, Department A1, Position Worker, List<Employment> Exits);

    /// <summary>
    /// Власне підприємство R → A (→ A1), B; звільнення першого числа поточного місяця. A: 6 за власним бажанням + 6 за ініціативою роботодавця, A1: 3 за
    /// власним бажанням, B: 7 + 8. Прямо в R (поза клітинками розрізу на глибині 1) — 2 звільнення за власним бажанням і 2 відсутні. Відсутні: 6 в A, 9 в B.
    /// Посада B — категорія «Робітники» (з великої літери, як в імпорті).
    /// </summary>
    private async Task<RestTree> BuildRest()
    {
        var org = await OrgData.Create(fx);
        var r = await org.Dept("Решта Корінь");
        var a = await org.Dept("Решта A", r);
        var b = await org.Dept("Решта B", r);
        var a1 = await org.Dept("Решта A1", a);
        var pos = await org.Position("Фахівець");
        var worker = await org.Position("Робітник");
        await fx.Exec($"update org.position set category = 'Робітники' where id = '{worker.Id}'");
        var ur = await org.Unit(r, pos, 10);
        var ua = await org.Unit(a, pos, 40);
        var ua1 = await org.Unit(a1, pos, 10);
        var ub = await org.Unit(b, worker, 40);
        var since = new DateOnly(2024, 1, 1);
        var day = MonthOf(Today());
        var exits = new List<Employment>();
        async Task Exits(StaffingUnit unit, int count, string basis)
        {
            for (var i = 0; i < count; i++)
            {
                var e = await org.Employ(await org.Person($"Решта{basis}{i}", "Тест"), unit, since, day);
                await fx.Exec($"update org.employment set exit_basis = '{basis}' where id = '{e.Id}'");
                exits.Add(e);
            }
        }
        await Exits(ua, 6, "kzpp-38");
        await Exits(ua, 6, "kzpp-40-1");
        await Exits(ua1, 3, "kzpp-38");
        await Exits(ub, 7, "kzpp-38");
        await Exits(ub, 8, "kzpp-40-1");
        await Exits(ur, 2, "kzpp-38");
        async Task Absent(StaffingUnit unit, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var e = await org.Employ(await org.Person($"Відсутній{i}", "Тест"), unit, since);
                await org.Absence(e, "sick_leave", day, day);
            }
        }
        await Absent(ua, 6);
        await Absent(ub, 9);
        await Absent(ur, 2);
        for (var i = 0; i < 10; i++) await org.Employ(await org.Person($"ПрацюєБ{i}", "Тест"), ub, since);
        await RunSnapshot(fx.Factory.Services);
        return new RestTree(org, r, a, b, a1, worker, exits);
    }

    private static bool Hidden(JsonNode cell, string comp) => cell["values"]![comp]!["suppressed"]!.GetValue<bool>();

    /// <summary>
    /// Блокер рев'ю B2: особи, прикріплені прямо до кореня області (поза клітинками розрізу), — клітинка «решта». Вона не показується, але бере участь
    /// у приховуванні: інакше «разом − Σ клітинок» відкриває 2 звільнення й 2 відсутніх кореня.
    /// </summary>
    [Fact]
    public async Task The_rest_outside_department_cells_cannot_be_recovered_from_total_minus_cells()
    {
        var t = await BuildRest();
        await using var _ = t.Org;
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, t.Root.Id));

        var turnover = await hrbp.GetJson($"{Api}/values?metric=turnover&cut=department");
        turnover["cells"]!.AsArray().Select(c => c!["key"]!.GetValue<string>()).ShouldBe([t.A.Id.ToString(), t.B.Id.ToString()], ignoreOrder: true);
        turnover["total"]!["values"]!["voluntary"]!["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        (Hidden(Cell(turnover, t.A.Id), "voluntary") || Hidden(Cell(turnover, t.B.Id), "voluntary"))
            .ShouldBeTrue("решта (2) прихована — ховається ще найменша видима клітинка стовпця");

        var absence = await hrbp.GetJson($"{Api}/values?metric=absence&cut=department");
        absence["total"]!["values"]!["rate"]!["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        Hidden(Cell(absence, t.A.Id), "rate").ShouldBeTrue("решта (2 відсутні) прихована — ховається найменша клітинка (A, 6)");
        Hidden(Cell(absence, t.B.Id), "rate").ShouldBeFalse();

        // Причини звільнення: у знімку поточного місяця всім звільненням цього дерева — «relocation».
        var ids = string.Join(",", t.Exits.Select(e => $"'{e.Id}'"));
        await fx.Exec($"update reports.employment_month set exit_reason = 'relocation' where month = '{MonthOf(Today()):yyyy-MM-dd}' and employment_id in ({ids})");
        var reasons = await hrbp.GetJson($"{Api}/values?metric=exit_reasons&cut=department");
        reasons["total"]!["values"]!["relocation"]!["suppressed"]!.GetValue<bool>().ShouldBeFalse();
        Hidden(Cell(reasons, t.B.Id), "relocation").ShouldBeTrue("A — 15, B — 15, решта — 2: ховаються обидві найменші");
        Hidden(Cell(reasons, t.A.Id), "relocation").ShouldBeTrue();

        // Частка відомих причин малої групи (A1: троє звільнених) — прихована.
        var a1 = await hrbp.GetJson($"{Api}/values?metric=exit_reasons&departmentId={t.A1.Id}");
        a1["total"]!["values"]!["known_share"]!["suppressed"]!.GetValue<bool>().ShouldBeTrue();
        var a = await hrbp.GetJson($"{Api}/values?metric=exit_reasons&departmentId={t.A.Id}");
        a["total"]!["values"]!["known_share"]!["value"]!.GetValue<decimal>().ShouldBe(100.0m);
    }

    /// <summary>
    /// M3: розріз за підрозділом через мапу (місяць, підрозділ) → клітинка дає ті самі числа, що й фільтр кожного підрозділу. M2: категорія з великої літери
    /// фільтрується в будь-якому регістрі, а значення з /dimensions працює як фільтр.
    /// </summary>
    [Fact]
    public async Task Department_cells_match_department_filters_and_category_filters_ignore_case()
    {
        var t = await BuildRest();
        await using var _ = t.Org;
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, t.Root.Id));

        foreach (var metric in new[] { "headcount", "headcount_avg", "fte", "staffing_rate" })
        {
            var byDept = await hrbp.GetJson($"{Api}/values?metric={metric}&cut=department&departmentId={t.Root.Id}");
            foreach (var d in new[] { t.A, t.B })
            {
                var filtered = await hrbp.GetJson($"{Api}/values?metric={metric}&departmentId={d.Id}");
                Cell(byDept, d.Id)["values"]!["value"]!["value"]!.GetValue<decimal>()
                    .ShouldBe(filtered["total"]!["values"]!["value"]!["value"]!.GetValue<decimal>(), $"{metric} {d.Name}");
            }
        }

        var b = (await hrbp.GetJson($"{Api}/values?metric=headcount&departmentId={t.B.Id}"))["total"]!["values"]!["value"]!["value"]!.GetValue<decimal>();
        b.ShouldBe(19m);
        foreach (var value in new[] { "Робітники", "робітники", "РОБІТНИКИ" })
            (await hrbp.GetJson($"{Api}/values?metric=headcount&category={Uri.EscapeDataString(value)}"))["total"]!["values"]!["value"]!["value"]!.GetValue<decimal>()
                .ShouldBe(b, value);
        var dims = await hrbp.GetJson($"{Api}/dimensions?kind=category&q={Uri.EscapeDataString("робіт")}");
        var category = dims.AsArray().Single(x => x!["label"]!.GetValue<string>() == "Робітники")!;
        var key = category["key"]!.GetValue<string>();
        (await hrbp.GetJson($"{Api}/values?metric=headcount&category={Uri.EscapeDataString(key)}"))["total"]!["values"]!["value"]!["value"]!.GetValue<decimal>().ShouldBe(b);
        var byCategory = await hrbp.GetJson($"{Api}/values?metric=headcount&cut=category");
        var cell = byCategory["cells"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == key)!;
        cell["label"]!.GetValue<string>().ShouldBe("Робітники");
        cell["values"]!["value"]!["value"]!.GetValue<decimal>().ShouldBe(b);
    }

    /// <summary>Огляд з підрозділом і підприємством: чужого підприємства — чутливі секції null (фільтр не відкидається мовчки), свого — є.</summary>
    [Fact]
    public async Task Summary_does_not_drop_the_enterprise_filter_of_sensitive_sections()
    {
        var t = await BuildRest();
        await using var _ = t.Org;
        await using var other = await OrgData.Create(fx);
        var foreign = await other.Dept("Решта Чужий");
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var mismatch = await hr.GetJson($"{Api}/summary?departmentId={t.A.Id}&enterpriseId={foreign.EnterpriseId}");
        mismatch["exits"].ShouldBeNull();
        mismatch["absence"].ShouldBeNull();
        var match = await hr.GetJson($"{Api}/summary?departmentId={t.A.Id}&enterpriseId={t.A.EnterpriseId}");
        match["exits"].ShouldNotBeNull();
        match["absence"].ShouldNotBeNull();

        // Фільтр підрозділу звіряється з розрізом рівня вище; ліміт клітинок стосується лише відповіді, тож багато підрозділів огляду не ламають.
        await Set("reports.max-cells", "1");
        var crowded = await hr.GetJson($"{Api}/summary?departmentId={t.A.Id}");
        crowded["exits"]!.ToJsonString().ShouldBe((await hr.GetJson($"{Api}/summary?departmentId={t.A.Id}&enterpriseId={t.A.EnterpriseId}"))["exits"]!.ToJsonString());
        (await hr.Get($"{Api}/values?metric=headcount&cut=department")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        await Set("reports.max-cells", "300");
    }

    /// <summary>M4: паралельні запити ручної перебудови — рівно один прийнято (частковий унікальний індекс building), решта 409.</summary>
    [Fact]
    public async Task Concurrent_manual_rebuilds_accept_exactly_one()
    {
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var month = Ym(MonthOf(Today()));
        // Попередня перебудова (інший тест) могла ще чекати диспетчера.
        for (var i = 0; i < 60 && await fx.Sql<long>("select count(*) from reports.snapshot_run where status = 'building'") > 0; i++)
        {
            await fx.Dispatch();
            await Task.Delay(500);
        }
        await hr.EnsureAntiforgery(); // токен ставиться раз: паралельні запити не повинні його перезаписувати
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => hr.Post($"{Api}/snapshots/{month}/rebuild", new { reason = "паралельно" })));
        responses.Count(r => r.StatusCode == HttpStatusCode.Accepted).ShouldBe(1);
        responses.Where(r => r.StatusCode != HttpStatusCode.Accepted).ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        (await fx.Sql<long>("select count(*) from reports.snapshot_run where status = 'building'")).ShouldBe(1);
        var runId = (await hr.Read<JsonNode>(responses.Single(r => r.StatusCode == HttpStatusCode.Accepted)))["runId"]!.GetValue<Guid>();
        string? status = null;
        for (var i = 0; i < 60 && status is null or "building"; i++)
        {
            await fx.Dispatch();
            status = await fx.Sql<string>($"select status from reports.snapshot_run where id = '{runId}'");
            if (status == "building") await Task.Delay(1000);
        }
        status.ShouldBe("open");
    }

    /// <summary>Завислий рядок building (процес упав) старший за 30 хв закривається нічним проходом як failed з кодом build_timeout.</summary>
    [Fact]
    public async Task A_stale_building_run_is_failed_by_the_nightly_sweep()
    {
        for (var i = 0; i < 60 && await fx.Sql<long>("select count(*) from reports.snapshot_run where status = 'building'") > 0; i++)
        {
            await fx.Dispatch();
            await Task.Delay(500);
        }
        var id = Guid.NewGuid();
        await fx.Exec($$"""
            insert into reports.snapshot_run (id, month, status, approximate, late_mapped, military_counted, started_at, rows, sources, trigger, created_at)
            values ('{{id}}', '2017-01-01', 'building', '{}', 0, false, now() - interval '31 minutes', '{}', '{}', 'manual', now())
            """);
        try
        {
            await RunSnapshot(fx.Factory.Services);
            (await fx.Sql<string>($"select status from reports.snapshot_run where id = '{id}'")).ShouldBe("failed");
            (await fx.Sql<string>($"select error_code from reports.snapshot_run where id = '{id}'")).ShouldBe("build_timeout");
        }
        finally { await fx.Exec($"delete from reports.snapshot_run where id = '{id}'"); }
    }

    private sealed class BusyJobs(params int[] results) : IReportsJobs
    {
        public int Calls { get; private set; }
        public Task<int> RunSnapshot(CancellationToken ct = default) => Task.FromResult(results[Math.Min(Calls++, results.Length - 1)]);
        public Task<int> RunRetention(CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> RunAlerts(CancellationToken ct = default) => Task.FromResult(0);
    }

    /// <summary>M4: нічний прохід не пропускає ніч, коли замок зайнятий, а повторює обмежену кількість разів.</summary>
    [Fact]
    public async Task The_nightly_job_retries_while_the_build_lock_is_busy()
    {
        var jobs = new BusyJobs(-1, -1, 4);
        (await worker::Hrm.Worker.Jobs.ReportsSnapshotJob.RunWithRetry(jobs, 6, TimeSpan.Zero, CancellationToken.None)).ShouldBe(4);
        jobs.Calls.ShouldBe(3);
        var always = new BusyJobs(-1);
        (await worker::Hrm.Worker.Jobs.ReportsSnapshotJob.RunWithRetry(always, 3, TimeSpan.Zero, CancellationToken.None)).ShouldBe(-1);
        always.Calls.ShouldBe(3);
        worker::Hrm.Worker.Jobs.ReportsSnapshotJob.Attempts.ShouldBeGreaterThan(1);
    }

    // ---------------- Доповнення каталогу (TDD hr-metrics-gaps) ----------------

    private static decimal? Num(JsonNode node, string comp) => node["values"]![comp]!["value"]?.GetValue<decimal>();

    /// <summary>
    /// Підрозділ «Багато»: 10 ставок, 12 людей (6 у тривалій відсутності) і 2 ставки з 4 людьми; «Мало»: 5 ставок, 3 людини, з них 2 у тривалій відсутності.
    /// «Третій» — 5 ставок і 5 тривало відсутніх, щоб додаткове приховування «Мало» не ховало «Багато».
    /// </summary>
    [Fact]
    public async Task Rates_of_absent_people_follow_the_absence_suppression()
    {
        await using var org = await OrgData.Create(fx);
        var root = await org.Dept("Ставки Корінь");
        var many = await org.Dept("Ставки Багато", root);
        var few = await org.Dept("Ставки Мало", root);
        var third = await org.Dept("Ставки Третій", root);
        var pos = await org.Position("Фахівець");
        var since = new DateOnly(2024, 1, 1);
        async Task Fill(Department d, decimal rate, int people, int absent)
        {
            var unit = await org.Unit(d, pos, rate);
            for (var i = 0; i < people; i++)
            {
                var e = await org.Employ(await org.Person($"Ставка{i}", "Тест"), unit, since);
                if (i < absent) await org.Absence(e, "sick_leave", Today().AddDays(-60), Today().AddDays(60));
            }
        }
        var function = $"fx{Guid.NewGuid():N}"[..12];
        await fx.Exec($"update org.position set function = '{function}', function_name = 'Вигадана {function}' where id = '{pos.Id}'");
        await Fill(many, 10, 12, 6);
        await Fill(many, 2, 4, 0);
        await Fill(few, 5, 3, 2);
        await Fill(third, 5, 5, 5);
        await RunSnapshot(fx.Factory.Services);

        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, root.Id));
        // Назва функції (Q-174) — підпис клітинки й фільтра; ключ лишається кодом.
        (await hrbp.GetJson($"{Api}/values?metric=staffing_rate&cut=function"))["cells"]!.AsArray().Select(c => (c!["key"]!.GetValue<string>(), c["label"]!.GetValue<string>()))
            .ShouldBe([(function, $"Вигадана {function}")]);
        (await hrbp.GetJson($"{Api}/dimensions?kind=function&q={Uri.EscapeDataString($"вигадана {function}")}")).AsArray().ShouldHaveSingleItem()!["key"]!.GetValue<string>().ShouldBe(function);
        var staffing = await hrbp.GetJson($"{Api}/values?metric=staffing_rate&cut=department&departmentId={root.Id}");
        var cell = Cell(staffing, many.Id);
        (Num(cell, "planned"), Num(cell, "filled"), Num(cell, "vacant"), Num(cell, "over_plan")).ShouldBe((12m, 12m, 0m, 4m));
        (Num(Cell(staffing, few.Id), "vacant"), Num(Cell(staffing, few.Id), "vacant_share")).ShouldBe((2m, 40.0m));

        var manyRates = (await hrbp.GetJson($"{Api}/values?metric=absent_rates&departmentId={many.Id}"))["total"]!;
        var manyLong = (await hrbp.GetJson($"{Api}/values?metric=absence&departmentId={many.Id}"))["total"]!;
        Hidden(manyRates, "held").ShouldBe(Hidden(manyLong, "long"));

        var rates = await hrbp.GetJson($"{Api}/values?metric=absent_rates&cut=department");
        var absence = await hrbp.GetJson($"{Api}/values?metric=absence&cut=department");
        foreach (var d in new[] { many, few, third })
            Hidden(Cell(rates, d.Id), "held").ShouldBe(Hidden(Cell(absence, d.Id), "long"), $"{d.Name}: ховається разом з absence.long");
        Hidden(Cell(rates, few.Id), "held").ShouldBeTrue("двоє — менше порога");
        Num(Cell(rates, few.Id), "held").ShouldBeNull();
        var total = rates["total"]!;
        Num(total, "held").ShouldBe(13m);
        total["values"]!.AsObject().Select(x => x.Key).ShouldBe(["held"], "заміщення разом із видимими ставками понад план відкрили б приховане");
        // Фільтр не відкриває того, що приховано в розрізі: інакше разом − сусіди = двоє з «Мало».
        foreach (var d in new[] { many, few, third })
            Hidden((await hrbp.GetJson($"{Api}/values?metric=absent_rates&departmentId={d.Id}"))["total"]!, "held").ShouldBe(Hidden(Cell(rates, d.Id), "held"), d.Name);

        var deficit = await hrbp.GetJson($"{Api}/values?metric=staffing_deficit&cut=department&departmentId={root.Id}");
        Num(Cell(deficit, few.Id), "months_below").ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(1m);
        Num(Cell(deficit, few.Id), "streak").ShouldNotBeNull().ShouldBeGreaterThanOrEqualTo(1m);
        (Num(Cell(deficit, many.Id), "months_below"), Num(Cell(deficit, many.Id), "streak")).ShouldBe((0m, 0m));

        var summary = await hrbp.GetJson($"{Api}/summary");
        summary["absentRates"]!["held"]!["value"]!.GetValue<decimal>().ShouldBe(13m);
        summary["workforce"]!["staffing_deficit"].ShouldNotBeNull();

        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, root.Id));
        foreach (var metric in new[] { "absent_rates", "tenure" })
            (await manager.Get($"{Api}/values?metric={metric}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden, metric);
        (await manager.GetJson($"{Api}/summary"))["absentRates"].ShouldBeNull();
    }

    /// <summary>
    /// Без справи Onboarding причин немає (частка 0), а вид плинності береться з підстави 1С. Стаж звільнених — з порогом. Фільтр підрозділу ховає те саме,
    /// що й розріз на рівень вище.
    /// </summary>
    [Fact]
    public async Task Leavers_tenure_is_averaged_and_a_department_filter_hides_what_the_parent_cut_hides()
    {
        var t = await BuildRest();
        await using var _ = t.Org;
        var hrbp = fx.ClientFor(await fx.CreateUser("hrbp", ScopeKind.Subtree, t.Root.Id));

        var reasons = (await hrbp.GetJson($"{Api}/values?metric=exit_reasons"))["total"]!;
        (Num(reasons, "exits"), Num(reasons, "known_share")).ShouldBe((32m, 0m));

        var tenure = await hrbp.GetJson($"{Api}/values?metric=tenure&cut=department");
        Num(tenure["total"]!, "leavers_years").ShouldBe(Math.Round((MonthOf(Today()).DayNumber - new DateOnly(2024, 1, 1).DayNumber) / 365.25m, 1, MidpointRounding.AwayFromZero));
        new[] { t.A, t.B }.Count(d => Hidden(Cell(tenure, d.Id), "leavers_years")).ShouldBeGreaterThanOrEqualTo(1, "двоє звільнених кореня — поза клітинками: разом − клітинки не повинне їх відкрити");
        Hidden((await hrbp.GetJson($"{Api}/values?metric=tenure&departmentId={t.A1.Id}"))["total"]!, "leavers_years").ShouldBeTrue("троє звільнених — менше порога");

        foreach (var (metric, comp) in new[] { ("tenure", "leavers_years"), ("absence", "rate"), ("turnover", "voluntary"), ("turnover", "involuntary"), ("exit_reasons", "known_share") })
        {
            var cut = await hrbp.GetJson($"{Api}/values?metric={metric}&cut=department");
            foreach (var d in new[] { t.A, t.B })
                if (Hidden(Cell(cut, d.Id), comp))
                    Hidden((await hrbp.GetJson($"{Api}/values?metric={metric}&departmentId={d.Id}"))["total"]!, comp).ShouldBeTrue($"{metric}.{comp}, {d.Name}");
        }

        var turnover = (await hrbp.GetJson($"{Api}/values?metric=turnover"))["total"]!;
        Num(turnover, "exits").ShouldBe(32m);
        Num(turnover, "total").ShouldNotBeNull().ShouldBeInRange(
            100m * 32m / (Num(turnover, "avg_headcount")!.Value + 0.05m) - 0.1m, 100m * 32m / (Num(turnover, "avg_headcount")!.Value - 0.05m) + 0.1m);
        var catalog = await hrbp.GetJson($"{Api}/catalog");
        catalog["metrics"]!.AsArray().Single(m => m!["code"]!.GetValue<string>() == "early_turnover")!["components"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["rate", "rate_long"]);
        (catalog["earlyLeaveDaysLong"]!.GetValue<int>(), catalog["militaryQuotaPct"]!.GetValue<int>()).ShouldBe((183, 50));
    }

    /// <summary>Квота бронювання — з показаних лічильників: прихований лічильник ховає обидві складові.</summary>
    [Fact]
    public async Task Reserve_quota_is_hidden_together_with_its_counters()
    {
        var t = await Build();
        await using var _ = t.Org;
        var client = fx.ClientFor(await fx.CreateUser("military_lead", ScopeKind.Enterprise, t.Root.Id));
        async Task<JsonNode> With(int liable, int reserved)
        {
            await fx.Exec("insert into reports.military_month (month, enterprise_id, liable, reserved, reserved_ending60, mobilized, demobilized_active) " +
                          $"values ('{MonthOf(Today()):yyyy-MM-dd}', '{t.Root.EnterpriseId}', {liable}, {reserved}, 0, 0, 0) " +
                          "on conflict (month, enterprise_id) do update set liable = excluded.liable, reserved = excluded.reserved");
            return (await client.GetJson($"{Api}/values?metric=military&cut=enterprise"))["total"]!;
        }
        var shown = await With(41, 12);
        (Num(shown, "quota_used"), Num(shown, "quota_left")).ShouldBe((29.3m, 8m));
        var hidden = await With(41, 3);
        Hidden(hidden, "reserved").ShouldBeTrue();
        (Hidden(hidden, "quota_used"), Hidden(hidden, "quota_left")).ShouldBe((true, true));
        (Num(hidden, "quota_used"), Num(hidden, "quota_left")).ShouldBe((null, null));
    }

    /// <summary>Своя квота підприємства (Q-323): порожньо — діє спільна; чуже підприємство — 404, без дозволу — 403, вимкнений тогл — 404; зміна — у журналі.</summary>
    [Fact]
    public async Task An_enterprise_can_have_its_own_reserve_quota()
    {
        var t = await Build();
        await using var _ = t.Org;
        await using var foreign = await OrgData.Create(fx);
        var other = await foreign.Dept("Квоти Чужий");
        await fx.Exec("insert into reports.military_month (month, enterprise_id, liable, reserved, reserved_ending60, mobilized, demobilized_active) " +
                      $"values ('{MonthOf(Today()):yyyy-MM-dd}', '{t.Root.EnterpriseId}', 41, 12, 0, 0, 0) " +
                      "on conflict (month, enterprise_id) do update set liable = excluded.liable, reserved = excluded.reserved");
        var lead = fx.ClientFor(await fx.CreateUser("military_lead", ScopeKind.Enterprise, t.Root.Id));
        async Task<JsonNode> Values() => (await lead.GetJson($"{Api}/values?metric=military&cut=enterprise"))["total"]!;
        (Num(await Values(), "quota_left"), Num(await Values(), "quota_pct")).ShouldBe((8m, 50m));

        var admin = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Enterprise, t.Root.Id));
        var url = $"{Api}/military-quotas/{t.Root.EnterpriseId}";
        var list = await admin.GetJson($"{Api}/military-quotas");
        list["commonPercent"]!.GetValue<int>().ShouldBe(50);
        list["items"]!.AsArray().ShouldHaveSingleItem()!["percent"].ShouldBeNull();
        (await admin.Put(url, new { percent = 75 })).StatusCode.ShouldBe(HttpStatusCode.OK);
        (Num(await Values(), "quota_left"), Num(await Values(), "quota_pct")).ShouldBe((18m, 75m));
        (await admin.Put(url, new { percent = 101 })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await admin.Put($"{Api}/military-quotas/{other.EnterpriseId}", new { percent = 60 })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await lead.Put(url, new { percent = 60 })).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        await fx.Exec("update settings.feature_toggle set enabled = false where key = 'reports.military'");
        try { (await admin.Get($"{Api}/military-quotas")).StatusCode.ShouldBe(HttpStatusCode.NotFound); }
        finally { await fx.Exec("update settings.feature_toggle set enabled = true where key = 'reports.military'"); }

        (await admin.Put(url, new { percent = (int?)null })).StatusCode.ShouldBe(HttpStatusCode.OK);
        Num(await Values(), "quota_left").ShouldBe(8m);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where entity_type ilike '%MilitaryQuota%'")).ShouldBeGreaterThanOrEqualTo(2);
    }
}
