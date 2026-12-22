using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Compensation.Application;

public static class PayrollErrors
{
    public const string Invalid = "comp_payroll_invalid";
    public const string NodeNotFound = "comp_payroll_node_not_found";
    public const string ReportNotFound = "comp_payroll_report_not_found";
    public const string ReportConflict = "comp_payroll_report_conflict";
    public const string ReportPublished = "comp_payroll_report_published";
    public const string ReportNoData = "comp_payroll_no_data";
    public const string SummaryRequired = "comp_payroll_summary_required";
}

/// <summary>Місяць ФОП з довідниками: дерево рахується для всієї компанії, тож приховування не залежить від області глядача.</summary>
internal sealed record PayrollView(
    DateOnly Month, PayrollTree Tree, IReadOnlyDictionary<Guid, MetricEnterprise> Enterprises, IReadOnlyDictionary<Guid, MetricDepartment> Departments,
    IReadOnlyDictionary<Guid, string> Positions, IReadOnlySet<Guid> Budgeted, IReadOnlySet<Guid> Accrued, IReadOnlySet<Guid> TestData, int MinGroup)
{
    public const string NoSegment = "Без сегмента";

    public PayrollRowDto? Row(string key) => Tree.Cell(key) is { } cell ? Row(cell) : null;

    public IReadOnlyList<PayrollRowDto> Rows(string table) => Tree.Rows(table).Select(Row).ToList();

    /// <summary>Таблиця вузла без зайвих рівнів: єдиний дочірній вузол (один сегмент, один кореневий підрозділ) — ті самі числа, тож показуємо його рядки.</summary>
    public string TableOf(string node)
    {
        while (Tree.Children.GetValueOrDefault(node) is { Count: 1 } only && Tree.Children.ContainsKey(only[0])) node = only[0];
        return node;
    }

    /// <summary>Сегментів більше одного: інакше рівень «сегмент» нічого не ділить.</summary>
    public bool Segmented => Tree.Children.GetValueOrDefault(PayrollNodes.Company) is { Count: > 1 };

    private PayrollRowDto Row(PayrollCell c)
    {
        var parts = c.Key.Split(':', 3);
        var kind = parts[0];
        Guid? id = kind switch
        {
            "position" => Guid.TryParse(parts[2], out var p) ? p : null,
            "enterprise" or "department" or "own" => Guid.Parse(parts[1]),
            _ => null
        };
        var label = kind switch
        {
            PayrollNodes.Company => "Уся компанія",
            "segment" => c.Key["segment:".Length..] is { Length: > 0 } s ? s : NoSegment,
            "enterprise" => Enterprises.GetValueOrDefault(id!.Value)?.Name ?? "—",
            "department" => Departments.GetValueOrDefault(id!.Value)?.Name ?? "—",
            "own" => "Без дочірніх підрозділів",
            "moved" => "Підрозділи, що перейшли в інше підприємство",
            _ => id is { } position ? Positions.GetValueOrDefault(position) ?? "—" : "Без посади"
        };
        return new PayrollRowDto(c.Key, kind, id, label, kind is not ("own" or "position" or "moved") && Tree.Children.ContainsKey(c.Key), c.Suppressed, c.Budget, c.Fact, c.Deviation,
            c.DeviationPercent, c.PlannedRate, c.FactFte, c.VacantRate, c.People, c.Raises, c.RaisesAmount, c.RateChanges, c.LongAbsent,
            c.Drivers.Select(d => new PayrollDriverDto(d.Code, d.Amount, d.Suppressed)).ToList());
    }
}

