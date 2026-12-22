using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Кілька тем консультації (TDD reporting-export, PR 1; БВ-17, Q-312). Усі дані вигадані.</summary>
[Collection("hrm")]
public class PsychTopicsTests(HrmFixture fx)
{
    private readonly PsychHarness _psych = new(fx);
    private const string B = PsychHarness.Base;

    private static string[] Codes(JsonNode node) => node["topicCodes"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();

    private static async Task<JsonNode> Card(PsychUser p, Guid id) =>
        (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations/{id}")))["consultation"]!;

    private static async Task<HttpResponseMessage> Save(PsychUser p, Guid id, object topics)
    {
        var version = (await Card(p, id))["version"]!.GetValue<uint>();
        return await p.Client.Put($"{B}/consultations/{id}", topics switch
        {
            string[] codes => new { topicCodes = codes, version },
            _ => (object)new { topicCode = (string)topics, version }
        });
    }

    [Fact]
    public async Task Classifier_has_13_active_topics_of_the_spec_and_keeps_old_ones_inactive()
    {
        var p = await _psych.NewPsychologist();
        var topics = (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/topics"))).AsArray();
        var active = topics.Where(t => t!["active"]!.GetValue<bool>()).Select(t => t!["code"]!.GetValue<string>()).ToList();
        active.Count.ShouldBe(13);
        active.First().ShouldBe("emotional_state");
        active.Last().ShouldBe("other");
        topics.Where(t => !t!["active"]!.GetValue<bool>()).Select(t => t!["code"]!.GetValue<string>()).ShouldBe(["relations", "adaptation", "anxiety"], ignoreOrder: true);
    }

    [Fact]
    public async Task Card_keeps_several_topics_filters_by_any_of_them_and_detects_stale_versions()
    {
        var p = await _psych.NewPsychologist();
        var card = await _psych.ManualConsultation(p, "Тематенко Вигаданий", null, finalize: false);
        var before = (await Card(p, card))["version"]!.GetValue<uint>();

        var saved = await p.Client.Read<JsonNode>(await Save(p, card, new[] { "stress", "loss", "burnout", "stress" }));
        Codes(saved).ShouldBe(["stress", "burnout", "loss"]);
        saved["topicCode"]!.GetValue<string>().ShouldBe("stress");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from psych.consultation_topic where consultation_id = '{card}'")).ShouldBe(3);

        foreach (var topic in new[] { "loss", "burnout" })
            (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations?topic={topic}&staffId={p.StaffId}"))).AsArray()
                .Select(r => r!["id"]!.GetValue<Guid>()).ShouldBe([card]);
        (await p.Client.Read<JsonNode>(await p.Client.Get($"{B}/consultations?topic=motivation&staffId={p.StaffId}"))).AsArray().Count.ShouldBe(0);

        // Перша тема та сама, змінилися лише інші: версія картки однаково росте, застаріла — 409, у change_log є запис.
        var version = saved["version"]!.GetValue<uint>();
        version.ShouldNotBe(before);
        var log = $"select count(*)::int as \"Value\" from psych.change_log where entity_id = '{card}' and action = 'update'";
        var updates = await fx.Sql<int>(log);
        var second = await p.Client.Read<JsonNode>(await p.Client.Put($"{B}/consultations/{card}", new { topicCodes = new[] { "stress", "conflicts" }, version }));
        Codes(second).ShouldBe(["stress", "conflicts"]);
        second["version"]!.GetValue<uint>().ShouldNotBe(version);
        (await fx.Sql<int>(log)).ShouldBe(updates + 1);
        (await fx.Sql<string>($"select string_agg(changes::text, ' ') as \"Value\" from psych.change_log where entity_id = '{card}'")).ShouldNotContain("conflicts");
        (await p.Client.Put($"{B}/consultations/{card}", new { topicCodes = new[] { "stress", "loss" }, version })).StatusCode.ShouldBe(HttpStatusCode.Conflict);
        Codes(await Card(p, card)).ShouldBe(["stress", "conflicts"]);
    }

    [Fact]
    public async Task Old_client_with_a_single_topic_does_not_drop_the_others()
    {
        var p = await _psych.NewPsychologist();
        var card = await _psych.ManualConsultation(p, "Тематенко Старий", null, finalize: false);
        (await Save(p, card, new[] { "stress", "loss" })).StatusCode.ShouldBe(HttpStatusCode.OK);
        Codes(await p.Client.Read<JsonNode>(await Save(p, card, "stress"))).ShouldBe(["stress", "loss"]);
        Codes(await p.Client.Read<JsonNode>(await Save(p, card, "burnout"))).ShouldBe(["burnout"]);
    }

    [Fact]
    public async Task Topic_count_unknown_and_inactive_codes_are_rejected_but_a_saved_inactive_topic_stays()
    {
        var p = await _psych.NewPsychologist();
        var card = await _psych.ManualConsultation(p, "Тематенко Межовий", null, finalize: false);

        async Task Rejected(string[] codes, HttpStatusCode status, string code)
        {
            var response = await Save(p, card, codes);
            response.StatusCode.ShouldBe(status);
            (await response.Code()).ShouldBe(code);
        }
        await Rejected([], HttpStatusCode.BadRequest, "topics_count");
        await Rejected(["stress", "burnout", "loss", "other", "conflicts", "motivation"], HttpStatusCode.BadRequest, "topics_count");
        await Rejected(["немає-такої"], HttpStatusCode.BadRequest, "topic_unknown");
        await Rejected(["stress", "anxiety"], HttpStatusCode.UnprocessableEntity, "topic_inactive");
        (await Save(p, card, new[] { "stress", "burnout", "loss", "other", "conflicts" })).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Стара картка з темою, яку вже деактивовано: тему можна лишити поруч із новою.
        var old = await _psych.ManualConsultation(p, "Тематенко Давній", null, finalize: false);
        await fx.Exec($"insert into psych.consultation_topic (consultation_id, topic_code) values ('{old}', 'anxiety')");
        Codes(await p.Client.Read<JsonNode>(await Save(p, old, new[] { "anxiety", "stress" }))).ShouldBe(["stress", "anxiety"], ignoreOrder: true);
    }

    [Fact]
    public async Task Stats_count_a_consultation_once_and_hide_small_topics()
    {
        // stress — 6 клієнтів, burnout — 5, loss — 4 (нижче порогу).
        var mine = await StatsFor(i => i switch { < 4 => ["stress", "burnout", "loss"], 4 => ["stress", "burnout"], _ => ["stress"] }, 6);
        mine["consultations"]!.GetValue<int>().ShouldBe(6);
        mine["uniqueClients"]!.GetValue<int>().ShouldBe(6);
        Shares(mine).ShouldBe(new Dictionary<string, double> { ["stress"] = 1.0 });
    }

    [Theory]
    [InlineData("month")]
    [InlineData("quarter")]
    public async Task Stats_hide_a_topic_when_the_group_without_it_is_small(string period)
    {
        // Жодної малої теми: stress — усі 6, burnout — 5. Частка burnout відкрила б, що без нього рівно один клієнт.
        Shares(await StatsFor(i => i < 5 ? ["stress", "burnout"] : ["stress"], 6, period)).Keys.ShouldBe(["stress"]);
        // Група без burnout — 5 клієнтів: показувати можна.
        Shares(await StatsFor(i => i < 5 ? ["stress", "burnout"] : ["stress"], 10, period)).ShouldBe(new Dictionary<string, double> { ["stress"] = 1.0, ["burnout"] = 0.5 });
    }

    private static Dictionary<string, double> Shares(JsonNode enterprise) =>
        enterprise["topics"]!.AsArray().ToDictionary(t => t!["code"]!.GetValue<string>(), t => t!["share"]!.GetValue<double>());

    private async Task<JsonNode> StatsFor(Func<int, string[]> topics, int clients, string period = "month")
    {
        var p = await _psych.NewPsychologist();
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var enterprise = Guid.NewGuid();
        await fx.Exec($"insert into org.enterprise (id, name, source, ext_ref, created_at) values ('{enterprise}', 'Вигадане підприємство тем', 'test:psych', '{enterprise:N}', now())");
        for (var i = 0; i < clients; i++)
        {
            var card = await _psych.ManualConsultation(p, $"Статистенко-{i} Вигаданий", enterprise, finalize: false);
            (await Save(p, card, topics(i))).StatusCode.ShouldBe(HttpStatusCode.OK);
            (await p.Client.Post($"{B}/consultations/{card}/finalize")).StatusCode.ShouldBe(HttpStatusCode.OK);
        }
        var body = await hr.Read<JsonNode>(await hr.Get($"{B}/stats?period={period}"));
        return body["enterprises"]!.AsArray().Single(e => e!["enterpriseId"]!.GetValue<Guid>() == enterprise)!;
    }
}
