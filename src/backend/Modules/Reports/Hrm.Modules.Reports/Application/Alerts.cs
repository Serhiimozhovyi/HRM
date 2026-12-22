using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Reports.Contracts;
using Hrm.Modules.Reports.Domain;
using Hrm.Modules.Reports.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Hrm.Platform.Work;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Reports.Application;

public static class HrAlertErrors
{
    public const string NotFound = "hr_alert_not_found";
    public const string VersionConflict = "hr_alert_version_conflict";
    public const string Closed = "hr_alert_closed";
    public const string FilterInvalid = "hr_alert_filter_invalid";
}

/// <summary>
/// Хто бачить алерт за дозволом: алерт підрозділу — область дозволу охоплює <c>department_id</c> за поточним деревом (<see cref="IDataScope"/>); алерт
/// підприємства — лише область «все» або «підприємство» цього підприємства (піддерево, навіть з кореня підприємства, не дає нічого).
/// <see cref="Payroll"/> — підприємства, чий контроль ФОП видно (алерт ФОП). <see cref="Required"/> — область додаткового дозволу (для алерту окладів — <c>comp.salary.read</c>), яка теж має охоплювати підрозділ.
/// </summary>
internal sealed record AlertView(DepartmentScope Departments, bool AllEnterprises, IReadOnlySet<Guid> Enterprises, DepartmentScope? Required = null,
    PayrollScope? Payroll = null)
{
    public static readonly AlertView None = new(DepartmentScope.None, false, new HashSet<Guid>());

    public bool Sees(MetricAlert a) => HrMetricAlertCodes.IsEnterpriseLevel(a.Code)
        ? AllEnterprises || Enterprises.Contains(a.EnterpriseId)
        : a.DepartmentId is { } d && Departments.Allows(d)
          && (a.Code == HrMetricAlertCodes.PayrollOverBudget ? Payroll?.Allows(a.EnterpriseId) ?? false : Required?.Allows(d) ?? true);

    public bool AllowsDepartment(Guid d) => Departments.Allows(d) && ((Required?.Allows(d) ?? true) || Payroll is { Any: true });
}

/// <summary>Підприємства, чий контроль ФОП бачить користувач (<c>comp.payroll.read</c> з областю «все» чи «підприємство», як на самій сторінці).</summary>
internal sealed record PayrollScope(bool All, IReadOnlySet<Guid> Enterprises)
{
    public bool Any => All || Enterprises.Count > 0;
    public bool Allows(Guid enterprise) => All || Enterprises.Contains(enterprise);
}

internal sealed class AlertAccess(ICurrentUser user, IDataScope dataScope, IMetricFacts metricFacts)
{
    private readonly Dictionary<string, AlertView> _views = new(StringComparer.Ordinal);

    public Guid? Me => user.UserId;

    public bool Has(string permission) => user.Has(permission);

    public async Task<AlertView> View(string permission, CancellationToken ct)
    {
        if (_views.TryGetValue(permission, out var cached)) return cached;
        var view = AlertView.None;
        if (user.Has(permission))
        {
            var (all, enterprises) = await Enterprises(permission, ct);
            // reports.alert.pay сам по собі окладів не відкриває: алерт окладів бачить лише той, чия область comp.salary.read теж охоплює підрозділ.
            var required = permission == ReportsPermissionCodes.AlertPay
                ? user.Has(CompensationPermissionCodes.SalaryRead) ? await dataScope.DepartmentIds(CompensationPermissionCodes.SalaryRead, ct) : DepartmentScope.None
                : null;
            // Так само алерт ФОП — лише разом із контролем ФОП цього підприємства.
            var payroll = permission == ReportsPermissionCodes.AlertPay && await Enterprises(CompensationPermissionCodes.PayrollRead, ct) is var (payAll, payIds)
                ? new PayrollScope(payAll, payIds)
                : null;
            view = new AlertView(await dataScope.DepartmentIds(permission, ct), all, enterprises, required, payroll);
        }
        _views[permission] = view;
        return view;
    }

