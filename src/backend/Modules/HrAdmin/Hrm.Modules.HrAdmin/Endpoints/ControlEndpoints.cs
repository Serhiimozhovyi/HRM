using Hrm.Modules.HrAdmin.Application;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Modules.HrAdmin.Endpoints;

/// <summary>
/// Строки, контроль даних і військовий облік. Кожен ендпоінт має дозвіл і тогол; область видимості перевіряє сервіс (чужий об'єкт — 404).
/// Відповіді — <c>Cache-Control: no-store</c>.
/// </summary>
internal static class ControlEndpoints
{
    private const long MaxUpload = 21L * 1024 * 1024;
    private const long MaxImportBytes = 20L * 1024 * 1024;

    private static readonly string[] TaskPermissions =
        [HrControlPermissionCodes.DeadlineHandle, HrControlPermissionCodes.DataCheckHandle, HrControlPermissionCodes.DataCheckPay];

    private static readonly string[] ControlFeatures = [HrControlFeatureKeys.Deadlines, HrControlFeatureKeys.DataCheck];

    public static void Map(IEndpointRouteBuilder api)
    {
        MapControl(api);
        MapMilitary(api);
    }

    private static void NoStore<T>(T group) where T : IEndpointConventionBuilder =>
        group.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

    private static void MapControl(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/hr-control").WithTags("HrControl");
        NoStore(g);

        g.MapGet("/summary", (ControlViews v, CancellationToken ct) => v.Summary(ct))
            .WithName("getHrControlSummary").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapGet("/deadlines", (string? kind, Guid? departmentId, int? days, string? status, string? cursor, int? limit, ControlViews v, CancellationToken ct) =>
                v.Deadlines(kind, departmentId, days, status, cursor, limit ?? 25, ct))
            .WithName("listHrControlDeadlines").RequirePermission(HrControlPermissionCodes.DeadlineHandle).RequireFeature(HrControlFeatureKeys.Deadlines);

        g.MapGet("/tasks", (string? area, string? kind, string? rule, string? status, Guid? departmentId, bool? mine, string? cursor, int? limit, ControlTaskService t, CancellationToken ct) =>
                t.List(false, area, kind, rule, status, departmentId, mine == true, cursor, limit ?? 25, ct))
            .WithName("listHrControlTasks").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapGet("/tasks/{id:guid}", (Guid id, ControlTaskService t, CancellationToken ct) => t.Card(false, id, ct))
            .WithName("getHrControlTask").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapPost("/tasks/{id:guid}/claim", (Guid id, HrControlVersionBody? body, ControlTaskService t, CancellationToken ct) => t.Claim(false, id, body?.Version, ct))
            .WithName("claimHrControlTask").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapPost("/tasks/{id:guid}/resolve", (Guid id, HrControlResolveBody body, ControlTaskService t, CancellationToken ct) =>
                t.Resolve(false, id, body.Resolution, body.Note, body.Version, ct))
            .WithName("resolveHrControlTask").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapPost("/tasks/{id:guid}/dismiss", (Guid id, HrControlDismissBody body, ControlTaskService t, CancellationToken ct) =>
                t.Dismiss(false, id, body.Reason, body.Note, body.Version, ct))
            .WithName("dismissHrControlTask").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapPost("/tasks/{id:guid}/reopen", (Guid id, HrControlVersionBody? body, ControlTaskService t, CancellationToken ct) => t.Reopen(false, id, body?.Version, ct))
            .WithName("reopenHrControlTask").RequireAnyPermission(TaskPermissions).RequireAnyFeature(ControlFeatures);

        g.MapPost("/data-check/run", (ControlViews v, CancellationToken ct) => v.RunDataCheck(ct))
            .WithName("runHrDataCheck").RequirePermission(HrControlPermissionCodes.DataCheckRun).RequireFeature(HrControlFeatureKeys.DataCheck);

        g.MapGet("/notices/{deadlineId:guid}", (Guid deadlineId, ControlViews v, CancellationToken ct) => v.Notice(deadlineId, ct))
            .WithName("getHrControlNotice").RequireAnyPermission(HrControlPermissionCodes.DeadlineNotice, HrControlPermissionCodes.DataCheckPay)
            .RequireAnyFeature(HrControlFeatureKeys.Deadlines, HrControlFeatureKeys.Military);
    }

