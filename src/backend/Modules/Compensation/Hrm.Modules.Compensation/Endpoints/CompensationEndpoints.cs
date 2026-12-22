using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Modules.Compensation.Endpoints;

internal static class CompensationEndpoints
{
    public const long MaxImportBytes = 20 * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder api)
    {
        PayrollEndpoints.Map(api);
        var g = api.MapGroup("/compensation").WithTags("Compensation")
            .RequireFeature(CompensationFeatureKeys.Module).RequireFeature(CompensationFeatureKeys.Salary);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        RewardEndpoints.Map(g);

        // Multipart без Idempotency-Key (ADR-0019 не дозволяє ключ на файлових ендпоінтах): повтор безпечний — повна заміна діапазонів джерела й dryRun.
        g.MapPost("/salary-ranges/imports", async (IFormFile? file, string? source, bool? dryRun, bool? confirmDeletes, CompensationQueries q, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0)
                    throw new AppException(SalaryRangeFiles.BadFile, "Додайте файл .xlsx або .json у полі «file».", StatusCodes.Status400BadRequest);
                if (file.Length > MaxImportBytes)
                    throw new AppException(SalaryRangeFiles.BadFile, "Файл більший за 20 МБ.", StatusCodes.Status400BadRequest);
                await using var stream = file.OpenReadStream();
                return await q.Import(stream, file.FileName, source, dryRun == true, confirmDeletes == true, ct);
            })
            .WithName("importSalaryRanges")
            .WithDescription("Імпорт зарплатних діапазонів C&B (адаптер file): повна заміна чинних діапазонів джерела (source — джерело оргструктури для ext_ref посад і " +
                             "підприємств; без нього — Compensation:Source). Аркуш ranges або JSON-масив: position_ext_ref | grade, enterprise_ext_ref?, valid_from, min, mid?, max. " +
                             "dryRun — лише звіт (рядок журналу з dryRun=true). Є помилки рядків — applied=false, нічого не змінено. Область «підприємство» замінює лише діапазони своїх підприємств. Коди: comp_import_bad_file, " +
                             "comp_import_bad_source (400), 403 (область підрозділу), confirmation_required (409: заміна прибирає понад comp.delete-max-percent чинних діапазонів, " +
                             "повторіть з confirmDeletes=true; у відповіді lost, existing, maxPercent). Помилки рядків — у звіті (рядок, ext_ref, код), без сум; ext_ref " +
                             "лише схожий на код (літери, цифри, -_./, до 64 символів, не число), інакше порожній. Суми приймають і експоненційний запис JSON.")
            .WithMetadata(new RequestSizeLimitAttribute(MaxImportBytes), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxImportBytes })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(CompensationPermissionCodes.Import);

        g.MapGet("/salary-ranges/imports", (string? cursor, int? limit, CompensationQueries q, CancellationToken ct) => q.Imports(cursor, limit, ct))
            .WithName("listSalaryRangeImports")
            .WithDescription("Журнал імпортів діапазонів (нові першими): адаптер, джерело, хто, dryRun, вставлено, замінено, відхилено, помилки рядків (рядок, код). " +
                             "Область «все» бачить усі імпорти; «підприємство» — лише імпорти, що замінювали діапазони її підприємств (без імпортів області «все» й заглушки); " +
                             "інакше 403.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequirePermission(CompensationPermissionCodes.Import);

        g.MapGet("/salary-ranges/imports/template", () =>
                Results.File(SalaryRangeFiles.Template(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "salary-ranges-template.xlsx"))
            .WithName("getSalaryRangeImportTemplate")
            .WithDescription("Порожній шаблон .xlsx: аркуш ranges з колонками й аркуш «довідка» з поясненнями (без даних).")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(CompensationPermissionCodes.Import);

        g.MapGet("/salary-ranges", (Guid? positionId, string? cursor, int? limit, CompensationQueries q, CancellationToken ct) => q.Ranges(positionId, cursor, limit, ct))
            .WithName("listSalaryRanges")
            .WithDescription("Чинні діапазони (не замінені): загальні й підприємств з області comp.salary.read. Фільтр positionId.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(CompensationPermissionCodes.SalaryRead);

        g.MapGet("/salary/stats", (string? asOf, string? cut, Guid? enterpriseId, Guid? positionId, CompensationQueries q, CancellationToken ct) =>
                q.Stats(asOf, cut, enterpriseId, positionId, ct))
            .WithName("getSalaryStats")
            .WithDescription("Статистика окладів за повну ставку з знімка місяця asOf (YYYY-MM; без нього — поточний): клітинка — посада × підприємство. cut=position з " +
                             "обов'язковим enterpriseId або cut=enterprise з обов'язковим positionId; рядка «разом» немає. n — різні особи; mean, median, min, max округлено " +
                             "до 100 грн (один оклад на особу — відносини з найбільшою ставкою); клітинка з n < platform.analytics-min-group прихована повністю. Область «все» або «підприємство». Перегляд пишеться в журнал " +
                             "доступу (comp_aggregate) до відповіді. Коди: comp_salary_stats_invalid (400), comp_enterprise_not_found (404, підприємство поза областю чи відсутнє), " +
                             "access_log_unavailable (503).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(CompensationPermissionCodes.SalaryStats);

        g.MapGet("/salary/below-range", (Guid? departmentId, Guid? positionId, string? cursor, int? limit, CompensationQueries q, CancellationToken ct) =>
                q.BelowRange(departmentId, positionId, cursor, limit, ct))
            .WithName("listBelowSalaryRange")
            .WithDescription("Поіменний список окладів нижче мінімуму діапазону з останнього знімка: ПІБ, посада, підрозділ, оклад за повну ставку, мінімум, різниця. " +
                             "Область підрозділу comp.salary.read; departmentId — піддерево (поза областю — 404 comp_department_not_found). Кожен запит пишеться в журнал " +
                             "доступу (comp_below_range) до відповіді; збій — 503 access_log_unavailable без даних.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(CompensationPermissionCodes.SalaryRead);
    }
}
