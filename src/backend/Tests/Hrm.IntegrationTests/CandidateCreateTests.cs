using System.Net;
using System.Text.Json.Nodes;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class CandidateCreateTests(HrmFixture fx)
{
    private const string Api = SearchApi.Api;

    private static object Body(string name, string? email, string[]? phones = null) =>
        new { fullName = name, email, phones = phones ?? [], city = "Київ", sourceCode = "work.ua", consentGivenOn = "2026-12-01" };

    [Fact]
    public async Task Visible_duplicate_by_email_is_409_candidate_exists_with_id_number_and_reasons_regardless_of_case()
    {
        var s = await Slice1Scenario.Create(fx);
        var email = $"dup.{s.Tag}@example.test";
        var first = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", Body($"Дубль{s.Tag} Перший", email)));

        var response = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Дубль{s.Tag} Другий", email.ToUpperInvariant()));
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("candidate_exists");
        problem["existingCandidateId"]!.GetValue<Guid>().ShouldBe(first["id"]!.GetValue<Guid>());
        problem["existingCandidateNumber"]!.GetValue<long>().ShouldBe(first["number"]!.GetValue<long>());
        problem["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["email"]);
    }

    [Fact]
    public async Task Visible_duplicate_by_phone_reports_phone_and_both_reasons_when_both_match()
    {
        var s = await Slice1Scenario.Create(fx);
        var email = $"dup2.{s.Tag}@example.test";
        var phone = Slice1Scenario.RandomPhoneDigits();
        await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", Body($"Дубль{s.Tag} Тел", email, [phone])));

        var byPhone = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Інший{s.Tag}", $"other.{s.Tag}@example.test", [$"+38{phone}"]));
        byPhone.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        JsonNode.Parse(await byPhone.Content.ReadAsStringAsync())!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["phone"]);

        var both = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Інший{s.Tag}", email, [phone]));
        JsonNode.Parse(await both.Content.ReadAsStringAsync())!["reasons"]!.AsArray().Select(r => r!.GetValue<string>()).ShouldBe(["email", "phone"]);
    }

    [Fact]
    public async Task Invisible_duplicate_is_409_possible_duplicate_without_any_data()
    {
        var s = await Slice1Scenario.Create(fx);
        var westVacancy = await s.OpenVacancy(west: true);
        var email = $"hidden.{s.Tag}@example.test";
        var created = await s.RecruiterWest.Read<JsonNode>(await s.RecruiterWest.Post($"{Api}/candidates", Body($"Прихований{s.Tag} Кандидат", email)));
        await s.Apply(s.RecruiterWest, westVacancy, created["id"]!.GetValue<Guid>());

        var response = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Новий{s.Tag}", email));
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var text = await response.Content.ReadAsStringAsync();
        var problem = JsonNode.Parse(text)!;
        problem["code"]!.GetValue<string>().ShouldBe("candidate_possible_duplicate");
        problem["existingCandidateId"].ShouldBeNull();
        problem["existingCandidateNumber"].ShouldBeNull();
        text.ShouldNotContain(created["id"]!.GetValue<Guid>().ToString());
        text.ShouldNotContain("Прихований");
    }

    [Fact]
    public async Task Mixed_duplicates_report_only_the_visible_candidate()
    {
        var s = await Slice1Scenario.Create(fx);
        var westVacancy = await s.OpenVacancy(west: true);
        var hiddenEmail = $"mixh.{s.Tag}@example.test";
        var hidden = await s.RecruiterWest.Read<JsonNode>(await s.RecruiterWest.Post($"{Api}/candidates", Body($"Схований{s.Tag}", hiddenEmail)));
        await s.Apply(s.RecruiterWest, westVacancy, hidden["id"]!.GetValue<Guid>());
        var phone = Slice1Scenario.RandomPhoneDigits();
        var visible = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", Body($"Видимий{s.Tag}", $"mixv.{s.Tag}@example.test", [phone])));

        var response = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Змішаний{s.Tag}", hiddenEmail, [phone]));
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("candidate_exists");
        problem["existingCandidateId"]!.GetValue<Guid>().ShouldBe(visible["id"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task Similar_name_alone_does_not_block_creation()
    {
        var s = await Slice1Scenario.Create(fx);
        await s.NewCandidate(s.RecruiterEast, $"Однофамілець{s.Tag} Іван");
        var response = await s.RecruiterEast.Post($"{Api}/candidates", Body($"Однофамілець{s.Tag} Іван", $"same.{s.Tag}@example.test"));
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Parallel_creates_with_the_same_email_give_one_201_and_one_candidate_exists()
    {
        var s = await Slice1Scenario.Create(fx);
        var email = $"race.{s.Tag}@example.test";
        await s.RecruiterEast.EnsureAntiforgery(); // токен ставиться раз: паралельні запити не повинні його перезаписувати
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(i =>
            s.RecruiterEast.Post($"{Api}/candidates", Body($"Гонка{s.Tag} {i}", email))));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        var loser = responses.Single(r => r.StatusCode != HttpStatusCode.Created);
        loser.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await loser.Code()).ShouldBe("candidate_exists");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.candidate_identity where kind = 'email' and value = '{email}'")).ShouldBe(1);
    }
}