/// <summary>Читає місяць ФОП і рахує дерево (<see cref="PayrollCalculator"/>). Прав не перевіряє: це робить викликач.</summary>
internal sealed class PayrollReader(CompensationDbContext db, IMetricFacts org, CompSettings settings)
{
    public async Task<PayrollView> Load(DateOnly month, CancellationToken ct)
    {
        var config = await settings.Read(ct);
        var departments = (await org.ListDepartments(ct)).ToDictionary(d => d.Id);
        var enterprises = (await org.ListEnterprises(ct)).ToDictionary(e => e.Id);
        var positions = (await org.ListPositions(ct)).ToDictionary(p => p.Id, p => p.Name);
        var facts = await db.PayrollLines.AsNoTracking().Where(l => l.Month == month)
            .Select(l => new PayrollFact(l.Kind, l.EnterpriseId, l.DepartmentId, l.PositionId, l.Article, l.Amount, l.Rate, l.People)).ToListAsync(ct);
        var current = await db.SalaryMonths.AsNoTracking().Where(s => s.Month == month)
            .Select(s => new { s.EmploymentId, s.EnterpriseId, s.PersonId, s.DepartmentId, s.PositionId, s.Fte, s.LongAbsent, s.SalaryFullRate }).ToListAsync(ct);
        var before = month.AddMonths(-1);
        var previous = await db.SalaryMonths.AsNoTracking().Where(s => s.Month == before).Select(s => new { s.EmploymentId, s.Fte, s.SalaryFullRate })
            .ToDictionaryAsync(s => s.EmploymentId, ct);
        // Лише підприємства з даними ФОП: штат решти не «перевитрата», а відсутність завантаження.
        var loaded = facts.Select(f => f.EnterpriseId).ToHashSet();
        var staff = current.Where(s => loaded.Contains(s.EnterpriseId)).Select(s =>
        {
            var p = previous.GetValueOrDefault(s.EmploymentId);
            return new PayrollStaff(s.EnterpriseId, s.PersonId, s.DepartmentId, s.PositionId, s.Fte, s.LongAbsent, s.SalaryFullRate, p is not null, p?.Fte ?? 0, p?.SalaryFullRate);
        }).ToList();
        var stub = (await db.PayrollLines.AsNoTracking().Where(l => l.Month == month && db.PayrollImports.Any(i => i.Id == l.ImportId && i.Adapter == CompAdapters.Stub))
            .Select(l => l.EnterpriseId).Distinct().ToListAsync(ct)).ToHashSet();
        var tree = PayrollCalculator.Build(facts, staff, departments.Values.Select(d => new PayrollDepartment(d.Id, d.EnterpriseId, d.ParentId)).ToList(),
            enterprises.ToDictionary(e => e.Key, e => string.IsNullOrWhiteSpace(e.Value.Segment) ? null : e.Value.Segment), current.Count > 0, current.Count > 0 && previous.Count > 0,
            config.MinGroup);
        return new PayrollView(month, tree, enterprises, departments, positions, Having(PayrollKinds.Budget), Having(PayrollKinds.Accrual), stub, config.MinGroup);

        IReadOnlySet<Guid> Having(string kind) => facts.Where(f => f.Kind == kind).Select(f => f.EnterpriseId).ToHashSet();
    }

