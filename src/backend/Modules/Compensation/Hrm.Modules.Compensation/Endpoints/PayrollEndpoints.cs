using Hrm.Modules.Compensation.Application;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Modules.Compensation.Endpoints;

/// <summary>
/// Контроль ФОП (БВ-9): <c>/api/v1/compensation/payroll</c>, тогли <c>comp</c> і <c>comp.payroll</c>. Idempotency-Key не приймаємо: збережена відповідь містила б
/// суми; повтор безпечний і так — чернетка місяця одна, зміни звіту — з версією.
/// </summary>
internal static class PayrollEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/compensation/payroll").WithTags("Compensation")
            .RequireFeature(CompensationFeatureKeys.Module).RequireFeature(CompensationFeatureKeys.Payroll);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/months", (PayrollControlQueries q, CancellationToken ct) => q.Months(ct))
            .WithName("listPayrollMonths")
            .WithDescription("Місяці з бюджетом чи нарахуваннями (нові першими) й підприємства в області «все» або «підприємство»; інакше 403. testData — вигадані дані заглушки.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequirePermission(CompensationPermissionCodes.PayrollRead);

        g.MapGet("/control", (string month, string? cut, string? segment, Guid? enterpriseId, Guid? departmentId, PayrollControlQueries q, CancellationToken ct) =>
                q.Control(month, cut, segment, enterpriseId, departmentId, ct))
            .WithName("getPayrollControl")
            .WithDescription("Бюджет, факт і відхилення ФОП місяця (YYYY-MM) з чинниками, що в сумі дають відхилення. Вузол — не більше одного з segment (порожній рядок — без " +
                             "сегмента), enterpriseId, departmentId; без них — уся компанія (область «підприємство» — її підприємства). cut=structure — дочірні вузли (рівень з єдиним вузлом пропускається); cut=position — " +
                             "посади підприємства (лише з enterpriseId). Групи, менші за platform.analytics-min-group, і ті, що їх дає віднімання, приховано. Перегляд — у журнал " +
                             "доступу (comp_payroll) до відповіді. Коди: comp_payroll_invalid (400), comp_payroll_node_not_found (404, чуже чи відсутнє), access_log_unavailable (503).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(CompensationPermissionCodes.PayrollRead);

        g.MapPost("/imports", async (IFormFile? file, string? source, bool? dryRun, bool? confirmDeletes, PayrollControlQueries q, CancellationToken ct) =>
            {
                if (file is null || file.Length == 0)
                    throw new AppException(SalaryRangeFiles.BadFile, "Додайте файл .xlsx або .json у полі «file».", StatusCodes.Status400BadRequest);
                if (file.Length > CompensationEndpoints.MaxImportBytes)
                    throw new AppException(SalaryRangeFiles.BadFile, "Файл більший за 20 МБ.", StatusCodes.Status400BadRequest);
                await using var stream = file.OpenReadStream();
                return await q.Import(stream, file.FileName, source, dryRun == true, confirmDeletes == true, ct);
            })
            .WithName("importPayroll")
            .WithDescription("Завантаження бюджету ФОП (аркуш budget) і зведених нарахувань (accruals; ПІБ немає, кількість отримувачів обов'язкова) з .xlsx чи .json. Файл " +
                             "повністю замінює свої місяці й підприємства, окремо для бюджету й нарахувань. Є помилки рядків — applied=false, нічого не змінено; dryRun — лише звіт. " +
                             "Коди: comp_import_bad_file, comp_import_bad_source (400), 403 (область підрозділу), confirmation_required (409: зникає понад comp.delete-max-percent " +
                             "наявних рядків, повторіть з confirmDeletes=true; у відповіді lost, existing, maxPercent).")
            .WithMetadata(new RequestSizeLimitAttribute(CompensationEndpoints.MaxImportBytes),
                new RequestFormLimitsAttribute { MultipartBodyLengthLimit = CompensationEndpoints.MaxImportBytes })
            .DisableAntiforgery()
            .Accepts<IFormFile>("multipart/form-data")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(CompensationPermissionCodes.PayrollImport);

        g.MapGet("/imports", (string? cursor, int? limit, PayrollControlQueries q, CancellationToken ct) => q.Imports(cursor, limit, ct))
            .WithName("listPayrollImports")
            .WithDescription("Журнал завантажень ФОП (нові першими): місяці, лічильники, помилки рядків без сум. Область «підприємство» бачить лише завантаження своїх підприємств.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequirePermission(CompensationPermissionCodes.PayrollImport);

        g.MapGet("/imports/template", () =>
                Results.File(PayrollFiles.Template(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "payroll-template.xlsx"))
            .WithName("getPayrollImportTemplate")
            .WithDescription("Порожній шаблон .xlsx: аркуші budget, accruals і «довідка» (без даних).")
            .Produces<byte[]>(StatusCodes.Status200OK, "application/octet-stream")
            .RequirePermission(CompensationPermissionCodes.PayrollImport);

        g.MapGet("/reports", (string? month, Guid? enterpriseId, PayrollReportService s, CancellationToken ct) => s.List(month, enterpriseId, ct))
            .WithName("listPayrollReports")
            .WithDescription("Місячні звіти ФОП (до 200, нові першими), без сум: чернетки — лише з comp.payroll.review, опубліковані — усім з comp.payroll.read в області.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequirePermission(CompensationPermissionCodes.PayrollRead);

        g.MapGet("/reports/{id:guid}", (Guid id, PayrollReportService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getPayrollReport")
            .WithDescription("Звіт: заморожені цифри, висновок; AI-аналіз — лише з comp.payroll.review. Чуже, чернетка для читача й відсутнє — 404 comp_payroll_report_not_found.")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(CompensationPermissionCodes.PayrollRead);

        g.MapPost("/reports", (PayrollReportCreateRequest body, PayrollReportService s, CancellationToken ct) => s.Create(body, ct))
            .WithName("buildPayrollReport")
            .WithDescription("Чернетка звіту за нинішніми даними місяця: нова або та сама з новими цифрами (аналіз скидається, висновок людини лишається). Коди: comp_payroll_invalid (400), " +
                             "comp_enterprise_not_found (404), comp_payroll_no_data (409: потрібні і бюджет, і нарахування), comp_payroll_report_conflict (409).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(CompensationPermissionCodes.PayrollReview);

        Change(g.MapPut("/reports/{id:guid}/summary", (Guid id, PayrollReportSummaryRequest body, PayrollReportService s, CancellationToken ct) => s.Edit(id, body, ct)),
            "updatePayrollReportSummary", "Висновок чернетки (до 4000 символів).");
        Change(g.MapPost("/reports/{id:guid}/analysis", (Guid id, PayrollReportVersionRequest body, PayrollReportService s, CancellationToken ct) => s.Analyze(id, body, ct)),
            "analyzePayrollReport", "Ставить AI-аналіз чернетки (404 feature_disabled — AI вимкнено). Аналіз уже в черзі — без змін.");
        Change(g.MapPost("/reports/{id:guid}/publish", (Guid id, PayrollReportVersionRequest body, PayrollReportService s, CancellationToken ct) => s.Publish(id, body, ct)),
            "publishPayrollReport", "Публікація: звіт бачать усі з comp.payroll.read в області, далі він не змінюється. Без висновку — 422 comp_payroll_summary_required.");
    }

    private static void Change(RouteHandlerBuilder b, string name, string description) => b
        .WithName(name)
        .WithDescription(description + " Тіло — з версією. Коди: comp_payroll_report_not_found (404), comp_payroll_report_published, comp_payroll_report_conflict (409).")
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .RequirePermission(CompensationPermissionCodes.PayrollReview);
}
