using System.Text.Json;
using System.Text.Json.Serialization;
using FluentValidation;
using Hrm.Platform.Domain;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Scalar.AspNetCore;
using Serilog;

namespace Hrm.Platform.Web;

public static class WebSetup
{
    public const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    public const string OidcScheme = OpenIdConnectDefaults.AuthenticationScheme;

    public static IServiceCollection AddHrmWeb(this IServiceCollection services, IConfiguration configuration, IHostEnvironment env)
    {
        services.AddHrmModules(configuration);

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });

        services.AddHrmForwardedHeaders(configuration);
        services.AddDataProtection().SetApplicationName("Talent OS").PersistKeysToDbContext<PlatformDbContext>();
        services.AddHsts(o => o.MaxAge = TimeSpan.FromDays(365));

        services.AddProblemDetails();
        services.AddExceptionHandler<HrmExceptionHandler>();
        // [Obsolete] на ендпоінті (метадані) позначає операцію deprecated в OpenAPI: клієнт бачить застарілий метод.
        services.AddOpenApi(o => o.AddOperationTransformer((operation, context, _) =>
        {
            if (context.Description.ActionDescriptor.EndpointMetadata.OfType<ObsoleteAttribute>().Any()) operation.Deprecated = true;
            return Task.CompletedTask;
        }));
        services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-XSRF-TOKEN";
            o.Cookie.Name = "hrm.antiforgery";
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = configuration.GetSection("Auth").GetValue("CookieSecure", true)
                ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        });
        services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

        var auth = configuration.GetSection("Auth");
        var secureCookie = auth.GetValue("CookieSecure", true);
        services.AddAuthentication(o =>
            {
                o.DefaultScheme = CookieScheme;
                o.DefaultChallengeScheme = CookieScheme;
            })
            .AddCookie(CookieScheme, o =>
            {
                o.Cookie.Name = "hrm.session";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = secureCookie ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = SessionPolicy.Lifetime;
                o.SlidingExpiration = false;
                o.Events.OnSigningIn = ctx =>
                {
                    SessionPolicy.OnSignIn(ctx.Properties, ctx.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow());
                    return Task.CompletedTask;
                };
                o.Events.OnValidatePrincipal = ValidateSession;
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
            })
            .AddOpenIdConnect(OidcScheme, o =>
            {
                o.SignInScheme = CookieScheme;
                o.Authority = auth["Authority"];
                o.ClientId = auth["ClientId"];
                o.ClientSecret = auth["ClientSecret"];
                o.RequireHttpsMetadata = auth.GetValue("RequireHttpsMetadata", true);
                o.ResponseType = "code";
                o.ResponseMode = "query";
                o.UsePkce = true;
                o.SaveTokens = true;
                o.GetClaimsFromUserInfoEndpoint = true;
                o.MapInboundClaims = false;
                o.Scope.Clear();
                foreach (var scope in new[] { "openid", "profile", "email" }) o.Scope.Add(scope);
                o.TokenValidationParameters.NameClaimType = "name";
                o.CallbackPath = "/signin-oidc";
                o.SignedOutCallbackPath = "/signout-callback-oidc";
                o.Events.OnTokenValidated = ProvisionUser;
            });
        services.AddAuthorization();
        services.AddSignalR();
        services.AddHostedService<RealtimeListener>();
        foreach (var module in ModuleCatalog.All) module.AddWebServices(services, configuration);
        return services;
    }

    private static async Task ValidateSession(CookieValidatePrincipalContext ctx)
    {
        var sp = ctx.HttpContext.RequestServices;
        var subject = SubjectOf(ctx.Principal);
        var verdict = await SessionPolicy.Evaluate(ctx.Properties, sp.GetRequiredService<TimeProvider>().GetUtcNow(),
            async () => subject is not null
                && await sp.GetRequiredService<IAccessResolver>().IsActive(subject, ctx.HttpContext.RequestAborted));
        switch (verdict)
        {
            case SessionVerdict.Reject:
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieScheme);
                break;
            case SessionVerdict.Renew:
                ctx.ShouldRenew = true;
                break;
        }
    }

    /// <summary>Перший вхід створює користувача в Access тут, щоб middleware на запитах лише читав.</summary>
    private static async Task ProvisionUser(TokenValidatedContext ctx)
    {
        var subject = SubjectOf(ctx.Principal);
        if (subject is null) return;
        var (name, email) = ProfileOf(ctx.Principal!, subject);
        await ctx.HttpContext.RequestServices.GetRequiredService<IAccessResolver>()
            .Provision(subject, name, email, EmailVerified(ctx.Principal!), ctx.HttpContext.RequestAborted);
    }

    internal static string? SubjectOf(System.Security.Claims.ClaimsPrincipal? user) =>
        user?.FindFirst("sub")?.Value ?? user?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

    internal static bool EmailVerified(System.Security.Claims.ClaimsPrincipal user) =>
        user.FindFirst("email_verified")?.Value is { } flag && bool.TryParse(flag, out var ok) && ok;

    internal static (string Name, string? Email) ProfileOf(System.Security.Claims.ClaimsPrincipal user, string subject) =>
        (user.FindFirst("name")?.Value ?? user.FindFirst("preferred_username")?.Value ?? subject, user.FindFirst("email")?.Value);

    public static WebApplication UseHrmWeb(this WebApplication app)
    {
        app.UseForwardedHeaders();
        if (!app.Environment.IsLocalOrDevelopment()) app.UseHsts();
        app.UseExceptionHandler();
        // 404 маршрутизатора (напр. не-UUID у {id:guid}) має ту саму форму ProblemDetails, що й NotFoundException обробників:
        // за відповіддю не видно, чи не збігся шаблон, чи запису немає, чи його приховано правами.
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = http.Response.StatusCode };
            if (http.Response.StatusCode == StatusCodes.Status404NotFound)
            {
                problem.Title = "Запис не знайдено.";
                problem.Extensions["code"] = "not_found";
            }
            await http.RequestServices.GetRequiredService<IProblemDetailsService>()
                .WriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem });
        });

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

        app.UseMiddleware<RequestBodyLimitMiddleware>();
        app.UseMiddleware<HubOriginMiddleware>();
        app.UseAuthentication();
        app.UseMiddleware<CurrentUserMiddleware>();
        app.UseRateLimiter();
        app.UseAuthorization();
        app.UseMiddleware<AntiforgeryMiddleware>();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

        app.MapOpenApi();
        if (app.Environment.IsLocalOrDevelopment()) app.MapScalarApiReference();

        BffEndpoints.Map(app);
        app.MapHub<HrmHub>("/hubs/app", o => o.CloseOnAuthenticationExpiration = true).RequireAuthorization();
        app.MapHrmEndpoints();

        if (spa)
            app.MapFallback(ctx =>
            {
                var path = ctx.Request.Path;
                if (path.StartsWithSegments("/api") || path.StartsWithSegments("/bff") || path.StartsWithSegments("/health") || path.StartsWithSegments("/hubs"))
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
}

internal sealed class CurrentUserMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, CurrentUser current, IAccessResolver resolver)
    {
        if (ctx.User.Identity?.IsAuthenticated == true)
        {
            var subject = WebSetup.SubjectOf(ctx.User);
            if (subject is not null)
            {
                var (name, email) = WebSetup.ProfileOf(ctx.User, subject);
                current.Set(await resolver.Resolve(subject, name, email, ctx.RequestAborted), WebSetup.EmailVerified(ctx.User) ? email : null);
            }
        }
        await next(ctx);
    }
}

