using System.Text.Json;
using Hrm.Modules.CandidatePortal.Application;
using Hrm.Modules.CandidatePortal.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.CandidatePortal.Endpoints;

public sealed record CodeRequest(string Code);
public sealed record PublicSessionDto(DateTimeOffset ExpiresAt, string Status);

/// <summary>
/// Кандидатський API (Hrm.Public). Автентифікація — cookie сесії анкети (HttpOnly, SameSite=Strict, лише /public), яку
/// видає підтвердження кодом із email. Без токена посилання в шляху відповіді на невідоме, прострочене й відкликане
/// посилання однакові (404).
/// </summary>
internal static class PublicEndpoints
{
    public const string SessionCookie = "portal.session";
    public const string TokenRateLimitPolicy = CandidatePortalModule.TokenRateLimitPolicy;
    public const string Prefix = "/public/v1/questionnaire";

    public static void Map(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Prefix).WithTags("PublicQuestionnaire");
        var feature = CandidatePortalModule.QuestionnairesFeature.Key;
        // 20 МБ — ліміт Settings files.max-bytes; +1 МБ на службові частини multipart.
        const long maxUpload = 21L * 1024 * 1024;

        g.MapGet("/template", (IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateQuery(), ct))
            .WithName("getQuestionnaireTemplate").RequireFeature(feature);

        g.MapPost("/links/{token}/otp", async (string token, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new RequestOtpCommand(token), ct);
                return Results.NoContent();
            })
            .WithName("requestQuestionnaireCode").RequireFeature(feature).RequireRateLimiting(TokenRateLimitPolicy);

        g.MapPost("/links/{token}/session", async (string token, CodeRequest body, HttpContext http, IConfiguration config, IDispatcher d, CancellationToken ct) =>
            {
                var issued = await d.Send(new CreateSessionCommand(token, body.Code), ct);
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
            .WithName("createQuestionnaireSession").RequireFeature(feature).RequireRateLimiting(TokenRateLimitPolicy);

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
}