    /// <summary>
    /// Відбиток даних місяця підприємства: набір завантажень, зведення знімків окладів місяця й попереднього та поріг малих груп. Час побудови знімка не
    /// береться: він щоночі новий і без змін. Викликати до <see cref="Load"/>: тоді паралельне завантаження робить звіт застарілим, а не «свіжим зі старими цифрами».
    /// </summary>
    public async Task<IReadOnlyDictionary<(DateOnly Month, Guid EnterpriseId), string>> Stamps(IReadOnlyCollection<DateOnly> months, CancellationToken ct)
    {
        var rows = await db.PayrollLines.AsNoTracking().Where(l => months.Contains(l.Month)).Select(l => new { l.Month, l.EnterpriseId, l.Kind, l.ImportId }).Distinct().ToListAsync(ct);
        var span = months.SelectMany(m => new[] { m, m.AddMonths(-1) }).Distinct().ToList();
        var staff = (await db.SalaryMonths.AsNoTracking().Where(s => span.Contains(s.Month)).GroupBy(s => new { s.Month, s.EnterpriseId })
            .Select(g => new
            {
                g.Key.Month, g.Key.EnterpriseId, Count = g.Count(), Fte = g.Sum(s => s.Fte), Pay = g.Sum(s => (s.SalaryFullRate ?? 0) * s.Fte), Absent = g.Count(s => s.LongAbsent)
            }).ToListAsync(ct)).ToDictionary(s => (s.Month, s.EnterpriseId), s => FormattableString.Invariant($"{s.Count}:{s.Fte:F4}:{s.Pay:F2}:{s.Absent}"));
        var min = (await settings.Read(ct)).MinGroup;
        return rows.GroupBy(r => (r.Month, r.EnterpriseId)).ToDictionary(g => g.Key, g => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join(',', g.Select(r => $"{r.Kind}:{r.ImportId:N}").Order(StringComparer.Ordinal))
            + $"|{staff.GetValueOrDefault(g.Key)}|{staff.GetValueOrDefault((g.Key.Month.AddMonths(-1), g.Key.EnterpriseId))}|{min}"))));
    }

    /// <summary>Останній завершений місяць, за який підприємство має і бюджет, і нарахування.</summary>
    public async Task<IReadOnlyDictionary<Guid, DateOnly>> LatestComplete(DateOnly before, CancellationToken ct)
    {
        var rows = await db.PayrollLines.AsNoTracking().Where(l => l.Month < before).Select(l => new { l.EnterpriseId, l.Month, l.Kind }).Distinct().ToListAsync(ct);
        return rows.GroupBy(r => (r.EnterpriseId, r.Month)).Where(g => g.Count() == 2).GroupBy(g => g.Key.EnterpriseId).ToDictionary(g => g.Key, g => g.Max(x => x.Key.Month));
    }
}

