using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Processes.Contracts;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>Спільні засоби тестів запитів керівника до HR: світ (підрозділи, ролі), створення й дії, фабрики з іншим часом і рушієм.</summary>
public abstract class HrRequestHarness(HrmFixture fixture) : IAsyncLifetime
{
    private protected HrmFixture fx { get; } = fixture;

    private protected const string Api = "/api/v1/hr-requests";

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <summary>Кожен запит сповіщає всіх кандидатів області (в тестах їх сотні): без прибирання черга листів заважає іншим тестам.</summary>
    public async ValueTask DisposeAsync() => await fx.Exec("delete from notify.email_outbox where dedupe_key like 'hr-requests.%'");

    private protected static DateOnly Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);

    private protected static DateTimeOffset KyivAt(DateOnly day, int hour, int minute)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private protected sealed class World : IAsyncDisposable
    {
        public required OrgData Org { get; init; }
        public required Department Dept { get; init; }
        public required Department Other { get; init; }
        public required Position Pos { get; init; }
        public required StaffingUnit Unit { get; init; }
        public required TestUser ManagerUser { get; init; }
        public required ApiClient Manager { get; init; }
        public required ApiClient Manager2 { get; init; }
        public required TestUser Manager2User { get; init; }
        public required ApiClient ForeignManager { get; init; }
        public required ApiClient Hr { get; init; }
        public required TestUser HrUser { get; init; }
        public required ApiClient ForeignHr { get; init; }
        public required ApiClient Cnb { get; init; }
        public required ApiClient Hrbp { get; init; }
        public required TestUser HrbpUser { get; init; }

        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private protected async Task<World> NewWorld()
    {
        var org = await OrgData.Create(fx);
        var dept = await org.Dept("Підрозділ Запитів");
        var other = await org.Dept("Чужий Запитів");
        var pos = await org.Position("Агроном Запитів");
        var unit = await org.Unit(dept, pos, 10m);
        var manager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        var manager2 = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        var hr = await fx.CreateUser("hr_admin", ScopeKind.Subtree, dept.Id);
        var hrbp = await fx.CreateUser("hrbp", ScopeKind.Subtree, dept.Id);
        return new World
        {
            Org = org, Dept = dept, Other = other, Pos = pos, Unit = unit,
            ManagerUser = manager, Manager = fx.ClientFor(manager), Manager2User = manager2, Manager2 = fx.ClientFor(manager2),
            ForeignManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, other.Id)),
            HrUser = hr, Hr = fx.ClientFor(hr), ForeignHr = fx.ClientFor(await fx.CreateUser("hr_admin", ScopeKind.Subtree, other.Id)),
            Cnb = fx.ClientFor(await fx.CreateUser("cnb", ScopeKind.Subtree, dept.Id)), HrbpUser = hrbp, Hrbp = fx.ClientFor(hrbp)
        };
    }

    private protected sealed record Employee(Person Person, Employment Employment);

    private protected async Task<Employee> NewEmployee(World w, Department? dept = null)
    {
        var person = await w.Org.Person($"Підлеглий{Guid.NewGuid():N}"[..14], "Тест");
        var unit = dept is null ? w.Unit : await w.Org.Unit(dept, w.Pos, 1m);
        return new Employee(person, await w.Org.Employ(person, unit, Today().AddDays(-400)));
    }

    private protected static object SalaryForm(string? justification = null) =>
        new { newSalary = 31000.5m, effectiveDate = Today().AddDays(3), justification = justification ?? "Вигадане обґрунтування зміни окладу" };

    private protected static object QuestionForm(string text = "Вигадане питання про довідку") => new { topic = "documents", text };

    private protected static object TrainingForm() =>
        new { program = "Вигаданий курс", provider = "Вигаданий провайдер", format = "online", dateFrom = Today().AddDays(10), dateTo = Today().AddDays(12), estimatedCost = 1500m, goal = "Вигадана мета" };

    private protected static object DismissalForm(int lastDayOffset = 14) => new { lastDay = Today().AddDays(lastDayOffset), initiative = "employee", comment = "Вигаданий коментар" };

    private protected async Task<JsonNode> Create(ApiClient client, string type, object form, Guid? employment = null, Guid? department = null)
    {
        var response = await client.Post(Api, new { type, subjectEmploymentId = employment, departmentId = department, form });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return await client.Read<JsonNode>(response);
    }

    private protected async Task<JsonNode> Submit(ApiClient client, Guid id)
    {
        var response = await client.Post($"{Api}/{id}/submit");
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync() + fx.Log.Text());
        return await client.Read<JsonNode>(response);
    }

    /// <summary>Чернетка → надіслано (запит на погодженні).</summary>
    private protected async Task<JsonNode> Sent(ApiClient client, string type, object form, Guid? employment = null, Guid? department = null)
    {
        var draft = await Create(client, type, form, employment, department);
        return await Submit(client, draft["id"]!.GetValue<Guid>());
    }

    private protected static Task<JsonNode> Card(ApiClient client, Guid id) => client.GetJson($"{Api}/{id}");

    private protected static Guid IdOf(JsonNode card) => card["id"]!.GetValue<Guid>();

    private protected static string StatusOf(JsonNode card) => card["status"]!.GetValue<string>();

    private protected static async Task<List<string>> InboxKeys(ApiClient client) =>
        (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();

    private protected async Task<int> Notices(Guid userId, string dedupe) =>
        await fx.Sql<int>($"select count(*)::int from notify.inbox_item where user_id = '{userId}' and dedupe_key = '{dedupe}'");

    private protected async Task<HttpResponseMessage> Decide(ApiClient client, Guid id, bool approve, string? comment = null) =>
        await client.Post($"{Api}/{id}/decision", new { approve, comment });

    private protected async Task<JsonNode> Approved(World w, string type, object form, Guid? employment, ApiClient initiator, ApiClient decider)
    {
        var sent = await Sent(initiator, type, form, employment, employment is null ? w.Dept.Id : null);
        var id = IdOf(sent);
        var decision = await Decide(decider, id, true);
        decision.StatusCode.ShouldBe(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
        return await decider.Read<JsonNode>(decision);
    }

    private protected WebApplicationFactory<Program> AtTime(DateTimeOffset now) =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTime(now));
        }));

    /// <summary>Фабрика, де запуск процесу завжди падає (збій між двома збереженнями): решту виконує справжній рушій.</summary>
    private protected WebApplicationFactory<Program> WithFailingStart() =>
        fx.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IProcessEngine));
            services.RemoveAll<IProcessEngine>();
            services.AddScoped<IProcessEngine>(sp => new FailingStartEngine(
                (IProcessEngine)(original.ImplementationFactory is { } factory ? factory(sp) : ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))));
        }));

    private sealed class FailingStartEngine(IProcessEngine inner) : IProcessEngine
    {
        public Task<ProcessStarted> Start(ProcessStart start, CancellationToken ct = default) => throw new InvalidOperationException("Вигаданий збій Processes");
        public Task Cancel(Guid runId, CancellationToken ct = default) => inner.Cancel(runId, ct);
        public Task<IReadOnlyList<ProcessRunInfo>> Get(IReadOnlyCollection<Guid> runIds, CancellationToken ct = default) => inner.Get(runIds, ct);
        public Task Purge(Guid runId, CancellationToken ct = default) => inner.Purge(runId, ct);
    }

    /// <summary>Фабрика з клієнтом-заглушкою AI BPMS (Processes:Bpms:Client = Stub).</summary>
    private protected WebApplicationFactory<Program> WithBpmsStub() => fx.Factory.WithWebHostBuilder(b => b.UseSetting("Processes:Bpms:Client", "Stub"));
}
