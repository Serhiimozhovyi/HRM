using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Однаковий 404: відсутній запис і запис чужого підрозділу не відрізняються за відповіддю на жодному GET-маршруті Recruiting з {id}.</summary>
[Collection("hrm")]
public class RecruitingNotFoundTests(HrmFixture fx)
{
    private const string Prefix = "/api/v1/recruiting/";

    private static IReadOnlyList<string> IdTemplates(HrmFixture fx) => fx.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
        .OfType<RouteEndpoint>()
        .Where(e => e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") == true)
        .Select(e => e.RoutePattern.RawText!.TrimStart('/'))
        .Where(t => t.StartsWith(Prefix.TrimStart('/'), StringComparison.OrdinalIgnoreCase) && t.Contains("{id:guid}"))
        .Distinct().Order().ToList();

    private static string Fill(string template, Func<string, Guid> idFor)
    {
        var url = template;
        foreach (var segment in template.Split('/').Where(s => s.StartsWith('{')))
        {
            var name = segment.Trim('{', '}').Split(':')[0];
            url = url.Replace(segment, idFor(name).ToString());
        }
        return "/" + url;
    }

    /// <summary>Масова операція рекрутера Сходу: для рекрутера Заходу вона чужа.</summary>
    private static async Task<Guid> BulkOperation(Slice1Scenario s, Guid vacancy)
    {
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Масовий{s.Tag} Запис");
                var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}candidates/bulk")
        {
            Content = System.Net.Http.Json.JsonContent.Create(
                new { action = "add_to_vacancy", selection = new { ids = new[] { candidate } }, @params = new { vacancyId = vacancy, sendLetter = false } },
                options: ApiClient.Json)
        };
        request.Headers.Add("Idempotency-Key", $"nf-{Guid.NewGuid():N}");
        await s.RecruiterEast.EnsureAntiforgery();
        var response = await s.RecruiterEast.Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["operationId"]!.GetValue<Guid>();
    }

    private static string KeysOf(string body) => string.Join(",", JsonNode.Parse(body)!.AsObject().Select(p => p.Key).Where(k => k != "traceId").Order());

    [Fact]
    public async Task Missing_and_foreign_records_give_the_same_404_on_every_recruiting_get_route_with_an_id()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Чужий{s.Tag} Запис");
        var application = await s.Apply(s.RecruiterEast, vacancy, candidate);
        var requisition = await fx.Sql<Guid>($"select requisition_id as \"Value\" from recruit.vacancy where id = '{vacancy}'");
        var day = DateTimeOffset.UtcNow.AddDays(7);
        var planned = await s.RecruiterEast.Post($"{Prefix}applications/{application}/interviews", new
        {
            kind = "hr", format = "phone", place = (string?)null, note = (string?)null, startsAt = day, endsAt = day.AddHours(1),
            participantIds = new[] { s.RecruiterEastUser.Id }, notifyCandidate = false, ignoreConflicts = true
        });
        planned.StatusCode.ShouldBe(HttpStatusCode.Created, await planned.Content.ReadAsStringAsync());
        var interview = (await s.RecruiterEast.Read<JsonNode>(planned))["id"]!.GetValue<Guid>();
        var foreign = new Dictionary<string, Guid>
        {
            ["candidates"] = candidate, ["applications"] = application, ["vacancies"] = vacancy, ["requisitions"] = requisition,
            ["interviews"] = interview, ["bulk-operations"] = await BulkOperation(s, vacancy)
        };

        var templates = IdTemplates(fx);
        templates.ShouldContain(t => t.Contains("candidates/{id:guid}"));
        templates.Count.ShouldBeGreaterThanOrEqualTo(8);
        foreach (var template in templates)
        {
            var resource = template[Prefix.TrimStart('/').Length..].Split('/')[0];
            foreign.ShouldContainKey(resource, template);
            var withStage = template.Contains("letter-preview") ? "?stage=interview" : "";

            var real = await s.RecruiterWest.Get(Fill(template, n => n == "id" ? foreign[resource] : Guid.NewGuid()) + withStage);
            var random = await s.RecruiterWest.Get(Fill(template, _ => Guid.NewGuid()) + withStage);

            var realText = await real.Content.ReadAsStringAsync();
            var randomText = await random.Content.ReadAsStringAsync();
            // Маршрут, на який у рекрутера немає права (напр. security-check), однаково дає 403 і для чужого, і для випадкового id.
            real.StatusCode.ShouldBeOneOf([HttpStatusCode.NotFound, HttpStatusCode.Forbidden], $"{template}: {realText}");
            random.StatusCode.ShouldBe(real.StatusCode, template);
            KeysOf(randomText).ShouldBe(KeysOf(realText), template);
            JsonNode.Parse(randomText)!["code"]!.GetValue<string>().ShouldBe(JsonNode.Parse(realText)!["code"]!.GetValue<string>(), template);
            JsonNode.Parse(randomText)!["title"]!.GetValue<string>().ShouldBe(JsonNode.Parse(realText)!["title"]!.GetValue<string>(), template);
            if (real.StatusCode != HttpStatusCode.NotFound) continue;
            (real.Headers.CacheControl?.NoStore).ShouldBe(true, template);
            (random.Headers.CacheControl?.NoStore).ShouldBe(true, template);
        }
    }

    [Fact]
    public async Task Router_404_for_a_non_uuid_id_has_the_same_problem_shape()
    {
        var s = await Slice1Scenario.Create(fx);
        var routed = await s.RecruiterEast.Get($"/api/v1/recruiting/candidates/{Guid.NewGuid()}");
        var router = await s.RecruiterEast.Get("/api/v1/recruiting/candidates/not-a-uuid");

        router.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var text = await router.Content.ReadAsStringAsync();
        var node = JsonNode.Parse(text)!;
        node["code"]!.GetValue<string>().ShouldBe("not_found");
        node["status"]!.GetValue<int>().ShouldBe(404);
        KeysOf(text).ShouldBe(KeysOf(await routed.Content.ReadAsStringAsync()));
    }
}
