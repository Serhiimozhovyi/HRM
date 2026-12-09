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

    public static void AddHrmLogging(this IHostApplicationBuilder builder)
    {
        builder.Services.AddSerilog((_, lc) => lc
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.Console());
    }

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
        services.AddOpenApi();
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
            .Provision(subject, name, email, ctx.HttpContext.RequestAborted);
    }

    internal static string? SubjectOf(System.Security.Claims.ClaimsPrincipal? user) =>
        user?.FindFirst("sub")?.Value ?? user?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

    internal static (string Name, string? Email) ProfileOf(System.Security.Claims.ClaimsPrincipal user, string subject) =>
        (user.FindFirst("name")?.Value ?? user.FindFirst("preferred_username")?.Value ?? subject, user.FindFirst("email")?.Value);

    public static WebApplication UseHrmWeb(this WebApplication app)
    {
        app.UseForwardedHeaders();
        if (!app.Environment.IsLocalOrDevelopment()) app.UseHsts();
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        var spa = !app.Environment.IsDevelopment() && File.Exists(Path.Combine(app.Environment.WebRootPath ?? "", "index.html"));
        if (spa) app.UseStaticFiles();

        app.UseAuthentication();
        app.UseMiddleware<CurrentUserMiddleware>();
        app.UseAuthorization();
        app.UseMiddleware<AntiforgeryMiddleware>();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

        app.MapOpenApi();
        if (app.Environment.IsLocalOrDevelopment()) app.MapScalarApiReference();

        BffEndpoints.Map(app);
        app.MapHrmEndpoints();

        if (spa)
            app.MapFallback(ctx =>
            {
                var path = ctx.Request.Path;
                if (path.StartsWithSegments("/api") || path.StartsWithSegments("/bff") || path.StartsWithSegments("/health"))
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                }
                ctx.Response.ContentType = "text/html";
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
                current.Set(await resolver.Resolve(subject, name, email, ctx.RequestAborted));
            }
        }
        await next(ctx);
    }
}

/// <summary>Небезпечні методи під /api вимагають заголовок X-XSRF-TOKEN (токен видає /bff/user).</summary>
internal sealed class AntiforgeryMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, IAntiforgery antiforgery)
    {
        if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method)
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

public sealed class HrmExceptionHandler(IProblemDetailsService problems, ILogger<HrmExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception exception, CancellationToken ct)
    {
        var problem = new ProblemDetails();
        switch (exception)
        {
            case ValidationException v:
                problem.Status = 400;
                problem.Title = "Дані не пройшли перевірку.";
                problem.Extensions["code"] = "validation";
                problem.Extensions["errors"] = v.Errors.GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
                break;
            case AppException app:
                problem.Status = app.Status;
                problem.Title = app.Message;
                problem.Extensions["code"] = app.Code;
                break;
            case DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg }:
                // Detail містить значення полів: у лог лише SqlState і ім'я обмеження.
                logger.LogWarning("Порушення унікальності {SqlState}, обмеження {Constraint}", pg.SqlState, pg.ConstraintName);
                problem.Status = 409;
                problem.Title = "Такий запис уже існує.";
                problem.Extensions["code"] = "conflict";
                break;
            case DbUpdateConcurrencyException:
                problem.Status = 409;
                problem.Title = "Запис змінено іншим користувачем. Оновіть сторінку й повторіть.";
                problem.Extensions["code"] = "concurrency";
                break;
            case BadHttpRequestException bad:
                problem.Status = 400;
                problem.Title = "Некоректний запит.";
                problem.Extensions["code"] = "bad_request";
                logger.LogDebug(bad, "Некоректний запит");
                break;
            default:
                if (exception is PostgresException or DbUpdateException { InnerException: PostgresException })
                {
                    var pg = exception as PostgresException ?? (PostgresException)exception.InnerException!;
                    logger.LogError("Помилка БД {SqlState}, обмеження {Constraint}, таблиця {Table}", pg.SqlState, pg.ConstraintName, pg.TableName);
                }
                else logger.LogError(exception, "Необроблена помилка");
                problem.Status = 500;
                problem.Title = "Внутрішня помилка сервера.";
                problem.Extensions["code"] = "internal";
                break;
        }
        ctx.Response.StatusCode = problem.Status!.Value;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = ctx, ProblemDetails = problem, Exception = exception });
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
