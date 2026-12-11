using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Hrm.Modules.Files.Contracts;
using Hrm.Modules.Recruiting.Application;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>Виправлення за рев'ю PR 1 «API для інтерфейсу найму» і потреби прототипу v4 (TDD, «Зміни після рев'ю PR 1»).</summary>
[Collection("hrm")]
public class RecruitingApiReviewTests(HrmFixture fx)
{
    private const string Api = SearchApi.Api;

    private static string NewKey() => $"k{Guid.NewGuid():N}";

    private static async Task<HttpResponseMessage> PostWithKey(ApiClient client, string url, string? key, object body)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static object CandidateBody(string name, string email) =>
        new { fullName = name, email, phones = Array.Empty<string>(), city = "Київ", sourceCode = "work.ua", consentGivenOn = "2026-12-01" };

    // ---- Ідемпотентність: обрив з'єднання після коміту ----

    /// <summary>Обриває з'єднання клієнта в момент, коли обробник створення вже закомітив кандидата й будує картку.</summary>
    private sealed class AbortAfterCommitFileStore(IFileStore inner, IHttpContextAccessor accessor) : IFileStore
    {
        public Task<StoredFile> Save(FileOwner owner, Stream content, string name, string contentType, CancellationToken ct = default) =>
            inner.Save(owner, content, name, contentType, ct);

        public Task<FileContent> Open(Guid fileId, CancellationToken ct = default) => inner.Open(fileId, ct);

        public Task<IReadOnlyList<StoredFile>> Describe(IReadOnlyCollection<Guid> fileIds, CancellationToken ct = default)
        {
            accessor.HttpContext?.Abort();
            ct.ThrowIfCancellationRequested(); // як будь-який запит до БД з токеном обірваного запиту
            return inner.Describe(fileIds, ct);
        }

        public Task Delete(Guid fileId, CancellationToken ct = default) => inner.Delete(fileId, ct);

        public Task Reassign(IReadOnlyCollection<Guid> fileIds, FileOwner newOwner, CancellationToken ct = default) =>
            inner.Reassign(fileIds, newOwner, ct);
    }