/// <summary>
/// Межа тіла запиту з метаданих ендпоінта (<see cref="Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata"/>): більший
/// <c>Content-Length</c> — 413 одразу; тіло без довжини обривається на межі (413). Працює й там, де сервер не має
/// <see cref="Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature"/> (TestServer).
/// </summary>
internal sealed class RequestBodyLimitMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>() is { MaxRequestBodySize: { } max })
        {
            if (ctx.Request.ContentLength > max)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
                feature.MaxRequestBodySize = max;
            ctx.Request.Body = new LimitedReadStream(ctx.Request.Body, max);
        }
        await next(ctx);
    }

    private sealed class LimitedReadStream(Stream inner, long max) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Count(await inner.ReadAsync(buffer, ct));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        private int Count(int n)
        {
            _read += n;
            if (_read > max) throw new BadHttpRequestException("Тіло запиту завелике.", StatusCodes.Status413PayloadTooLarge);
            return n;
        }
    }
}

/// <summary>Небезпечні методи під /api вимагають заголовок X-XSRF-TOKEN (токен видає /bff/user).</summary>
internal sealed class AntiforgeryMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, IAntiforgery antiforgery)
    {
        if ((ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/hubs"))
            && !HttpMethods.IsGet(ctx.Request.Method)
            && !HttpMethods.IsHead(ctx.Request.Method) && !HttpMethods.IsOptions(ctx.Request.Method))
        {
            try { await antiforgery.ValidateRequestAsync(ctx); }
            catch (AntiforgeryValidationException)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new ProblemDetails
                {
                    Status = 400,
                    Title = "Недійсний токен захисту від підробки запитів.",
                    Extensions = { ["code"] = "antiforgery" }
                });
                return;
            }
        }
        await next(ctx);
    }
}

internal sealed class DatabaseHealthCheck(PlatformDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await db.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("БД недоступна");
}

internal static class BffEndpoints
{
    public sealed record BffScope(string Role, string Scope, Guid? RootDepartmentId);
    public sealed record BffUser(string Name, IReadOnlyList<string> Permissions, IReadOnlyList<BffScope> Scopes);

    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/bff").WithTags("Bff");

        g.MapGet("/login", (string? returnUrl) =>
                Results.Challenge(new AuthenticationProperties { RedirectUri = SafeLocal(returnUrl) }, [WebSetup.OidcScheme]))
            .WithName("bffLogin").AllowAnonymous().ExcludeFromDescription();

        g.MapGet("/logout", () =>
                Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, [WebSetup.CookieScheme, WebSetup.OidcScheme]))
            .WithName("bffLogout").AllowAnonymous().ExcludeFromDescription();

        g.MapGet("/user", (ICurrentUser user, IAntiforgery antiforgery, HttpContext ctx, IConfiguration config) =>
            {
                var tokens = antiforgery.GetAndStoreTokens(ctx);
                ctx.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken!, new CookieOptions
                {
                    HttpOnly = false,
                    SameSite = SameSiteMode.Strict,
                    Secure = config.GetSection("Auth").GetValue("CookieSecure", true),
                    Path = "/"
                });
                return new BffUser(
                    user.Name,
                    user.Permissions.Order().ToList(),
                    user.Grants.Select(x => new BffScope(x.RoleCode, x.Scope.ToString().ToLowerInvariant(), x.RootDepartmentId)).ToList());
            })
            .WithName("getBffUser").RequireAuthorization();
    }

    private static string SafeLocal(string? url) =>
        url is { Length: > 0 } && url[0] == '/' && !url.StartsWith("//") && !url.StartsWith("/\\") ? url : "/";
}
