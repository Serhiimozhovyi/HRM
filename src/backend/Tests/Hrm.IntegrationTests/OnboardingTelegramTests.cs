using Hrm.Modules.Notifications.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

public partial class OnboardingTests
{
    /// <summary>Q-126: нагадування новачку в Telegram — лише дата, без назви пункту й імені, раз на день строку.</summary>
    [Fact]
    public async Task Newcomer_with_telegram_is_reminded_about_the_plan_without_details()
    {
        await using var app = fx.Factory.WithWebHostBuilder(b => b.UseSetting(TelegramAdapters.AdapterKey, "stub").UseSetting(TelegramAdapters.AllowStubKey, "true"));
        var h = await Hire();
        await Update(h.S.Hr, h.Case, Today().AddDays(10));
        var newcomer = await fx.CreateUser("employee", ScopeKind.Own, null);
        var chat = $"nc-{Guid.NewGuid():N}"[..16];
        await fx.Exec($"update onboard.onboarding_case set newcomer_user_id = '{newcomer.Id}' where id = '{h.Case}'");
        await fx.Exec($"insert into notify.telegram_link (id, user_id, chat_id, consent_at, consent_version, created_at) values (gen_random_uuid(), '{newcomer.Id}', '{chat}', now(), 'test', now())");
        var card = await Card(h.S.Hr, h.Case);
        foreach (var kind in new[] { "account", "equipment" })
            await fx.Exec($"update onboard.case_task set title = 'Таємний пункт', assignee_kind = 'newcomer', assignee_role = null, status = 'open', due_date = (now() at time zone 'Europe/Kyiv')::date + 1 where id = '{TaskOf(card, kind)["id"]!.GetValue<Guid>()}'");
        await Reminders();
        for (var i = 0; i < 50; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None) == 0) break;
        }
        await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<ITelegramJobs>().SendPending();

        (await Count($"notify.telegram_stub_message where chat_id = '{chat}'")).ShouldBe(1);
        var text = await fx.Sql<string>($"select text as \"Value\" from notify.telegram_stub_message where chat_id = '{chat}'");
        text.ShouldContain(Today().AddDays(1).ToString("dd.MM.yyyy"));
        text.ShouldNotContain("Таємний");
        text.ShouldNotContain(h.Name);
    }
}
