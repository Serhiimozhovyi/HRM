extern alias publichost;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hrm.Modules.Access.Domain;
using Hrm.Modules.Files.Infrastructure;
using Hrm.Modules.Access.Infrastructure;
using Hrm.Modules.Notifications.Infrastructure;
using Hrm.Modules.Settings.Domain;
using Hrm.Modules.Settings.Infrastructure;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;
using Testcontainers.PostgreSql;

namespace Hrm.IntegrationTests;

public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string TestScheme = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Sub", out var sub)) return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim>
        {
            new("sub", sub.ToString()),
            new("name", Request.Headers["X-Test-Name"].ToString()),
            new("email", Request.Headers["X-Test-Email"].ToString())
        };
        if (Request.Headers.TryGetValue("X-Test-Email-Verified", out var verified)) claims.Add(new Claim("email_verified", verified.ToString()));
        var identity = new ClaimsIdentity(claims, TestScheme, "name", "role");
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), TestScheme)));
    }
}

public sealed class FakeEmailTransport : IEmailTransport
{
    public List<(string To, string Subject, string Body)> Sent { get; } = [];

    /// <summary>Адреси, на які відправлення завершується помилкою.</summary>
    public HashSet<string> FailFor { get; } = [];

    public Task Send(string to, string subject, string body, CancellationToken ct)
    {
        lock (Sent)
        {
            if (FailFor.Contains(to)) throw new InvalidOperationException($"SMTP недоступний (тест): <{to}> відхилено.");
            Sent.Add((to, subject, body));
        }
        return Task.CompletedTask;
    }
}

/// <summary>Підміна ClamAV: «заражений» — вміст із рядком EICAR-TEST; недоступний — із рядком SCANNER-DOWN.</summary>
public sealed class FakeVirusScanner : IVirusScanner
{
    public async Task<ScanResult> Scan(Stream content, CancellationToken ct)
    {
        using var reader = new StreamReader(content, System.Text.Encoding.Latin1, leaveOpen: true);
        var text = await reader.ReadToEndAsync(ct);
        content.Position = 0;
        if (text.Contains("SCANNER-DOWN")) throw new InvalidOperationException("ClamAV недоступний (тест).");
        return new ScanResult(text.Contains("EICAR-TEST"), text.Contains("EICAR-TEST") ? "Eicar-Test-Signature" : null);
    }
}

/// <summary>Усі події журналу хостів тестів (Serilog через DI): перевірка, що секрети й ПД туди не потрапляють.</summary>
public sealed class CapturedLog : Serilog.Core.ILogEventSink
{
    private readonly List<string> _lines = [];

    public void Emit(Serilog.Events.LogEvent logEvent)
    {
        using var writer = new StringWriter();
        logEvent.RenderMessage(writer);
        foreach (var (key, value) in logEvent.Properties) writer.Write($" {key}={value}");
        if (logEvent.Exception is { } ex) writer.Write($" {ex}");
        lock (_lines) _lines.Add(writer.ToString());
    }

    public string Text()
    {
        lock (_lines) return string.Join('\n', _lines);
    }
}

public sealed class HrmFixture : IAsyncLifetime
{
    private readonly string _filesRoot = Path.Combine(Path.GetTempPath(), $"hrm-test-files-{Guid.NewGuid():N}");
    /// <summary>Базу ділять усі хости й контексти набору: типових 100 з'єднань під кінець повного прогону бракує (53300), і випадковий запит падає з 500.</summary>
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:17").WithCommand("-c", "max_connections=300").Build();
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public WebApplicationFactory<publichost::Program> PublicFactory { get; private set; } = null!;
    public FakeEmailTransport Email { get; } = new();
    public CapturedLog Log { get; } = new();

