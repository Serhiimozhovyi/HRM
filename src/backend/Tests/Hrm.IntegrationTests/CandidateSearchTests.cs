using System.Net;
using System.Text.Json.Nodes;
using Hrm.Platform.Security;

namespace Hrm.IntegrationTests;

internal static class SearchApi
{
    public const string Api = "/api/v1/recruiting";

    public static async Task<JsonNode> Search(this ApiClient client, object body) =>
        await client.Read<JsonNode>(await client.Post($"{Api}/candidates/search", body));

    public static List<Guid> Ids(this JsonNode result) =>
        result["items"]!.AsArray().Select(i => i!["id"]!.GetValue<Guid>()).ToList();

    public static async Task<List<Guid>> IdsOf(this ApiClient client, object? filter = null, string? q = null, int limit = 100) =>
        (await client.Search(new { q, filter, limit })).Ids();

    /// <summary>Усі сторінки за курсором nextCursor (порядок збережено).</summary>
    public static async Task<List<JsonNode>> AllPages(this ApiClient client, object body, Func<string?, object> withCursor)
    {
        var pages = new List<JsonNode>();
        string? cursor = null;
        for (var i = 0; i < 200; i++)
        {
            var page = await client.Search(withCursor(cursor));
            pages.Add(page);
            cursor = page["nextCursor"]?.GetValue<string>();
            if (cursor is null) return pages;
        }
        throw new InvalidOperationException("Курсор не завершується.");
    }
}

[Collection("hrm")]
public class CandidateSearchTests(HrmFixture fx)
{
    private const string Api = SearchApi.Api;

    private static async Task<JsonNode> Create(ApiClient client, string fullName, string? email = null, string[]? phones = null,
        string source = "work.ua", string city = "Київ")
    {
        var response = await client.Post($"{Api}/candidates", new
        {
            fullName, email = email ?? Slice1Scenario.UniqueEmail(), phones = phones ?? [Slice1Scenario.RandomPhoneDigits()], city,
            sourceCode = source, consentGivenOn = "2026-12-01"
        });
        return await client.Read<JsonNode>(response);
    }

    [Fact]
    public async Task Filter_by_vacancy_makes_the_matching_application_primary()
    {
        var s = await Slice1Scenario.Create(fx);
        var (first, second) = (await s.OpenVacancy(), await s.OpenVacancy());
        var candidate = (await Create(s.RecruiterEast, $"Двічі Поданий{s.Tag}"))["id"]!.GetValue<Guid>();
        await s.Apply(s.RecruiterEast, first, candidate);
        await s.Apply(s.RecruiterEast, second, candidate);
        foreach (var vacancy in new[] { first, second })
        {
            var row = (await s.RecruiterEast.Search(new { filter = new { vacancyIds = new[] { vacancy } } }))["items"]!.AsArray().Single()!;
            row["primaryApplication"]!["vacancyId"]!.GetValue<Guid>().ShouldBe(vacancy);
            row["activeApplications"]!.GetValue<int>().ShouldBe(2);
        }
    }

    // ---- Номери й індекси ----

    [Fact]
    public async Task New_candidates_and_applications_get_increasing_unique_numbers_and_the_search_indexes_exist()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var first = await Create(s.RecruiterEast, $"Номер Перший{s.Tag}");
        var second = await Create(s.RecruiterEast, $"Номер Другий{s.Tag}");
        await s.Apply(s.RecruiterEast, vacancy, second["id"]!.GetValue<Guid>());

