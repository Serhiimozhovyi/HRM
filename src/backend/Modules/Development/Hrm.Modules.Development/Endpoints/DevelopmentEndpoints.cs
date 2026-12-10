using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.Development.Endpoints;

internal static class DevelopmentEndpoints
{
    // 10 МБ — ліміт файлу імпорту; +1 МБ на службові частини multipart.
    private const long MaxUpload = 11L * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/development").WithTags("Development").RequireFeature(DevelopmentFeatureKeys.Module);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        // ---- Моє навчання ----
        g.MapGet("/me", (LearningViews v, CancellationToken ct) => v.Mine(ct))
            .WithName("getMyLearning").RequirePermission(DevelopmentPermissionCodes.LearningSelf);

        g.MapPost("/me/assignments/{id:guid}/start", (Guid id, LearningAssignments a, CancellationToken ct) => a.Start(id, ct))
            .WithName("startMyLearning").RequirePermission(DevelopmentPermissionCodes.LearningSelf);

        // ---- Команда ----
        g.MapGet("/team/summary", (Guid? departmentId, LearningViews v, CancellationToken ct) => v.TeamSummary(departmentId, ct))
            .WithName("getLearningTeamSummary").RequirePermission(DevelopmentPermissionCodes.TeamRead);

        g.MapGet("/team", (Guid? departmentId, string? status, string? q, string? cursor, LearningViews v, CancellationToken ct) => v.Team(departmentId, status, q, cursor, ct))
            .WithName("listLearningTeam").RequirePermission(DevelopmentPermissionCodes.TeamRead);