    private async Task<(bool All, HashSet<Guid> Ids)> Enterprises(string permission, CancellationToken ct)
    {
        var grants = user.Grants.Where(g => g.Permissions.Contains(permission)).ToList();
        if (grants.Any(g => g.Scope == ScopeKind.All)) return (true, []);
        var roots = grants.Where(g => g.Scope == ScopeKind.Enterprise && g.RootDepartmentId is not null).Select(g => g.RootDepartmentId!.Value).ToHashSet();
        return (false, roots.Count == 0 ? [] : (await metricFacts.ListDepartments(ct)).Where(d => roots.Contains(d.Id)).Select(d => d.EnterpriseId).ToHashSet());
    }

    /// <summary>Бачить алерт: дозвіл перегляду коду (<c>reports.alert.read</c> чи <c>reports.alert.pay</c>) з областю, що охоплює суб'єкт.</summary>
    public async Task<bool> Sees(MetricAlert a, CancellationToken ct) => (await View(HrMetricAlertCodes.ReadPermission(a.Code), ct)).Sees(a);

    public async Task<bool> CanHandle(MetricAlert a, CancellationToken ct) => (await View(HrMetricAlertCodes.HandlePermission(a.Code), ct)).Sees(a);
}

/// <summary>Назви підприємств і підрозділів алертів — з довідників знімка місяця алерту (без ПІБ); якщо знімка
/// цього місяця немає (алерт ФОП рахується зі звіту, а не зі знімка) — поточна назва з оргструктури.</summary>
internal sealed class AlertLabels(ReportsDbContext db, IMetricFacts metricFacts)
{
    public async Task<(Dictionary<(DateOnly, Guid), string> Enterprises, Dictionary<(DateOnly, Guid), string> Departments)> For(
        IReadOnlyCollection<MetricAlert> alerts, CancellationToken ct)
    {
        var months = alerts.Select(a => a.Month).Distinct().ToList();
        var enterpriseIds = alerts.Select(a => a.EnterpriseId).Distinct().ToList();
        var departmentIds = alerts.Where(a => a.DepartmentId is not null).Select(a => a.DepartmentId!.Value).Distinct().ToList();
        var enterprises = await db.EnterpriseMonths.AsNoTracking().Where(e => months.Contains(e.Month) && enterpriseIds.Contains(e.EnterpriseId))
            .ToDictionaryAsync(e => (e.Month, e.EnterpriseId), e => e.Name, ct);
        var departments = departmentIds.Count == 0
            ? new Dictionary<(DateOnly, Guid), string>()
            : await db.DepartmentMonths.AsNoTracking().Where(d => months.Contains(d.Month) && departmentIds.Contains(d.DepartmentId))
                .ToDictionaryAsync(d => (d.Month, d.DepartmentId), d => d.Name, ct);

        var noEnterprise = alerts.Where(a => !enterprises.ContainsKey((a.Month, a.EnterpriseId))).Select(a => (a.Month, Id: a.EnterpriseId)).Distinct().ToList();
        if (noEnterprise.Count > 0)
        {
            var names = (await metricFacts.ListEnterprises(ct)).ToDictionary(e => e.Id, e => e.Name);
            foreach (var key in noEnterprise)
                if (names.TryGetValue(key.Id, out var name)) enterprises[key] = name;
        }
        var noDepartment = alerts.Where(a => a.DepartmentId is { } d && !departments.ContainsKey((a.Month, d))).Select(a => (a.Month, Id: a.DepartmentId!.Value)).Distinct().ToList();
        if (noDepartment.Count > 0)
        {
            var names = (await metricFacts.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.Name);
            foreach (var key in noDepartment)
                if (names.TryGetValue(key.Id, out var name)) departments[key] = name;
        }
        return (enterprises, departments);
    }

