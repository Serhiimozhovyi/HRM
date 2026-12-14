using System.Text.Json;
using Hrm.Modules.CandidatePortal.Application;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.CandidatePortal.Endpoints;

/// <summary>Токен посилання з листа (фрагмент <c>/q#токен</c>): у тілі запиту, а не в шляху — шлях потрапляє в журнали доступу.</summary>
public sealed record LinkRequest(string Token);

public sealed record SessionRequest(string Token, string Code);

public sealed record PublicSessionDto(DateTimeOffset ExpiresAt, string Status);

/// <summary>
/// Ліміт запитів на один токен посилання (реалізує хост Hrm.Public). Перевіряється фільтром ендпоінтів коду й сесії після
/// прив'язки тіла. Без реєстрації ліміту немає (лише ліміти в БД: коди на годину, спроби коду, спроби за життя посилання).
/// </summary>
public interface ILinkRateLimiter
{
    bool TryAcquire(string? token);
}

/// <summary>
/// Кандидатський API (Hrm.Public). Автентифікація — cookie сесії анкети (HttpOnly, SameSite=Strict, лише /public), яку
/// видає підтвердження кодом із email. Токен посилання — лише в тілі POST; відповіді на невідоме, прострочене й
/// відкликане посилання однакові (404).
/// </summary>
internal static class PublicEndpoints
{
    public const string SessionCookie = "portal.session";
    public const string Prefix = "/public/v1/questionnaire";

    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Prefix).WithTags("PublicQuestionnaire");
        var feature = CandidatePortalModule.QuestionnairesFeature.Key;
        // 20 МБ — ліміт Settings files.max-bytes; +1 МБ на службові частини multipart.
        const long maxUpload = 21L * 1024 * 1024;

        g.MapGet("/template", (int? version, IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateQuery(version), ct))
            .WithName("getQuestionnaireTemplate").RequireFeature(feature);

        g.MapPost("/otp", async (LinkRequest body, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new RequestOtpCommand(body.Token), ct);
                return Results.NoContent();
            })
            .WithName("requestQuestionnaireCode").RequireFeature(feature)
            .AddEndpointFilter(async (ctx, next) => await LimitByToken(ctx, ctx.GetArgument<LinkRequest>(0)?.Token, next));

        g.MapPost("/session", async (SessionRequest body, HttpContext http, IConfiguration config, IDispatcher d, CancellationToken ct) =>
            {
                var issued = await d.Send(new CreateSessionCommand(body.Token, body.Code), ct);
                http.Response.Cookies.Append(SessionCookie, issued.SessionToken, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Secure = config.GetSection("Auth").GetValue("CookieSecure", true),
                    Path = "/public",
                    IsEssential = true
                });
                return new PublicSessionDto(issued.ExpiresAt, issued.Status);
            })
            .WithName("createQuestionnaireSession").RequireFeature(feature)
            .AddEndpointFilter(async (ctx, next) => await LimitByToken(ctx, ctx.GetArgument<SessionRequest>(0)?.Token, next));

        g.MapDelete("/session", async (HttpContext http, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new CloseSessionCommand(Session(http)), ct);
                http.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/public" });
                return Results.NoContent();
            })
            .WithName("closeQuestionnaireSession").RequireFeature(feature);

        g.MapGet("", (HttpContext http, IDispatcher d, CancellationToken ct) => d.Query(new GetPublicQuestionnaireQuery(Session(http)), ct))
            .WithName("getPublicQuestionnaire").RequireFeature(feature);

        g.MapPut("/sections/{sectionId}", (string sectionId, SectionRequest body, HttpContext http, IDispatcher d, CancellationToken ct) =>
                d.Send(new SaveSectionCommand(Session(http), sectionId, body.Data), ct))
            .WithName("saveQuestionnaireSection").RequireFeature(feature)
            .WithMetadata(new RequestSizeLimitAttribute(256 * 1024));

        g.MapPost("/documents", async (IFormFile? file, string kind, HttpContext http, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("file_missing", "Додайте файл у полі «file».", 400);
                await using var stream = file.OpenReadStream();
                var result = await d.Send(new UploadPublicDocumentCommand(Session(http), kind, stream, file.FileName, file.ContentType), ct);
                return TypedResults.Created($"{Prefix}/documents/{result.FileId}", result);
            })
            .WithName("uploadQuestionnaireDocument")
            .WithMetadata(new RequestSizeLimitAttribute(maxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = maxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequireFeature(feature);

        g.MapDelete("/documents/{fileId:guid}", async (Guid fileId, HttpContext http, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new DeletePublicDocumentCommand(Session(http), fileId), ct);
                return Results.NoContent();
            })
            .WithName("deleteQuestionnaireDocument").RequireFeature(feature);

        g.MapPost("/submit", (HttpContext http, IDispatcher d, CancellationToken ct) => d.Send(new SubmitQuestionnaireCommand(Session(http)), ct))
            .WithName("submitQuestionnaire").RequireFeature(feature);
    }

    private static string? Session(HttpContext http) => http.Request.Cookies[SessionCookie];

    private static async ValueTask<object?> LimitByToken(EndpointFilterInvocationContext ctx, string? token, EndpointFilterDelegate next)
    {
        var limiter = ctx.HttpContext.RequestServices.GetService<ILinkRateLimiter>();
        if (limiter is not null && !limiter.TryAcquire(token))
            return Results.Problem(title: "Забагато запитів. Спробуйте трохи пізніше.", statusCode: StatusCodes.Status429TooManyRequests,
                extensions: new Dictionary<string, object?> { ["code"] = "rate_limited" });
        return await next(ctx);
    }
}
