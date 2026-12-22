using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

/// <summary>Вихід із кадрового резерву, фільтр, вид і лічильник «Резерв» (Q-120). Усі дані вигадані.</summary>
[Collection("hrm")]
public class CandidateReserveTests(HrmFixture fx)
{
    private const string Api = "/api/v1/recruiting";

    private static Task<HttpResponseMessage> Enter(ApiClient c, Guid id, string mode = "keep_applications") => c.Post($"{Api}/candidates/{id}/reserve", new { mode });
    private static Task<HttpResponseMessage> Leave(ApiClient c, Guid id, string? reason = null) => c.Post($"{Api}/candidates/{id}/reserve/leave", new { reason });

    private static async Task<HttpResponseMessage> Bulk(ApiClient client, object body)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Api}/candidates/bulk") { Content = JsonContent.Create(body, options: ApiClient.Json) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return await client.Http.SendAsync(request);
    }

    private static async Task<List<Guid>> Search(ApiClient c, object body) =>
        (await c.Read<JsonNode>(await c.Post($"{Api}/candidates/search", body)))["items"]!.AsArray().Select(x => x!["id"]!.GetValue<Guid>()).ToList();

    [Fact]
    public async Task Card_enter_and_leave_are_kept_in_history_with_a_private_reason()
    {
        var s = await Slice1Scenario.Create(fx);
        var c = s.RecruiterEast;
        var id = await s.NewCandidate(c, $"Резервний{s.Tag} Кандидат");
        var other = await s.NewCandidate(c, $"Звичайний{s.Tag} Кандидат");

        var card = await c.Read<JsonNode>(await Enter(c, id));
        card["reserveSince"].ShouldNotBeNull();
        card["reserveDays"]!.GetValue<int>().ShouldBe(0);
        (await c.Read<JsonNode>(await Enter(c, id)))["reserveHistory"]!.AsArray().Count.ShouldBe(1, "повторне внесення нічого не міняє");

        (await Search(c, new { filter = new { inReserve = true } })).ShouldBe([id]);
        (await Search(c, new { filter = new { inReserve = false } })).ShouldBe([other]);
        var view = (await c.Read<JsonNode>(await c.Get($"{Api}/candidate-views?counts=true"))).AsArray().Single(v => v!["name"]!.GetValue<string>() == "Резерв")!;
        view["count"]!.GetValue<int>().ShouldBe(1);
        (await Search(c, new { viewId = view["id"]!.GetValue<Guid>() })).ShouldBe([id]);

        (await Leave(c, id, new string('я', 501))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var left = await c.Read<JsonNode>(await Leave(c, id, "Вигадана причина-5520"));
        left["reserveSince"].ShouldBeNull();
        var history = left["reserveHistory"]!.AsArray();
        history.Select(h => h!["action"]!.GetValue<string>()).ShouldBe(["removed", "added"]);
        history[0]!["reason"]!.GetValue<string>().ShouldBe("Вигадана причина-5520");
        history[0]!["byName"]!.GetValue<string>().ShouldBe(s.RecruiterEastUser.Name);
        (await Search(c, new { filter = new { inReserve = true } })).ShouldBeEmpty();
        (await c.Read<JsonNode>(await Leave(c, id)))["reserveHistory"]!.AsArray().Count.ShouldBe(2);
        (await fx.Sql<string>("select coalesce(string_agg(t::text, '|'), '') as \"Value\" from audit.change_log t")).ShouldNotContain("причина-5520");
    }

    [Fact]
    public async Task Rights_are_the_same_as_for_entering()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var id = await s.NewCandidate(s.RecruiterEast, $"Правовий{s.Tag} Кандидат");
        await s.Apply(s.RecruiterEast, vacancy, id, sendLetter: false);
        (await Enter(s.RecruiterEast, id)).EnsureSuccessStatusCode();

        (await Leave(s.RecruiterWest, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Leave(s.Manager, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Enter(s.Manager, id)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Enter(s.RecruiterEast, id, "close")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await fx.Sql<bool>($"select reserve_since is not null as \"Value\" from recruit.candidate where id = '{id}'")).ShouldBeTrue();

        // Причину виходу бачить той, хто веде резерв; керівник найму — лише сам факт.
        (await Leave(s.RecruiterEast, id, "Вигадана причина-5522")).EnsureSuccessStatusCode();
        var seen = (await s.Manager.GetJson($"{Api}/candidates/{id}"))["reserveHistory"]!.AsArray();
        seen.Count.ShouldBe(2);
        seen[0]!["reason"].ShouldBeNull();

        // Рекрутер іншого підрозділу, який бачить кандидата лише як керівник найму: право є, та область не ця.
        await fx.Exec($"""
            insert into access.role_assignment (id, user_id, role_id, scope, root_department_id, created_at)
            select gen_random_uuid(), '{s.ManagerUser.Id}', id, 'subtree', '{s.Org.West}', now() from access.role where code = 'recruiter'
            """);
        var both = fx.ClientFor(s.ManagerUser);
        (await Leave(both, id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await both.GetJson($"{Api}/candidates/{id}"))["reserveHistory"]![0]!["reason"].ShouldBeNull();
    }

    [Fact]
    public async Task Bulk_leave_reports_each_candidate_and_hides_foreign_ones()
    {
        var s = await Slice1Scenario.Create(fx);
        var c = s.RecruiterEast;
        var inside = await s.NewCandidate(c, $"Масовий{s.Tag} Один");
        var outside = await s.NewCandidate(c, $"Масовий{s.Tag} Два");
        var foreign = await s.NewCandidate(s.RecruiterWest, $"Західний{s.Tag} Три");
        (await Enter(c, inside)).EnsureSuccessStatusCode();
        (await Enter(s.RecruiterWest, foreign)).EnsureSuccessStatusCode();

        var response = await Bulk(c, new
        {
            action = "leave_reserve", selection = new { ids = new[] { inside, outside, foreign } }, @params = new { comment = "Вигадана причина-5521" }
        });
        var result = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        response.StatusCode.ShouldBe(HttpStatusCode.OK, result.ToJsonString());
        string Code(Guid id) => result["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!["code"]!.GetValue<string>();
        (Code(inside), Code(outside), Code(foreign)).ShouldBe(("ok", "not_in_reserve", "not_found"));
        (await fx.Sql<string>($"select reason as \"Value\" from recruit.reserve_entry where candidate_id = '{inside}' and action = 'removed'")).ShouldBe("Вигадана причина-5521");
        (await fx.Sql<bool>($"select reserve_since is not null as \"Value\" from recruit.candidate where id = '{foreign}'")).ShouldBeTrue();
        (await fx.Sql<string>("select coalesce(string_agg(t::text, '|'), '') as \"Value\" from recruit.bulk_operation t")).ShouldNotContain("причина-5521");
    }
}