    /// <summary>Назви функцій за кодом (Q-174); без алертів із функцією довідник не читаємо.</summary>
    public async Task<IReadOnlyDictionary<string, string>> Functions(IEnumerable<MetricAlert> alerts, CancellationToken ct) =>
        alerts.Any(a => FunctionCode(a) is not null) ? (await metricFacts.ListPositions(ct)).FunctionNames() : new Dictionary<string, string>();

    public static string? FunctionCode(MetricAlert a) => AlertDetails.Read(a.Details).GetValueOrDefault("function");
}

internal static class AlertTexts
{
    public static string Title(string code) => code switch
    {
        HrMetricAlertCodes.StaffingCritical => "Укомплектованість критичної функції нижче порогу",
        HrMetricAlertCodes.EarlyTurnover => "Рання плинність вище порогу",
        HrMetricAlertCodes.TurnoverAboveAverage => "Плинність підрозділу вища за середню підприємства",
        HrMetricAlertCodes.BelowSalaryRange => "Оклади нижче мінімуму діапазону",
        HrMetricAlertCodes.PayrollOverBudget => "ФОП вище бюджету",
        _ => "Алерт HR-метрики"
    };

    public static string Link(Guid id) => $"/reports/hr-metrics/alerts/{id}";
}

/// <summary>Список, картка й «узято до відома» алертів (лише видимі користувачу; чужий — 404).</summary>
internal sealed class AlertService(ReportsDbContext db, AlertAccess access, AlertLabels labels, TimeProvider time)
{
    private const int Batch = 500;

    public async Task<HrMetricAlertPage> List(string? status, string? code, Guid? enterpriseId, Guid? departmentId, string? cursor, int? limit, CancellationToken ct)
    {
        var statuses = (status?.Trim().ToLowerInvariant()) switch
        {
            null or "" or "active" => new[] { AlertStatuses.Open, AlertStatuses.Acknowledged },
            "all" => AlertStatuses.All.ToArray(),
            var s when AlertStatuses.All.Contains(s) => [s],
            _ => throw new AppException(HrAlertErrors.FilterInvalid, "Статус: active, open, acknowledged, closed або all.", StatusCodes.Status400BadRequest)
        };
        var codeFilter = string.IsNullOrWhiteSpace(code) ? null : code.Trim().ToLowerInvariant();
        if (codeFilter is not null && !HrMetricAlertCodes.All.Contains(codeFilter))
            throw new AppException(HrAlertErrors.FilterInvalid, "Невідомий код алерту.", StatusCodes.Status400BadRequest);
        Guid? after = null;
        if (cursor is not null)
            after = Guid.TryParse(cursor, out var c) ? c : throw new AppException("invalid_cursor", "Некоректний курсор.", StatusCodes.Status400BadRequest);
        var take = Math.Clamp(limit ?? 50, 1, 200);

        var read = await access.View(ReportsPermissionCodes.AlertRead, ct);
        var pay = await access.View(ReportsPermissionCodes.AlertPay, ct);
        if (departmentId is { } fd && !read.Departments.Allows(fd) && !pay.AllowsDepartment(fd))
            throw new NotFoundException(HrMetricErrors.DepartmentNotFound, "Підрозділ не знайдено.");

        // З відстеженням: версія (xmin) — тіньова властивість, без відстеження її значення немає.
        var query = db.Alerts.Where(a => statuses.Contains(a.Status));
        if (codeFilter is not null) query = query.Where(a => a.Code == codeFilter);
        if (enterpriseId is { } e) query = query.Where(a => a.EnterpriseId == e);
        if (departmentId is { } d) query = query.Where(a => a.DepartmentId == d);

        // Видимість залежить від коду й області: фільтр у пам'яті пакетами (алертів — десятки чи сотні), keyset за id (UUID v7 — порядок створення).
        var items = new List<MetricAlert>();
        while (items.Count <= take)
        {
            var page = query;
            if (after is { } a) page = page.Where(x => x.Id.CompareTo(a) < 0);
            var rows = await page.OrderByDescending(x => x.Id).Take(Batch).ToListAsync(ct);
            if (rows.Count == 0) break;
            foreach (var row in rows)
            {
                if ((HrMetricAlertCodes.IsPay(row.Code) ? pay : read).Sees(row)) items.Add(row);
                if (items.Count > take) break;
            }
            after = rows[^1].Id;
            if (rows.Count < Batch) break;
        }
        var more = items.Count > take;
        if (more) items = items.Take(take).ToList();
        var dtos = await Dtos(items, ct);
        return new HrMetricAlertPage(dtos, more ? items[^1].Id.ToString() : null);
    }