    /// <summary>Вигадані ключі лише для тестів.</summary>
    public static readonly string FieldKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 11)).ToArray());
    public static readonly string BlindKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 61)).ToArray());
    public const string PublicRole = "hrm_public";
    public const string PublicRolePassword = "hrm-public-test-pwd";
    public const string AppRole = "hrm_app";
    public const string AppRolePassword = "hrm-app-test-pwd";
    public const string PsychRole = "hrm_psych";
    public const string PsychRolePassword = "hrm-psych-test-pwd";
    public static readonly string PsychFieldKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 31)).ToArray());
    public static readonly string PsychBlindKey = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 81)).ToArray());
    /// <summary>sub вигаданого головного психолога з Psychology:BootstrapLeads (створюється при старті Hrm.Web).</summary>
    public const string BootstrapLeadSub = "00000000-0000-4000-8000-00000000b001";

    /// <summary>Підключення власника БД (у тестах — superuser контейнера): міграції, гранти, прямі SQL «як DBA».</summary>
    public string AdminConnectionString => _db.GetConnectionString();
    public string AppConnectionString => RoleConnection(AppRole, AppRolePassword);
    public string PsychConnectionString => RoleConnection(PsychRole, PsychRolePassword);

    public string RoleConnection(string role, string password) =>
        new NpgsqlConnectionStringBuilder(_db.GetConnectionString()) { Username = role, Password = password }.ConnectionString;

    /// <summary>Налаштування Hrm.Web/Worker у тестах: Web працює роллю hrm_app, Psychology — роллю hrm_psych з окремими ключами.</summary>
    public IReadOnlyDictionary<string, string?> HostSettings => new Dictionary<string, string?>
    {
        ["ConnectionStrings:Hrm"] = AppConnectionString,
        ["ConnectionStrings:HrmPsych"] = PsychConnectionString,
        ["Auth:Authority"] = "http://keycloak.invalid/realms/test",
        ["Auth:RequireHttpsMetadata"] = "false",
        ["Auth:CookieSecure"] = "false",
        ["Files:Storage"] = "Disk",
        ["Files:Disk:Root"] = _filesRoot,
        ["Encryption:FieldKey"] = FieldKey,
        ["Encryption:BlindIndexKey"] = BlindKey,
        ["Psychology:Encryption:FieldKey"] = PsychFieldKey,
        ["Psychology:Encryption:BlindIndexKey"] = PsychBlindKey,
        ["Portal:PublicBaseUrl"] = PublicBaseUrl,
        // Кадрові події: заглушку адаптерів 1С/DocNet зареєстровано (тест вмикає її власним хостом), за замовчуванням — manual.
        ["HrAdmin:HrEvents:AllowStub"] = "true"
    };

    /// <summary>Hrm.Migrator у тестах: той самий код, що й консоль (рядок HrmMigrator, роль-власник); без hosted-сервісів.</summary>
    public IServiceProvider BuildMigrator(IReadOnlyDictionary<string, string?>? overrides = null, string environment = "Testing")
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
            new Microsoft.Extensions.Hosting.HostApplicationBuilderSettings { EnvironmentName = environment });
        foreach (var (key, value) in HostSettings.Where(kv => kv.Key is not ("ConnectionStrings:Hrm" or "ConnectionStrings:HrmPsych")))
            builder.Configuration[key] = value;
        builder.Configuration["ConnectionStrings:HrmMigrator"] = AdminConnectionString;
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>()) builder.Configuration[key] = value;
        builder.Services.AddSingleton<Serilog.Core.ILogEventSink>(Log);
        builder.AddHrmLogging();
        builder.UseMigratorConnection();
        builder.Services.AddHrmModules(builder.Configuration);
        return builder.Build().Services;
    }

    public const string PublicBaseUrl = "http://portal.test";

    /// <summary>JSON-файл конфігурації тестового Hrm.Web з Psychology:BootstrapLeads (вигаданий sub).</summary>
    public string BootstrapJsonPath => Path.Combine(_filesRoot, "appsettings.psych-bootstrap.json");
    public string FilesRoot => _filesRoot;
    public string PublicConnectionString => new NpgsqlConnectionStringBuilder(_db.GetConnectionString())
        { Username = PublicRole, Password = PublicRolePassword }.ConnectionString;

    /// <summary>Фікстура колекції «hrm» (одна на запуск): її бачить <see cref="RetireTestUsersAttribute"/>.</summary>
    public static HrmFixture? Current { get; private set; }

    private readonly System.Collections.Concurrent.ConcurrentQueue<Guid> _createdUsers = new();

    /// <summary>
    /// Знімає призначення ролей з користувачів, створених тестом, що завершився. Кожен сценарій створює власних кадровиків
    /// (область «все»), і без цього кожна подія сповіщає їх усіх: вартість тесту росте разом із кількістю попередніх (квадратично).
    /// Дані самих користувачів лишаються; тести створюють власних і чужих призначень не потребують.
    /// </summary>
    public async Task RetireCreatedUsers()
    {
        var ids = new List<Guid>();
        while (_createdUsers.TryDequeue(out var id)) ids.Add(id);
        if (ids.Count == 0) return;
        await this.Exec($"delete from access.role_assignment where user_id in ({string.Join(',', ids.Select(i => $"'{i}'"))})");
    }

    public async ValueTask InitializeAsync()
    {
        Current = this;
        await _db.StartAsync();
        // Міграції й гранти — роллю-власником (як Hrm.Migrator); потім Web/Worker підключаються роллю hrm_app (SDR-0001, п. 1).
        await MigrationRunner.Run(BuildMigrator());
        await this.Exec($"alter role {AppRole} login password '{AppRolePassword}'");
        await this.Exec($"do $$ begin if exists (select 1 from pg_roles where rolname = '{PsychRole}') then alter role {PsychRole} login password '{PsychRolePassword}'; end if; end $$");
        await this.Exec($"alter role {PublicRole} login password '{PublicRolePassword}'");
        // Psychology:BootstrapLeads читається лише з JSON-файлів конфігурації (як у Hrm.Configuration), не з in-memory/змінних.
        Directory.CreateDirectory(_filesRoot);
        File.WriteAllText(BootstrapJsonPath, $$$"""{"Psychology":{"BootstrapLeads":["{{{BootstrapLeadSub}}}"]}}""");
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            foreach (var (key, value) in HostSettings) b.UseSetting(key, value);
            b.ConfigureAppConfiguration((_, config) => config.AddJsonFile(BootstrapJsonPath, optional: false));
            b.ConfigureTestServices(services =>
            {
                services.PostConfigure<AuthenticationOptions>(o =>
                {
                    o.DefaultScheme = TestAuthHandler.TestScheme;
                    o.DefaultAuthenticateScheme = TestAuthHandler.TestScheme;
                    o.DefaultChallengeScheme = TestAuthHandler.TestScheme;
                });
                services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.TestScheme, _ => { });
                services.AddSingleton<IEmailTransport>(Email);
                services.AddSingleton<Serilog.Core.ILogEventSink>(Log);
                services.AddScoped<IVirusScanner, FakeVirusScanner>();
                services.AddIntegrationEvents(typeof(TestPing).Assembly);
                services.AddScoped<IIntegrationEventHandler<TestPing>, TestPingFirstHandler>();
                services.AddScoped<IIntegrationEventHandler<TestPing>, TestPingSecondHandler>();
            });
        });
        await EnableAllToggles();
        PublicFactory = CreatePublicFactory();
        _ = PublicFactory.Server;
    }

    /// <summary>
    /// Hrm.Public на тій самій БД під роллю hrm_public; <paramref name="settings"/> перекривають конфігурацію (ліміти тощо).
    /// <paramref name="insecureCookies"/> = false лишає Auth:CookieSecure за замовчуванням (true), як у проді.
    /// </summary>
    public WebApplicationFactory<publichost::Program> CreatePublicFactory(
        Dictionary<string, string?>? settings = null, bool insecureCookies = true, string environment = "Testing") =>
        new WebApplicationFactory<publichost::Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment(environment);
            b.UseSetting("ConnectionStrings:HrmPublic", PublicConnectionString);
            if (insecureCookies) b.UseSetting("Auth:CookieSecure", "false");
            b.UseSetting("Files:Storage", "Disk");
            b.UseSetting("Files:Disk:Root", _filesRoot);
            b.UseSetting("Encryption:FieldKey", FieldKey);
            b.UseSetting("Encryption:BlindIndexKey", BlindKey);
            b.UseSetting("Public:RateLimit:IpPerMinute", "100000");
            b.UseSetting("Public:RateLimit:TokenPerMinute", "100000");
            foreach (var (key, value) in settings ?? []) b.UseSetting(key, value);
            b.ConfigureTestServices(services =>
            {
                services.AddScoped<IVirusScanner, FakeVirusScanner>();
                services.AddSingleton<Serilog.Core.ILogEventSink>(Log);
                // Середовище не Local/Test (перевірка правил поза Local): дискове сховище там заборонене, тест його лишає.
                if (environment is not ("Test" or "Testing" or "Local"))
                    services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
            });
        });

    public async ValueTask DisposeAsync()
    {
        await PublicFactory.DisposeAsync();
        await Factory.DisposeAsync();
        await _db.DisposeAsync();
        if (Directory.Exists(_filesRoot)) Directory.Delete(_filesRoot, true);
    }

    public async Task EnableAllToggles()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SettingsDbContext>();
        var rows = await db.FeatureToggles.ToListAsync();
        foreach (var f in ModuleCatalog.All.SelectMany(m => m.Features))
        {
            // Автонадсилання анкети на етапі security_check тести зрізу 1 не очікують: portal-тести вмикають його самі.
            // Так само psych.names-on-demand: тогл змінює відповіді Psychology (імена зникають зі списків); тести цього зрізу вмикають його самі.
            // hr-events.requests змінює виконання погоджених переведень і змін окладу (подія замість ручного «Виконано»): тести кадрових подій вмикають його самі.
            // hr-events.onboarding змінює справи Onboarding (наказ, пункти кроків 4/5, вхідні): тести стрічки вмикають його самі.
            // recruiting.offer забороняє «Прийнятий» без прийнятого оферу й вимикає лист етапу «Офер»: тести воронки на це не розраховані, тести оферу вмикають його самі.
            // recruiting.former-employee пише журнал доступу при кожному перегляді збігу: його тести вмикають самі.
            var enabled = f.Key is not ("recruiting.former-employee" or "portal.auto-send" or "psych.names-on-demand" or "hr-events.requests" or "hr-events.onboarding" or "recruiting.offer");
            var row = rows.FirstOrDefault(r => r.Key == f.Key);
            if (row is null) db.FeatureToggles.Add(new FeatureToggle(f.Key, f.Ticket, f.Title, f.Purpose, enabled));
            else row.SetEnabled(enabled);
        }
        await db.SaveChangesAsync();
    }

    public T Scoped<T>(Func<IServiceProvider, T> use)
    {
        using var scope = Factory.Services.CreateScope();
        return use(scope.ServiceProvider);
    }

    public async Task Grant(TestUser user, string role, ScopeKind scope, Guid? rootDepartmentId)
    {
        await using var scope2 = Factory.Services.CreateAsyncScope();
        var db = scope2.ServiceProvider.GetRequiredService<AccessDbContext>();
        var roleRow = await db.Roles.AsNoTracking().FirstAsync(r => r.Code == role);
        db.RoleAssignments.Add(new RoleAssignment(user.Id, roleRow.Id, scope, rootDepartmentId));
        await db.SaveChangesAsync();
    }

    /// <summary>Створює користувача з роллю й областю напряму в БД (як це зробив би адміністратор).</summary>
    public async Task<TestUser> CreateUser(string role, ScopeKind scope, Guid? rootDepartmentId, string? name = null)
    {
        var sub = Guid.NewGuid().ToString();
        var displayName = name ?? $"{role}-{sub[..4]}";
        var email = $"{sub[..8]}@example.test";
        await using var scope2 = Factory.Services.CreateAsyncScope();
        var db = scope2.ServiceProvider.GetRequiredService<AccessDbContext>();
        var user = new AccessUser(sub, displayName, email);
        db.Users.Add(user);
        var roleRow = await db.Roles.AsNoTracking().FirstAsync(r => r.Code == role);
        db.RoleAssignments.Add(new RoleAssignment(user.Id, roleRow.Id, scope, rootDepartmentId));
        await db.SaveChangesAsync();
        _createdUsers.Enqueue(user.Id);
        return new TestUser(sub, displayName, email, user.Id);
    }

    /// <summary>Додаткове призначення ролі з власною областю (до першого запиту користувача: кеш тримає права).</summary>
    public async Task AddRole(TestUser user, string role, ScopeKind scope, Guid? rootDepartmentId)
    {
        await using var scope2 = Factory.Services.CreateAsyncScope();
        var db = scope2.ServiceProvider.GetRequiredService<AccessDbContext>();
        var roleRow = await db.Roles.AsNoTracking().FirstAsync(r => r.Code == role);
        db.RoleAssignments.Add(new RoleAssignment(user.Id, roleRow.Id, scope, rootDepartmentId));
        await db.SaveChangesAsync();
    }

    public ApiClient ClientFor(TestUser user, bool emailVerified = false)
    {
        var http = Factory.CreateClient();
        if (emailVerified) http.DefaultRequestHeaders.Add("X-Test-Email-Verified", "true");
        http.DefaultRequestHeaders.Add("X-Test-Sub", user.Subject);
        http.DefaultRequestHeaders.Add("X-Test-Name", user.Name);
        http.DefaultRequestHeaders.Add("X-Test-Email", user.Email);
        return new ApiClient(http);
    }

    public ApiClient Anonymous() => new(Factory.CreateClient());

    /// <summary>Клієнт того самого тестового користувача на похідній фабриці (<c>Factory.WithWebHostBuilder</c>).</summary>
    public static ApiClient ClientOn(WebApplicationFactory<Program> factory, TestUser user)
    {
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Sub", user.Subject);
        http.DefaultRequestHeaders.Add("X-Test-Name", user.Name);
        http.DefaultRequestHeaders.Add("X-Test-Email", user.Email);
        return new ApiClient(http);
    }
}

