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

    /// <summary>
    /// Детермінована гонка: конкурент уставив той самий email у незакомічену транзакцію. Перевірка дубліката запиту його не бачить,
    /// вставка запиту чекає на унікальному індексі, а після коміту конкурента отримує порушення ux_candidate_identity_email_phone;
    /// обробник очищає контекст, повторює перевірку й відповідає candidate_exists з id конкурента (автор бачить свого кандидата).
    /// </summary>
    [Fact]
    public async Task A_unique_index_conflict_after_the_duplicate_check_is_retried_and_answers_candidate_exists()
    {
        var s = await Slice1Scenario.Create(fx);
        var email = $"interleave.{s.Tag}@example.test";
        var rival = Guid.CreateVersion7();
        await using var connection = new Npgsql.NpgsqlConnection(fx.AdminConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var insert = new Npgsql.NpgsqlCommand("""
            insert into recruit.candidate (id, full_name, email, phones, city, source_id, consent_given_on, created_at, created_by)
            values (@id, @name, @email, array[]::text[], null, (select id from recruit.candidate_source where code = 'work.ua'), date '2026-12-01', now(), @author);
            insert into recruit.candidate_identity (id, candidate_id, kind, value, created_at, created_by)
            values (gen_random_uuid(), @id, 'email', @email, now(), @author);
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue("id", rival);
            insert.Parameters.AddWithValue("name", $"Конкурент{s.Tag}");
            insert.Parameters.AddWithValue("email", email);
            insert.Parameters.AddWithValue("author", s.RecruiterEastUser.Id);
            await insert.ExecuteNonQueryAsync();
        }

        var request = s.RecruiterEast.Post($"{Api}/candidates", Body($"Перехоплений{s.Tag}", email));
        // Чекаємо, доки вставка запиту стане в чергу на блокуванні індексу (перевірку дубліката вона вже пройшла).
        var waiting = 0;
        for (var i = 0; i < 200 && waiting == 0 && !request.IsCompleted; i++)
        {
            await Task.Delay(50);
            waiting = await fx.Sql<int>("""
                select count(*)::int as "Value" from pg_stat_activity
                where wait_event_type = 'Lock' and query ilike '%insert into recruit.candidate_identity%'
                """);
        }
        waiting.ShouldBeGreaterThan(0, "запит мав чекати на унікальному індексі");
        await transaction.CommitAsync();

        var response = await request;
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["code"]!.GetValue<string>().ShouldBe("candidate_exists");
        problem["existingCandidateId"]!.GetValue<Guid>().ShouldBe(rival);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.candidate_identity where kind = 'email' and value = '{email}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.candidate where full_name = 'Перехоплений{s.Tag}'")).ShouldBe(0);
    }
}