    public async Task<HrMetricAlertDto> Get(Guid id, CancellationToken ct)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (alert is null || !await access.Sees(alert, ct)) throw NotFound();
        return (await Dtos([alert], ct))[0];
    }

    public async Task<HrMetricAlertDto> Acknowledge(Guid id, HrMetricAlertAcknowledgeRequest? body, CancellationToken ct)
    {
        var alert = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (alert is null || !await access.Sees(alert, ct)) throw NotFound();
        if (!await access.CanHandle(alert, ct)) throw new ForbiddenException("Немає дозволу брати цей алерт до відома.");
        if (alert.Status == AlertStatuses.Closed) throw new AppException(HrAlertErrors.Closed, "Алерт уже закрито.", StatusCodes.Status409Conflict);
        if (alert.Status == AlertStatuses.Acknowledged) return (await Dtos([alert], ct))[0];
        if (body?.Version is { } v) db.Entry(alert).Property<uint>("xmin").OriginalValue = v;
        alert.Acknowledge(access.Me, time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            var current = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw NotFound();
            throw new AppException(HrAlertErrors.VersionConflict, "Алерт уже змінився: оновіть сторінку й повторіть.", StatusCodes.Status409Conflict,
                new Dictionary<string, object?> { ["version"] = db.Entry(current).Property<uint>("xmin").CurrentValue, ["alertStatus"] = current.Status });
        }
        return (await Dtos([alert], ct))[0];
    }

    private static NotFoundException NotFound() => new(HrAlertErrors.NotFound, "Алерт не знайдено.");

    private async Task<List<HrMetricAlertDto>> Dtos(IReadOnlyList<MetricAlert> alerts, CancellationToken ct)
    {
        if (alerts.Count == 0) return [];
        var (enterprises, departments) = await labels.For(alerts, ct);
        var functions = await labels.Functions(alerts, ct);
        var result = new List<HrMetricAlertDto>(alerts.Count);
        foreach (var a in alerts)
        {
            var enterprise = enterprises.GetValueOrDefault((a.Month, a.EnterpriseId)) ?? "—";
            var subject = a.DepartmentId is { } d
                ? new HrMetricAlertSubjectDto("department", d, departments.GetValueOrDefault((a.Month, d)) ?? "—", a.EnterpriseId, enterprise)
                : new HrMetricAlertSubjectDto("enterprise", a.EnterpriseId, enterprise, a.EnterpriseId, enterprise);
            var function = AlertLabels.FunctionCode(a);
            result.Add(new HrMetricAlertDto(a.Id, a.Code, AlertTexts.Title(a.Code), subject, function is null ? null : functions.GetValueOrDefault(function) ?? function, a.Month.ToString("yyyy-MM"),
                a.Value, a.Threshold, a.Status, a.ClosedReason, a.FirstSeenOn, a.LastSeenOn, a.AcknowledgedAt, a.ClosedAt,
                a.Status == AlertStatuses.Open && await access.CanHandle(a, ct), AlertTexts.Link(a.Id), db.Entry(a).Property<uint>("xmin").CurrentValue));
        }
        return result;
    }
}

