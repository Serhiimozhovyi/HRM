using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Platform.Idempotency;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class IdempotencyTests(HrmFixture fx)
{
    private const string Url = SearchApi.Api + "/candidates";

    private static object Body(string name, string email) =>
        new { fullName = name, email, phones = Array.Empty<string>(), city = "Київ", sourceCode = "work.ua", consentGivenOn = "2026-12-01" };

    private static async Task<HttpResponseMessage> Post(ApiClient client, string? key, object body)
    {
        await client.EnsureAntiforgery();
        using var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(body, options: ApiClient.Json) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static string NewKey() => $"k{Guid.NewGuid():N}";

    private Task<int> CandidatesWithEmail(string email) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from recruit.candidate_identity where kind = 'email' and value = '{email}'");

    [Fact]
    public async Task Replay_returns_the_same_response_and_creates_nothing_new()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        var email = $"idem.{s.Tag}@example.test";
        var body = Body($"Ідемпотентний{s.Tag}", email);

        var first = await Post(s.RecruiterEast, key, body);
        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        first.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
        var firstText = await first.Content.ReadAsStringAsync();

        var second = await Post(s.RecruiterEast, key, body);
        second.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        second.Headers.Location.ShouldBe(first.Headers.Location);
        (await second.Content.ReadAsStringAsync()).ShouldBe(firstText);
        (await CandidatesWithEmail(email)).ShouldBe(1);
        second.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    [Fact]
    public async Task Same_key_with_a_different_body_is_422_idempotency_key_reused()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        (await Post(s.RecruiterEast, key, Body($"Перший{s.Tag}", $"a.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var other = await Post(s.RecruiterEast, key, Body($"Другий{s.Tag}", $"b.{s.Tag}@example.test"));
        other.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await other.Code()).ShouldBe("idempotency_key_reused");
    }

    [Fact]
    public async Task Key_spaces_are_per_actor()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        (await Post(s.RecruiterEast, key, Body($"Східний{s.Tag}", $"e.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var west = await Post(s.RecruiterWest, key, Body($"Західний{s.Tag}", $"w.{s.Tag}@example.test"));
        west.StatusCode.ShouldBe(HttpStatusCode.Created);
        west.Headers.Contains("Idempotency-Replayed").ShouldBeFalse();
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("кирилиця")]
    public async Task Invalid_key_is_400_and_missing_key_is_allowed_for_create(string key)
    {
        var s = await Slice1Scenario.Create(fx);
        var bad = await Post(s.RecruiterEast, key, Body($"Ключ{s.Tag}", $"k.{s.Tag}@example.test"));
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await bad.Code()).ShouldBe("idempotency_key_invalid");
        (await Post(s.RecruiterEast, new string('a', 65), Body($"Ключ{s.Tag}", $"k.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await Post(s.RecruiterEast, null, Body($"БезКлюча{s.Tag}", $"nk.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Concurrent_requests_with_one_key_create_one_candidate()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        var email = $"conc.{s.Tag}@example.test";
        var body = Body($"Паралель{s.Tag}", email);
        await s.RecruiterEast.EnsureAntiforgery();
        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Post(s.RecruiterEast, key, body)));

        responses.Count(r => r.StatusCode == HttpStatusCode.Created && !r.Headers.Contains("Idempotency-Replayed")).ShouldBe(1);
        foreach (var r in responses.Where(r => r.StatusCode != HttpStatusCode.Created || r.Headers.Contains("Idempotency-Replayed")))
        {
            if (r.StatusCode == HttpStatusCode.Created) continue; // повтор після завершення
            r.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await r.Code()).ShouldBe("idempotency_in_progress");
            r.Headers.RetryAfter.ShouldNotBeNull();
        }
        (await CandidatesWithEmail(email)).ShouldBe(1);
    }

    [Fact]
    public async Task Expired_reservation_is_taken_over_and_a_crash_after_commit_gives_candidate_exists_without_duplicate()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        var email = $"crash.{s.Tag}@example.test";
        var body = Body($"Збій{s.Tag}", email);
        (await Post(s.RecruiterEast, key, body)).StatusCode.ShouldBe(HttpStatusCode.Created);

        // Імітація збою: кандидата створено, а відповідь не збережено (бронь у in_progress, locked_until у минулому).
        await fx.Exec($"""
            update platform.idempotency_key set status = 'in_progress', response_status = null, response_protected = null, location = null,
                   locked_until = now() - interval '5 minutes'
            where key = '{key}'
            """);
        var retry = await Post(s.RecruiterEast, key, body);
        retry.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await retry.Code()).ShouldBe("candidate_exists");
        (await CandidatesWithEmail(email)).ShouldBe(1);

        // Бронь без завершення з активним locked_until блокує повтор.
        await fx.Exec($"update platform.idempotency_key set status = 'in_progress', response_status = null, response_protected = null, locked_until = now() + interval '5 minutes' where key = '{key}'");
        var locked = await Post(s.RecruiterEast, key, body);
        locked.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await locked.Code()).ShouldBe("idempotency_in_progress");
    }

    [Fact]
    public async Task Stored_response_is_ciphertext_and_409_is_replayed_but_400_is_not_stored()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        var email = $"enc.{s.Tag}@example.test";
        (await Post(s.RecruiterEast, key, Body($"Шифр{s.Tag} Прізвище", email))).StatusCode.ShouldBe(HttpStatusCode.Created);

        var stored = await fx.Sql<string>($"select response_protected as \"Value\" from platform.idempotency_key where key = '{key}'");
        stored.ShouldStartWith("v1:");
        stored.ShouldNotContain("Шифр");
        stored.ShouldNotContain(email);
        (await fx.Sql<string>($"select location as \"Value\" from platform.idempotency_key where key = '{key}'")).ShouldStartWith("/api/v1/recruiting/candidates/");

        // 409 candidate_exists теж зберігається й повторюється.
        var key2 = NewKey();
        var dupBody = Body($"Інше{s.Tag}", email);
        var c1 = await Post(s.RecruiterEast, key2, dupBody);
        c1.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var c2 = await Post(s.RecruiterEast, key2, dupBody);
        c2.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        c2.Headers.GetValues("Idempotency-Replayed").Single().ShouldBe("true");
        (await c2.Content.ReadAsStringAsync()).ShouldBe(await c1.Content.ReadAsStringAsync());

        // 400 (валідація) не зберігається: бронь знімається.
        var key3 = NewKey();
        var invalid = await Post(s.RecruiterEast, key3, new { fullName = "", email = (string?)null });
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.idempotency_key where key = '{key3}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Purge_job_removes_only_expired_keys()
    {
        var s = await Slice1Scenario.Create(fx);
        var oldKey = NewKey();
        var freshKey = NewKey();
        (await Post(s.RecruiterEast, oldKey, Body($"Старий{s.Tag}", $"old.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        (await Post(s.RecruiterEast, freshKey, Body($"Свіжий{s.Tag}", $"fresh.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        await fx.Exec($"update platform.idempotency_key set expires_at = now() - interval '1 minute' where key = '{oldKey}'");

        await using var scope = fx.Factory.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<IIdempotencyJobs>().Purge()).ShouldBeGreaterThanOrEqualTo(1);

        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.idempotency_key where key = '{oldKey}'")).ShouldBe(0);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.idempotency_key where key = '{freshKey}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Default_retention_is_24_hours()
    {
        var s = await Slice1Scenario.Create(fx);
        var key = NewKey();
        (await Post(s.RecruiterEast, key, Body($"Ттл{s.Tag}", $"ttl.{s.Tag}@example.test"))).StatusCode.ShouldBe(HttpStatusCode.Created);
        var hours = await fx.Sql<double>($"select extract(epoch from (expires_at - created_at)) / 3600 as \"Value\" from platform.idempotency_key where key = '{key}'");
        hours.ShouldBe(24, 0.01);
    }

    [Fact]
    public async Task Application_role_can_use_the_table_and_audit_does_not_log_it()
    {
        (await fx.Sql<bool>("select has_table_privilege('hrm_app', 'platform.idempotency_key', 'INSERT, SELECT, UPDATE, DELETE') as \"Value\"")).ShouldBeTrue();
        (await fx.Sql<int>("select count(*)::int as \"Value\" from audit.change_log where entity_type ilike '%IdempotencyKey%'")).ShouldBe(0);
    }
}
