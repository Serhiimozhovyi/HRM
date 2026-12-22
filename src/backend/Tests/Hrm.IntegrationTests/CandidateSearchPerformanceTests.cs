using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Hrm.IntegrationTests;

/// <summary>
/// Продуктивність пошуку кандидатів на 10 000 кандидатах і 30 000 наймах (TDD «API для інтерфейсу найму»). Окремий запуск:
/// <c>dotnet test --project Tests/Hrm.IntegrationTests --filter-trait "Category=Performance"</c>.
/// Дані сідяться параметризованим SQL з generate_series (лише вигадані ПІБ і контакти) і видаляються після тесту.
/// </summary>
[Collection("hrm")]
[Trait("Category", "Performance")]
public class CandidateSearchPerformanceTests(HrmFixture fx, ITestOutputHelper output)
{
    private const int Candidates = 10_000;
    private const int Repeats = 20;
    private const int WarmUps = 3;

    private static readonly string[] SurnamesCyr = ["Ковальчук", "Шевченко", "Бондаренко", "Мельник", "Коваленко", "Ткачук", "Кравчук", "Олійник", "Лисенко", "Мороз"];
    private static readonly string[] SurnamesLat = ["kovalchuk", "shevchenko", "bondarenko", "melnyk", "kovalenko", "tkachuk", "kravchuk", "oliynyk", "lysenko", "moroz"];
    private static readonly string[] FirstCyr = ["Олена", "Іван", "Марія", "Андрій", "Наталія", "Петро", "Оксана", "Сергій", "Тетяна", "Дмитро"];
    private static readonly string[] FirstLat = ["olena", "ivan", "mariia", "andrii", "nataliia", "petro", "oksana", "serhii", "tetiana", "dmytro"];

    private async Task<NpgsqlConnection> Open()
    {
        var connection = new NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task Run(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, connection) { CommandTimeout = 120 };
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task Seed(NpgsqlConnection c, Guid marker, Guid[] departments)
    {
        (string, object)[] common = [("marker", marker)];
        // 40 заявок і вакансій у 4 підрозділах (по 10).
        await Run(c, """
            insert into recruit.requisition (id, status, staffing_unit_id, department_id, position_name, department_name, headcount, fields, version, submit_count, created_at, created_by)
            select md5(@marker::text || ':req:' || n)::uuid, 'Approved', gen_random_uuid(), (@departments)[(n % 4) + 1], 'Тестова посада ' || n, 'Підрозділ ' || (n % 4), 5, '{}'::jsonb, 1, 1, now(), @marker
            from generate_series(0, 39) n
            """, ("marker", marker), ("departments", departments));
        await Run(c, """
            insert into recruit.vacancy (id, requisition_id, department_id, title, department_name, openings, status, opened_at, created_at, created_by)
            select md5(@marker::text || ':vac:' || n)::uuid, md5(@marker::text || ':req:' || n)::uuid, (@departments)[(n % 4) + 1], 'Тестова посада ' || n, 'Підрозділ ' || (n % 4),
                   5, 'open', now() - interval '30 days', now(), @marker
            from generate_series(0, 39) n
            """, ("marker", marker), ("departments", departments));
        // 10 000 кандидатів: вигадані ПІБ, email і телефони.
        await Run(c, """
            insert into recruit.candidate (id, full_name, email, phones, city, source_id, consent_given_on, created_at, created_by)
            select md5(@marker::text || ':cand:' || n)::uuid,
                   (@sc)[(n % 10) + 1] || ' ' || (@fc)[((n / 10) % 10) + 1], 'perf' || n || '.' || left(@marker::text, 8) || '@example.test',
                   array['38050' || lpad(n::text, 7, '0')], case when n % 3 = 0 then 'Київ' when n % 3 = 1 then 'Львів' else 'Одеса' end,
                   (select id from recruit.candidate_source order by code limit 1 offset (n % 3)), date '2026-12-01',
                   now() - (n % 90) * interval '1 day' - (n % 1440) * interval '1 minute', @marker
            from generate_series(0, 9999) n
            """, ("marker", marker), ("sc", SurnamesCyr), ("fc", FirstCyr));
        await Run(c, """
            insert into recruit.candidate_identity (id, candidate_id, kind, value, created_at, created_by)
            select gen_random_uuid(), md5(@marker::text || ':cand:' || n)::uuid, case when k.kind like 'name%' then 'name' else k.kind end,
                   case k.kind when 'email' then 'perf' || n || '.' || left(@marker::text, 8) || '@example.test'
                               when 'phone' then '38050' || lpad(n::text, 7, '0')
                               when 'name1' then (@sl)[(n % 10) + 1] || ' ' || (@fl)[((n / 10) % 10) + 1]
                               else (@fl)[((n / 10) % 10) + 1] || ' ' || (@sl)[(n % 10) + 1] end,
                   now(), @marker
            from generate_series(0, 9999) n cross join (values ('email'), ('phone'), ('name1'), ('name2')) k(kind)
            """, ("marker", marker), ("sl", SurnamesLat), ("fl", FirstLat));
        // 30 000 наймів: по три на кандидата, різні вакансії; різні етапи, прострочення й рекрутери.
        await Run(c, """
            with stages as (select array_agg(code order by sort_order) as codes from recruit.pipeline_stage where not is_terminal)
            insert into recruit.application (id, candidate_id, vacancy_id, department_id, stage_code, stage_entered_at, sla_due_at, status, recruiter_id, created_at, created_by)
            select md5(@marker::text || ':app:' || n || ':' || k)::uuid, md5(@marker::text || ':cand:' || n)::uuid, md5(@marker::text || ':vac:' || ((n + k * 13) % 40))::uuid,
                   (@departments)[(((n + k * 13) % 40) % 4) + 1], (select codes[((n + k) % array_length(codes, 1)) + 1] from stages),
                   now() - interval '3 days', case when (n + k) % 4 = 0 then now() - interval '1 day' when (n + k) % 4 = 1 then now() + interval '2 days' else null end,
                   case when (n + k) % 10 = 0 then 'Rejected' else 'Active' end, (@recruiters)[((n + k) % 3) + 1], now(), @marker
            from generate_series(0, 9999) n cross join generate_series(0, 2) k
            """, ("marker", marker), ("departments", departments),
            ("recruiters", new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() }));
        await Run(c, "analyze recruit.candidate; analyze recruit.candidate_identity; analyze recruit.application; analyze recruit.vacancy;");
    }