        second["number"]!.GetValue<long>().ShouldBeGreaterThan(first["number"]!.GetValue<long>());
        (await fx.Sql<int>("select count(*)::int as \"Value\" from recruit.candidate where number is null")).ShouldBe(0);
        (await fx.Sql<int>("select (count(*) - count(distinct number))::int as \"Value\" from recruit.application")).ShouldBe(0);
        foreach (var index in new[]
                 {
                     "ux_candidate_number", "ix_candidate_live_id", "ix_candidate_live_name", "ix_candidate_live_number", "ix_candidate_identity_contact_trgm",
                     "ix_candidate_identity_name_trgm", "ix_application_candidate_active", "ix_application_department_candidate", "ix_application_recruiter",
                     "ux_application_number"
                 })
            (await fx.Sql<int>($"select count(*)::int as \"Value\" from pg_indexes where schemaname = 'recruit' and indexname = '{index}'")).ShouldBe(1, index);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from pg_sequences where schemaname = 'recruit' and sequencename in ('candidate_number', 'application_number')")).ShouldBe(2);
    }

    // ---- Рядок пошуку ----

    [Fact]
    public async Task Q_finds_by_name_in_cyrillic_and_latin_email_phone_digits_numbers_and_ids()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var digits = Slice1Scenario.RandomPhoneDigits();
        var email = $"olena.{s.Tag}@mail.example.test";
        var created = await Create(s.RecruiterEast, $"Ковальчук{s.Tag} Олена", email, [$"+38 ({digits[..3]}) {digits[3..6]}-{digits[6..8]}-{digits[8..]}"]);
        var id = created["id"]!.GetValue<Guid>();
        var number = created["number"]!.GetValue<long>();
        var application = await s.Apply(s.RecruiterEast, vacancy, id);
        var row = (await s.RecruiterEast.Search(new { q = $"К-{number}" }))["items"]!.AsArray().Single(i => i!["id"]!.GetValue<Guid>() == id)!;
        var applicationNumber = row["primaryApplication"]!["number"]!.GetValue<long>();
        await Create(s.RecruiterEast, $"Інший Кандидат{s.Tag}");

        var queries = new[]
        {
            $"ковальчук{s.Tag}", $"Kovalchuk{s.Tag}", $"kovalch", "Олена Ковальчук" + s.Tag, "olena kovalchuk" + s.Tag,
            "@mail.example", $"OLENA.{s.Tag}@MAIL", $"{digits[..3]} {digits[3..6]}", $"+38{digits[..6]}", $"38{digits}", digits[1..],
            $"К-{number}", $"к{number}", $"K-{number}", $"#{number}", $"{number}", $"Н-{applicationNumber}", $"#{applicationNumber}",
            id.ToString(), application.ToString()
        };
        foreach (var q in queries)
        {
            var ids = await s.RecruiterEast.IdsOf(q: q);
            ids.ShouldContain(id, $"q = «{q}»");
        }
        // Невідповідні запити не знаходять кандидата.
        (await s.RecruiterEast.IdsOf(q: $"Зовсім{s.Tag}Інший")).ShouldBeEmpty();
        (await s.RecruiterEast.IdsOf(q: $"К-{number + 1_000_000}")).ShouldBeEmpty();
        (await s.RecruiterEast.IdsOf(q: Guid.NewGuid().ToString())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Prefix_k_finds_only_a_candidate_number_and_prefix_n_only_an_application_number()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var created = await Create(s.RecruiterEast, $"Префікс{s.Tag} Тест");
        var id = created["id"]!.GetValue<Guid>();
        await s.Apply(s.RecruiterEast, vacancy, id);
        var row = (await s.RecruiterEast.Search(new { q = $"#{created["number"]!.GetValue<long>()}" }))["items"]!.AsArray()
            .Single(i => i!["id"]!.GetValue<Guid>() == id)!;
        var applicationNumber = row["primaryApplication"]!["number"]!.GetValue<long>();
        var other = await Create(s.RecruiterEast, $"Інший{s.Tag} Префікс");
        var otherId = other["id"]!.GetValue<Guid>();
        await s.Apply(s.RecruiterEast, vacancy, otherId);

        // «К-<номер найму>» шукає кандидата з таким номером, а не найм.
        var byCandidateNumber = await s.RecruiterEast.IdsOf(q: $"К-{applicationNumber}");
        byCandidateNumber.ShouldNotContain(id, "К- не шукає номер найму, якщо в кандидата інший номер");
        (await s.RecruiterEast.IdsOf(q: $"Н-{applicationNumber}")).ShouldContain(id);
        (await s.RecruiterEast.IdsOf(q: $"Н-{created["number"]!.GetValue<long>()}")).ShouldNotContain(id);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("12 3")]
    [InlineData("x@")]
    public async Task Too_short_q_is_400_search_too_short(string q)
    {
        var s = await Slice1Scenario.Create(fx);

        var response = await s.RecruiterEast.Post($"{Api}/candidates/search", new { q });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Code()).ShouldBe("search_too_short");
    }

    [Fact]
    public async Task Search_text_is_never_written_to_the_application_log()
    {
        var s = await Slice1Scenario.Create(fx);
        var marker = $"Журнальний{s.Tag}Маркер";
        await Create(s.RecruiterEast, $"{marker} Іван");

        await s.RecruiterEast.Search(new { q = marker });
        (await s.RecruiterEast.Post($"{Api}/candidates/search", new { q = "ab" })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        fx.Log.Text().ShouldNotContain(marker);
        fx.Log.Text().ShouldNotContain("/candidates/search?");
    }

    [Fact]
    public async Task Merged_candidates_never_appear_in_search()
    {
        var s = await Slice1Scenario.Create(fx);
        var target = await Create(s.RecruiterEast, $"Основний{s.Tag} Кандидат");
        var source = await Create(s.RecruiterEast, $"Дублікат{s.Tag} Кандидат");
        var vacancy = await s.OpenVacancy();
        await s.Apply(s.RecruiterEast, vacancy, target["id"]!.GetValue<Guid>());
        await s.Apply(s.RecruiterEast, await s.OpenVacancy(), source["id"]!.GetValue<Guid>());

        (await s.RecruiterEast.Post($"{Api}/candidates/{target["id"]!.GetValue<Guid>()}/merge", new { sourceId = source["id"]!.GetValue<Guid>() }))
            .EnsureSuccessStatusCode();

        var ids = await s.RecruiterEast.IdsOf(q: $"Кандидат");
        ids.ShouldContain(target["id"]!.GetValue<Guid>());
        ids.ShouldNotContain(source["id"]!.GetValue<Guid>());
        (await s.RecruiterEast.Search(new { q = $"К-{source["number"]!.GetValue<long>()}" })).Ids().ShouldBeEmpty();
    }

    // ---- Область видимості ----

    [Fact]
    public async Task Search_respects_the_data_scope_and_foreign_vacancies_in_the_filter_give_an_empty_result_not_an_error()
    {
        var s = await Slice1Scenario.Create(fx);
        var east = await s.OpenVacancy();
        var west = await s.OpenVacancy(west: true);
        var eastCandidate = await s.NewCandidate(s.RecruiterEast, $"Східний{s.Tag} Кандидат");
        await s.Apply(s.RecruiterEast, east, eastCandidate);
        var westCandidate = await s.NewCandidate(s.RecruiterWest, $"Західний{s.Tag} Кандидат");
        await s.Apply(s.RecruiterWest, west, westCandidate);

        (await s.RecruiterEast.IdsOf(q: s.Tag)).ShouldBe([eastCandidate]);
        (await s.RecruiterWest.IdsOf(q: s.Tag)).ShouldBe([westCandidate]);
        (await s.Hr.IdsOf(q: s.Tag)).ShouldBe([eastCandidate, westCandidate], ignoreOrder: true);

        // Чужа й неіснуюча вакансія у фільтрі поводяться однаково: порожньо, 200.
        foreach (var vacancy in new[] { west, Guid.NewGuid() })
        {
            var response = await s.RecruiterEast.Post($"{Api}/candidates/search", new { filter = new { vacancyIds = new[] { vacancy } }, include = new[] { "total" } });
            response.StatusCode.ShouldBe(HttpStatusCode.OK);
            var result = await s.RecruiterEast.Read<JsonNode>(response);
            result.Ids().ShouldBeEmpty();
            result["total"]!.GetValue<int>().ShouldBe(0);
        }
        // Номер й UUID чужого кандидата теж нічого не розкривають (а своїм номером кандидат знаходиться — перевірка не порожня).
        (await s.RecruiterEast.IdsOf(q: westCandidate.ToString())).ShouldBeEmpty();
        var westNumber = await fx.Sql<long>($"select number as \"Value\" from recruit.candidate where id = '{westCandidate}'");
        (await s.RecruiterEast.IdsOf(q: $"К-{westNumber}")).ShouldBeEmpty();
        (await s.RecruiterWest.IdsOf(q: $"К-{westNumber}")).ShouldBe([westCandidate]);
        // Facets і total бачать лише область користувача.
        var east2 = await s.RecruiterEast.Search(new { include = new[] { "total", "facets" } });
        east2["total"]!.GetValue<int>().ShouldBe(1);
        var vacancies = east2["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "vacancy")!["options"]!.AsArray();
        vacancies.Select(o => o!["value"]!.GetValue<string>()).ShouldBe([east.ToString()]);
    }

    [Fact]
    public async Task The_author_without_applications_sees_the_candidate_in_the_list_and_another_recruiter_does_not()
    {
        var s = await Slice1Scenario.Create(fx);
        var id = await s.NewCandidate(s.RecruiterEast, $"Без Найму{s.Tag}");

        (await s.RecruiterEast.IdsOf(q: s.Tag)).ShouldBe([id]);
        (await s.RecruiterWest.IdsOf(q: s.Tag)).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_response_is_never_cached()
    {
        var s = await Slice1Scenario.Create(fx);

        var search = await s.RecruiterEast.Post($"{Api}/candidates/search", new { });
        var list = await s.RecruiterEast.Get($"{Api}/candidates");
        var denied = await s.RecruiterEast.Get($"{Api}/candidates/{Guid.NewGuid()}");

        foreach (var response in new[] { search, list, denied })
            response.Headers.CacheControl?.NoStore.ShouldBeTrue($"{response.RequestMessage!.RequestUri}");
    }

    [Fact]
    public async Task Invalid_requests_are_400_validation_or_cursor_invalid()
    {
        var s = await Slice1Scenario.Create(fx);
        var c = s.RecruiterEast;

        foreach (var body in new object[]
                 {
                     new { limit = 0 }, new { limit = 101 }, new { include = new[] { "everything" } },
                     new { filter = new { stages = new[] { "nonexistent_stage" } } }, new { filter = new { sources = new[] { "nonexistent.source" } } },
                     new { filter = new { stages = Enumerable.Range(0, 51).Select(i => $"s{i}").ToArray() } },
                     new { filter = new { applicationStatuses = new[] { "closed" } } }, new { filter = new { recruiterIds = new[] { "nobody" } } },
                     new { filter = new { created = new { relative = "yesterday" } } },
                     new { filter = new { created = new { from = "2026-12-10", to = "2026-12-01" } } }
                 })
        {
            var response = await c.Post($"{Api}/candidates/search", body);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, System.Text.Json.JsonSerializer.Serialize(body));
            (await response.Code()).ShouldBe("validation");
        }
        var cursor = await c.Post($"{Api}/candidates/search", new { cursor = "not-a-cursor" });
        cursor.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await cursor.Code()).ShouldBe("cursor_invalid");
        (await c.Post($"{Api}/candidates/search", new { viewId = Guid.NewGuid() })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Фільтри ----

    private sealed record FilterWorld(
        Slice1Scenario S, Guid V1, Guid V2, Guid A, Guid B, Guid C, Guid D, Guid E, Guid AppA, Guid AppB, Guid AppB2, Guid AppC, Guid AppE);

    private async Task<FilterWorld> BuildFilterWorld()
    {
        var s = await Slice1Scenario.Create(fx);
        var v1 = await s.OpenVacancy();
        var v2 = await s.OpenVacancy();
        var a = await s.NewCandidate(s.RecruiterEast, $"Анна{s.Tag} Перша");
        var b = await s.NewCandidate(s.RecruiterEast, $"Борис{s.Tag} Другий");
        var c = await s.NewCandidate(s.RecruiterEast, $"Віра{s.Tag} Третя", source: "referral");
        var d = (await Create(s.RecruiterEast, $"Гнат{s.Tag} Четвертий", city: "Львів"))["id"]!.GetValue<Guid>();
        var e = await s.NewCandidate(s.RecruiterEast, $"Дарина{s.Tag} П'ята");

        var appA = await s.Apply(s.RecruiterEast, v1, a);
        await s.MoveOk(s.RecruiterEast, appA, "screening");
        var appB = await s.Apply(s.RecruiterEast, v1, b); // received
        var appB2 = await s.Apply(s.RecruiterEast, v2, b);
        await s.MoveOk(s.RecruiterEast, appB2, "screening");
        await s.MoveOk(s.RecruiterEast, appB2, "hr_interview");
        var appC = await s.Apply(s.RecruiterEast, v2, c);
        await s.MoveOk(s.RecruiterEast, appC, "screening");
        await s.MoveOk(s.RecruiterEast, appC, "hr_interview");
        var appE = await s.Apply(s.RecruiterEast, v1, e);
        await s.MoveOk(s.RecruiterEast, appE, "rejected", rejectReason: "Не підходить");
        return new FilterWorld(s, v1, v2, a, b, c, d, e, appA, appB, appB2, appC, appE);
    }

    private static void Same(IEnumerable<Guid> actual, params Guid[] expected) => actual.ShouldBe(expected, ignoreOrder: true);

    [Fact]
    public async Task Each_filter_works_alone_and_filters_of_the_hiring_level_apply_to_one_application()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;

        Same(await c.IdsOf(new { vacancyIds = new[] { w.V1 } }), w.A, w.B, w.E);
        Same(await c.IdsOf(new { stages = new[] { "screening" } }), w.A);
        // Пастка: B має найм на V1 (received) і найм на V2 (hr_interview), але не «V1 + hr_interview».
        Same(await c.IdsOf(new { vacancyIds = new[] { w.V1 }, stages = new[] { "hr_interview" } }));
        Same(await c.IdsOf(new { vacancyIds = new[] { w.V2 }, stages = new[] { "hr_interview" } }), w.B, w.C);
        Same(await c.IdsOf(new { vacancyIds = new[] { w.V1, w.V2 }, stages = new[] { "screening", "received" } }), w.A, w.B);
        Same(await c.IdsOf(new { applicationStatuses = new[] { "rejected" } }), w.E);
        Same(await c.IdsOf(new { applicationStatuses = new[] { "active" } }), w.A, w.B, w.C);
        Same(await c.IdsOf(new { applicationStatuses = new[] { "active", "rejected" } }), w.A, w.B, w.C, w.E);
        Same(await c.IdsOf(new { sources = new[] { "referral" } }), w.C);
        Same(await c.IdsOf(new { cities = new[] { "Львів" } }), w.D);
        Same(await c.IdsOf(new { hasActiveApplication = true }), w.A, w.B, w.C);
        Same(await c.IdsOf(new { hasActiveApplication = false }), w.D, w.E);
        Same(await c.IdsOf(new { recruiterIds = new[] { "me" } }), w.A, w.B, w.C, w.E);
        Same(await c.IdsOf(new { recruiterIds = new[] { Guid.NewGuid().ToString() } }));
        Same(await c.IdsOf(new { created = new { relative = "today" } }), w.A, w.B, w.C, w.D, w.E);
        Same(await c.IdsOf(new { created = new { from = "2020-01-01", to = "2020-01-31" } }));
        Same(await c.IdsOf(new { created = new { from = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd") } }), w.A, w.B, w.C, w.D, w.E);

        // Між полями «і», усередині поля «або»; порожні масиви фільтра не задають.
        Same(await c.IdsOf(new { sources = new[] { "work.ua", "referral" }, stages = new[] { "screening", "hr_interview" } }), w.A, w.B, w.C);
        Same(await c.IdsOf(new { sources = Array.Empty<string>(), stages = Array.Empty<string>() }), w.A, w.B, w.C, w.D, w.E);
    }

    [Fact]
    public async Task Overdue_and_shortlisted_filters_use_the_same_visible_application()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '2 days' where id = '{w.AppA}'");
        (await c.Post($"{Api}/applications/{w.AppC}/shortlist", new { shortlisted = true })).EnsureSuccessStatusCode();

        Same(await c.IdsOf(new { overdue = true }), w.A);
        Same(await c.IdsOf(new { overdue = false }), w.B, w.C);
        Same(await c.IdsOf(new { shortlisted = true }), w.C);
        Same(await c.IdsOf(new { shortlisted = false }), w.A, w.B, w.E);
        // Прострочений найм A на V1, а не на V2: вакансія й прострочення діють на один найм.
        Same(await c.IdsOf(new { overdue = true, vacancyIds = new[] { w.V1 } }), w.A);
        Same(await c.IdsOf(new { overdue = true, vacancyIds = new[] { w.V2 } }));
        var row = (await c.Search(new { q = w.A.ToString() }))["items"]![0]!;
        row["primaryApplication"]!["isOverdue"]!.GetValue<bool>().ShouldBeTrue();
        row["activeApplications"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task Row_carries_primary_application_active_count_and_next_due()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;

        var b = (await c.Search(new { q = w.B.ToString() }))["items"]![0]!;
        b["activeApplications"]!.GetValue<int>().ShouldBe(2);
        b["source"]!.GetValue<string>().ShouldBe("work.ua");
        // Основний найм — з найближчим строком; V1@received (2 доби від входу) раніше за V2@hr_interview (5 діб).
        var primary = b["primaryApplication"]!;
        primary["id"]!.GetValue<Guid>().ShouldBe(w.AppB);
        primary["vacancyId"]!.GetValue<Guid>().ShouldBe(w.V1);
        primary["stage"]!.GetValue<string>().ShouldBe("received");
        primary["stageName"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        primary["vacancyTitle"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        primary["version"]!.GetValue<long>().ShouldBeGreaterThan(0);
        b["nextDueAt"]!.GetValue<DateTimeOffset>().ShouldBe(primary["slaDueAt"]!.GetValue<DateTimeOffset>());

        var d = (await c.Search(new { q = w.D.ToString() }))["items"]![0]!;
        d["primaryApplication"].ShouldBeNull();
        d["nextDueAt"].ShouldBeNull();
        d["activeApplications"]!.GetValue<int>().ShouldBe(0);

        // Закритий найм не є «активним»: E лише з відмовленим наймом.
        var e = (await c.Search(new { q = w.E.ToString() }))["items"]![0]!;
        e["primaryApplication"].ShouldBeNull();
        e["activeApplications"]!.GetValue<int>().ShouldBe(0);
    }

    // ---- Фасети ----

    [Fact]
    public async Task Facet_counts_exclude_their_own_filter_keep_the_selected_option_and_match_total_of_the_same_query()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;

        var result = await c.Search(new { filter = new { stages = new[] { "screening" } }, include = new[] { "total", "facets" } });

        result["total"]!.GetValue<int>().ShouldBe(1);
        JsonArray Options(string field) => result["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == field)!["options"]!.AsArray();
        var stages = Options("stage").ToDictionary(o => o!["value"]!.GetValue<string>(), o => o!);
        // Вибраний «screening» не обнуляє інші етапи: видно, скільки дасть додавання ще одного.
        stages["screening"]!["selected"]!.GetValue<bool>().ShouldBeTrue();
        stages["screening"]!["count"]!.GetValue<int>().ShouldBe(1);
        stages["hr_interview"]!["count"]!.GetValue<int>().ShouldBe(2);
        stages["hr_interview"]!["selected"]!.GetValue<bool>().ShouldBeFalse();
        stages["received"]!["count"]!.GetValue<int>().ShouldBe(1);
        stages["rejected"]!["count"]!.GetValue<int>().ShouldBe(1);
        stages["hr_interview"]!["label"]!.GetValue<string>().ShouldNotBe("hr_interview");
        // Інші поля рахуються з фільтром етапу.
        var vacancies = Options("vacancy").ToDictionary(o => o!["value"]!.GetValue<string>(), o => o!["count"]!.GetValue<int>());
        vacancies.ShouldBe(new Dictionary<string, int> { [w.V1.ToString()] = 1 });
        Options("source").Single()!["value"]!.GetValue<string>().ShouldBe("work.ua");
    }

    [Fact]
    public async Task Selected_options_with_zero_count_are_returned_and_options_are_sorted_by_count()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;

        var result = await c.Search(new { filter = new { stages = new[] { "hired" }, sources = new[] { "linkedin" } }, include = new[] { "facets" } });

        JsonArray Options(string field) => result["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == field)!["options"]!.AsArray();
        var hired = Options("stage").Single(o => o!["value"]!.GetValue<string>() == "hired")!;
        hired["count"]!.GetValue<int>().ShouldBe(0);
        hired["selected"]!.GetValue<bool>().ShouldBeTrue();
        var linkedin = Options("source").Single(o => o!["value"]!.GetValue<string>() == "linkedin")!;
        linkedin["count"]!.GetValue<int>().ShouldBe(0);
        linkedin["selected"]!.GetValue<bool>().ShouldBeTrue();
        var counts = Options("stage").Select(o => o!["count"]!.GetValue<int>()).ToList();
        counts.ShouldBe(counts.OrderByDescending(x => x).ToList());
        result["items"].ShouldNotBeNull();
        result.Ids().ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_facet_option_count_equals_total_of_the_query_with_only_that_option_selected()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;
        await fx.Exec($"update recruit.application set sla_due_at = now() - interval '2 days' where id in ('{w.AppA}', '{w.AppC}')");
        var baseFilter = new Dictionary<string, object?> { ["applicationStatuses"] = new[] { "active" }, ["sources"] = new[] { "work.ua", "referral" } };

        async Task<int> Total(Dictionary<string, object?> filter) =>
            (await c.Search(new { filter, include = new[] { "total" } }))["total"]!.GetValue<int>();

        var facets = (await c.Search(new { filter = baseFilter, include = new[] { "facets" } }))["facets"]!.AsArray();
        facets.Select(f => f!["field"]!.GetValue<string>()).ShouldBe(["stage", "vacancy", "source", "recruiter", "overdue"]);
        var checkedOptions = 0;
        foreach (var facet in facets)
        {
            var field = facet!["field"]!.GetValue<string>();
            foreach (var option in facet["options"]!.AsArray())
            {
                var value = option!["value"]!.GetValue<string>();
                var filter = new Dictionary<string, object?>(baseFilter);
                switch (field)
                {
                    case "stage": filter["stages"] = new[] { value }; break;
                    case "vacancy": filter["vacancyIds"] = new[] { Guid.Parse(value) }; break;
                    case "source": filter["sources"] = new[] { value }; break;
                    case "recruiter": filter["recruiterIds"] = new[] { value }; break;
                    default: filter["overdue"] = bool.Parse(value); break;
                }
                (await Total(filter)).ShouldBe(option["count"]!.GetValue<int>(), $"{field} = {value}");
                checkedOptions++;
            }
        }
        checkedOptions.ShouldBeGreaterThan(8);
        var overdue = facets.Single(f => f!["field"]!.GetValue<string>() == "overdue")!["options"]!.AsArray();
        overdue.Single(o => o!["value"]!.GetValue<string>() == "true")!["count"]!.GetValue<int>().ShouldBe(2);
        overdue.Single(o => o!["value"]!.GetValue<string>() == "false")!["count"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public async Task The_recruiter_facet_labels_recruiters_by_name_and_the_candidate_counts_once_per_option()
    {
        var w = await BuildFilterWorld();
        var c = w.S.RecruiterEast;
        // Другий найм B на тому самому етапі, що й перший: кандидат у фасеті етапу рахується один раз.
        var v3 = await w.S.OpenVacancy();
        var app = await w.S.Apply(c, v3, w.B);
        await w.S.MoveOk(c, app, "screening");
        var second = await w.S.Apply(c, v3, w.A);
        await w.S.MoveOk(c, second, "screening");

        var facets = (await c.Search(new { include = new[] { "facets" } }))["facets"]!.AsArray();
        var stage = facets.Single(f => f!["field"]!.GetValue<string>() == "stage")!["options"]!.AsArray()
            .ToDictionary(o => o!["value"]!.GetValue<string>(), o => o!["count"]!.GetValue<int>());
        stage["screening"].ShouldBe(2); // A (два найми на screening) і B
        var recruiter = facets.Single(f => f!["field"]!.GetValue<string>() == "recruiter")!["options"]!.AsArray().Single()!;
        recruiter["value"]!.GetValue<Guid>().ShouldBe(w.S.RecruiterEastUser.Id);
        recruiter["label"]!.GetValue<string>().ShouldBe(w.S.RecruiterEastUser.Name);
    }

    // ---- Сторінки ----

    private async Task<(Slice1Scenario S, List<Guid> Ids)> BuildPagingWorld(int sameName = 8)
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var ids = new List<Guid>();
        var names = new List<string>();
        for (var i = 0; i < sameName; i++) names.Add($"Однаковий{s.Tag} Тест");
        names.AddRange([$"Єва{s.Tag} Тест", $"Іван{s.Tag} Тест", $"Їжак{s.Tag} Тест", $"Андрій{s.Tag} Тест", $"Богдан{s.Tag} Тест", $"Ярина{s.Tag} Тест", $"Юрій{s.Tag} Тест", $"Женя{s.Tag} Тест"]);
        foreach (var name in names) ids.Add(await s.NewCandidate(s.RecruiterEast, name));
        // Найми з різними строками лише в частини кандидатів: решта має null у nextDueAt.
        for (var i = 0; i < ids.Count; i += 3)
        {
            var app = await s.Apply(s.RecruiterEast, vacancy, ids[i]);
            await fx.Exec($"update recruit.application set sla_due_at = now() + interval '{1 + i % 4} days' where id = '{app}'");
        }
        return (s, ids);
    }

    [Theory]
    [InlineData("createdAt", "desc")]
    [InlineData("createdAt", "asc")]
    [InlineData("number", "desc")]
    [InlineData("number", "asc")]
    [InlineData("fullName", "asc")]
    [InlineData("fullName", "desc")]
    [InlineData("nextDueAt", "asc")]
    [InlineData("nextDueAt", "desc")]
    public async Task Paging_through_next_cursor_gives_every_row_exactly_once_in_the_declared_order(string field, string dir)
    {
        var (s, ids) = await BuildPagingWorld();
        var c = s.RecruiterEast;
        object Body(string? cursor) => new { q = s.Tag, sort = new { field, dir }, limit = 4, cursor, include = new[] { "total" } };

        var pages = await c.AllPages(Body(null), Body);

        var rows = pages.SelectMany(p => p["items"]!.AsArray()).ToList();
        rows.Select(r => r!["id"]!.GetValue<Guid>()).Order().ShouldBe(ids.Order().ToList());
        rows.Select(r => r!["id"]!.GetValue<Guid>()).Distinct().Count().ShouldBe(ids.Count);
        pages[0]["total"]!.GetValue<int>().ShouldBe(ids.Count);
        pages.Count.ShouldBe((int)Math.Ceiling(ids.Count / 4.0));
        pages[0]["prevCursor"].ShouldBeNull();
        pages[^1]["nextCursor"].ShouldBeNull();

        var sign = dir == "asc" ? 1 : -1;
        int ById(JsonNode a, JsonNode b) => sign * string.CompareOrdinal(a["id"]!.GetValue<Guid>().ToString(), b["id"]!.GetValue<Guid>().ToString());
        for (var i = 1; i < rows.Count; i++)
        {
            var (a, b) = (rows[i - 1]!, rows[i]!);
            int order = field switch
            {
                "createdAt" => ById(a, b),
                "number" => sign * a["number"]!.GetValue<long>().CompareTo(b["number"]!.GetValue<long>()) is var n and not 0 ? n : ById(a, b),
                "fullName" => sign * string.Compare(a["fullName"]!.GetValue<string>(), b["fullName"]!.GetValue<string>(),
                    new System.Globalization.CultureInfo("uk-UA"), System.Globalization.CompareOptions.None) is var f and not 0 ? f : ById(a, b),
                _ => NextDueOrder(a, b, sign) is var d and not 0 ? d : ById(a, b)
            };
            order.ShouldBeLessThanOrEqualTo(0, $"{field} {dir}: рядок {i}: {a["fullName"]} → {b["fullName"]}");
        }
        if (field == "nextDueAt")
        {
            var nulls = rows.Select(r => r!["nextDueAt"] is null).ToList();
            // asc: null наприкінці; desc: null на початку.
            nulls.SkipWhile(n => dir == "desc" ? n : !n).SkipWhile(n => dir == "desc" ? !n : n).ShouldBeEmpty();
            nulls.Any(n => n).ShouldBeTrue();
            nulls.Any(n => !n).ShouldBeTrue();
        }
    }

    private static int NextDueOrder(JsonNode a, JsonNode b, int sign)
    {
        var (x, y) = (a["nextDueAt"]?.GetValue<DateTimeOffset>(), b["nextDueAt"]?.GetValue<DateTimeOffset>());
        if (x is null && y is null) return 0;
        // PostgreSQL: NULLS LAST при asc, NULLS FIRST при desc.
        if (x is null) return sign > 0 ? 1 : -1;
        if (y is null) return sign > 0 ? -1 : 1;
        return sign * x.Value.CompareTo(y.Value);
    }

    [Theory]
    [InlineData("createdAt", "desc")]
    [InlineData("fullName", "asc")]
    [InlineData("nextDueAt", "asc")]
    public async Task A_candidate_inserted_between_pages_neither_duplicates_nor_loses_rows(string field, string dir)
    {
        var (s, ids) = await BuildPagingWorld(sameName: 3);
        var c = s.RecruiterEast;
        object Body(string? cursor) => new { q = s.Tag, sort = new { field, dir }, limit = 5, cursor };

        var first = await c.Search(Body(null));
        var seen = first.Ids();
        // Новий кандидат, що за всіма сортуваннями стоїть до курсора (А... і найновіший), і ще один після нього.
        var early = await s.NewCandidate(s.RecruiterEast, $"Аарон{s.Tag} Тест");
        var late = await s.NewCandidate(s.RecruiterEast, $"Яків{s.Tag} Тест");
        var cursor = first["nextCursor"]!.GetValue<string>();
        while (cursor is not null)
        {
            var page = await c.Search(Body(cursor));
            seen.AddRange(page.Ids());
            cursor = page["nextCursor"]?.GetValue<string>();
        }

        seen.Distinct().Count().ShouldBe(seen.Count, "жоден рядок не повторюється");
        foreach (var id in ids) seen.ShouldContain(id, "жоден з початкових рядків не губиться");
        // Нові рядки можуть з'явитися лише там, де їхнє місце ще попереду курсора, і не більше одного разу.
        foreach (var id in new[] { early, late }) seen.Count(x => x == id).ShouldBeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task Prev_cursor_returns_the_previous_page_in_the_same_order()
    {
        var (s, _) = await BuildPagingWorld();
        var c = s.RecruiterEast;
        foreach (var (field, dir) in new[] { ("createdAt", "desc"), ("fullName", "asc"), ("nextDueAt", "desc"), ("number", "asc") })
        {
            object Body(string? cursor) => new { q = s.Tag, sort = new { field, dir }, limit = 4, cursor };
            var page1 = await c.Search(Body(null));
            var page2 = await c.Search(Body(page1["nextCursor"]!.GetValue<string>()));
            var page3 = await c.Search(Body(page2["nextCursor"]!.GetValue<string>()));

            page2["prevCursor"].ShouldNotBeNull();
            var back = await c.Search(Body(page2["prevCursor"]!.GetValue<string>()));
            back.Ids().ShouldBe(page1.Ids(), $"{field} {dir}: prev від сторінки 2");
            back["prevCursor"].ShouldBeNull($"{field} {dir}: перед першою сторінкою нічого немає");
            back["nextCursor"].ShouldNotBeNull();
            // Вперед від сторінки 1 до 2 і до 3, а потім назад до 2.
            var back3 = await c.Search(Body(page3["prevCursor"]!.GetValue<string>()));
            back3.Ids().ShouldBe(page2.Ids(), $"{field} {dir}: prev від сторінки 3");
            var forwardAgain = await c.Search(Body(back3["nextCursor"]!.GetValue<string>()));
            forwardAgain.Ids().ShouldBe(page3.Ids(), $"{field} {dir}: next після prev");
        }
    }

    [Fact]
    public async Task A_cursor_from_another_query_or_sort_is_cursor_invalid()
    {
        var (s, _) = await BuildPagingWorld(sameName: 2);
        var c = s.RecruiterEast;
        var page = await c.Search(new { q = s.Tag, limit = 3, sort = new { field = "fullName", dir = "asc" } });
        var cursor = page["nextCursor"]!.GetValue<string>();

        foreach (var body in new object[]
                 {
                     new { q = s.Tag, limit = 3, sort = new { field = "fullName", dir = "desc" }, cursor },
                     new { q = s.Tag, limit = 3, sort = new { field = "number", dir = "asc" }, cursor },
                     new { q = "Тест", limit = 3, sort = new { field = "fullName", dir = "asc" }, cursor },
                     new { q = s.Tag, limit = 3, sort = new { field = "fullName", dir = "asc" }, filter = new { sources = new[] { "work.ua" } }, cursor }
                 })
        {
            var response = await c.Post($"{Api}/candidates/search", body);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            (await response.Code()).ShouldBe("cursor_invalid");
        }
        // Курсор іншого користувача з тим самим запитом нічого не розкриває: він діє лише в області свого власника.
        (await s.RecruiterWest.Search(new { q = s.Tag, limit = 3, sort = new { field = "fullName", dir = "asc" }, cursor })).Ids().ShouldBeEmpty();
    }

    [Fact]
    public async Task Total_is_exact_only_when_requested_and_default_page_size_is_fifty()
    {
        var s = await Slice1Scenario.Create(fx);
        for (var i = 0; i < 3; i++) await s.NewCandidate(s.RecruiterEast, $"Підрахунок{s.Tag}{i} Тест");

        var without = await s.RecruiterEast.Search(new { q = s.Tag });
        var with = await s.RecruiterEast.Search(new { q = s.Tag, include = new[] { "total" } });

        without["total"].ShouldBeNull();
        without["facets"].ShouldBeNull();
        with["total"]!.GetValue<int>().ShouldBe(3);
        with["facets"].ShouldBeNull();
        with["nextCursor"].ShouldBeNull();
    }
}
