using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Notifications.Contracts;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.IntegrationTests;

/// <summary>
/// Канал Telegram (ADR-0040; Q-13, Q-14, Q-101, Q-126, Q-296) на заглушці: прив'язка кодом (сам і за папірцем), білий список повідомлень, відключення, права й область,
/// відсутність id чату й коду у відповідях і журналі. Усі дані вигадані.
/// </summary>
[Collection("hrm")]
public class TelegramTests(HrmFixture fx) : DevelopmentHarness(fx)
{
    private const string Telegram = "/api/v1/notifications/telegram";
    private const string Events = Api + "/events";
    private static readonly object Consent = new { consent = true };

    private static string NewChat() => $"chat-{Guid.NewGuid():N}"[..20];

    private WebApplicationFactory<Program> Stub(DateTimeOffset? now = null)
    {
        void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder b)
        {
            b.UseSetting(TelegramAdapters.AdapterKey, "stub");
            b.UseSetting(TelegramAdapters.AllowStubKey, "true");
            b.UseSetting(TelegramAdapters.BotUsernameKey, "vygadanyi_bot");
        }
        return now is { } at ? AtTime(at, Configure) : fx.Factory.WithWebHostBuilder(Configure);
    }

    private static async Task<T> Run<T>(WebApplicationFactory<Program> app, Func<ITelegramJobs, Task<T>> action)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ITelegramJobs>());
    }

    /// <summary>Події й черга — у фабриці із заглушкою: у звичайній канал ручний і в Telegram нічого не ставиться.</summary>
    private async Task Deliver(WebApplicationFactory<Program> app)
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        for (var i = 0; i < 50; i++)
        {
            await using var scope = app.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatch(CancellationToken.None) == 0) break;
        }
        await Run(app, j => j.SendPending());
    }

    private async Task<string> Write(WebApplicationFactory<Program> app, string chat, string text)
    {
        await fx.Exec($"insert into notify.telegram_stub_message (inbound, chat_id, text, at) values (true, '{chat}', '{text}', now())");
        await Run(app, j => j.Receive());
        return (await Messages(chat))[^1];
    }

    private async Task<List<string>> Messages(string chat) =>
        (await fx.Sql<string>($"select coalesce(string_agg(text, '|' order by id), '') as \"Value\" from notify.telegram_stub_message where chat_id = '{chat}' and not inbound"))
        .Split('|', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static async Task<string> Code(ApiClient client, HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await client.Read<JsonNode>(response))["code"]!.GetValue<string>();
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.ShouldBe(status, await response.Content.ReadAsStringAsync());
        (await response.Code()).ShouldBe(code);
    }

    [Fact]
    public async Task Employee_connects_with_a_code_gets_reminders_and_disconnects()
    {
        await using var w = await NewWorld();
        await using var app = Stub();
        var e = await NewEmployee(w);
        var (user, _) = await Account(e);
        var me = ClientOn(app, user);
        var admin = ClientOn(app, w.AdminUser);
        var chat = NewChat();

        await Refused(await me.Post($"{Telegram}/me/code", new { consent = false }), HttpStatusCode.UnprocessableEntity, "telegram_consent_required");
        var first = await Code(me, await me.Post($"{Telegram}/me/code", Consent));
        var issued = await me.Read<JsonNode>(await me.Post($"{Telegram}/me/code", Consent));
        var code = issued["code"]!.GetValue<string>();
        issued["link"]!.GetValue<string>().ShouldBe($"https://t.me/vygadanyi_bot?start={code.Replace("-", "")}");
        (await Write(app, chat, first)).ShouldStartWith("Код не підійшов", customMessage: "новий код скасовує попередній");
        (await Write(app, chat, $"/start {code.ToLowerInvariant()}")).ShouldStartWith("Готово");
        (await Write(app, NewChat(), code)).ShouldStartWith("Код не підійшов", customMessage: "код одноразовий");

        var status = await me.GetJson($"{Telegram}/me");
        status["connected"]!.GetValue<bool>().ShouldBeTrue();
        foreach (var secret in new[] { chat, code, code.Replace("-", "") })
        {
            status.ToJsonString().ShouldNotContain(secret);
            fx.Log.Text().ShouldNotContain(secret);
        }

        var title = $"Вигадана охорона праці {Guid.NewGuid():N}"[..32];
        var assignment = (await Assign(admin, await NewCourse(admin, title), e.Person.Id))["id"]!.GetValue<Guid>();
        await Deliver(app);
        await Deliver(app);
        var sent = await Messages(chat);
        sent.Count(m => m.Contains(title)).ShouldBe(1);
        sent[^1].ShouldStartWith("Вам призначено навчання");
        sent[^1].ShouldNotContain(e.Person.LastName);
        sent[^1].ShouldNotContain("{{");
        // Назва курсу, що сама розкриває чутливе, у чат не йде.
        await Assign(admin, await NewCourse(admin, "Психологічна стійкість (вигадано)"), e.Person.Id);
        await Deliver(app);
        (await Messages(chat))[^1].ShouldContain("подробиці в HRM");
        (await Messages(chat)).ShouldNotContain(m => m.Contains("сихологічна"));

        // Нагадування, що чекало, після відключення не йде; чат забуто.
        await fx.Exec($"update notify.telegram_outbox set status = 'pending', sent_at = null where dedupe_key = 'development:{assignment}:assigned'");
        (await me.Delete($"{Telegram}/me")).IsSuccessStatusCode.ShouldBeTrue();
        var before = (await Messages(chat)).Count;
        await Deliver(app);
        (await Messages(chat)).Count.ShouldBe(before);
        (await Count($"notify.telegram_link where chat_id = '{chat}'")).ShouldBe(0);
        (await Count($"notify.telegram_outbox where dedupe_key = 'development:{assignment}:assigned'")).ShouldBe(0);
    }

    [Fact]
    public async Task Person_without_an_account_gets_event_reminders_by_a_printed_code_and_the_lead_warns_only_the_rest()
    {
        await using var w = await NewWorld();
        await WithEvents(true, async () =>
        {
            await using var app = Stub();
            var admin = ClientOn(app, w.AdminUser);
            var trainer = await NewEmployee(w);
            var (trainerUser, _) = await Account(trainer);
            var linked = await NewEmployee(w);
            var other = await NewEmployee(w);
            var day = Today().AddDays(10);
            var start = KyivAt(day, 9, 0);
            var title = $"Вигаданий захід {Guid.NewGuid():N}"[..24];
            var created = await admin.Post(Events, new
            {
                courseId = await NewCourse(admin, title), title = "Вигадана група", startsAt = start, endsAt = start.AddHours(4), location = "Таємний клас", onlineLinkText = (string?)null,
                responsiblePersonId = trainer.Person.Id, capacity = 10, enterpriseId = w.Org.EnterpriseId
            });
            created.StatusCode.ShouldBe(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
            var ev = (await admin.Read<JsonNode>(created))["id"]!.GetValue<Guid>();
            (await admin.Post($"{Events}/{ev}/participants", new { personIds = new[] { linked.Person.Id, other.Person.Id } })).StatusCode.ShouldBe(HttpStatusCode.OK);

            var code = await Code(admin, await admin.Post($"{Telegram}/people/{linked.Person.Id}/code", Consent));
            var chat = NewChat();
            (await Write(app, chat, code)).ShouldStartWith("Готово");
            var list = (await admin.GetJson($"{Telegram}/people?q={Uri.EscapeDataString(linked.Person.LastName)}")).AsArray();
            list.Single()!["connected"]!.GetValue<bool>().ShouldBeTrue();
            list.ToJsonString().ShouldNotContain(chat);
            (await Count($"audit.access_log where entity_type = 'person_telegram' and entity_id = '{linked.Person.Id}' and user_id = '{w.AdminUser.Id}'")).ShouldBeGreaterThanOrEqualTo(2);
            fx.Log.Text().ShouldNotContain(code);
            fx.Log.Text().ShouldNotContain(chat);

            async Task At(DateTimeOffset now)
            {
                await using var clock = Stub(now);
                var jobs = Jobs(clock, out var scope);
                await using (scope) await jobs.RunEvents();
                await Deliver(clock);
            }
            await At(start.AddDays(-7));
            (await Messages(chat)).ShouldNotContain(m => m.Contains(title), "за 7 днів попереджає відповідальний");
            await At(start.AddDays(-1));
            await At(start.AddHours(-1));
            await At(start.AddMinutes(-55));
            var texts = (await Messages(chat)).Where(m => m.Contains(title)).ToList();
            texts.Count.ShouldBe(2, "за день і за годину, по одному");
            texts.ShouldAllBe(m => m.Contains("09:00") && !m.Contains("Таємний") && !m.Contains(linked.Person.LastName));
            (await Count($"develop.event_reminder where event_id = '{ev}' and person_id = '{other.Person.Id}' and status = 'skipped_no_user'")).ShouldBe(3);

            // Q-296: у списку відповідального лишається той, хто Telegram не прив'язав.
            (await fx.Sql<string>($"select body as \"Value\" from notify.inbox_item where user_id = '{trainerUser.Id}' and dedupe_key like 'development:event:{ev}:%:d1:0'")).ShouldContain("без облікового запису: 1");
            var mine = await ClientOn(app, trainerUser).GetJson($"{Api}/my-events/{ev}");
            mine["withoutAccount"]!.GetValue<int>().ShouldBe(1);
            mine["participants"]!.AsArray().Single(p => p!["hasTelegram"]!.GetValue<bool>())!["personId"]!.GetValue<Guid>().ShouldBe(linked.Person.Id);
        });
    }

    [Fact]
    public async Task Codes_for_people_need_permission_scope_and_no_account()
    {
        await using var w = await NewWorld();
        await using var app = Stub();
        var here = await NewEmployee(w);
        var foreign = await NewEmployee(w, w.Other);
        var withAccount = await NewEmployee(w);
        var (own, _) = await Account(withAccount);
        var hr = ClientOn(app, await fx.CreateUser("hr_admin", ScopeKind.Subtree, w.Dept.Id));

        await Refused(await hr.Post($"{Telegram}/people/{foreign.Person.Id}/code", Consent), HttpStatusCode.NotFound, "person_not_found");
        (await hr.Delete($"{Telegram}/people/{foreign.Person.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await hr.GetJson($"{Telegram}/people?q={Uri.EscapeDataString(foreign.Person.LastName)}")).AsArray().ShouldBeEmpty();
        await Refused(await hr.Post($"{Telegram}/people/{here.Person.Id}/code", new { consent = false }), HttpStatusCode.UnprocessableEntity, "telegram_consent_required");
        await Refused(await hr.Post($"{Telegram}/people/{withAccount.Person.Id}/code", Consent), HttpStatusCode.UnprocessableEntity, "telegram_has_account");
        foreach (var client in new[] { ClientOn(app, own), ClientOn(app, w.ManagerUser) })
        {
            (await client.Get($"{Telegram}/people")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Post($"{Telegram}/people/{here.Person.Id}/code", Consent)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await client.Get($"{Telegram}/test")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        // Прострочений код не діє; чинний підключає, адміністратор відключає.
        var expired = await Code(hr, await hr.Post($"{Telegram}/people/{here.Person.Id}/code", Consent));
        await fx.Exec($"update notify.telegram_code set expires_at = now() - interval '1 minute' where person_id = '{here.Person.Id}'");
        var chat = NewChat();
        (await Write(app, chat, expired)).ShouldStartWith("Код не підійшов");
        (await Write(app, chat, await Code(hr, await hr.Post($"{Telegram}/people/{here.Person.Id}/code", Consent)))).ShouldStartWith("Готово");
        // Один чат — одна людина.
        var second = await NewEmployee(w);
        (await Write(app, chat, await Code(hr, await hr.Post($"{Telegram}/people/{second.Person.Id}/code", Consent)))).ShouldStartWith("Цей чат уже підключено до іншої");
        (await hr.Delete($"{Telegram}/people/{here.Person.Id}")).IsSuccessStatusCode.ShouldBeTrue();
        (await Count($"notify.telegram_link where chat_id = '{chat}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Stop_a_blocked_bot_and_a_dismissal_remove_the_link()
    {
        await using var w = await NewWorld();
        await using var app = Stub();
        var admin = ClientOn(app, w.AdminUser);
        async Task<(Employee Person, string Chat)> Linked()
        {
            var e = await NewEmployee(w);
            var chat = NewChat();
            (await Write(app, chat, await Code(admin, await admin.Post($"{Telegram}/people/{e.Person.Id}/code", Consent)))).ShouldStartWith("Готово");
            return (e, chat);
        }
        var stopped = await Linked();
        (await Write(app, stopped.Chat, "/stop")).ShouldStartWith("Чат відключено");
        (await Count($"notify.telegram_link where person_id = '{stopped.Person.Person.Id}'")).ShouldBe(0);

        var blocked = await Linked();
        await fx.Exec($"update notify.telegram_link set chat_id = 'blocked-{blocked.Chat}' where person_id = '{blocked.Person.Person.Id}'");
        await Assign(admin, await NewCourse(admin), blocked.Person.Person.Id);
        await Deliver(app);
        (await Count($"notify.telegram_link where person_id = '{blocked.Person.Person.Id}'")).ShouldBe(0);

        // Тимчасовий збій: повтор пізніше, прив'язка лишається.
        var flaky = await Linked();
        await fx.Exec($"update notify.telegram_link set chat_id = 'fail-{flaky.Chat}' where person_id = '{flaky.Person.Person.Id}'");
        var a = (await Assign(admin, await NewCourse(admin), flaky.Person.Person.Id))["id"]!.GetValue<Guid>();
        await Deliver(app);
        (await Count($"notify.telegram_outbox where dedupe_key = 'development:{a}:assigned' and status = 'pending' and attempts = 1 and next_attempt_at > now()")).ShouldBe(1);

        var dismissed = await Linked();
        await fx.Exec($"update org.employment set end_date = current_date - 2 where id = '{dismissed.Person.Employment.Id}'");
        await Run(app, j => j.Purge());
        (await Count($"notify.telegram_link where person_id = '{dismissed.Person.Person.Id}'")).ShouldBe(0);
        (await Count($"notify.telegram_link where person_id = '{flaky.Person.Person.Id}'")).ShouldBe(1);
        await fx.Exec($"delete from notify.telegram_outbox where dedupe_key = 'development:{a}:assigned'");
    }

    [Fact]
    public async Task Channel_off_or_not_connected_hides_everything_but_disconnecting()
    {
        await using var w = await NewWorld();
        await using var app = Stub();
        var e = await NewEmployee(w);
        var (user, manualMe) = await Account(e);
        var me = ClientOn(app, user);
        var chat = NewChat();
        await Write(app, chat, await Code(me, await me.Post($"{Telegram}/me/code", Consent)));
        var it = await fx.CreateUser("it_admin", ScopeKind.All, null);

        await WithToggleOff("notifications.telegram", async () =>
        {
            var status = await me.GetJson($"{Telegram}/me");
            status["enabled"]!.GetValue<bool>().ShouldBeFalse();
            status["connected"]!.GetValue<bool>().ShouldBeTrue();
            await Refused(await me.Post($"{Telegram}/me/code", Consent), HttpStatusCode.NotFound, "feature_disabled");
            await Refused(await ClientOn(app, w.AdminUser).Get($"{Telegram}/people"), HttpStatusCode.NotFound, "feature_disabled");
            await Refused(await ClientOn(app, it).Get($"{Telegram}/test"), HttpStatusCode.NotFound, "feature_disabled");
            var before = (await Messages(chat)).Count;
            await Assign(ClientOn(app, w.AdminUser), await NewCourse(w.Admin), e.Person.Id);
            await Deliver(app);
            (await Messages(chat)).Count.ShouldBe(before);
        });

        // Без адаптера: увімкнений тогл нічого не дає, а ввімкнути його не можна.
        (await manualMe.GetJson($"{Telegram}/me"))["enabled"]!.GetValue<bool>().ShouldBeFalse();
        await Refused(await fx.ClientFor(it).Get($"{Telegram}/test"), HttpStatusCode.NotFound, "feature_disabled");
        (await manualMe.Delete($"{Telegram}/me")).IsSuccessStatusCode.ShouldBeTrue();
        (await Count($"notify.telegram_link where chat_id = '{chat}'")).ShouldBe(0);

        // Тестова сторінка: повідомлення «від чату» одразу обробляється.
        var tester = ClientOn(app, it);
        var r = await tester.Post($"{Telegram}/test", new { chatId = chat, text = "Привіт" });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
        (await tester.Read<JsonNode>(r)).AsArray().Where(m => m!["chatId"]!.GetValue<string>() == chat).Select(m => m!["text"]!.GetValue<string>())
            .ShouldContain(t => t.StartsWith("Надішліть код"));
        (await tester.Post($"{Telegram}/test", new { chatId = "", text = "x" })).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Only_whitelisted_templates_exist_for_telegram()
    {
        var codes = (await fx.Sql<string>("select string_agg(code, ',') as \"Value\" from notify.template where channel = 'telegram'")).Split(',');
        codes.ShouldBe(TelegramTemplateCodes.All, ignoreOrder: true);
        (await Count("notify.template where channel = 'telegram' and (body ~* 'person|name|score|reason|link|salary|place')")).ShouldBe(0);
        (await Count($"notify.telegram_outbox where publication_id is null and template_code not in ({string.Join(", ", TelegramTemplateCodes.All.Select(c => $"'{c}'"))})")).ShouldBe(0);
    }
}