    [Fact]
    public async Task Client_abort_after_commit_still_stores_201_and_the_retry_replays_it_instead_of_candidate_exists()
    {
        var s = await Slice1Scenario.Create(fx);
        using var aborting = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IFileStore));
            services.AddScoped<IFileStore>(sp => new AbortAfterCommitFileStore(
                (IFileStore)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!), sp.GetRequiredService<IHttpContextAccessor>()));
        }));
        var client = HrmFixture.ClientOn(aborting, s.RecruiterEastUser);
        var key = NewKey();
        var email = $"abort.{s.Tag}@example.test";
        var body = CandidateBody($"Обрив{s.Tag} Зʼєднання", email);

        var clientSawAbort = false;
        try { await PostWithKey(client, $"{Api}/candidates", key, body); }
        catch (Exception) { clientSawAbort = true; }
        clientSawAbort.ShouldBeTrue("клієнт мав побачити обрив з'єднання");

        // Обробник дійшов до кінця попри обрив: відповідь збережено.
        string? status = null;
        for (var i = 0; i < 100 && status != "completed"; i++)
        {
            await Task.Delay(100);
            status = await fx.Sql<string?>($"select status as \"Value\" from platform.idempotency_key where key = '{key}'");
        }
        status.ShouldBe("completed");

        var retry = await PostWithKey(s.RecruiterEast, $"{Api}/candidates", key, body);
        retry.StatusCode.ShouldBe(HttpStatusCode.Created);
        retry.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        var created = await s.RecruiterEast.Read<JsonNode>(retry);
        (await fx.Sql<Guid>($"select candidate_id as \"Value\" from recruit.candidate_identity where kind = 'email' and value = '{email}'"))
            .ShouldBe(created["id"]!.GetValue<Guid>());
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.candidate_identity where kind = 'email' and value = '{email}'")).ShouldBe(1);
    }

    // ---- Ідемпотентність прив'язки до вакансії (прототип v4) ----

    [Fact]
    public async Task Applying_to_a_vacancy_with_a_key_is_replayed_and_creates_one_application()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Прив'язка{s.Tag}");
        var key = NewKey();
        var url = $"{Api}/vacancies/{vacancy}/applications";

        var first = await PostWithKey(s.RecruiterEast, url, key, new { candidateId = candidate, sendLetter = false });
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var second = await PostWithKey(s.RecruiterEast, url, key, new { candidateId = candidate, sendLetter = false });
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await second.Content.ReadAsStringAsync()).ShouldBe(await first.Content.ReadAsStringAsync());
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where candidate_id = '{candidate}'")).ShouldBe(1);

        // Без ключа природний захист: другий найм на ту саму вакансію — 409 application_exists.
        var again = await PostWithKey(s.RecruiterEast, url, null, new { candidateId = candidate, sendLetter = false });
        again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await again.Code()).ShouldBe("application_exists");
    }

    [Fact]
    public async Task Continue_by_contact_with_a_key_is_replayed_and_the_vacancy_is_part_of_the_route()
    {
        var s = await Slice1Scenario.Create(fx);
        var west = await s.OpenVacancy(west: true);
        var east = await s.OpenVacancy();
        var email = Slice1Scenario.UniqueEmail("contact");
        var hidden = await s.NewCandidate(s.RecruiterWest, $"Закритий{s.Tag}", email);
        await s.Apply(s.RecruiterWest, west, hidden);
        var key = NewKey();
        var url = $"{Api}/vacancies/{east}/applications/by-contact";

        var first = await PostWithKey(s.RecruiterEast, url, key, new { email, sendLetter = false });
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        var second = await PostWithKey(s.RecruiterEast, url, key, new { email, sendLetter = false });
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.application where candidate_id = '{hidden}' and vacancy_id = '{east}'")).ShouldBe(1);

        // Без вакансії операції немає: маршрут без id вакансії не існує.
        (await PostWithKey(s.RecruiterEast, $"{Api}/vacancies/applications/by-contact", NewKey(), new { email })).StatusCode
            .ShouldBe(HttpStatusCode.NotFound);
    }

    // ---- Створення кандидата: кілька телефонів, дата згоди, порожнє місто (прототип v4) ----

    [Fact]
    public async Task Create_keeps_all_phones_the_consent_date_and_an_empty_city_stays_empty()
    {
        var s = await Slice1Scenario.Create(fx);
        var phones = new[] { Slice1Scenario.RandomPhoneDigits(), Slice1Scenario.RandomPhoneDigits(), Slice1Scenario.RandomPhoneDigits() };
        var created = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidates", new
        {
            fullName = $"Багатотелефонний{s.Tag}", email = Slice1Scenario.UniqueEmail(), phones, city = "", sourceCode = "work.ua",
            consentGivenOn = "2026-11-20"
        }));

        var card = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Get($"{Api}/candidates/{created["id"]}"));
        foreach (var dto in new[] { created, card })
        {
            dto["phones"]!.AsArray().Select(p => p!.GetValue<string>()).ShouldBe(phones.Select(p => "38" + p), ignoreOrder: true);
            dto["city"].ShouldBeNull();
            dto["consentGivenOn"]!.GetValue<string>().ShouldBe("2026-11-20");
        }
    }

    // ---- Область «своє»: вакансії власних наймів у фільтрі й фасеті ----

    [Fact]
    public async Task Own_scope_recruiter_filters_and_sees_facets_by_vacancies_of_own_applications_in_other_departments()
    {
        var s = await Slice1Scenario.Create(fx);
        var west = await s.OpenVacancy(west: true);
        var otherWest = await s.OpenVacancy(west: true);
        var ownUser = await fx.CreateUser("recruiter", ScopeKind.Own, null);
        var own = fx.ClientFor(ownUser);
        var candidate = await s.NewCandidate(s.RecruiterWest, $"Власний{s.Tag} Найм");
        var application = await s.Apply(s.RecruiterWest, west, candidate);
        // Найм і кандидата створив користувач з областю «своє» (раніше працював у Західному підрозділі).
        await fx.Exec($"update recruit.candidate set created_by = '{ownUser.Id}' where id = '{candidate}'");
        await fx.Exec($"update recruit.application set created_by = '{ownUser.Id}' where id = '{application}'");

        (await own.IdsOf(q: s.Tag)).ShouldBe([candidate]);
        var filtered = await own.Search(new { q = s.Tag, filter = new { vacancyIds = new[] { west } }, include = new[] { "total", "facets" } });
        filtered.Ids().ShouldBe([candidate]);
        filtered["total"]!.GetValue<int>().ShouldBe(1);
        var vacancyOptions = filtered["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "vacancy")!["options"]!.AsArray();
        var option = vacancyOptions.Single(o => o!["value"]!.GetValue<string>() == west.ToString())!;
        option["label"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        option["count"]!.GetValue<int>().ShouldBe(1);
        option["selected"]!.GetValue<bool>().ShouldBeTrue();

        // Вакансія того самого чужого підрозділу без власних наймів лишається невидимою: порожньо й без підпису.
        var foreign = await own.Search(new { filter = new { vacancyIds = new[] { otherWest } }, include = new[] { "facets" } });
        foreign.Ids().ShouldBeEmpty();
        foreign["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "vacancy")!["options"]!.AsArray()
            .ShouldNotContain(o => o!["value"]!.GetValue<string>() == otherWest.ToString());
    }

    // ---- Фасет рекрутера не підписує довільний id ----

    [Fact]
    public async Task Recruiter_facet_never_labels_a_user_who_is_not_a_recruiter_of_a_visible_application()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"Рекрутерний{s.Tag}"));

        var result = await s.RecruiterEast.Search(new { filter = new { recruiterIds = new[] { s.ManagerUser.Id.ToString(), "me" } }, include = new[] { "facets" } });
        var text = result.ToJsonString();
        text.ShouldNotContain(s.ManagerUser.Id.ToString());
        text.ShouldNotContain(s.ManagerUser.Name);
        var options = result["facets"]!.AsArray().Single(f => f!["field"]!.GetValue<string>() == "recruiter")!["options"]!.AsArray();
        options.Single(o => o!["value"]!.GetValue<string>() == s.RecruiterEastUser.Id.ToString())!["label"]!.GetValue<string>()
            .ShouldBe(s.RecruiterEastUser.Name);
    }

    // ---- Бюджет часу ----

    [Fact]
    public async Task Exhausted_budgets_return_the_page_with_null_total_facets_and_view_counts_and_the_timed_out_flags()
    {
        var s = await Slice1Scenario.Create(fx);
        var candidate = await s.NewCandidate(s.RecruiterEast, $"Бюджетний{s.Tag}");
        using var tight = fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services => services.AddSingleton(new SearchBudgets
        {
            Total = TimeSpan.Zero, Facets = TimeSpan.Zero, ViewCounts = TimeSpan.Zero
        })));
        var client = HrmFixture.ClientOn(tight, s.RecruiterEastUser);

        var result = await client.Search(new { q = s.Tag, include = new[] { "total", "facets" } });
        result.Ids().ShouldBe([candidate]);
        result["total"].ShouldBeNull();
        result["totalTimedOut"]!.GetValue<bool>().ShouldBeTrue();
        result["facets"].ShouldBeNull();
        result["facetsTimedOut"]!.GetValue<bool>().ShouldBeTrue();

        var views = (await client.Read<JsonNode>(await client.Get($"{Api}/candidate-views?counts=true"))).AsArray();
        views.ShouldNotBeEmpty();
        foreach (var view in views)
        {
            view!["count"].ShouldBeNull();
            view["countTimedOut"]!.GetValue<bool>().ShouldBeTrue();
        }

        // Звичайні бюджети: усе пораховано, прапорці false.
        var normal = await s.RecruiterEast.Search(new { q = s.Tag, include = new[] { "total", "facets" } });
        normal["total"]!.GetValue<int>().ShouldBe(1);
        normal["totalTimedOut"]!.GetValue<bool>().ShouldBeFalse();
        normal["facetsTimedOut"]!.GetValue<bool>().ShouldBeFalse();
    }

    // ---- Курсор і сортування ----

    private static JsonObject DecodeCursor(string cursor)
    {
        var padded = cursor.Replace('-', '+').Replace('_', '/');
        padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
        return JsonNode.Parse(Convert.FromBase64String(padded))!.AsObject();
    }

    private static string EncodeCursor(JsonObject cursor) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(cursor.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task Cursor_values_are_checked_a_due_date_with_an_offset_works_and_a_non_number_is_cursor_invalid()
    {
        var s = await Slice1Scenario.Create(fx);
        var vacancy = await s.OpenVacancy();
        for (var i = 0; i < 3; i++)
            await s.Apply(s.RecruiterEast, vacancy, await s.NewCandidate(s.RecruiterEast, $"Курсорний{s.Tag} {i}"));

        object Body(string field, string? cursor) => new { q = s.Tag, sort = new { field, dir = "asc" }, limit = 1, cursor };

        var first = await s.RecruiterEast.Search(Body("nextDueAt", null));
        var cursor = DecodeCursor(first["nextCursor"]!.GetValue<string>());
        var due = DateTimeOffset.Parse(cursor["v"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
        var expected = (await s.RecruiterEast.Search(Body("nextDueAt", first["nextCursor"]!.GetValue<string>()))).Ids();
        cursor["v"] = due.ToOffset(TimeSpan.FromHours(2)).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var shifted = await s.RecruiterEast.Post($"{Api}/candidates/search", Body("nextDueAt", EncodeCursor(cursor)));
        shifted.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await s.RecruiterEast.Read<JsonNode>(shifted)).Ids().ShouldBe(expected);

        var byNumber = await s.RecruiterEast.Search(Body("number", null));
        var numberCursor = DecodeCursor(byNumber["nextCursor"]!.GetValue<string>());
        numberCursor["v"] = "не число";
        var bad = await s.RecruiterEast.Post($"{Api}/candidates/search", Body("number", EncodeCursor(numberCursor)));
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await bad.Code()).ShouldBe("cursor_invalid");
    }

    [Fact]
    public async Task Sort_without_dir_uses_the_field_default_newest_first_for_created_at()
    {
        var s = await Slice1Scenario.Create(fx);
        var older = await s.NewCandidate(s.RecruiterEast, $"Сортований{s.Tag} Перший");
        var newer = await s.NewCandidate(s.RecruiterEast, $"Сортований{s.Tag} Другий");

        (await s.RecruiterEast.Search(new { q = s.Tag, sort = new { field = "createdAt" } })).Ids().ShouldBe([newer, older]);
        (await s.RecruiterEast.Search(new { q = s.Tag, sort = new { field = "number" } })).Ids().ShouldBe([newer, older]);
        (await s.RecruiterEast.Search(new { q = s.Tag, sort = new { field = "createdAt", dir = "asc" } })).Ids().ShouldBe([older, newer]);

        var view = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidate-views",
            new { name = $"Без напряму {s.Tag}", sort = new { field = "fullName" } }));
        view["sort"]!["dir"]!.GetValue<string>().ShouldBe("asc");
    }

    // ---- Види: назви без урахування регістру, паралельні створення, копії довгих назв ----

    [Fact]
    public async Task Parallel_creates_of_one_name_in_different_case_give_one_view_and_view_name_exists()
    {
        var s = await Slice1Scenario.Create(fx);
        await s.RecruiterEast.EnsureAntiforgery();
        var names = new[] { $"Паралельний {s.Tag}", $"ПАРАЛЕЛЬНИЙ {s.Tag.ToUpperInvariant()}", $"паралельний {s.Tag}", $"Паралельний {s.Tag}" };
        var responses = await Task.WhenAll(names.Select(name => s.RecruiterEast.Post($"{Api}/candidate-views", new { name })));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created).ShouldBe(1);
        foreach (var r in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            r.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await r.Code()).ShouldBe("view_name_exists");
        }
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.saved_view where owner_user_id = '{s.RecruiterEastUser.Id}' and lower(name) = lower('Паралельний {s.Tag}')"))
            .ShouldBe(1);

        // Унікальність тримає й сама БД (індекс за lower(name)), не лише перевірка в обробнику.
        await Should.ThrowAsync<Npgsql.PostgresException>(() => fx.Exec($$"""
            insert into recruit.saved_view (id, owner_user_id, list_key, name, filter, sort, columns, is_default, sort_order, created_at)
            values (gen_random_uuid(), '{{s.RecruiterEastUser.Id}}', 'candidates', 'ПАРАЛЕЛЬНИЙ {{s.Tag}}', '{}', '{}', '[]', false, 99, now())
            """));
    }

    [Fact]
    public async Task Copies_of_a_100_character_name_stay_within_the_limit_and_distinct()
    {
        var s = await Slice1Scenario.Create(fx);
        var name = (s.Tag + new string('Д', 100))[..100];
        var source = await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidate-views", new { name }));

        var copies = new List<string>();
        for (var i = 0; i < 3; i++)
            copies.Add((await s.RecruiterEast.Read<JsonNode>(await s.RecruiterEast.Post($"{Api}/candidate-views/{source["id"]}/copy")))["name"]!.GetValue<string>());

        copies.ShouldAllBe(c => c.Length <= 100 && c.Contains("(копія)"));
        copies.Distinct(StringComparer.OrdinalIgnoreCase).Count().ShouldBe(3);
    }
}
