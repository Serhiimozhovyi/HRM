extern alias worker;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Hrm.Modules.Audit.Infrastructure;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OutboxDispatchJob = worker::Hrm.Worker.Jobs.OutboxDispatchJob;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class PlatformTests(HrmFixture fx)
{
    [Fact]
    public async Task Anonymous_gets_401_and_user_without_permission_gets_403()
    {
        (await fx.Anonymous().Get("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var employee = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        (await employee.Get("/api/v1/me")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var forbidden = await employee.Get("/api/v1/recruiting/requisitions");
        forbidden.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        forbidden.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
    }

    [Fact]
    public async Task Unsafe_requests_without_the_xsrf_header_are_rejected()
    {
        var admin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));

        var response = await admin.Http.PutAsJsonAsyncNoToken("/api/v1/settings/toggles/org.import", new { enabled = true });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain("antiforgery");
    }

    [Fact]
    public async Task Bff_user_returns_name_permissions_and_scopes()
    {
        var root = Guid.NewGuid();
        var user = fx.ClientFor(await fx.CreateUser("recruiter", ScopeKind.Subtree, root, "Рекрутер Тест"));

        var me = await user.Read<JsonNode>(await user.Get("/bff/user"));

        me["name"]!.GetValue<string>().ShouldBe("Рекрутер Тест");
        me["permissions"]!.AsArray().Select(p => p!.GetValue<string>()).ShouldContain("recruiting.requisition.read");
        me["scopes"]![0]!["role"]!.GetValue<string>().ShouldBe("recruiter");
        me["scopes"]![0]!["scope"]!.GetValue<string>().ShouldBe("subtree");
        me["scopes"]![0]!["rootDepartmentId"]!.GetValue<Guid>().ShouldBe(root);
        (await fx.Anonymous().Get("/bff/user")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Health_and_openapi_are_available_anonymously()
    {
        var anon = fx.Anonymous();

        (await anon.Get("/health/live")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anon.Get("/health/ready")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var doc = await anon.Read<JsonNode>(await anon.Get("/openapi/v1.json"));
        doc["paths"]!.AsObject().ContainsKey("/api/v1/recruiting/requisitions").ShouldBeTrue();
    }

    [Fact]
    public async Task Openapi_keeps_onboarding_probation_contract_apart_from_recruiting_decision_schemas()
    {
        // Раніше DecisionRequest/DecisionDto Onboarding збігалися за ім'ям з Recruiting, і клієнт отримував чужу схему.
        var doc = await fx.Anonymous().Read<JsonNode>(await fx.Anonymous().Get("/openapi/v1.json"));
        var schemas = doc["components"]!["schemas"]!.AsObject();
        schemas["ProbationDecisionRequest"]!["properties"]!.AsObject().ContainsKey("newEndDate").ShouldBeTrue();
        schemas["ProbationDecisionDto"]!["properties"]!.AsObject().ContainsKey("readiness").ShouldBeTrue();
        schemas["DecisionRequest"]!["properties"]!.AsObject().ContainsKey("decision").ShouldBeFalse();
        schemas["HistoryItemDto"]!["properties"]!.AsObject().ContainsKey("kind").ShouldBeTrue(); // Onboarding; історія Psychology — ConsultationHistoryItemDto
    }

    [Fact]
    public async Task Disabled_toggle_hides_the_feature_and_can_be_switched_back()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var admin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        try
        {
            (await admin.Put("/api/v1/settings/toggles/recruiting.requisitions", new { enabled = false })).EnsureSuccessStatusCode();
            (await manager.Get("/api/v1/recruiting/requisitions")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

            var toggles = (await admin.Read<JsonNode>(await admin.Get("/api/v1/settings/toggles"))).AsArray();
            toggles.Single(t => t!["key"]!.GetValue<string>() == "recruiting.requisitions")!["enabled"]!.GetValue<bool>().ShouldBeFalse();
            toggles.ShouldAllBe(t => !string.IsNullOrWhiteSpace(t!["title"]!.GetValue<string>()) && !string.IsNullOrWhiteSpace(t["purpose"]!.GetValue<string>()));
        }
        finally
        {
            await admin.Put("/api/v1/settings/toggles/recruiting.requisitions", new { enabled = true });
        }
        (await manager.Get("/api/v1/recruiting/requisitions")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await admin.Put("/api/v1/settings/toggles/no.such", new { enabled = true })).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Outbox_job_checks_its_toggle_on_every_tick()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var id = (await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        await manager.Post($"/api/v1/recruiting/requisitions/{id}/submit");
        var admin = fx.ClientFor(await fx.CreateUser("it_admin", ScopeKind.All, null));
        string Status() => $"select status as \"Value\" from platform.outbox_message where payload->>'RequisitionId' = '{id}'";

        async Task RunJob()
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            await new OutboxDispatchJob(sp.GetRequiredService<IFeatureToggles>(), sp.GetRequiredService<OutboxDispatcher>(),
                NullLogger<OutboxDispatchJob>.Instance).Run(CancellationToken.None);
        }

        try
        {
            (await admin.Put("/api/v1/settings/toggles/platform.outbox-dispatch", new { enabled = false })).EnsureSuccessStatusCode();
            await RunJob();
            (await fx.Sql<string>(Status())).ShouldBe("pending");
        }
        finally
        {
            await admin.Put("/api/v1/settings/toggles/platform.outbox-dispatch", new { enabled = true });
        }
        await RunJob();
        (await fx.Sql<string>(Status())).ShouldBe("processed");
    }

    [Fact]
    public async Task Undeliverable_outbox_message_is_retried_with_backoff_and_then_marked_dead()
    {
        var id = Guid.CreateVersion7();
        await fx.Exec($"insert into platform.outbox_message (id, type, payload, status, attempts, created_at, next_attempt_at) values ('{id}', 'No.Such.Event, Nowhere', '[]', 'pending', 0, now() - interval '1 year', now())");

        // Рівно одна пачка за крок: найстаріша дата ставить наше повідомлення першим у пачці, тож воно отримує рівно одну спробу,
        // скільки б інших подій не лишили попередні тести (повторний прохід циклом міг би дати другу спробу після затримки).
        // Затримка рахується від моменту позначення нашого повідомлення, а не від кінця пачки: у пачці можуть бути десятки подій інших тестів,
        // і їхня доставка триває секундами, тож порівняння з now() після пачки (20 с backoff проти «now() + 10 с») залежало від тривалості пачки.
        // Межі — від годинника до й після пачки (той самий системний TimeProvider), тож перевірка точна й не залежить від швидкості доставки.
        var before = DateTimeOffset.UtcNow;
        await DispatchOneBatch();
        var after = DateTimeOffset.UtcNow;
        (await fx.Sql<int>($"select attempts as \"Value\" from platform.outbox_message where id = '{id}'")).ShouldBe(1);
        var next = await fx.Sql<DateTime>($"select next_attempt_at as \"Value\" from platform.outbox_message where id = '{id}'");
        var backoff = TimeSpan.FromSeconds(20); // 2^1 × 10 с після першої невдалої спроби
        var tolerance = TimeSpan.FromMilliseconds(1); // timestamptz зберігає мікросекунди
        new DateTimeOffset(DateTime.SpecifyKind(next, DateTimeKind.Utc)).ShouldBeInRange(before + backoff - tolerance, after + backoff + tolerance);

        for (var i = 0; i < 12; i++)
        {
            await fx.Exec($"update platform.outbox_message set next_attempt_at = now() where id = '{id}' and status = 'pending'");
            await DispatchOneBatch();
        }
        (await fx.Sql<string>($"select status as \"Value\" from platform.outbox_message where id = '{id}'")).ShouldBe("dead");
        (await fx.Sql<int>($"select attempts as \"Value\" from platform.outbox_message where id = '{id}'")).ShouldBe(OutboxDispatcher.MaxAttempts);
    }

    private async Task DispatchOneBatch()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None);
    }

    [Fact]
    public async Task Audit_log_rejects_updates_and_deletes()
    {
        await fx.CreateUser("employee", ScopeKind.Own, null);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var any = await scope.ServiceProvider.GetRequiredService<AuditDbContext>().AuditEntries.AsNoTracking().FirstAsync();

        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"update audit.change_log set action = 'x' where id = '{any.Id}'"));
        await Should.ThrowAsync<PostgresException>(() => fx.Exec($"delete from audit.change_log where id = '{any.Id}'"));
        await Should.ThrowAsync<PostgresException>(() => fx.Exec("truncate audit.change_log"));
    }

    [Fact]
    public async Task Base_reference_data_is_seeded_by_migrations()
    {
        (await fx.Sql<int>("select count(*)::int as \"Value\" from access.role where is_system")).ShouldBe(17); // 9 базових + facilities + psych_lead + military_clerk + military_lead + learning_admin + veteran_coordinator + veteran_lead + finance
        (await fx.Sql<int>("select count(*)::int as \"Value\" from notify.template where code = 'requisition.submitted'")).ShouldBe(2);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from notify.template where subject like '%Talent OS%' or body like '%Talent OS%'")).ShouldBe(0);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from notify.template where code = 'requisition.submitted' and subject like 'HRM AgriChain:%'")).ShouldBe(1);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from settings.feature_toggle")).ShouldBeGreaterThanOrEqualTo(4);
        (await fx.Sql<int>("select count(*)::int as \"Value\" from access.role_permission rp join access.role r on r.id = rp.role_id where r.code = 'hr_admin' and rp.permission_code = 'recruiting.requisition.approve'")).ShouldBe(1);
    }
}

internal static class HttpExtensions
{
    public static Task<HttpResponseMessage> PutAsJsonAsyncNoToken(this HttpClient http, string url, object body) =>
        http.PutAsync(url, JsonContent.Create(body));
}
