using Hrm.Modules.Development.Application;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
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

        MapProgramsAndRules(g);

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

    /// <summary>Зріз 2, PR 1 (тогл <c>development.rules</c>): програми, записи, правила, проходи виявлення тригерів.</summary>
    private static void MapProgramsAndRules(RouteGroupBuilder g)
    {
        const string Codes404 = "Чужа область і відсутній об'єкт — однаковий 404.";

        // ---- Програми ----
        var programs = g.MapGroup("/programs").RequireFeature(DevelopmentFeatureKeys.Rules);
        programs.MapGet("/", (string? q, string? status, string? cursor, LearningPrograms p, CancellationToken ct) => p.List(q, status, cursor, ct))
            .WithName("listLearningPrograms").WithDescription("Програми: status — active (за замовчуванням), archived або all; пошук за назвою.")
            .RequirePermission(DevelopmentPermissionCodes.CatalogRead);
        programs.MapGet("/{id:guid}", (Guid id, LearningPrograms p, CancellationToken ct) => p.Get(id, ct))
            .WithName("getLearningProgram").WithDescription("Коди: program_not_found (404).").RequirePermission(DevelopmentPermissionCodes.CatalogRead);
        programs.MapPost("/", (LearningProgramBody body, LearningPrograms p, CancellationToken ct) => p.Create(body, ct))
            .WithName("createLearningProgram")
            .WithDescription("До 30 курсів каталогу з видом і строком (днів від старту). Коди: program_title_invalid, program_courses_invalid, due_days_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.ProgramManage)
            .WithIdempotency(required: false);
        programs.MapPut("/{id:guid}", (Guid id, LearningProgramBody body, LearningPrograms p, CancellationToken ct) => p.Update(id, body, ct))
            .WithName("updateLearningProgram")
            .WithDescription("Зміна назви й складу діє лише на нові записи. Коди: program_not_found (404), program_title_invalid, program_courses_invalid, due_days_invalid (422), concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/archive", (Guid id, LearningPrograms p, CancellationToken ct) => p.SetArchived(id, true, ct))
            .WithName("archiveLearningProgram").RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/restore", (Guid id, LearningPrograms p, CancellationToken ct) => p.SetArchived(id, false, ct))
            .WithName("restoreLearningProgram").RequirePermission(DevelopmentPermissionCodes.ProgramManage);
        programs.MapPost("/{id:guid}/enrolments", (Guid id, LearningProgramEnrolBody body, LearningPrograms p, CancellationToken ct) => p.Enrol(id, body, ct))
            .WithName("enrolLearningProgram")
            .WithDescription("До 100 осіб; область — підрозділ кожної особи (чужа — 404 person_not_found на весь запит). Курс, уже активно призначений, не дублюється. " +
                             "Коди: program_not_found, person_not_found (404); people_required, people_too_many, program_courses_invalid, started_on_invalid (422); " +
                             "program_archived, program_already_enrolled (409, з enrolmentId — коли запит на одну особу, уже записану).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage)
            .WithIdempotency(required: false);

        var enrolments = g.MapGroup("/program-enrolments").RequireFeature(DevelopmentFeatureKeys.Rules);
        enrolments.MapGet("/", (Guid? programId, Guid? departmentId, string? status, string? cursor, LearningPrograms p, CancellationToken ct) =>
                p.Enrolments(programId, departmentId, status, cursor, ct))
            .WithName("listLearningProgramEnrolments").WithDescription("Записи області. Коди: department_not_found (404).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);
        enrolments.MapPost("/{id:guid}/cancel", (Guid id, LearningVersionBody? body, LearningPrograms p, CancellationToken ct) => p.Cancel(id, body, ct))
            .WithName("cancelLearningProgramEnrolment")
            .WithDescription("Скасовує незавершені призначення запису (program_cancelled). Коди: program_not_found (404), enrolment_status_invalid, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.AssignmentManage);

        // ---- Правила ----
        var rules = g.MapGroup("/rules").RequireFeature(DevelopmentFeatureKeys.Rules);
        rules.MapGet("/", (string? trigger, string? status, string? cursor, LearningRules r, CancellationToken ct) => r.List(trigger, status, cursor, ct))
            .WithName("listLearningRules").WithDescription("Правила, чий фільтр підрозділів у області (порожній фільтр — лише область «все»); status за замовчуванням — усі, крім archived.")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapGet("/{id:guid}", (Guid id, LearningRules r, CancellationToken ct) => r.Get(id, ct))
            .WithName("getLearningRule").WithDescription("Коди: rule_not_found (404). " + Codes404).RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/", (LearningRuleBody body, LearningRules r, CancellationToken ct) => r.Create(body, ct))
            .WithName("createLearningRule")
            .WithDescription("Нове правило в статусі draft. Коди: department_not_found (404); rule_title_invalid, rule_trigger_invalid (зокрема reserve, mentor), rule_target_invalid, " +
                             "rule_filter_invalid, due_days_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage)
            .WithIdempotency(required: false);
        rules.MapPut("/{id:guid}", (Guid id, LearningRuleBody body, LearningRules r, CancellationToken ct) => r.Update(id, body, ct))
            .WithName("updateLearningRule")
            .WithDescription("Коди: rule_not_found, department_not_found (404); rule_locked (тригер чи ціль після першої активації), rule_status_invalid (архів), " +
                             "rule_trigger_invalid, rule_target_invalid, rule_filter_invalid (422); concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/activate", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Active, body, ct))
            .WithName("activateLearningRule").WithDescription("Правило діє на події, виявлені після активації. Коди: rule_not_found (404), rule_status_invalid, rule_target_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/pause", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Paused, body, ct))
            .WithName("pauseLearningRule").WithDescription("Події, оброблені під час паузи, для правила втрачені. Коди: rule_not_found (404), rule_status_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapPost("/{id:guid}/archive", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Move(id, RuleStatuses.Archived, body, ct))
            .WithName("archiveLearningRule").WithDescription("Створених призначень не скасовує. Коди: rule_not_found (404), rule_status_invalid (422).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        rules.MapGet("/{id:guid}/applications", (Guid id, string? outcome, string? cursor, LearningRules r, CancellationToken ct) => r.Applications(id, outcome, cursor, ct))
            .WithName("listLearningRuleApplications").WithDescription("Коди: rule_not_found (404).").RequirePermission(DevelopmentPermissionCodes.RuleManage);

        // ---- Проходи виявлення (область «все», інакше 403) ----
        var runs = g.MapGroup("/trigger-runs").RequireFeature(DevelopmentFeatureKeys.Rules);
        runs.MapGet("/", (string? status, string? cursor, LearningRules r, CancellationToken ct) => r.Runs(status, cursor, ct))
            .WithName("listLearningTriggerRuns").WithDescription("Лише область «все» (інакше 403). awaitingDecision — прохід чекає confirm/discard.").RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapGet("/{id:guid}/events", (Guid id, string? trigger, string? cursor, LearningRules r, CancellationToken ct) => r.Events(id, trigger, cursor, ct))
            .WithName("listLearningTriggerRunEvents").WithDescription("Лише область «все» (інакше 403). Коди: trigger_run_not_found (404).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapPost("/{id:guid}/confirm", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Decide(id, true, body, ct))
            .WithName("confirmLearningTriggerRun")
            .WithDescription("Прохід, що чекає рішення (awaitingDecision: held або failed з необробленими переведеннями чи керівниками): переведення й керівників застосує development-sync з повторною перевіркою. Коди: trigger_run_not_found (404), trigger_run_decided, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
        runs.MapPost("/{id:guid}/discard", (Guid id, LearningVersionBody? body, LearningRules r, CancellationToken ct) => r.Decide(id, false, body, ct))
            .WithName("discardLearningTriggerRun")
            .WithDescription("Прохід, що чекає рішення (awaitingDecision: held або failed з необробленими переведеннями чи керівниками): переведення й керівники проходу оброблені без застосувань (прийоми — ні). Коди: trigger_run_not_found (404), trigger_run_decided, concurrency (409).")
            .RequirePermission(DevelopmentPermissionCodes.RuleManage);
    }
}