        // Картка: сам працівник, команда чи адміністратор — вхід за будь-яким із дозволів, далі область (чужий — 404).
        g.MapGet("/people/{personId:guid}", (Guid personId, LearningViews v, CancellationToken ct) => v.Person(personId, ct))
            .WithName("getLearningPerson")
            .RequireAnyPermission(DevelopmentPermissionCodes.LearningSelf, DevelopmentPermissionCodes.TeamRead, DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/team/recommendations", (LearningRecommendBody body, LearningAssignments a, CancellationToken ct) => a.Recommend(body, ct))
            .WithName("recommendLearning").RequirePermission(DevelopmentPermissionCodes.AssignTeam);

        g.MapDelete("/team/recommendations/{assignmentId:guid}", async (Guid assignmentId, LearningAssignments a, CancellationToken ct) =>
            {
                await a.CancelRecommendation(assignmentId, ct);
                return Results.NoContent();
            })
            .WithName("cancelLearningRecommendation").RequirePermission(DevelopmentPermissionCodes.AssignTeam);

        // ---- Каталог ----
        g.MapGet("/courses", (string? q, string? direction, string? source, string? status, string? cursor, int? limit, LearningCatalog c, CancellationToken ct) =>
                c.List(q, direction, source, status, cursor, limit, ct))
            .WithName("listLearningCourses").RequirePermission(DevelopmentPermissionCodes.CatalogRead);

        g.MapPost("/courses", (LearningCourseBody body, LearningCatalog c, CancellationToken ct) => c.Create(body, ct))
            .WithName("createLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPut("/courses/{id:guid}", (Guid id, LearningCourseBody body, LearningCatalog c, CancellationToken ct) => c.Update(id, body, ct))
            .WithName("updateLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPost("/courses/{id:guid}/archive", (Guid id, LearningCatalog c, CancellationToken ct) => c.SetArchived(id, true, ct))
            .WithName("archiveLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        g.MapPost("/courses/{id:guid}/restore", (Guid id, LearningCatalog c, CancellationToken ct) => c.SetArchived(id, false, ct))
            .WithName("restoreLearningCourse").RequirePermission(DevelopmentPermissionCodes.CatalogManage);

        // ---- Призначення ----
        g.MapGet("/assignments", (Guid? courseId, Guid? departmentId, string? status, string? kind, string? source, bool? overdue, string? cursor, int? limit,
                LearningAssignments a, CancellationToken ct) => a.List(new LearningAssignmentFilter(courseId, departmentId, status, kind, source, overdue), cursor, limit, ct))
            .WithName("listLearningAssignments").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapGet("/assignments/export.xlsx", async (Guid? courseId, Guid? departmentId, string? status, string? kind, string? source, bool? overdue, LearningAssignments a, CancellationToken ct) =>
            {
                var file = await a.Export(new LearningAssignmentFilter(courseId, departmentId, status, kind, source, overdue), ct);
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Name);
            })
            .WithName("exportLearningAssignments").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments", async (LearningAssignBody body, LearningAssignments a, CancellationToken ct) =>
            {
                var r = await a.Assign(body, ct);
                return r.Assignment is { } created
                    ? Results.Ok(created)
                    : Results.Json(new { code = "already_assigned", message = "Курс уже призначено працівнику.", assignmentId = r.ExistingId }, statusCode: StatusCodes.Status409Conflict);
            })
            .WithName("createLearningAssignment")
            .Produces<LearningAssignmentDto>(StatusCodes.Status200OK)
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        // Довідник посад для масового призначення за посадами: адміністратору навчання не потрібен дозвіл штатного розкладу Org.
        g.MapGet("/positions", ([FromQuery(Name = "departmentId")] Guid[]? departmentIds, LearningAssignments a, CancellationToken ct) => a.Positions(departmentIds, ct))
            .WithName("listLearningPositions").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/bulk/preview", (LearningBulkBody body, LearningAssignments a, CancellationToken ct) => a.BulkPreview(body, ct))
            .WithName("previewLearningBulk").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/bulk", (LearningBulkBody body, LearningAssignments a, CancellationToken ct) => a.Bulk(body, ct))
            .WithName("createLearningBulk").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/{id:guid}/cancel", (Guid id, LearningCancelBody? body, LearningAssignments a, CancellationToken ct) => a.Cancel(id, body, ct))
            .WithName("cancelLearningAssignment").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/assignments/{id:guid}/complete", (Guid id, LearningCompleteBody body, LearningAssignments a, CancellationToken ct) => a.Complete(id, body, ct))
            .WithName("completeLearningAssignment").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPut("/assignments/{id:guid}/due", (Guid id, LearningDueBody body, LearningAssignments a, CancellationToken ct) => a.SetDue(id, body, ct))
            .WithName("setLearningAssignmentDue").RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        g.MapPost("/completions", (LearningCompletionBody body, LearningAssignments a, CancellationToken ct) => a.Record(body, ct))
            .WithName("recordLearningCompletion").RequirePermission(DevelopmentPermissionCodes.CompletionRecord);

        // ---- Запити HR на навчання ----
        var requests = g.MapGroup("/requests").RequireFeature(DevelopmentFeatureKeys.HrRequests);
        requests.MapGet("/", (string? status, LearningRequests r, CancellationToken ct) => r.List(status, ct))
            .WithName("listLearningRequests").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapGet("/{id:guid}", (Guid id, LearningRequests r, CancellationToken ct) => r.Get(id, ct))
            .WithName("getLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapPost("/{id:guid}/assign", (Guid id, LearningRequestAssignBody body, LearningRequests r, CancellationToken ct) => r.Assign(id, body, ct))
            .WithName("assignLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);
        requests.MapPost("/{id:guid}/return", (Guid id, LearningRequests r, CancellationToken ct) => r.Return(id, ct))
            .WithName("returnLearningRequest").RequirePermission(DevelopmentPermissionCodes.RequestHandle);

        // ---- LMS ----
        var lms = g.MapGroup("/lms");
        lms.MapPost("/import", async (IFormFile? file, string? dataset, bool? dryRun, bool? confirmArchive, LmsAdmin admin, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("lms_import_no_file", "Додайте файл у полі «file».", 400);
                if (file.Length > LmsAdmin.MaxImportBytes) throw new AppException("lms_import_too_large", "Файл більший за 10 МБ.", 400);
                await using var stream = file.OpenReadStream();
                var report = await admin.Import(stream, file.FileName, dataset, dryRun == true, confirmArchive == true, ct);
                // Масове архівування без підтвердження нічого не змінило: 409 зі звітом.
                return report.ConfirmationRequired && confirmArchive != true && dryRun != true
                    ? Results.Json(report, statusCode: StatusCodes.Status409Conflict)
                    : Results.Ok(report);
            })
            .WithName("importLms")
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<LearningImportReportDto>(StatusCodes.Status200OK)
            .Produces<LearningImportReportDto>(StatusCodes.Status409Conflict)
            .RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapPost("/pull", async (bool? confirmArchive, LmsAdmin admin, CancellationToken ct) =>
            {
                var report = await admin.PullNow(confirmArchive == true, ct);
                return report.ConfirmationRequired && confirmArchive != true ? Results.Json(report, statusCode: StatusCodes.Status409Conflict) : Results.Ok(report);
            })
            .WithName("pullLms")
            .Produces<LearningImportReportDto>(StatusCodes.Status200OK)
            .Produces<LearningImportReportDto>(StatusCodes.Status409Conflict)
            .RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/pending-enrolments", (string? kind, string? cursor, int? limit, LmsAdmin admin, CancellationToken ct) => admin.Pending(kind, cursor, limit, ct))
            .WithName("listLmsPendingEnrolments").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/pending-enrolments.xlsx", async (string? kind, LmsAdmin admin, HttpContext http, CancellationToken ct) =>
            {
                var file = await admin.PendingExport(kind, ct);
                // Id обміну вивантаження: «Внесено в LMS» з exchangeId позначає лише рядки цього файлу.
                http.Response.Headers["X-Lms-Exchange-Id"] = file.ExchangeId.ToString();
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Name);
            })
            .WithName("exportLmsPendingEnrolments").Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapPost("/enrolments/mark-done", async (LearningMarkDoneBody body, LmsAdmin admin, CancellationToken ct) => new { marked = await admin.MarkDone(body, ct) })
            .WithName("markLmsEnrolmentsDone").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/status", (LmsAdmin admin, CancellationToken ct) => admin.Status(ct))
            .WithName("getLmsStatus").RequirePermission(DevelopmentPermissionCodes.LmsImport);

        lms.MapGet("/exchanges", (string? cursor, LmsAdmin admin, CancellationToken ct) => admin.Exchanges(cursor, ct))
            .WithName("listLmsExchanges").RequirePermission(DevelopmentPermissionCodes.LmsImport);
    }
}
