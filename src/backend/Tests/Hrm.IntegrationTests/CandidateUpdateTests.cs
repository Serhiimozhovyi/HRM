using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

/// <summary>Зміна ПІБ, контактів і міста кандидата: пошук за новими даними, дублікати, область видимості.</summary>
[Collection("hrm")]
public class CandidateUpdateTests(HrmFixture fx)
{
    private const string Api = SearchApi.Api;

    private static async Task<Guid> Create(ApiClient client, string name, string? email, params string[] phones) =>
        (await client.Read<JsonNode>(await client.Post($"{Api}/candidates",
            new { fullName = name, email, phones, city = "Київ", sourceCode = "work.ua", consentGivenOn = "2026-12-01" })))["id"]!.GetValue<Guid>();

    private static object Body(string name, string? email, string[]? phones = null, string? city = null) => new { fullName = name, email, phones = phones ?? [], city };

    private static async Task<List<Guid>> Match(ApiClient client, string email) =>
        (await client.Read<JsonNode>(await client.Post($"{Api}/candidates/match", new { email }))).AsArray().Select(m => m!["id"]!.GetValue<Guid>()).ToList();

    [Fact]
    public async Task New_contacts_replace_the_old_ones_in_the_card_and_in_the_search()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = await Create(s.RecruiterEast, $"Помилка{s.Tag} Іван", $"old.{s.Tag}@example.test");
        var phone = Slice1Scenario.RandomPhoneDigits();

        var card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Put($"{Api}/candidates/{id}",
            Body($"Виправлено{s.Tag} Іван", $"new.{s.Tag}@example.test", [phone], "Полтава")));

        card["fullName"]!.GetValue<string>().ShouldBe($"Виправлено{s.Tag} Іван");
        card["email"]!.GetValue<string>().ShouldBe($"new.{s.Tag}@example.test");
        card["phones"]!.AsArray().Count.ShouldBe(1);
        card["city"]!.GetValue<string>().ShouldBe("Полтава");
        (await Match(s.RecruiterEast, $"new.{s.Tag}@example.test")).ShouldBe([id]);
        (await Match(s.RecruiterEast, $"old.{s.Tag}@example.test")).ShouldBeEmpty();
        // Повтор тих самих даних — не дублікат самого себе.
        (await s.RecruiterEast.Put($"{Api}/candidates/{id}", Body($"Виправлено{s.Tag} Іван", $"new.{s.Tag}@example.test", [phone]))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Contacts_of_another_candidate_and_empty_contacts_are_rejected()
    {
        var s = await Slice1Scenario.Create(fx);
        var other = await Create(s.RecruiterEast, $"Інший{s.Tag}", $"other.{s.Tag}@example.test");
        var id = await Create(s.RecruiterEast, $"Свій{s.Tag}", $"mine.{s.Tag}@example.test");

        var duplicate = await s.RecruiterEast.Put($"{Api}/candidates/{id}", Body($"Свій{s.Tag}", $"other.{s.Tag}@example.test"));
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await duplicate.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("candidate_exists");
        problem["existingCandidateId"]!.GetValue<Guid>().ShouldBe(other);

        (await s.RecruiterEast.Put($"{Api}/candidates/{id}", Body($"Свій{s.Tag}", null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Match(s.RecruiterEast, $"mine.{s.Tag}@example.test")).ShouldBe([id]);
    }

    [Fact]
    public async Task Recruiter_of_another_area_gets_404()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy(west: true);
        var id = await Create(s.RecruiterWest, $"Захід{s.Tag}", $"west.{s.Tag}@example.test");
        await s.Apply(s.RecruiterWest, vacancy, id);

        (await s.RecruiterEast.Put($"{Api}/candidates/{id}", Body($"Чужий{s.Tag}", $"west.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
