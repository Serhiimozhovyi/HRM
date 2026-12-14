using System.Net;
using System.Threading.RateLimiting;
using Hrm.Modules.CandidatePortal;
using Hrm.Modules.CandidatePortal.Endpoints;
using Hrm.Modules.Files;
using Hrm.Modules.Settings;
using Hrm.Platform.Messaging;
using Hrm.Platform.Modules;
using Hrm.Platform.Persistence;
using Hrm.Platform.Web;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Hrm.Public;

public sealed class PublicRateLimitOptions
{
    public int IpPerMinute { get; set; } = 120;
    public int TokenPerMinute { get; set; } = 10;
}

/// <summary>
/// Композиція публічного хоста (ADR-0010, SDR-0001, п. 7): лише ендпоінти анкети, без автентифікації працівників і CORS,
/// власна роль БД <c>hrm_public</c>, rate limit за IP і за токеном посилання. Модулі — лише ті, що потрібні анкеті.
/// </summary>
public static class PublicHost
{
    /// <summary>Модулі Hrm.Public: Platform (outbox, аудит), Settings (тогли), Files (документи кандидата) і Candidate Portal.</summary>
    public static IReadOnlyList<IModule> Modules { get; } =
        [new PlatformModule(), new SettingsModule(), new FilesModule(), new CandidatePortalModule()];

    /// <summary>Модуль-власник файлів, з яким працює хост (Files:AllowedOwnerModules; у БД — RLS для hrm_public).</summary>
    public const string FilesOwnerModule = "CandidatePortal";

    /// <summary>Секрети Key Vault, які завантажує хост: лише <c>hrm-public--*</c>, без <c>hrm--</c> і <c>common--</c>.</summary>
    public static IReadOnlyList<string> SecretPrefixes => HrmKeyVaultSecretManager.PublicPrefixes;

    public static void ConfigureConfiguration(WebApplicationBuilder builder)
    {
        builder.Configuration.AddHrmFiles(builder.Environment.EnvironmentName);
        builder.Configuration.AddHrmKeyVault(builder.Environment, SecretPrefixes);
        Narrow(builder.Configuration);
        if (builder.Configuration["Public:Urls"] is { Length: > 0 } urls) builder.Configuration["Urls"] = urls;
    }

    /// <summary>
    /// Звужує успадковану конфігурацію до потреб хоста: власний рядок підключення ролі hrm_public замість привілейованого
    /// ConnectionStrings:Hrm; власні ключі S3 із секції Public:Files (успадковані Files:S3:AccessKey/SecretKey Hrm.Web
    /// скидаються, без них — ланцюжок облікових даних середовища); бакет не створюється (його створює Hrm.Web); файли —
    /// лише модуля CandidatePortal.
    /// </summary>
    public static void Narrow(IConfigurationManager configuration)
    {
        var connection = configuration.GetConnectionString("HrmPublic");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Не задано ConnectionStrings:HrmPublic (підключення ролі hrm_public).");
        configuration[$"ConnectionStrings:{DbRegistration.ConnectionStringName}"] = connection;
        // Рядки ролей інших хостів (hrm_psych, hrm_migrator) спільні файли конфігурації не повинні віддавати публічному хосту.
        configuration["ConnectionStrings:HrmPsych"] = null;
        configuration[$"ConnectionStrings:{DbRegistration.MigratorConnectionStringName}"] = null;
        configuration["Psychology:Encryption:FieldKey"] = null;
        configuration["Psychology:Encryption:BlindIndexKey"] = null;

        configuration["Files:S3:AccessKey"] = null;
        configuration["Files:S3:SecretKey"] = null;
        foreach (var (key, value) in configuration.GetSection("Public:Files").AsEnumerable(makePathsRelative: true))
            if (value is not null) configuration[$"Files:{key}"] = value;
        configuration["Files:S3:CreateBucket"] = "false";
        configuration["Files:AllowedOwnerModules:0"] = FilesOwnerModule;
    }

    public static void AddServices(WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var configuration = builder.Configuration;
        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = false);
        builder.AddHrmLogging();