    private async Task Cleanup(NpgsqlConnection c, Guid marker, string tag)
    {
        await Run(c, "delete from recruit.saved_view where name like @pattern", ("pattern", $"Перф % {tag}"));
        foreach (var table in new[] { "application", "candidate_identity", "candidate", "vacancy", "requisition" })
            await Run(c, $"delete from recruit.{table} where created_by = @marker", ("marker", marker));
    }

    private static double P95(List<double> samples) => samples.Order().ElementAt((int)Math.Ceiling(samples.Count * 0.95) - 1);

    private async Task<double> Measure(string name, string who, Func<Task<HttpResponseMessage>> call)
    {
        for (var i = 0; i < WarmUps; i++) (await call()).EnsureSuccessStatusCode();
        var samples = new List<double>();
        for (var i = 0; i < Repeats; i++)
        {
            var watch = Stopwatch.StartNew();
            var response = await call();
            watch.Stop();
            response.IsSuccessStatusCode.ShouldBeTrue($"{name}/{who}: {await response.Content.ReadAsStringAsync()}");
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        var p95 = P95(samples);
        output.WriteLine($"{name,-44} {who,-10} p50={samples.Order().ElementAt(Repeats / 2),7:F1} мс  p95={p95,7:F1} мс  max={samples.Max(),7:F1} мс");
        return p95;
    }

    /// <summary>
    /// SQL, який EF Core справді відправив під час виклику (подія діагностики CommandExecuted), з параметрами. План знімається саме з
    /// нього, а не з рукописного запиту: регресія плану в згенерованому SQL інакше лишилась би непомітною.
    /// </summary>
    private sealed class EfCommandCapture : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly IDisposable _subscription;
        private readonly List<IDisposable> _listeners = [];
        public List<NpgsqlCommand> Commands { get; } = [];
        public bool Enabled { get; set; }

        public EfCommandCapture() => _subscription = DiagnosticListener.AllListeners.Subscribe(this);

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == DbLoggerCategory.Name) lock (_listeners) _listeners.Add(listener.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> e)
        {
            if (!Enabled || e.Key != RelationalEventId.CommandExecuted.Name || e.Value is not CommandExecutedEventData data) return;
            if (data.Command is not NpgsqlCommand command || !command.CommandText.Contains("recruit.", StringComparison.Ordinal)) return;
            var copy = new NpgsqlCommand(command.CommandText);
            foreach (NpgsqlParameter p in command.Parameters) copy.Parameters.Add(p.Clone());
            lock (Commands) Commands.Add(copy);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            _subscription.Dispose();
            lock (_listeners) foreach (var l in _listeners) l.Dispose();
        }
    }

    /// <summary>Знімає SQL одного виклику API і пише <c>EXPLAIN (ANALYZE, BUFFERS)</c> кожного запиту пошуку.</summary>
    private async Task ExplainCall(NpgsqlConnection c, EfCommandCapture capture, string title, Func<Task<HttpResponseMessage>> call)
    {
        lock (capture.Commands) capture.Commands.Clear();
        capture.Enabled = true;
        (await call()).EnsureSuccessStatusCode();
        capture.Enabled = false;
        List<NpgsqlCommand> commands;
        lock (capture.Commands) commands = [.. capture.Commands];
        commands.ShouldNotBeEmpty(title);
        var n = 0;
        foreach (var command in commands.Where(x => x.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)))
        {
            var text = new StringBuilder();
            await using var explain = new NpgsqlCommand("explain (analyze, buffers) " + command.CommandText, c);
            foreach (NpgsqlParameter p in command.Parameters) explain.Parameters.Add(p.Clone());
            await using (var reader = await explain.ExecuteReaderAsync())
                while (await reader.ReadAsync()) text.AppendLine(reader.GetString(0));
            output.WriteLine($"--- EXPLAIN (ANALYZE, BUFFERS): {title}, запит {++n}\n{command.CommandText}\n{text}");
        }
    }

    [Fact]
    public async Task Search_stays_within_the_p95_limits_on_10k_candidates_and_30k_applications()
    {
        var s = await Slice1Scenario.Create(fx);
        var marker = Guid.NewGuid();
        var departments = new[] { s.Org.East, s.Org.West, s.Org.Hr, s.Org.Sales };
        await using var c = await Open();
        var watch = Stopwatch.StartNew();
        try
        {
            await Seed(c, marker, departments);
            output.WriteLine($"Сід: {watch.Elapsed.TotalSeconds:F1} с");
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where created_by = '{marker}'")).ShouldBe(Candidates * 3);

            var vacancy = await fx.Sql<Guid>($"select id as \"Value\" from recruit.vacancy where created_by = '{marker}' and department_id = '{s.Org.East}' order by id limit 1");
            // Десять видів: п'ять системних і п'ять особистих.
            foreach (var client in new[] { s.RecruiterEast, s.Hr })
                for (var i = 0; i < 5; i++)
                    (await client.Post(SearchApi.Api + "/candidate-views", new { name = $"Перф {i} {s.Tag}", filter = new { stages = new[] { "screening" }, cities = new[] { "Київ" } } }))
                        .EnsureSuccessStatusCode();

            // Запити не порожні (інакше вимір нічого не каже): збіги за ПІБ і телефоном є в обох областях.
            foreach (var probe in new[] { s.RecruiterEast, s.Hr })
                foreach (var q in new[] { "ков", "000123" })
                    (await probe.Search(new { q, include = new[] { "total" } }))["total"]!.GetValue<int>().ShouldBeGreaterThan(0, q);

            var limits = new List<(string Name, string Who, double P95, double Limit)>();
            foreach (var (who, client) in new[] { ("scope", s.RecruiterEast), ("all", s.Hr) })
            {
                Task<HttpResponseMessage> Search(object body) => client.Post($"{SearchApi.Api}/candidates/search", body);
                limits.Add(("1 перша сторінка з total і фасетами", who, await Measure("1 перша сторінка з total і фасетами", who,
                    () => Search(new { include = new[] { "total", "facets" } })), 500));
                limits.Add(("2 етап + вакансія", who, await Measure("2 етап + вакансія", who,
                    () => Search(new { filter = new { stages = new[] { "screening" }, vacancyIds = new[] { vacancy } }, include = new[] { "total", "facets" } })), 500));
                limits.Add(("3 q з 3 літер ПІБ", who, await Measure("3 q з 3 літер ПІБ", who, () => Search(new { q = "ков", include = new[] { "total" } })), 500));
                limits.Add(("4 q з 6 цифр телефону", who, await Measure("4 q з 6 цифр телефону", who, () => Search(new { q = "000123", include = new[] { "total" } })), 500));
                limits.Add(("5a сортування nextDueAt, сторінка 20", who, await Measure("5a сортування nextDueAt, сторінка 20", who,
                    () => Search(new { sort = new { field = "nextDueAt", dir = "asc" }, limit = 20 })), 500));
                limits.Add(("5b сортування fullName, сторінка 20", who, await Measure("5b сортування fullName, сторінка 20", who,
                    () => Search(new { sort = new { field = "fullName", dir = "asc" }, limit = 20 })), 500));
                limits.Add(("6 списки видів з лічильниками (10 видів)", who, await Measure("6 списки видів з лічильниками (10 видів)", who,
                    () => client.Get($"{SearchApi.Api}/candidate-views?counts=true")), 1000));
            }

            using (var capture = new EfCommandCapture())
            {
                Task<HttpResponseMessage> Scoped(object body) => s.RecruiterEast.Post($"{SearchApi.Api}/candidates/search", body);
                await ExplainCall(c, capture, "1 перша сторінка з total і фасетами (scope)", () => Scoped(new { include = new[] { "total", "facets" } }));
                await ExplainCall(c, capture, "3 q з 3 літер ПІБ (scope)", () => Scoped(new { q = "ков", include = new[] { "total" } }));
                await ExplainCall(c, capture, "4 q з 6 цифр телефону (scope)", () => Scoped(new { q = "000123", include = new[] { "total" } }));
                await ExplainCall(c, capture, "5b сортування fullName, наступна сторінка (scope)", async () =>
                {
                    var page = await s.RecruiterEast.Search(new { sort = new { field = "fullName", dir = "asc" }, limit = 20 });
                    return await Scoped(new { sort = new { field = "fullName", dir = "asc" }, limit = 20, cursor = page["nextCursor"]!.GetValue<string>() });
                });
            }

            foreach (var (name, who, p95, limit) in limits) p95.ShouldBeLessThanOrEqualTo(limit, $"{name} ({who})");
        }
        finally
        {
            await Cleanup(c, marker, s.Tag);
        }
    }
}
