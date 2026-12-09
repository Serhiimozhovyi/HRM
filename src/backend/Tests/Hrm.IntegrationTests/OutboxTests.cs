using System.Text.Json.Nodes;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class OutboxTests(HrmFixture fx)
{
    private async Task<Guid> Enqueue(Guid marker, string status = "pending", string next = "now()")
    {
        var id = Guid.CreateVersion7();
        await fx.Exec($"""
            insert into platform.outbox_message (id, type, payload, status, attempts, created_at, next_attempt_at)
            values ('{id}', 'tests.ping', jsonb_build_object('Marker', '{marker}'), '{status}', 0, now(), {next})
            """);
        return id;
    }

    private Task<int> InboxItems(Guid marker) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where dedupe_key = 'ping:{marker}'");

    private Task<string> Status(Guid id) =>
        fx.Sql<string>($"select status as \"Value\" from platform.outbox_message where id = '{id}'");

    private static int Calls(Dictionary<Guid, int> calls, Guid marker)
    {
        lock (calls) return calls.GetValueOrDefault(marker);
    }

    [Fact]
    public async Task Events_are_stored_under_stable_names()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var hr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.All, null));
        var org = await fx.ImportSample(hr, tag);
        var manager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, org.Sales));
        var id = (await manager.Read<JsonNode>(await manager.Post("/api/v1/recruiting/requisitions", new { staffingUnitId = org.EastUnit, headcount = 1 })))["id"]!.GetValue<Guid>();
        await manager.Post($"/api/v1/recruiting/requisitions/{id}/submit");

        (await fx.Sql<string>($"select type as \"Value\" from platform.outbox_message where payload->>'RequisitionId' = '{id}'"))
            .ShouldBe("recruiting.requisition-submitted");
        (await fx.Sql<string>($"select type as \"Value\" from platform.outbox_message where payload->>'Source' = '{org.Source}'"))
            .ShouldBe("org.imported");
    }

    [Fact]
    public async Task Handler_effects_and_inbox_row_commit_together_and_a_replay_after_a_crash_does_not_duplicate_effects()
    {
        var marker = Guid.NewGuid();
        var id = await Enqueue(marker);

        await fx.Dispatch();

        (await Status(id)).ShouldBe("processed");
        (await InboxItems(marker)).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from platform.inbox_message where message_id = '{id}'")).ShouldBe(2);

        // Збій між комітом обробника й позначкою «processed»: рядок outbox лишається в обробці.
        await fx.Exec($"update platform.outbox_message set status = 'processing', processed_at = null, next_attempt_at = now() - interval '1 minute' where id = '{id}'");
        await fx.Dispatch();

        (await Status(id)).ShouldBe("processed");
        (await InboxItems(marker)).ShouldBe(1);
        Calls(TestPingFirstHandler.Calls, marker).ShouldBe(1);
        Calls(TestPingSecondHandler.Calls, marker).ShouldBe(1);
    }

    [Fact]
    public async Task Failing_second_handler_does_not_rerun_the_first_one()
    {
        var marker = Guid.NewGuid();
        lock (TestPingSecondHandler.FailFor) TestPingSecondHandler.FailFor.Add(marker);
        var id = await Enqueue(marker);
        try
        {
            await fx.Dispatch();
            (await Status(id)).ShouldBe("pending");
            (await fx.Sql<int>($"select attempts as \"Value\" from platform.outbox_message where id = '{id}'")).ShouldBe(1);
            (await InboxItems(marker)).ShouldBe(1);
        }
        finally
        {
            lock (TestPingSecondHandler.FailFor) TestPingSecondHandler.FailFor.Remove(marker);
        }

        await fx.Exec($"update platform.outbox_message set next_attempt_at = now() where id = '{id}'");
        await fx.Dispatch();

        (await Status(id)).ShouldBe("processed");
        Calls(TestPingFirstHandler.Calls, marker).ShouldBe(1);
        Calls(TestPingSecondHandler.Calls, marker).ShouldBe(2);
        (await InboxItems(marker)).ShouldBe(1);
    }

    [Fact]
    public async Task Expired_lease_is_reclaimed_but_a_live_lease_is_left_alone()
    {
        var live = Guid.NewGuid();
        var expired = Guid.NewGuid();
        var liveId = await Enqueue(live, "processing", "now() + interval '10 minutes'");
        var expiredId = await Enqueue(expired, "processing", "now() - interval '1 second'");

        await fx.Dispatch();

        (await Status(expiredId)).ShouldBe("processed");
        Calls(TestPingFirstHandler.Calls, expired).ShouldBe(1);
        (await Status(liveId)).ShouldBe("processing");
        Calls(TestPingFirstHandler.Calls, live).ShouldBe(0);
    }

    [Fact]
    public async Task Failed_save_does_not_leave_audit_rows_behind_for_a_retry()
    {
        var subject = Guid.NewGuid().ToString();
        await fx.CreateUser("employee", ScopeKind.Own, null);
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var existing = await db.Users.AsNoTracking().FirstAsync();
        var good = new AccessUser(subject, "Добрий", null);
        var duplicate = new AccessUser(existing.KeycloakId, "Дубль", null);
        db.Users.AddRange(good, duplicate);

        var ex = await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync());
        ex.InnerException.ShouldBeOfType<PostgresException>().SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        db.Entry(duplicate).State = EntityState.Detached;
        await db.SaveChangesAsync();

        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_id = '{good.Id}'")).ShouldBe(1);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from audit.change_log where entity_id = '{duplicate.Id}'")).ShouldBe(0);
    }
}