        services.AddSingleton(new PermissionCatalog(Modules.SelectMany(m => m.Permissions).ToList()));
        services.AddSingleton(new FeatureCatalog(Modules.SelectMany(m => m.Features).ToList()));
        foreach (var module in Modules) module.AddServices(services, configuration);

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
            o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase));
        });
        services.AddHrmForwardedHeaders(configuration);
        services.AddHsts(o => o.MaxAge = TimeSpan.FromDays(365));
        services.AddProblemDetails();
        services.AddExceptionHandler<HrmExceptionHandler>();
        services.AddOpenApi();
        services.AddHealthChecks().AddCheck<DatabaseCheck>("database", tags: ["ready"]);
        services.Configure<PublicRateLimitOptions>(configuration.GetSection("Public:RateLimit"));
        services.AddRateLimiter(o =>
        {
            var limits = configuration.GetSection("Public:RateLimit").Get<PublicRateLimitOptions>() ?? new();
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                await ctx.HttpContext.Response.WriteAsJsonAsync(new
                {
                    status = 429,
                    title = "Забагато запитів. Спробуйте трохи пізніше.",
                    code = "rate_limited"
                }, ct);
            };
            // Глобально: фіксоване вікно на IP (за X-Forwarded-For, якщо проксі довірений).
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = limits.IpPerMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        // Запити коду й підтвердження обмежуються ще й на токен посилання (з тіла запиту, див. TokenRateLimiter), щоб підбір
        // не обходили зміною IP.
        services.AddSingleton<ILinkRateLimiter>(_ => new TokenRateLimiter(
            (configuration.GetSection("Public:RateLimit").Get<PublicRateLimitOptions>() ?? new()).TokenPerMinute));
        // Без CORS: кандидатський застосунок віддається тим самим хостом.
    }

    public static WebApplication Use(WebApplication app)
    {
        app.UseForwardedHeaders();
        if (!app.Environment.IsLocalOrDevelopment()) app.UseHsts();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.Use(async (ctx, next) =>
        {
            // Відповіді з персональними даними не кешуються ні браузером, ні проксі.
            if (ctx.Request.Path.StartsWithSegments("/public")) ctx.Response.Headers.CacheControl = "no-store";
            SecurityHeaders.Apply(ctx.Response.Headers);
            await next();
        });

        // Застосунок candidate-portal лежить у wwwroot (збірка фронтенду); у Development його віддає dev-сервер Angular.
        var spa = !app.Environment.IsDevelopment() && File.Exists(Path.Combine(app.Environment.WebRootPath ?? "", "index.html"));
        // index.html і переклади /i18n/*.json — без кешу браузера (лише з перевіркою ETag), інакше після оновлення видно сирі ключі.
        if (spa) app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = c =>
            {
                var path = c.Context.Request.Path;
                if (path.StartsWithSegments("/i18n") || c.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                    c.Context.Response.Headers.CacheControl = "no-cache";
            }
        });

        app.UseRouting();
        app.UseRateLimiter();

        app.MapHealthChecks("/health").AllowAnonymous();
        app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
        {
            Predicate = c => c.Tags.Contains("ready")
        }).AllowAnonymous();
        if (app.Environment.IsLocalOrDevelopment()) app.MapOpenApi();

        CandidatePortalModule.MapPublicEndpoints(app);

        app.MapFallback(ctx =>
        {
            if (!spa || ctx.Request.Path.StartsWithSegments("/public") || ctx.Request.Path.StartsWithSegments("/health"))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
            ctx.Response.ContentType = "text/html";
            ctx.Response.Headers.CacheControl = "no-cache";
            return ctx.Response.SendFileAsync(Path.Combine(app.Environment.WebRootPath!, "index.html"));
        });
        return app;
    }

    /// <summary>
    /// Заголовки безпеки для всіх відповідей: без Referer (адреса сторінки не йде третім сторонам), заборона вбудовування у
    /// фрейми, CSP лише з власного походження (стилі компонентів Angular — інлайн), без MIME-sniffing.
    /// </summary>
    public static class SecurityHeaders
    {
        public const string ContentSecurityPolicy =
            "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; " +
            "connect-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

        public static void Apply(IHeaderDictionary headers)
        {
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.XFrameOptions = "DENY";
        }
    }

    private sealed class DatabaseCheck(PlatformDbContext db) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
    {
        public async Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
            Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken ct = default) =>
            await db.Database.CanConnectAsync(ct)
                ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy()
                : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("БД недоступна");
    }
}

/// <summary>
/// Фіксоване вікно (1 хв) на токен посилання для запиту коду й створення сесії. Токен приходить у тілі запиту (не в шляху:
/// шлях потрапляє в журнали доступу), тож ліміт застосовує фільтр ендпоінта після прив'язки тіла, а не middleware.
/// Ключ розділу — SHA-256 токена, самого токена в пам'яті лімітера немає.
/// </summary>
public sealed class TokenRateLimiter(int permitPerMinute) : ILinkRateLimiter, IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(key,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(1, permitPerMinute), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    public bool TryAcquire(string? token)
    {
        var key = string.IsNullOrEmpty(token)
            ? "no-token"
            : Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
        using var lease = _limiter.AttemptAcquire(key);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
