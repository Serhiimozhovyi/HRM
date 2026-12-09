extern alias worker;
using System.Reflection;
using Hangfire;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Modules.Notifications.Domain;
using Hrm.Modules.Notifications.Infrastructure;
using EmailSendJob = worker::Hrm.Worker.Jobs.EmailSendJob;
using OutboxDispatchJob = worker::Hrm.Worker.Jobs.OutboxDispatchJob;

namespace Hrm.IntegrationTests;

[Collection("hrm")]
public class EmailQueueTests(HrmFixture fx)
{
    private async Task<List<string>> Queue(int count)
    {
        var tag = Guid.NewGuid().ToString("N")[..8];
        var addresses = Enumerable.Range(0, count).Select(i => $"{tag}-{i}@example.test").ToList();
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        foreach (var a in addresses) db.EmailOutbox.Add(new EmailOutboxItem(null, a, "Тема", "Текст", $"test:{a}"));
        await db.SaveChangesAsync();
        return addresses;
    }

    // Спільна тестова БД може містити листи інших тестів, тож відправляємо пачками, доки черга не спорожніє.
    private async Task<int> Send()
    {
        var total = 0;
        for (var i = 0; i < 50; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var sent = await scope.ServiceProvider.GetRequiredService<IEmailQueueProcessor>().SendPending();
            if (sent == 0) break;
            total += sent;
        }
        return total;
    }

    private static string Quote(IEnumerable<string> values) => string.Join(",", values.Select(v => $"'{v}'"));

    [Fact]
    public async Task Parallel_senders_claim_different_messages_and_each_email_is_sent_once()
    {
        var addresses = await Queue(30);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Send()));

        foreach (var a in addresses) fx.Email.Sent.Count(m => m.To == a).ShouldBe(1, a);
        (await fx.Sql<int>($"select count(*)::int as \"Value\" from notify.email_outbox where to_email in ({Quote(addresses)}) and status = 'sent'")).ShouldBe(30);
    }

    [Fact]
    public async Task Failed_send_backs_off_exponentially_and_becomes_failed_after_max_attempts()
    {
        var address = (await Queue(1)).Single();
        lock (fx.Email.Sent) fx.Email.FailFor.Add(address);
        try
        {
            await Send();
            var where = $"to_email = '{address}'";
            (await fx.Sql<string>($"select status as \"Value\" from notify.email_outbox where {where}")).ShouldBe("pending");
            (await fx.Sql<int>($"select attempts as \"Value\" from notify.email_outbox where {where}")).ShouldBe(1);
            (await fx.Sql<bool>($"select next_attempt_at > now() + interval '20 seconds' as \"Value\" from notify.email_outbox where {where}")).ShouldBeTrue();

            // Поки час наступної спроби не настав, лист не береться.
            await Send();
            (await fx.Sql<int>($"select attempts as \"Value\" from notify.email_outbox where {where}")).ShouldBe(1);

            for (var i = 0; i < 6; i++)
            {
                await fx.Exec($"update notify.email_outbox set next_attempt_at = now() where {where} and status = 'pending'");
                await Send();
            }
            (await fx.Sql<string>($"select status as \"Value\" from notify.email_outbox where {where}")).ShouldBe("failed");
            (await fx.Sql<int>($"select attempts as \"Value\" from notify.email_outbox where {where}")).ShouldBe(5);
            fx.Email.Sent.ShouldNotContain(m => m.To == address);
            // Текст помилки транспорту містить адресу: у БД лишається лише знеособлений опис.
            var lastError = await fx.Sql<string>($"select last_error as \"Value\" from notify.email_outbox where {where}");
            lastError.ShouldNotBeNullOrEmpty();
            lastError.ShouldNotContain(address);
            lastError.ShouldNotContain("@");
        }
        finally
        {
            lock (fx.Email.Sent) fx.Email.FailFor.Remove(address);
        }
    }

    [Fact]
    public async Task Expired_sending_lease_is_reclaimed_and_a_live_one_is_not()
    {
        var addresses = await Queue(2);
        await fx.Exec($"update notify.email_outbox set status = 'sending', next_attempt_at = now() + interval '5 minutes' where to_email = '{addresses[0]}'");
        await fx.Exec($"update notify.email_outbox set status = 'sending', next_attempt_at = now() - interval '1 second' where to_email = '{addresses[1]}'");

        await Send();

        fx.Email.Sent.ShouldNotContain(m => m.To == addresses[0]);
        fx.Email.Sent.Count(m => m.To == addresses[1]).ShouldBe(1);
        (await fx.Sql<string>($"select status as \"Value\" from notify.email_outbox where to_email = '{addresses[0]}'")).ShouldBe("sending");
    }

    [Theory]
    [InlineData(typeof(EmailSendJob))]
    [InlineData(typeof(OutboxDispatchJob))]
    public void Hangfire_jobs_do_not_run_concurrently(Type job)
    {
        var attribute = job.GetMethod("Run")!.GetCustomAttribute<DisableConcurrentExecutionAttribute>();

        attribute.ShouldNotBeNull();
    }
}