/// <summary>Після кожного тесту прибирає призначення ролей його користувачів (див. <see cref="HrmFixture.RetireCreatedUsers"/>).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class RetireTestUsersAttribute : Xunit.v3.BeforeAfterTestAttribute
{
    public override void After(System.Reflection.MethodInfo methodUnderTest, Xunit.v3.IXunitTest test)
    {
        // Лише після тестів колекції «hrm»: вони йдуть по черзі, тож черга містить користувачів саме цього тесту. Тести поза колекцією
        // (напр. StandSeed — власна БД) йдуть паралельно з нею, і їхнє завершення забирало б ролі в користувачів тесту «hrm», що ще триває (403).
        if (test.TestCase.TestCollection.CollectionDefinition != typeof(HrmCollection)) return;
        if (HrmFixture.Current is { } fx) fx.RetireCreatedUsers().GetAwaiter().GetResult();
    }
}

public sealed record TestUser(string Subject, string Name, string Email, Guid Id);

[CollectionDefinition("hrm")]
public sealed class HrmCollection : ICollectionFixture<HrmFixture>;

/// <summary>HTTP-клієнт, який проходить той самий antiforgery-протокол, що й браузер: токен із /bff/user у заголовку.</summary>
public sealed class ApiClient(HttpClient http)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private volatile bool _tokenSet;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    public HttpClient Http => http;

    /// <summary>
    /// Токен ставиться раз і під замком: паралельні перші запити того самого клієнта інакше кожен брали б свою пару cookie/заголовок з /bff/user
    /// і перезаписували одна одну — частина запитів ішла б з розбіжною парою й отримувала 400 antiforgery.
    /// </summary>
    public async Task EnsureAntiforgery()
    {
        if (_tokenSet) return;
        await _tokenLock.WaitAsync();
        try
        {
            if (_tokenSet) return;
            var response = await http.GetAsync("/bff/user");
            response.EnsureSuccessStatusCode();
            var cookie = response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("XSRF-TOKEN="));
            var token = Uri.UnescapeDataString(cookie["XSRF-TOKEN=".Length..].Split(';')[0]);
            http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
            http.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token);
            _tokenSet = true;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    public Task<HttpResponseMessage> Get(string url) => http.GetAsync(url);

    public async Task<HttpResponseMessage> Post(string url, object? body = null)
    {
        await EnsureAntiforgery();
        return await http.PostAsJsonAsync(url, body ?? new { }, Json);
    }

    public async Task<HttpResponseMessage> Delete(string url)
    {
        await EnsureAntiforgery();
        return await http.DeleteAsync(url);
    }

    public async Task<HttpResponseMessage> Put(string url, object body)
    {
        await EnsureAntiforgery();
        return await http.PutAsJsonAsync(url, body, Json);
    }

    public async Task<HttpResponseMessage> PostFile(string url, byte[] file, string fileName)
    {
        await EnsureAntiforgery();
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(part, "file", fileName);
        return await http.PostAsync(url, content);
    }

    /// <summary>Завантаження файлу в довільне поле multipart; тип вмісту задає клієнт, як у браузері.</summary>
    public async Task<HttpResponseMessage> PostUpload(string url, byte[] file, string fileName, string contentType = "application/octet-stream")
    {
        await EnsureAntiforgery();
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(part, "file", fileName);
        return await http.PostAsync(url, content);
    }

    public async Task<T> Read<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.ShouldBeTrue($"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {text}");
        return JsonSerializer.Deserialize<T>(text, Json)!;
    }
}
