using System.Net;
using System.Text.Json.Nodes;
using Hrm.Modules.Org.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.IntegrationTests;

/// <summary>Спільні засоби тестів розвитку персоналу: світ (підрозділи, ролі), працівники з обліковими записами, курси, фабрики з іншим часом і адаптером LMS.</summary>
public abstract class DevelopmentHarness(HrmFixture fixture) : IAsyncLifetime
{
    private protected HrmFixture fx { get; } = fixture;

    private protected const string Api = "/api/v1/development";

    private string _started = "";

    /// <summary>Час початку тесту за годинником БД (<c>now()::text</c>): відбір рядків, створених тестом.</summary>
    private protected string Started => _started;

    public async ValueTask InitializeAsync() => _started = await fx.Sql<string>("select now()::text");

    /// <summary>Листи розвитку, створені за час тесту, прибираються: колекція послідовна, чужих тут немає.</summary>
    public async ValueTask DisposeAsync()
    {
        await fx.Exec("update platform.outbox_message set next_attempt_at = now() where status = 'pending' and next_attempt_at > now()");
        await fx.Drain();
        await fx.Exec($"delete from notify.email_outbox where dedupe_key like 'development:%' or (status = 'pending' and created_at >= '{_started}'::timestamptz)");
    }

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
        public required TestUser AdminUser { get; init; }
        public required ApiClient Admin { get; init; }
        public required TestUser ManagerUser { get; init; }
        public required ApiClient Manager { get; init; }
        public required ApiClient ForeignManager { get; init; }