/// <summary>
/// Контроль ФОП (БВ-9): завантаження, журнал, місяці, дерево з відхиленнями. Область — лише «все» чи «підприємство» (як статистика окладів): керівникам
/// підрозділів ФОП не показується до рішення (open-questions). Перегляд сум пише <c>audit.access_log</c> до відповіді (fail-closed).
/// </summary>
internal sealed partial class PayrollControlQueries(
    CompensationDbContext db, PayrollImporter importer, PayrollReader reader, CompAccess access, IMetricFacts org, IAccessLog accessLog, IConfiguration configuration, TimeProvider time)
{
    public const string AccessEntity = "comp_payroll";

    [GeneratedRegex("^[a-z0-9][a-z0-9:_-]{0,63}$")]
    private static partial Regex SourcePattern();

    public async Task<PayrollImportReportDto> Import(Stream file, string fileName, string? source, bool dryRun, bool confirmDeletes, CancellationToken ct)
    {
        var scope = await Scope(CompensationPermissionCodes.PayrollImport, ct);
        source = string.IsNullOrWhiteSpace(source) ? CompSourceSettings.Source(configuration) : source.Trim();
        if (!SourcePattern().IsMatch(source))
            throw new AppException(CompErrors.BadSource, "Джерело — код джерела оргструктури (латиниця, цифри, «:», «-», «_», до 64 символів).", StatusCodes.Status400BadRequest);
        return await importer.Apply(new FilePayrollSource(file, fileName, source, Kyiv.MonthOf(Kyiv.Today(time))),
            new PayrollApplyOptions(dryRun, confirmDeletes, access.Me, scope.All ? null : scope.Ids), ct);
    }

    public async Task<PayrollImportRunPage> Imports(string? cursor, int? limit, CancellationToken ct)
    {
        var scope = await Scope(CompensationPermissionCodes.PayrollImport, ct);
        var take = Math.Clamp(limit ?? 20, 1, 100);
        var query = db.PayrollImports.AsNoTracking().AsQueryable();
        // Область «підприємство»: завантаження з тією самою областю, що стосуються лише її підприємств; файли без жодного впізнаного рядка — лише власні.
        if (!scope.All)
        {
            var mine = scope.Ids.ToArray();
            var me = access.Me;
            query = query.Where(r => r.Limited && r.EnterpriseIds.All(e => mine.Contains(e)) && (r.EnterpriseIds.Length > 0 || r.ByUserId == me));
        }
        if (cursor is not null)
        {
            var (at, id) = Cursors.Read(cursor);
            query = query.Where(r => r.StartedAt < at || (r.StartedAt == at && r.Id.CompareTo(id) < 0));
        }
        var rows = await query.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(take + 1).ToListAsync(ct);
        var items = rows.Take(take).Select(r => new PayrollImportRunDto(r.Id, r.Adapter, r.Source, r.StartedAt, r.ByUserId, r.DryRun, r.Applied,
            r.Months.Select(PayrollMonths.Format).ToList(), r.BudgetRows, r.AccrualRows, r.Replaced, r.Rejected,
            JsonSerializer.Deserialize<List<PayrollRowErrorDto>>(r.Errors, JsonSerializerOptions.Web) ?? [])).ToList();
        return new PayrollImportRunPage(items, rows.Count > take ? Cursors.Write(rows[take - 1].StartedAt, rows[take - 1].Id) : null);
    }

    public async Task<PayrollMonthsDto> Months(CancellationToken ct)
    {
        var scope = await Scope(CompensationPermissionCodes.PayrollRead, ct);
        var mine = scope.Ids.ToList();
        var rows = await db.PayrollLines.AsNoTracking().Where(l => scope.All || mine.Contains(l.EnterpriseId)).Select(l => new { l.Month, l.Kind, l.ImportId }).Distinct().ToListAsync(ct);
        var ids = rows.Select(r => r.ImportId).Distinct().ToList();
        var stub = (await db.PayrollImports.AsNoTracking().Where(i => ids.Contains(i.Id) && i.Adapter == CompAdapters.Stub).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        var months = rows.GroupBy(r => r.Month).OrderByDescending(g => g.Key).Select(g => new PayrollMonthDto(PayrollMonths.Format(g.Key),
            g.Any(r => r.Kind == PayrollKinds.Budget), g.Any(r => r.Kind == PayrollKinds.Accrual), g.Any(r => stub.Contains(r.ImportId)))).ToList();
        var enterprises = (await org.ListEnterprises(ct)).Where(e => scope.Allows(e.Id)).OrderBy(e => e.Name, StringComparer.CurrentCulture)
            .Select(e => new PayrollEnterpriseDto(e.Id, e.Name, e.Segment)).ToList();
        return new PayrollMonthsDto(months, enterprises, scope.All);
    }

    public async Task<PayrollControlDto> Control(string? month, string? cut, string? segment, Guid? enterpriseId, Guid? departmentId, CancellationToken ct)
    {
        var scope = await Scope(CompensationPermissionCodes.PayrollRead, ct);
        if (!PayrollRowRules.TryMonth(month ?? "", out var m)) throw Invalid("month — місяць YYYY-MM.");
        var c = string.IsNullOrWhiteSpace(cut) ? "structure" : cut.Trim();
        if (c is not ("structure" or "position")) throw Invalid("cut — structure або position.");
        if (new[] { segment is not null, enterpriseId is not null, departmentId is not null }.Count(x => x) > 1) throw Invalid("Оберіть щось одне: segment, enterpriseId чи departmentId.");
        // Посади — лише в межах підприємства: інших перетинів немає, бо їхня різниця розкривала б малі групи.
        if (c == "position" && enterpriseId is null) throw Invalid("Розріз за посадами — лише для підприємства (enterpriseId).");

        var view = await reader.Load(m, ct);
        var node = Node(view, scope, segment, enterpriseId, departmentId);
        IReadOnlyList<PayrollRowDto> rows;
        PayrollRowDto? total = null;
        if (node is null)
            rows = view.Enterprises.Keys.Where(scope.Allows).Select(id => view.Row(PayrollNodes.Enterprise(id))).OfType<PayrollRowDto>().ToList();
        else
        {
            total = view.Row(node);
            rows = view.Rows(c == "position" ? PayrollTree.PositionsOf(enterpriseId!.Value) : view.TableOf(node));
        }
        rows = [.. rows.OrderBy(r => r.Suppressed).ThenByDescending(r => r.Deviation ?? 0).ThenBy(r => r.Label, StringComparer.CurrentCulture)];
        var shown = EnterprisesOf(view, scope, segment, enterpriseId, departmentId);
        await accessLog.RecordMany(AccessEntity, shown.Count > 0 ? shown : [Guid.Empty], AccessActions.View,
            $"month={PayrollMonths.Format(m)};cut={c};enterpriseId={enterpriseId};departmentId={departmentId};rows={rows.Count}", ct);
        return new PayrollControlDto(PayrollMonths.Format(m), c, Path(view, scope, segment, enterpriseId, departmentId), total, rows, view.MinGroup,
            shown.Any(view.Budgeted.Contains), shown.Any(view.Accrued.Contains), view.Tree.HasSnapshot, view.Tree.HasPrevious, shown.Any(view.TestData.Contains));
    }

    /// <summary>Обраний вузол; null — корінь для області «підприємство» з кількома підприємствами. Чуже й неіснуюче — однаковий 404.</summary>
    private static string? Node(PayrollView view, EnterpriseAccess scope, string? segment, Guid? enterpriseId, Guid? departmentId)
    {
        if (departmentId is { } d)
        {
            if (!view.Departments.TryGetValue(d, out var department) || !scope.Allows(department.EnterpriseId)) throw NotFound();
            return PayrollNodes.Department(d);
        }
        if (enterpriseId is { } e)
        {
            if (!view.Enterprises.ContainsKey(e) || !scope.Allows(e)) throw NotFound();
            return PayrollNodes.Enterprise(e);
        }
        if (segment is not null)
        {
            // Підсумок сегмента охоплює й чужі підприємства: лише область «все».
            if (!scope.All || view.Enterprises.Values.All(x => (x.Segment ?? "") != segment)) throw NotFound();
            return PayrollNodes.Segment(segment);
        }
        if (scope.All) return PayrollNodes.Company;
        return scope.Ids.Count == 1 ? PayrollNodes.Enterprise(scope.Ids.Single()) : null;
    }

    private static List<Guid> EnterprisesOf(PayrollView view, EnterpriseAccess scope, string? segment, Guid? enterpriseId, Guid? departmentId) =>
        departmentId is { } d ? [view.Departments[d].EnterpriseId]
        : enterpriseId is { } e ? [e]
        : view.Enterprises.Values.Where(x => scope.Allows(x.Id) && (segment is null || (x.Segment ?? "") == segment) && (view.Budgeted.Contains(x.Id) || view.Accrued.Contains(x.Id)))
            .Select(x => x.Id).ToList();

    private static List<PayrollPathDto> Path(PayrollView view, EnterpriseAccess scope, string? segment, Guid? enterpriseId, Guid? departmentId)
    {
        var path = new List<PayrollPathDto> { new(PayrollNodes.Company, null, scope.All ? "Уся компанія" : "Мої підприємства") };
        var enterprise = departmentId is { } d ? view.Departments[d].EnterpriseId : enterpriseId;
        var s = enterprise is { } e ? view.Enterprises[e].Segment ?? "" : segment;
        if (scope.All && s is not null && (view.Segmented || enterprise is null)) path.Add(new PayrollPathDto("segment", null, s.Length > 0 ? s : PayrollView.NoSegment));
        if (enterprise is { } id) path.Add(new PayrollPathDto("enterprise", id, view.Enterprises[id].Name));
        var chain = new List<PayrollPathDto>();
        for (var node = departmentId; node is { } n && view.Departments.TryGetValue(n, out var x) && chain.Count < 64; node = x.ParentId) chain.Add(new PayrollPathDto("department", n, x.Name));
        chain.Reverse();
        path.AddRange(chain);
        return path;
    }

    private async Task<EnterpriseAccess> Scope(string permission, CancellationToken ct)
    {
        var scope = await access.Enterprises(permission, ct);
        return scope.Any ? scope : throw new ForbiddenException("Контроль ФОП: потрібна область «вся компанія» або «підприємство».");
    }

    private static AppException Invalid(string message) => new(PayrollErrors.Invalid, message, StatusCodes.Status400BadRequest);
    private static NotFoundException NotFound() => new(PayrollErrors.NodeNotFound, "Підрозділ, підприємство чи сегмент не знайдено.");
}
