using System.Text.Json;
using Hrm.Modules.CandidatePortal.Application;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.CandidatePortal.Endpoints;

public sealed record SectionRequest(JsonElement Data);

internal static class StaffEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/portal").WithTags("Portal");
        // Персональні дані (зокрема пільги й судимість) не лишаються в кеші браузера чи проксі.
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });
        var feature = CandidatePortalModule.QuestionnairesFeature.Key;

        // Рекрутер: надіслати (повторно надіслати) посилання на анкету за заявкою й бачити лише статус.
        g.MapPost("/applications/{applicationId:guid}/questionnaire/send", (Guid applicationId, IDispatcher d, CancellationToken ct) =>
                d.Send(new SendQuestionnaireCommand(applicationId), ct))
            .WithName("sendQuestionnaire").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireSend);

        g.MapGet("/applications/{applicationId:guid}/questionnaire", (Guid applicationId, IDispatcher d, CancellationToken ct) =>
                d.Query(new GetQuestionnaireStatusQuery(applicationId), ct))
            .WithName("getQuestionnaireStatus").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireStatus);

        // Кадровик.
        g.MapGet("/questionnaires", (string? status, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListQuestionnairesQuery(status, limit ?? 50), ct))
            .WithName("listQuestionnaires").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireRead);

        // Шаблон анкети для відображення (підписи полів): той самий, що бачить кандидат. Окремо для кадровика й СБ (різні дозволи).
        g.MapGet("/questionnaires/template", (int? version, IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateQuery(version), ct))
            .WithName("getStaffQuestionnaireTemplate").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireRead);

        g.MapGet("/questionnaires/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetQuestionnaireQuery(id), ct))
            .WithName("getQuestionnaire").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireRead);

        // «Особовий листок»: проєкція лише позначених полів, без розділу IV (TDD questionnaire-fields-v2, PR 2).
        g.MapGet("/questionnaires/{id:guid}/personal-sheet", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetPersonalSheetQuery(id), ct))
            .WithName("getQuestionnairePersonalSheet").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireRead);

        g.MapPut("/questionnaires/{id:guid}/sections/{sectionId}", (Guid id, string sectionId, SectionRequest body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CorrectSectionCommand(id, sectionId, body.Data), ct))
            .WithName("correctQuestionnaireSection").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireVerify);

        g.MapPost("/questionnaires/{id:guid}/verify", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new VerifyQuestionnaireCommand(id), ct))
            .WithName("verifyQuestionnaire").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireVerify);

        g.MapGet("/questionnaires/{id:guid}/export", async (Guid id, string? format, IDispatcher d, HttpContext http, CancellationToken ct) =>
            {
                var file = await d.Query(new ExportQuestionnaireQuery(id, (format ?? "xlsx").ToLowerInvariant()), ct);
                http.Response.Headers.XContentTypeOptions = "nosniff";
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(file.Content, file.ContentType, file.FileName);
            })
            .WithName("exportQuestionnaire")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireExport);

        g.MapPost("/questionnaires/{id:guid}/transferred", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new MarkTransferredCommand(id), ct))
            .WithName("markQuestionnaireTransferred").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireExport);

        // Служба безпеки: розділ IV і документи.
        g.MapGet("/security/questionnaires", (string? status, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListSecurityQuestionnairesQuery(status, limit ?? 50), ct))
            .WithName("listSecurityQuestionnaires").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireSecurity);

        g.MapGet("/security/template", (int? version, IDispatcher d, CancellationToken ct) => d.Query(new GetTemplateQuery(version), ct))
            .WithName("getSecurityQuestionnaireTemplate").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireSecurity);

        g.MapGet("/questionnaires/{id:guid}/security", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetSecuritySectionQuery(id), ct))
            .WithName("getQuestionnaireSecuritySection").RequireFeature(feature).RequirePermission(PortalPermissions.QuestionnaireSecurity);
    }
}
