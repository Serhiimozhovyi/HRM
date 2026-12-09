using System.Net;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Hrm.IntegrationTests;

public class WebHostingUnitTests
{
    private sealed class CapturingProblems : IProblemDetailsService
    {
        public ProblemDetails? Problem { get; private set; }

        public ValueTask WriteAsync(ProblemDetailsContext context)
        {
            Problem = context.ProblemDetails;
            return ValueTask.CompletedTask;
        }

        public ValueTask<bool> TryWriteAsync(ProblemDetailsContext context)
        {
            Problem = context.ProblemDetails;
            return ValueTask.FromResult(true);
        }
    }

    private sealed class ListLogger : ILogger<HrmExceptionHandler>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add($"{formatter(state, exception)} {exception}");
    }

    private static PostgresException Pg(string sqlState) =>
        new("помилка", "ERROR", "ERROR", sqlState, detail: "Key (email)=(secret@example.test) already exists.",
            constraintName: "ix_demo_unique", tableName: "demo");

    [Fact]
    public async Task Unique_violation_is_a_409_conflict_and_the_detail_is_never_logged()
    {
        var problems = new CapturingProblems();
        var log = new ListLogger();
        var handler = new HrmExceptionHandler(problems, log);
        var ctx = new DefaultHttpContext();

        var handled = await handler.TryHandleAsync(ctx,
            new DbUpdateException("save", Pg(PostgresErrorCodes.UniqueViolation)), CancellationToken.None);

        handled.ShouldBeTrue();
        ctx.Response.StatusCode.ShouldBe(409);
        problems.Problem!.Extensions["code"].ShouldBe("conflict");
        string.Join('\n', log.Lines).ShouldNotContain("secret@example.test");
        string.Join('\n', log.Lines).ShouldContain("23505");
        string.Join('\n', log.Lines).ShouldContain("ix_demo_unique");
    }

    [Fact]
    public async Task Other_database_errors_are_500_and_do_not_log_the_detail()
    {
        var problems = new CapturingProblems();
        var log = new ListLogger();
        var ctx = new DefaultHttpContext();

        await new HrmExceptionHandler(problems, log).TryHandleAsync(ctx,
            new DbUpdateException("save", Pg(PostgresErrorCodes.StringDataRightTruncation)), CancellationToken.None);

        ctx.Response.StatusCode.ShouldBe(500);
        problems.Problem!.Extensions["code"].ShouldBe("internal");
        string.Join('\n', log.Lines).ShouldNotContain("secret@example.test");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Error_detail_is_included_only_when_asked(bool include)
    {
        var cs = DbRegistration.WithErrorDetail("Host=h;Database=d;Username=u", include);

        new NpgsqlConnectionStringBuilder(cs).IncludeErrorDetail.ShouldBe(include);
    }

    [Fact]
    public void Forwarded_headers_keep_defaults_unless_configured()
    {
        static ForwardedHeadersOptions Build(Dictionary<string, string?> values)
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            var services = new ServiceCollection().AddHrmForwardedHeaders(config);
            return services.BuildServiceProvider().GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        }

        var defaults = Build([]);
        defaults.ForwardedHeaders.ShouldBe(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
        defaults.KnownProxies.ShouldContain(IPAddress.IPv6Loopback);

        var configured = Build(new()
        {
            ["ForwardedHeaders:KnownProxies:0"] = "10.1.2.3",
            ["ForwardedHeaders:KnownNetworks:0"] = "172.16.0.0/12"
        });
        configured.KnownProxies.ShouldBe([IPAddress.Parse("10.1.2.3")]);
        configured.KnownIPNetworks.Count.ShouldBe(1);
        configured.KnownIPNetworks[0].Contains(IPAddress.Parse("172.20.1.1")).ShouldBeTrue();
    }

    [Theory]
    [InlineData("hrm--Auth--ClientSecret", "Auth:ClientSecret")]
    [InlineData("common--Smtp--Password", "Smtp:Password")]
    [InlineData("HRM--ConnectionStrings--Hrm", "ConnectionStrings:Hrm")]
    public void Key_vault_secret_names_map_to_configuration_keys(string secret, string key)
    {
        HrmKeyVaultSecretManager.TryMap(secret, out var mapped).ShouldBeTrue();
        mapped.ShouldBe(key);
    }

    [Theory]
    [InlineData("other--Auth--ClientSecret")]
    [InlineData("hrm--")]
    [InlineData("Auth--ClientSecret")]
    public void Key_vault_ignores_secrets_without_the_known_prefixes(string secret) =>
        HrmKeyVaultSecretManager.TryMap(secret, out _).ShouldBeFalse();

    [Fact]
    public void Key_vault_is_not_added_in_local_even_when_configured()
    {
        var config = new ConfigurationManager();
        config["KeyVault:Uri"] = "https://example.vault.azure.net/";
        var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Local" };
        var before = config.Sources.Count;

        config.AddHrmKeyVault(env);

        config.Sources.Count.ShouldBe(before);
    }
}

[Collection("hrm")]
public class WebHostingTests(HrmFixture fx)
{
    [Fact]
    public async Task Data_protection_keys_are_persisted_in_the_database()
    {
        var client = fx.ClientFor(await fx.CreateUser("employee", ScopeKind.Own, null));
        (await client.Get("/bff/user")).EnsureSuccessStatusCode();

        (await fx.Sql<int>("select count(*)::int as \"Value\" from platform.data_protection_keys")).ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public void Session_cookie_has_an_absolute_eight_hour_lifetime()
    {
        var options = fx.Factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

        options.SlidingExpiration.ShouldBeFalse();
        options.ExpireTimeSpan.ShouldBe(TimeSpan.FromHours(8));
        options.Events.OnValidatePrincipal.ShouldNotBeNull();
    }

    [Fact]
    public async Task Xsrf_cookie_is_secure_by_default_and_plain_only_when_configured()
    {
        var user = await fx.CreateUser("employee", ScopeKind.Own, null);
        using var secure = fx.Factory.WithWebHostBuilder(b => b.UseSetting("Auth:CookieSecure", "true"));
        var client = secure.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Test-Sub", user.Subject);
        client.DefaultRequestHeaders.Add("X-Test-Name", user.Name);
        client.DefaultRequestHeaders.Add("X-Test-Email", user.Email);

        var response = await client.GetAsync("/bff/user");
        response.EnsureSuccessStatusCode();
        var cookie = response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("XSRF-TOKEN="));

        cookie.ToLowerInvariant().ShouldContain("secure");

        var local = await fx.ClientFor(user).Http.GetAsync("/bff/user");
        local.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("XSRF-TOKEN=")).ToLowerInvariant().ShouldNotContain("secure");
    }
}
