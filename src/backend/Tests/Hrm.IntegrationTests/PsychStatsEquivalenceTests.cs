using System.Text.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>
/// Вигадані рядки консультацій одного підприємства за 2025 рік (TDD candidate-assessments, критерій 15): кілька місяців і кварталів,
/// клітинки нижче порогу, прихований місяць і квартал. Id фіксовані, щоб відповідь <c>GET /psych/stats</c> була відтворюваною.
/// </summary>
public static class PsychStatsEquivalenceFixture
{
    public static readonly Guid Enterprise = Guid.Parse("5e0a7c11-0000-4000-8000-00000000e001");
    public const string EnterpriseName = "Вигадане підприємство статистики";

    public static Guid Client(int n) => Guid.Parse($"5e0a7c11-0000-4000-8000-0000000c{n:D4}");

    public static Guid Row(int n) => Guid.Parse($"5e0a7c11-0000-4000-8000-0000000d{n:D4}");

    /// <summary>(клієнт, дата, тип звернення, формат, категорія, тематика).</summary>
    public static readonly (int Client, DateOnly HeldOn, string Visit, string Format, string Category, string? Topic)[] Rows =
    [
        .. Enumerable.Range(1, 5).Select(c => (c, new DateOnly(2025, 1, 10 + c), "primary", "in_person", "employee", (string?)"stress")),
        (6, new DateOnly(2025, 1, 20), "primary", "phone", "veteran", "anxiety"),
        .. Enumerable.Range(1, 5).Select(c => (c, new DateOnly(2025, 2, 3 + c), "repeat", "online", "employee", (string?)"stress")),
        (7, new DateOnly(2025, 2, 17), "primary", "online", "employee", "burnout"),
        .. Enumerable.Range(8, 4).Select(c => (c, new DateOnly(2025, 3, c), "primary", "in_person", "employee", (string?)"other")),
        (12, new DateOnly(2025, 3, 20), "primary", "in_person", "employee", null),
        .. Enumerable.Range(1, 6).Select(c => (c, new DateOnly(2025, 5, 5 + c), "repeat", "in_person", "employee", (string?)"relations")),
        (10, new DateOnly(2025, 5, 20), "primary", "phone", "employee", "loss"),
        .. Enumerable.Range(11, 4).Select(c => (c, new DateOnly(2025, 8, c), "primary", "online", "employee", (string?)"adaptation")),
        (15, new DateOnly(2025, 8, 25), "primary", "online", "veteran", "adaptation")
    ];

    public static readonly (string Name, string Query)[] Queries =
    [
        ("month-2025-02", "period=month&from=2025-02-01"),
        ("month-2025-03", "period=month&from=2025-03-01"),
        ("quarter-2025-q1", "period=quarter&from=2025-01-01"),
        ("quarter-2025-q2", "period=quarter&from=2025-04-01"),
        ("year-2025", "period=year&from=2025-01-01")
    ];

    public static string Cleanup() => $"""
        delete from psych.consultation where enterprise_id = '{Enterprise}';
        delete from psych.client where id in ({string.Join(',', Enumerable.Range(1, 15).Select(n => $"'{Client(n)}'"))});
        delete from org.enterprise where id = '{Enterprise}';
        """;

    public static string Seed(Guid staffId)
    {
        var clients = string.Join(",\n", Enumerable.Range(1, 15).Select(n =>
            $"('{Client(n)}', 'test', 'test', 'test', '{Enterprise}', 'employee', 1, '2025-01-01T00:00:00Z', 'psychologist', '2025-01-01T00:00:00Z')"));
        var rows = string.Join(",\n", Rows.Select((r, i) =>
            $"('{Row(i + 1)}', '{Client(r.Client)}', '{staffId}', '{r.HeldOn:yyyy-MM-dd}', '{r.HeldOn:yyyy-MM-dd}T09:00:00Z', '{r.Format}', '{r.Visit}', '{r.Category}', {(r.Topic is null ? "null" : $"'{r.Topic}'")}, 'final', '{Enterprise}', '2025-01-01T00:00:00Z')"));
        return $"""
            insert into org.enterprise (id, name, source, ext_ref, created_at) values ('{Enterprise}', '{EnterpriseName}', 'test:psych', '{Enterprise:N}', now());
            insert into psych.client (id, identity_protected, name_protected, org_snapshot_protected, enterprise_id, category, consent_version, consent_at, consent_source, created_at) values
            {clients};
            insert into psych.consultation (id, client_id, staff_id, held_on, starts_at, format, visit_type, category, topic_code, status, enterprise_id, created_at) values
            {rows};
            insert into psych.consultation_topic (consultation_id, topic_code)
              select id, topic_code from psych.consultation where enterprise_id = '{Enterprise}' and topic_code is not null;
            """;
    }

    /// <summary>Канонічний JSON: властивості за абеткою, масиви — за канонічним текстом елементів (порядок рядків БД не впливає).</summary>
    public static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Canonical(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Canonical).OrderBy(x => x?.ToJsonString(), StringComparer.Ordinal).ToArray()),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString())
    };
}

/// <summary>
/// Перехід агрегатів Psychology на платформний <c>SmallCellSuppression</c> не змінює відповідь <c>GET /psych/stats</c>: знімок
/// <c>Snapshots/psych-stats-equivalence.json</c> знято на коді до переходу (перший коміт PR 1 зрізу 2). 2026-12-22 знімок свідомо
/// змінено (R-PS, PR 1): приховано теми, для яких група «без теми» мала чи виводиться відніманням періодів; PR 3: квартал і рік не
/// відкривають клітинку, приховану в місяці лише додатково (поруч з малою), а додатково ховається та, якої не складають видимі місяці.
/// </summary>
[Collection("hrm")]
public class PsychStatsEquivalenceTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);

    [Fact]
    public async Task Stats_response_equals_the_snapshot_taken_before_the_switch_to_platform_suppression()
    {
        var p = await _psych.NewPsychologist();
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        await fx.Exec(PsychStatsEquivalenceFixture.Cleanup());
        await fx.Exec(PsychStatsEquivalenceFixture.Seed(p.StaffId));
        try
        {
            var actual = new JsonObject();
            foreach (var (name, query) in PsychStatsEquivalenceFixture.Queries)
            {
                var response = await hr.Get($"{PsychHarness.Base}/stats?{query}");
                response.EnsureSuccessStatusCode();
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
                var mine = body["enterprises"]!.AsArray().Single(e => e!["enterpriseId"]!.GetValue<Guid>() == PsychStatsEquivalenceFixture.Enterprise)!;
                actual[name] = new JsonObject
                {
                    ["period"] = body["period"]!.DeepClone(), ["from"] = body["from"]!.DeepClone(), ["to"] = body["to"]!.DeepClone(),
                    ["minGroup"] = body["minGroup"]!.DeepClone(), ["enterprise"] = mine.DeepClone()
                };
            }
            var canonical = PsychStatsEquivalenceFixture.Canonical(actual)!.ToJsonString(
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (Environment.GetEnvironmentVariable("PSYCH_STATS_SNAPSHOT_OUT") is { Length: > 0 } output)
            {
                await File.WriteAllTextAsync(output, canonical + "\n");
                return;
            }
            var expected = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Snapshots", "psych-stats-equivalence.json"));
            canonical.ShouldBe(expected.TrimEnd('\n'));
        }
        finally
        {
            await fx.Exec(PsychStatsEquivalenceFixture.Cleanup());
        }
    }
}
