using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Psychology.Application;
using Hrm.Modules.Psychology.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.IntegrationTests;

/// <summary>Допоміжне для тестів Psychology: головний психолог з bootstrap, психологи, працівники, слоти. Усі дані вигадані й без змісту.</summary>
public sealed class PsychHarness(HrmFixture fx)
{
    public const string Base = "/api/v1/psych";
    public const string RequestText = "ТЕСТ-ОПИС-ЗАПИТУ-777";
    public const string NotesText = "ТЕСТ-НОТАТКИ-555";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static TestUser? _lead;

    public async Task<TestUser> LeadUser()
    {
        if (_lead is not null) return _lead;
        await Gate.WaitAsync();
        try
        {
            if (_lead is not null) return _lead;
            await fx.Factory.Services.GetRequiredService<PsychBootstrap>().Run(CancellationToken.None);
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var user = await scope.ServiceProvider.GetRequiredService<AccessDbContext>().Users.AsNoTracking()
                .FirstAsync(u => u.KeycloakId == HrmFixture.BootstrapLeadSub);
            _lead = new TestUser(HrmFixture.BootstrapLeadSub, user.Name, "lead@example.test", user.Id);
            return _lead;
        }
        finally { Gate.Release(); }
    }

    public async Task<ApiClient> Lead() => fx.ClientFor(await LeadUser());

    /// <summary>Новий психолог: користувач (employee) → головний додає його до складу → роль psychologist від модуля.</summary>
    public async Task<PsychUser> NewPsychologist(string? name = null)
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var displayName = name ?? $"Психолог-{tag}";
        var user = await fx.CreateUser("employee", ScopeKind.Own, null, displayName);
        var lead = await Lead();
        var response = await lead.Post($"{Base}/staff", new { userId = user.Id, kind = "psychologist", displayName });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var staffId = (await lead.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
        return new PsychUser(user, fx.ClientFor(user), staffId, displayName);
    }

    public async Task<(TestUser User, ApiClient Client)> NewEmployee()
    {
        var user = await fx.CreateUser("employee", ScopeKind.Own, null, $"Працівник-{Guid.NewGuid():N}"[..20]);
        return (user, fx.ClientFor(user));
    }

    /// <summary>Слот психолога: початок — на <paramref name="hours"/> годин від зараз, заокруглений до хвилини.</summary>
    public async Task<Guid> Slot(PsychUser psych, double hours, int minutes = 50, string[]? formats = null)
    {
        var start = DateTimeOffset.UtcNow.AddHours(hours);
        start = new DateTimeOffset(start.Year, start.Month, start.Day, start.Hour, start.Minute, 0, TimeSpan.Zero);
        var response = await psych.Client.Post($"{Base}/slots", new { startsAt = start, endsAt = start.AddMinutes(minutes), formats = formats ?? ["online", "in_person", "phone"] });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await psych.Client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    public Task<HttpResponseMessage> Book(ApiClient employee, Guid slotId, string format = "online", string? request = RequestText, int consent = 1) =>
        employee.Post($"{Base}/my/bookings", new { slotId, format, request, consentVersion = consent });

    public async Task<Guid> BookOk(ApiClient employee, Guid slotId, string format = "online", string? request = RequestText)
    {
        var response = await Book(employee, slotId, format, request);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await employee.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    /// <summary>Доставляє події psych.outbox_message (як джоба psych-outbox-dispatch).</summary>
    public async Task<int> DispatchPsych()
    {
        var total = 0;
        for (var i = 0; i < 50; i++)
        {
            await using var scope = fx.Factory.Services.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<OutboxDispatcher<PsychDbContext>>().DispatchBatch(CancellationToken.None);
            total += count;
            if (count < OutboxDispatcher<PsychDbContext>.BatchSize) break;
        }
        return total;
    }

    public async Task<T> Jobs<T>(Func<IPsychJobs, Task<T>> run)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<IPsychJobs>());
    }

    /// <summary>Непрозорий ключ дедуплікації сповіщення (HMAC ключем Psychology), як його рахує PsychNotifier.</summary>
    public string Key(Guid bookingId, string kind, string recipient = PsychNotifier.ClientRecipient)
    {
        using var scope = fx.Factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<PsychCrypto>().NotifyKey(bookingId, kind, recipient);
    }

    public Task<int> Inbox(Guid userId, Guid bookingId, string kind, string recipient = PsychNotifier.ClientRecipient) =>
        Inbox(userId, Key(bookingId, kind, recipient));

    /// <summary>Працівник з обліковим записом, прив'язаним до вигаданої особи Org (як після імпорту з 1С).</summary>
    public async Task<(TestUser User, ApiClient Client, Guid PersonId)> NewLinkedEmployee()
    {
        var (user, client) = await NewEmployee();
        var person = Guid.NewGuid();
        await fx.Exec($"""
            insert into org.person (id, source, ext_ref, last_name, first_name, created_at) values ('{person}', 'test:psych', '{person:N}', 'Вигаданий', 'Тест{person.ToString("N")[..6]}', now());
            update access."user" set employee_id = '{person}' where id = '{user.Id}';
            """);
        return (user, client, person);
    }

    public Task<int> Inbox(Guid userId, string dedupeKey) =>
        fx.Sql<int>($"select count(*)::int as \"Value\" from notify.inbox_item where user_id = '{userId}' and dedupe_key = '{dedupeKey}'");

    /// <summary>Картка консультації з запису: створює психолог.</summary>
    public async Task<Guid> OpenConsultation(PsychUser psych, Guid bookingId)
    {
        var response = await psych.Client.Post($"{Base}/consultations", new { bookingId });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await psych.Client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    public async Task<Guid> ManualConsultation(PsychUser psych, string name, Guid? enterpriseId, bool finalize)
    {
        var response = await psych.Client.Post($"{Base}/consultations", new { manualClient = new { fullName = name, enterpriseId } });
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await psych.Client.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
        if (finalize) (await psych.Client.Post($"{Base}/consultations/{id}/finalize")).StatusCode.ShouldBe(HttpStatusCode.OK);
        return id;
    }
}

public sealed record PsychUser(TestUser User, ApiClient Client, Guid StaffId, string Name);