    private static void MapMilitary(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/military").WithTags("Military").RequireFeature(HrControlFeatureKeys.Military);
        // Юридичний замок під час роботи (ADR-0017): без висновку юриста поза Local, CI і Testing — як вимкнений тогол.
        g.AddEndpointFilter(async (ctx, next) =>
        {
            if (!await ctx.HttpContext.RequestServices.GetRequiredService<MilitaryGate>().IsOn(ctx.HttpContext.RequestAborted))
                throw new NotFoundException("feature_disabled", "Функцію вимкнено.");
            return await next(ctx);
        });
        NoStore(g);

        g.MapGet("/summary", (MilitaryViews v, CancellationToken ct) => v.Summary(ct))
            .WithName("getMilitarySummary").RequirePermission(HrControlPermissionCodes.MilitaryRead);

        g.MapGet("/records", (string? q, string? status, string? service, bool? reserved, bool? deferred, int? dueWithin, Guid? departmentId, string? cursor, int? limit, MilitaryViews v, CancellationToken ct) =>
                v.Records(q, status, service, reserved, deferred, dueWithin, departmentId, cursor, limit ?? 25, ct))
            .WithName("listMilitaryRecords").RequirePermission(HrControlPermissionCodes.MilitaryRead);

        g.MapGet("/records/{id:guid}", (Guid id, MilitaryViews v, CancellationToken ct) => v.Card(id, ct))
            .WithName("getMilitaryRecord")
            .WithDescription("Картка військового обліку. Рядок журналу доступу зберігається до читання й розшифрування реквізитів; якщо журнал " +
                             "недоступний — 503 access_log_unavailable без жодного поля даних (закрита секція з повтором). Відповідь: Cache-Control: no-store.")
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(HrControlPermissionCodes.MilitaryRead);

        g.MapGet("/changes", (DateOnly? from, DateOnly? to, string? kind, string? cursor, int? limit, MilitaryViews v, CancellationToken ct) =>
                v.Changes(from, to, kind, cursor, limit ?? 25, ct))
            .WithName("listMilitaryChanges").RequirePermission(HrControlPermissionCodes.MilitaryRead);

        g.MapGet("/tasks", (string? kind, string? status, Guid? departmentId, bool? mine, string? cursor, int? limit, ControlTaskService t, CancellationToken ct) =>
                t.List(true, null, kind, null, status, departmentId, mine == true, cursor, limit ?? 25, ct))
            .WithName("listMilitaryTasks").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapGet("/tasks/{id:guid}", (Guid id, ControlTaskService t, CancellationToken ct) => t.Card(true, id, ct))
            .WithName("getMilitaryTask").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapPost("/tasks/{id:guid}/claim", (Guid id, HrControlVersionBody? body, ControlTaskService t, CancellationToken ct) => t.Claim(true, id, body?.Version, ct))
            .WithName("claimMilitaryTask").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapPost("/tasks/{id:guid}/stage", (Guid id, HrControlStageBody body, ControlTaskService t, CancellationToken ct) => t.Stage(true, id, body.Stage, body.Version, ct))
            .WithName("stageMilitaryTask").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapPost("/tasks/{id:guid}/resolve", (Guid id, HrControlResolveBody body, ControlTaskService t, CancellationToken ct) =>
                t.Resolve(true, id, body.Resolution, body.Note, body.Version, ct))
            .WithName("resolveMilitaryTask").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapPost("/tasks/{id:guid}/reopen", (Guid id, HrControlVersionBody? body, ControlTaskService t, CancellationToken ct) => t.Reopen(true, id, body?.Version, ct))
            .WithName("reopenMilitaryTask").RequirePermission(HrControlPermissionCodes.MilitaryHandle);

        g.MapPost("/import", async (IFormFile? file, string? source, bool? dryRun, bool? confirmDeletes, MilitaryViews v, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0) throw new AppException("military_import_no_file", "Додайте файл у полі «file».", 400);
                if (file.Length > MaxImportBytes) throw new AppException("military_import_too_large", "Файл більший за 20 МБ.", 400);
                await using var stream = file.OpenReadStream();
                var report = await v.Import(stream, file.FileName, source, dryRun == true, confirmDeletes == true, ct);
                // Масове зняття без підтвердження нічого не змінило: 409 зі звітом.
                return report.ConfirmationRequired && confirmDeletes != true && dryRun != true
                    ? Results.Json(report, statusCode: StatusCodes.Status409Conflict)
                    : Results.Ok(report);
            })
            .WithName("importMilitary")
            .WithMetadata(new RequestSizeLimitAttribute(MaxUpload), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUpload })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<MilitaryImportReport>(StatusCodes.Status200OK)
            .Produces<MilitaryImportReport>(StatusCodes.Status409Conflict)
            .RequirePermission(HrControlPermissionCodes.MilitaryImport);

        g.MapGet("/imports", (MilitaryViews v, CancellationToken ct) => v.Imports(ct))
            .WithName("listMilitaryImports").RequirePermission(HrControlPermissionCodes.MilitaryImport);
    }
}
