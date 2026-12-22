using Hrm.Modules.Reports.Application;
using Hrm.Modules.Reports.Contracts;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Modules;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Modules.Reports.Endpoints;

internal static class ReportsEndpoints
{
    private const string Filters =
        "Фільтри: departmentId (піддерево; поза областю — 404 hr_metric_department_not_found), enterpriseId, segment, function, positionId, category, employmentType " +
        "(порожнє значення виміру — unknown). Чутливі метрики (early_turnover, exit_reasons, absence, види turnover): cut — none, enterprise, department; лише фільтр " +
        "departmentId на глибинах reports.sensitive-depths; інакше 400 hr_metric_filter_not_allowed. ";

    private static readonly string[] AnyMetric =
    [
        ReportsPermissionCodes.MetricsRead, ReportsPermissionCodes.MetricsExits, ReportsPermissionCodes.MetricsAbsence, ReportsPermissionCodes.MetricsMilitary
    ];

    public static void Map(IEndpointRouteBuilder api)
    {
        var g = api.MapGroup("/reports/hr-metrics").WithTags("Reports")
            .RequireFeature(ReportsFeatureKeys.Module).RequireFeature(ReportsFeatureKeys.HrMetrics);
        g.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(ctx);
        });

        g.MapGet("/catalog", (MetricService s, CancellationToken ct) => s.Catalog(ct))
            .WithName("getHrMetricCatalog")
            .WithDescription("Каталог метрик: код, назва, формула, складові, розрізи, фільтри, періоди, чутливість; available — є дозвіл (military — ще тогл reports.military). " +
                             "Також поріг малих груп, вікна ранньої плинності, поріг укомплектованості, квота бронювання й глибини чутливих метрик.")
            .RequireAnyPermission(AnyMetric);

        g.MapGet("/summary", (string? period, string? anchor, Guid? departmentId, Guid? enterpriseId, MetricService s, CancellationToken ct) =>
                s.Summary(period, anchor, departmentId, enterpriseId, ct))
            .WithName("getHrMetricSummary")
            .WithDescription("Плитки огляду за період (month|quarter|year, anchor YYYY-MM; без anchor — поточний місяць) з monthStatus, builtAt, approximate і sources. " +
                             "Секції без дозволу — null: exits (reports.metrics.exits), absence й absentRates (reports.metrics.absence), military (reports.metrics.military, тогл reports.military, " +
                             "область «все» або «підприємство»; перегляд пишеться в журнал доступу до відповіді — збій 503 access_log_unavailable).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(ReportsPermissionCodes.MetricsRead);

        g.MapGet("/values", (string? metric, string? period, string? anchor, string? cut, Guid? departmentId, Guid? enterpriseId, string? segment, string? function,
                    Guid? positionId, string? category, string? employmentType, MetricService s, CancellationToken ct) =>
                s.Values(metric, period, anchor, cut, new HrMetricFilterQuery(departmentId, enterpriseId, segment, function, positionId, category, employmentType), ct))
            .WithName("getHrMetricValues")
            .WithDescription("Одна метрика на запит: клітинки розрізу (key, label, values) і «разом»; values — словник складових → {value, suppressed}. " +
                             "cut: none, segment, enterprise, function, department, position, category, employment_type. " + Filters +
                             "componentLabels — назви кодів причин (exit_reasons). " +
                             "Коди: hr_metric_unknown (400), hr_metric_forbidden (403, немає дозволу метрики), hr_metric_period_invalid, hr_metric_cut_invalid, " +
                             "hr_metric_filter_not_allowed, hr_metric_too_many_cells (400, понад reports.max-cells). military: лише область «все» чи «підприємство» " +
                             "(інакше 404 hr_metric_enterprise_not_found), тогл reports.military (інакше 404), рядок журналу доступу reports_military до відповіді " +
                             "(збій — 503 access_log_unavailable).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAnyPermission(AnyMetric);

        g.MapGet("/series", (string? metric, string? from, string? to, Guid? departmentId, Guid? enterpriseId, string? segment, string? function, Guid? positionId,
                    string? category, string? employmentType, MetricService s, CancellationToken ct) =>
                s.Series(metric, from, to, new HrMetricFilterQuery(departmentId, enterpriseId, segment, function, positionId, category, employmentType), ct))
            .WithName("getHrMetricSeries")
            .WithDescription("Ряд «разом» метрики помісячно (from, to — YYYY-MM; без них — останні 12 місяців; до 60 точок) з monthStatus і approximate кожного місяця. " +
                             Filters + "Коди ті самі, що в getHrMetricValues.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAnyPermission(AnyMetric);

        g.MapGet("/dimensions", (string? kind, string? q, MetricService s, CancellationToken ct) => s.Dimensions(kind, q, ct))
            .WithName("listHrMetricDimensionValues")
            .WithDescription("Значення виміру для фільтрів з останнього знімка (до 50): kind — department (лише в області), enterprise, position, segment, function, category, " +
                             "employment_type; q — пошук за назвою.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAnyPermission(AnyMetric);

        g.MapGet("/snapshots", (string? cursor, int? limit, MetricService s, CancellationToken ct) => s.Snapshots(cursor, limit, ct))
            .WithName("listHrMetricSnapshots")
            .WithDescription("Журнал побудов знімків (нові першими): місяць, статус (building, open, closed, failed), тригер (nightly, org_imported, backfill, manual), " +
                             "позначки наближеності, пізня прив'язка, хто й чому перебудував вручну.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(ReportsPermissionCodes.SnapshotManage);

        g.MapPost("/snapshots/{month}/rebuild", async (string month, HrSnapshotRebuildRequest? body,
                [FromHeader(Name = IdempotencyEndpointExtensions.HeaderName)] string? idempotencyKey, MetricService s, CancellationToken ct) =>
                TypedResults.Accepted($"/api/v1/reports/hr-metrics/snapshots", await s.Rebuild(month, body, ct)))
            .WithName("rebuildHrMetricSnapshot")
            .WithDescription("Ставить перебудову місяця (YYYY-MM) у чергу: 202 з runId. Закритий місяць — з причиною (reason, до 1000 символів; у журнал змін), довідники " +
                             "заморожуються наново з поточного Org (позначка structure). Коди: hr_snapshot_month_invalid (400, майбутній чи поза ретенцією), " +
                             "hr_snapshot_reason_required (400), hr_snapshot_running (409, триває інша побудова). Повторний POST з тим самим Idempotency-Key повертає ту саму відповідь.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequirePermission(ReportsPermissionCodes.SnapshotManage)
            .WithIdempotency(required: false);

        var quotas = g.MapGroup("/military-quotas").RequireFeature(ReportsFeatureKeys.Military);
        quotas.MapGet("", (MilitaryQuotaService s, CancellationToken ct) => s.List(ct))
            .WithName("listMilitaryQuotas")
            .WithDescription("Квоти бронювання за підприємствами області («все» чи «підприємство»): percent — своя, null — діє спільна commonPercent (reports.military-quota-pct). " +
                             "Лічильників обліку немає.")
            .RequirePermission(SettingDefinition.HrPolicyPermission);

        quotas.MapPut("/{enterpriseId:guid}", (Guid enterpriseId, MilitaryQuotaRequest body, MilitaryQuotaService s, CancellationToken ct) => s.Set(enterpriseId, body, ct))
            .WithName("setMilitaryQuota")
            .WithDescription("Задає квоту підприємства: percent 1…100 або null — повернути спільну. Зміна — у журналі змін. Коди: hr_military_quota_invalid (400), " +
                             "hr_metric_enterprise_not_found (404, поза областю).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(SettingDefinition.HrPolicyPermission);

        var alerts = g.MapGroup("/alerts").RequireFeature(ReportsFeatureKeys.Alerts);
        string[] alertRead = [ReportsPermissionCodes.AlertRead, ReportsPermissionCodes.AlertPay];

        alerts.MapGet("", (string? status, string? code, Guid? enterpriseId, Guid? departmentId, string? cursor, int? limit, AlertService s, CancellationToken ct) =>
                s.List(status, code, enterpriseId, departmentId, cursor, limit, ct))
            .WithName("listHrMetricAlerts")
            .WithDescription("Алерти HR-метрик, нові першими. status: active (за замовчуванням: open і acknowledged), open, acknowledged, closed, all; code: " +
                             "staffing-critical, early-turnover, turnover-above-avg, below-salary-range, payroll-over-budget. Видимість: алерти підрозділу — за областю reports.alert.read " +
                             "(below-salary-range — reports.alert.pay і comp.salary.read; payroll-over-budget — reports.alert.pay і comp.payroll.read на підприємство), алерти підприємства — лише з областю «все» чи «підприємство». Коди: hr_alert_filter_invalid (400), " +
                             "hr_metric_department_not_found (404, departmentId поза областю).")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAnyPermission(alertRead);

        alerts.MapGet("/{id:guid}", (Guid id, AlertService s, CancellationToken ct) => s.Get(id, ct))
            .WithName("getHrMetricAlert")
            .WithDescription("Картка алерту з версією. Чужий чи невидимий — 404 hr_alert_not_found.")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAnyPermission(alertRead);

        alerts.MapPost("/{id:guid}/acknowledge", (Guid id, HrMetricAlertAcknowledgeRequest? body, AlertService s, CancellationToken ct) => s.Acknowledge(id, body, ct))
            .WithName("acknowledgeHrMetricAlert")
            .WithDescription("«Узято до відома»: алерт лишається видимим, повідомлень і вхідної дії більше немає, доки умова не зникне. Повтор — та сама відповідь. " +
                             "Дозвіл reports.alert.handle (алерти оплати — reports.alert.pay) в області алерту. Коди: hr_alert_not_found (404), 403, " +
                             "hr_alert_closed (409), hr_alert_version_conflict (409, у відповіді version і alertStatus).")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAnyPermission(ReportsPermissionCodes.AlertHandle, ReportsPermissionCodes.AlertPay);
    }
}
