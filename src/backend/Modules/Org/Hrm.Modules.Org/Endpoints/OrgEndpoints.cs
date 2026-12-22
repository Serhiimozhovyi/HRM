using Hrm.Modules.Org.Application;
using Hrm.Modules.Org.Application.Absences;
using Microsoft.AspNetCore.Mvc;
using Hrm.Platform.Domain;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;

namespace Hrm.Modules.Org.Endpoints;

internal static partial class OrgEndpoints
{
    private const long MaxImportBytes = 20 * 1024 * 1024;

    [System.Text.RegularExpressions.GeneratedRegex("^file:[a-z0-9-]{1,40}$")]
    private static partial System.Text.RegularExpressions.Regex SourcePattern();

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/org").WithTags("Org");

        g.MapGet("/departments", (IDispatcher d, CancellationToken ct) => d.Query(new ListDepartmentsQuery(), ct))
            .WithName("listDepartments")
            .RequirePermission(OrgPermissions.DepartmentRead);

        g.MapGet("/staffing-units", (Guid? departmentId, IDispatcher d, CancellationToken ct) =>
                d.Query(new ListStaffingUnitsQuery(departmentId), ct))
            .WithName("listStaffingUnits")
            .RequirePermission(OrgPermissions.StaffingUnitRead);

        // Кластери підприємств і категорії посад, поки їх не передає 1С (Q-291).
        g.MapGet("/dimensions", (string? q, bool? missing, OrgDimensions o, CancellationToken ct) => o.Get(q, missing, ct))
            .WithName("getOrgDimensions").RequirePermission(OrgPermissions.Import)
            .WithDescription("Підприємства з кластером і посади з категорією (q — частина назви, missing — лише без категорії, до 200). Лише область «все», інакше 403.");
        g.MapPut("/dimensions/clusters", async (OrgDimensionBody body, OrgDimensions o, CancellationToken ct) =>
            {
                await o.SetCluster(body, ct);
                return Results.NoContent();
            })
            .WithName("setEnterpriseCluster").RequirePermission(OrgPermissions.Import).Produces(StatusCodes.Status204NoContent)
            .WithDescription("Коди: enterprise_not_found (404); value_from_1c (409); ids_invalid, value_too_long (422).");
        g.MapPut("/dimensions/categories", async (OrgDimensionBody body, OrgDimensions o, CancellationToken ct) =>
            {
                await o.SetCategory(body, ct);
                return Results.NoContent();
            })
            .WithName("setPositionCategory").RequirePermission(OrgPermissions.Import).Produces(StatusCodes.Status204NoContent)
            .WithDescription("Коди: position_not_found (404); value_from_1c (409); ids_invalid, value_too_long (422).");

        g.MapPost("/import", async (IFormFile? file, string? source, bool? confirmDeletes, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0)
                    throw new AppException("org_import_no_file", "Додайте файл у полі «file».", 400);
                if (file.Length > MaxImportBytes)
                    throw new AppException("org_import_too_large", "Файл більший за 20 МБ.", 400);
                // Джерело задає ключ upsert (source, ext_ref): лише file:<код>, щоб імпорт не перезаписав дані 1С,
                // і без імені файлу, щоб перейменований файл не створив дублікатів.
                source ??= "file:org";
                if (!SourcePattern().IsMatch(source))
                    throw new AppException("org_import_bad_source", "Джерело має вигляд file:<код> (латиниця, цифри, дефіс).", 400);
                await using var stream = file.OpenReadStream();
                return await d.Send(new ImportOrgCommand(stream, source, confirmDeletes == true), ct);
            })
            .WithName("importOrg")
            .WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxImportBytes })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequireFeature(OrgModule.ImportFeature.Key)
            .RequirePermission(OrgPermissions.Import);

        // Ручний адаптер порту відсутностей (є на всіх середовищах): source — джерело трудових відносин Org, до яких належать записи.
        g.MapPost("/absences/import", async (IFormFile? file, string? source, bool? dryRun, bool? confirmDeletes, IDispatcher d, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0)
                    throw new AppException("org_import_no_file", "Додайте файл у полі «file».", 400);
                if (file.Length > MaxImportBytes)
                    throw new AppException("org_import_too_large", "Файл більший за 20 МБ.", 400);
                source ??= "file:org";
                if (!SourcePattern().IsMatch(source))
                    throw new AppException("org_import_bad_source", "Джерело має вигляд file:<код> (латиниця, цифри, дефіс).", 400);
                await using var stream = file.OpenReadStream();
                return await d.Send(new ImportAbsencesCommand(stream, source, dryRun == true, confirmDeletes == true), ct);
            })
            .WithName("importAbsences")
            .WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxImportBytes })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .RequireFeature(OrgModule.AbsenceImportFeature.Key)
            .RequirePermission(OrgPermissions.Import);
    }
}
