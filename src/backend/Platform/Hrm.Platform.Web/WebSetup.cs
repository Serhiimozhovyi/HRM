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
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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

        services.AddProblemDetails();
        services.AddExceptionHandler<HrmExceptionHandler>();
        services.AddOpenApi();
        services.AddAntiforgery(o =>
        {
            o.HeaderName = "X-XSRF-TOKEN";
            o.Cookie.Name = "hrm.antiforgery";
            o.Cookie.SameSite = SameSiteMode.Strict;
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
                o.ExpireTimeSpan = TimeSpan.FromHours(8);
                o.SlidingExpiration = true;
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
            });
        services.AddAuthorization();
        return services;
    }

    public static WebApplication UseHrmWeb(this WebApplication app)
    {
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
            var subject = ctx.User.FindFirst("sub")?.Value ?? ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (subject is not null)
            {
                var name = ctx.User.FindFirst("name")?.Value ?? ctx.User.FindFirst("preferred_username")?.Value ?? subject;
                var email = ctx.User.FindFirst("email")?.Value;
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

internal sealed class HrmExceptionHandler(IProblemDetailsService problems, ILogger<HrmExceptionHandler> logger) : IExceptionHandler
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
                logger.LogError(exception, "Необроблена помилка");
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

        g.MapGet("/user", (ICurrentUser user, IAntiforgery antiforgery, HttpContext ctx) =>
            {
                var tokens = antiforgery.GetAndStoreTokens(ctx);
                ctx.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken!, new CookieOptions
                {
                    HttpOnly = false,
                    SameSite = SameSiteMode.Strict,
                    Secure = ctx.Request.IsHttps,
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