/// <summary>Довідник алертів для Notifications: назви з довідника знімка, числа, дозвіл адресатів, посилання. Без ПІБ і сум.</summary>
internal sealed class MetricAlertDirectory(ReportsDbContext db, AlertLabels labels) : IMetricAlertDirectory
{
    public async Task<HrMetricAlertNotice?> Get(Guid alertId, CancellationToken ct = default)
    {
        var a = await db.Alerts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == alertId, ct);
        if (a is null) return null;
        var (enterprises, departments) = await labels.For([a], ct);
        var function = AlertLabels.FunctionCode(a);
        return new HrMetricAlertNotice(a.Id, a.Code, a.Status, HrMetricAlertCodes.ReadPermission(a.Code), a.EnterpriseId,
            enterprises.GetValueOrDefault((a.Month, a.EnterpriseId)) ?? "—", a.DepartmentId,
            a.DepartmentId is { } d ? departments.GetValueOrDefault((a.Month, d)) ?? "—" : null,
            function is null ? null : (await labels.Functions([a], ct)).GetValueOrDefault(function) ?? function, a.Value, a.Threshold, a.Month, AlertTexts.Link(a.Id))
        {
            AlsoRequired = a.Code == HrMetricAlertCodes.BelowSalaryRange ? [CompensationPermissionCodes.SalaryRead] : [],
            AlsoRequiredForEnterprise = a.Code == HrMetricAlertCodes.PayrollOverBudget ? [CompensationPermissionCodes.PayrollRead] : []
        };
    }
}

/// <summary>
/// Вхідні (вид <c>reports.alert</c>): відкриті (не «узято до відома») алерти, які користувач бачить. Строк — <c>first_seen_on</c> +
/// <c>reports.alert.fix-days</c>.
/// </summary>
internal sealed class ReportsAlertActionSource(ReportsDbContext db, AlertAccess access, AlertLabels labels, ReportsSettings settings, IFeatureToggles toggles,
    SnapshotBuilder builder) : IPendingActionSource
{
    public const string Kind = "reports.alert";

    public string Module => "Reports";

    public async Task<PendingActionPage> ForCurrentUser(int max, CancellationToken ct)
    {
        if (access.Me is null || max <= 0) return PendingActionPage.Empty;
        if (!access.Has(ReportsPermissionCodes.AlertRead) && !access.Has(ReportsPermissionCodes.AlertPay)) return PendingActionPage.Empty;
        if (!await AlertsGate.IsOn(toggles, ct)) return PendingActionPage.Empty;
        var open = await db.Alerts.AsNoTracking().Where(a => a.Status == AlertStatuses.Open).ToListAsync(ct);
        var visible = new List<MetricAlert>();
        foreach (var a in open)
            if (await access.Sees(a, ct)) visible.Add(a);
        if (visible.Count == 0) return PendingActionPage.Empty;
        var fixDays = (await settings.ReadAlerts(ct)).FixDays;
        var today = builder.Today();
        var (enterprises, departments) = await labels.For(visible, ct);
        var actions = visible.Select(a =>
        {
            var due = a.FirstSeenOn.AddDays(fixDays);
            var department = a.DepartmentId is { } d ? departments.GetValueOrDefault((a.Month, d)) : null;
            var subject = department ?? enterprises.GetValueOrDefault((a.Month, a.EnterpriseId)) ?? "—";
            return new PendingAction($"{Kind}:{a.Id}", Module, Kind, AlertTexts.Title(a.Code), subject, department, due, due < today, AlertTexts.Link(a.Id));
        }).ToList();
        return PendingActionOrder.Merge([(actions, actions.Count, actions.Count(x => x.Overdue))], max);
    }
}

/// <summary>Знімок поточного місяця перебудовано (<c>reports.snapshot-built</c>) → оцінка алертів. Ідемпотентно: повтор лише оновлює ті самі алерти.</summary>
internal sealed class SnapshotBuiltAlertsHandler(ReportsDbContext db, AlertEvaluator evaluator, SnapshotBuilder builder) : IIntegrationEventHandler<HrSnapshotBuilt>
{
    public async Task Handle(HrSnapshotBuilt integrationEvent, CancellationToken ct)
    {
        _ = db;
        if (!integrationEvent.Months.Contains(SnapshotBuilder.MonthOf(builder.Today()))) return;
        await evaluator.Run(ct);
    }
}
