using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.HrAdmin.Endpoints;

internal static class HrRequestEndpoints
{
    // 20 МБ — ліміт Settings files.max-bytes; +1 МБ на службові частини multipart.
    private const long MaxUpload = 21L * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/hr-requests").WithTags("HrRequests").RequireFeature(HrAdminFeatureKeys.Module);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/types", (IDispatcher d, CancellationToken ct) => d.Query(new GetRequestTypesQuery(), ct))
            .WithName("listHrRequestTypes").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapGet("/people", (string? search, string? cursor, IDispatcher d, CancellationToken ct) => d.Query(new GetRequestPeopleQuery(search, cursor), ct))
            .WithName("listHrRequestPeople").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapGet("/", (string? view, string? status, string? type, Guid? departmentId, string? awaiting, string? cursor, int? limit, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListRequestsQuery(view, status, type, departmentId, awaiting, cursor, limit ?? 25), ct))
            .WithName("listHrRequests").RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapPost("/", (HrRequestCreateBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CreateRequestCommand(body.Type, body.SubjectEmploymentId, body.DepartmentId, body.Form), ct))
            .WithName("createHrRequest").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapGet("/{id:guid}", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetRequestQuery(id), ct))
            .WithName("getHrRequest")
            .WithDescription("Картка запиту. Новий оклад (form.newSalary у переведенні й зміні окладу) отримує ініціатор або користувач з hradmin.hr-event.pay, " +
                             "область якого містить підрозділ запиту; показ не ініціатору пишеться в audit.access_log (details = salary). Іншим поля newSalary " +
                             "у form немає (ключ відсутній). Списки й «Вхідні» окладу не містять (Q-210).")
            .RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapPut("/{id:guid}", (Guid id, HrRequestUpdateBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new UpdateRequestCommand(id, body.Version, body.SubjectEmploymentId, body.DepartmentId, body.Form), ct))
            .WithName("updateHrRequest").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapDelete("/{id:guid}", async (Guid id, IDispatcher d, CancellationToken ct) =>
            {
                await d.Send(new DeleteRequestCommand(id), ct);
                return Results.NoContent();
            })
            .WithName("deleteHrRequest").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapPost("/{id:guid}/submit", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new SubmitRequestCommand(id), ct))
            .WithName("submitHrRequest").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        g.MapPost("/{id:guid}/copy", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new CopyRequestCommand(id), ct))
            .WithName("copyHrRequest").RequirePermission(HrAdminPermissionCodes.RequestCreate);

        // Дії над запитом: доступ до дії визначає стан, область і роль (див. картку), дозвіл `read` — вхід до перегляду.
        g.MapPost("/{id:guid}/claim", (Guid id, IDispatcher d, CancellationToken ct) => d.Send(new ClaimRequestCommand(id), ct))
            .WithName("claimHrRequest").RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapPost("/{id:guid}/decision", (Guid id, HrRequestDecisionBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DecideRequestCommand(id, body.Approve, body.Comment), ct))
            .WithName("decideHrRequest").RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapPost("/{id:guid}/pay-review", (Guid id, HrRequestPayReviewBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new ReviewRequestPayCommand(id, body.Confirm, body.Comment), ct))
            .WithName("reviewHrRequestPay")
            .WithDescription("Крок C&B у переведенні з новим окладом: підтвердити оклад або не погодитися (коментар обов'язковий). Без підтвердження рішення " +
                             "«погодити» дає 409 pay_review_required чи pay_review_declined; погодити має інша людина (409 pay_review_same_person). " +
                             "404 — тогл hr-requests.pay-review вимкнено.")
            .RequirePermission(HrControlPermissionCodes.DataCheckPay);

        g.MapGet("/{id:guid}/salary-check", (Guid id, IDispatcher d, CancellationToken ct) => d.Query(new GetRequestSalaryCheckQuery(id), ct))
            .WithName("getHrRequestSalaryCheck")
            .WithDescription("Новий оклад у запиті на зміну окладу проти діапазону посади (within, below, above, unknown) і бюджету ФОП підрозділу (within, over, unknown). " +
                             "Лише коди, без меж і сум; рішення не блокує. Бачить той, хто вирішує чи виконує запит і має hradmin.hr-event.pay; ініціатору — 403. " +
                             "404 — тогл hr-requests.salary-check вимкнено чи в запиті немає що перевіряти.")
            .RequireFeature(HrAdminFeatureKeys.SalaryCheck).RequirePermission(HrEventPermissionCodes.Pay);

        g.MapPost("/{id:guid}/done", (Guid id, HrRequestDoneBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new DoneRequestCommand(id, body.Note, body.FileIds), ct))
            .WithName("completeHrRequest")
            .WithDescription("Позначити погоджений запит виконаним. 409 use_hr_event — запит виконує кадрова подія (переведення, зміна окладу з увімкненими " +
                             "hr-events і hr-events.requests): він стане виконаним, коли подію буде завершено.")
            .RequirePermission(HrAdminPermissionCodes.RequestHandle);

        g.MapPost("/{id:guid}/cancel", (Guid id, HrRequestCancelBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CancelRequestCommand(id, body.Reason), ct))
            .WithName("cancelHrRequest")
            .WithDescription("Скасувати запит: ініціатор — до рішення, кадровик — погоджений (з причиною). Кадрова подія з цього запиту скасовується разом із ним; " +
                             "409 hr_event_registered — наказ події вже внесено в 1С.")
            .RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapPost("/{id:guid}/comments", (Guid id, HrRequestCommentBody body, IDispatcher d, CancellationToken ct) =>
                d.Send(new CommentRequestCommand(id, body.Kind, body.Body, body.Internal), ct))
            .WithName("commentHrRequest").RequirePermission(HrAdminPermissionCodes.RequestRead);

        // ---- Файли ----
        g.MapPost("/{id:guid}/files", async (Guid id, IFormFile? file, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("file_missing", "Додайте файл у полі «file».", 400);
                await using var stream = file.OpenReadStream();
                return await d.Send(new UploadRequestFileCommand(id, stream, file.FileName, file.ContentType), ct);
            })
            .WithName("uploadHrRequestFile")
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapDelete("/{id:guid}/files/{fileId:guid}", (Guid id, Guid fileId, IDispatcher d, CancellationToken ct) => d.Send(new DeleteRequestFileCommand(id, fileId), ct))
            .WithName("deleteHrRequestFile").RequirePermission(HrAdminPermissionCodes.RequestRead);

        g.MapGet("/{id:guid}/files/{fileId:guid}", async (Guid id, Guid fileId, IDispatcher d, CancellationToken ct) =>
            {
                var file = await d.Query(new DownloadRequestFileQuery(id, fileId), ct);
                return Results.File(file.Content, file.ContentType, file.Name);
            })
            .WithName("downloadHrRequestFile")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(HrAdminPermissionCodes.RequestRead);
    }
}