        public ValueTask DisposeAsync() => Org.DisposeAsync();
    }

    private protected async Task<World> NewWorld()
    {
        var org = await OrgData.Create(fx);
        var dept = await org.Dept("Підрозділ Навчання");
        var other = await org.Dept("Чужий Навчання");
        var pos = await org.Position("Агроном Навчання");
        var unit = await org.Unit(dept, pos, 10m);
        var admin = await fx.CreateUser("learning_admin", ScopeKind.All, null);
        var manager = await fx.CreateUser("hiring_manager", ScopeKind.Subtree, dept.Id);
        return new World
        {
            Org = org, Dept = dept, Other = other, Pos = pos, Unit = unit, AdminUser = admin, Admin = fx.ClientFor(admin), ManagerUser = manager, Manager = fx.ClientFor(manager),
            ForeignManager = fx.ClientFor(await fx.CreateUser("hiring_manager", ScopeKind.Subtree, other.Id))
        };
    }

    private protected sealed record Employee(Person Person, Employment Employment);

    private protected async Task<Employee> NewEmployee(World w, Department? dept = null, string? email = null)
    {
        var person = await w.Org.Person($"Навчальний{Guid.NewGuid():N}"[..14], "Тест", email);
        var unit = dept is null ? w.Unit : await w.Org.Unit(dept, w.Pos, 1m);
        return new Employee(person, await w.Org.Employ(person, unit, Today().AddDays(-400)));
    }

    /// <summary>Обліковий запис працівника (роль employee, область «своє»): employee_id задається до першого запиту, бо кеш користувача його тримає.</summary>
    private protected async Task<(TestUser User, ApiClient Client)> Account(Employee e)
    {
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        await fx.Exec($"update access.\"user\" set employee_id = '{e.Person.Id}' where id = '{user.Id}'");
        return (user, fx.ClientFor(user));
    }

    private protected static async Task<Guid> NewCourse(ApiClient admin, string? title = null, int? defaultDueDays = null)
    {
        var response = await admin.Post($"{Api}/courses", new
        {
            title = title ?? $"Вигаданий курс {Guid.NewGuid():N}"[..24], provider = "Вигаданий провайдер", direction = "safety", format = "online", hours = 2m, defaultDueDays
        });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await admin.Read<JsonNode>(response))["id"]!.GetValue<Guid>();
    }

    private protected static async Task Completed(ApiClient admin, Guid course, Employee e, DateOnly on)
    {
        var r = await admin.Post($"{Api}/completions", new { courseId = course, personId = e.Person.Id, completedOn = on });
        r.StatusCode.ShouldBe(HttpStatusCode.OK, await r.Content.ReadAsStringAsync());
    }

    private protected static async Task<JsonNode> Assign(ApiClient admin, Guid course, Guid person, string kind = "mandatory", int? dueDays = 10, DateOnly? dueOn = null)
    {
        var response = await admin.Post($"{Api}/assignments", new { courseId = course, personId = person, kind, dueDays = dueOn is null ? dueDays : null, dueOn });
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await admin.Read<JsonNode>(response);
    }

    private protected static async Task<List<string>> InboxKeys(ApiClient client) =>
        (await client.GetJson("/api/v1/manager/inbox?limit=200"))["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();

    private protected Task<int> Count(string sql) => fx.Sql<int>($"select count(*)::int from {sql}");

    /// <summary>Фабрика з фіксованим часом: межі доби за Києвом.</summary>
    private protected WebApplicationFactory<Program> AtTime(DateTimeOffset now, Action<IWebHostBuilder>? configure = null) =>
        fx.Factory.WithWebHostBuilder(b =>
        {
            configure?.Invoke(b);
            b.ConfigureTestServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedTime(now));
            });
        });

    /// <summary>Фабрика з адаптером LMS «заглушка» (Testing дозволяє): джерело курсів унікальне для тесту, особи зіставляються за ext_ref джерела Org світу.</summary>
    private protected WebApplicationFactory<Program> WithLms(World w, string source, string adapter = "stub", string? failures = null) =>
        fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Development:Lms:Adapter", adapter);
            b.UseSetting("Development:Lms:AllowStub", "true");
            b.UseSetting("Development:Lms:Source", source);
            b.UseSetting("Development:Lms:PersonSource", w.Org.Source);
            if (failures is not null) b.UseSetting("Development:Lms:StubFailures", failures);
        });

    private protected static ApiClient ClientOn(WebApplicationFactory<Program> factory, TestUser user)
    {
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Sub", user.Subject);
        http.DefaultRequestHeaders.Add("X-Test-Name", user.Name);
        http.DefaultRequestHeaders.Add("X-Test-Email", user.Email);
        return new ApiClient(http);
    }

    private protected static Hrm.Modules.Development.Contracts.IDevelopmentJobs Jobs(WebApplicationFactory<Program> factory, out IAsyncDisposable scope)
    {
        var s = factory.Services.CreateAsyncScope();
        scope = s;
        return s.ServiceProvider.GetRequiredService<Hrm.Modules.Development.Contracts.IDevelopmentJobs>();
    }

    /// <summary>Тогл <c>development.events</c> (зріз 3) вимкнено за замовчуванням: тест вмикає або вимикає його на час дії й повертає як було.</summary>
    private protected async Task WithEvents(bool enabled, Func<Task> action)
    {
        var was = await fx.Sql<bool>("select enabled from settings.feature_toggle where key = 'development.events'");
        await fx.Exec($"update settings.feature_toggle set enabled = {enabled} where key = 'development.events'");
        try { await action(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = {was} where key = 'development.events'"); }
    }

    private protected async Task WithToggleOff(string key, Func<Task> action)
    {
        await fx.Exec($"update settings.feature_toggle set enabled = false where key = '{key}'");
        try { await action(); }
        finally { await fx.Exec($"update settings.feature_toggle set enabled = true where key = '{key}'"); }
    }

    private protected async Task WithSetting(string key, string value, Func<Task> action)
    {
        var old = await fx.Sql<string>($"select value from settings.setting where key = '{key}'");
        await fx.Exec($"update settings.setting set value = '{value}' where key = '{key}'");
        try { await action(); }
        finally { await fx.Exec($"update settings.setting set value = '{old}' where key = '{key}'"); }
    }
}
