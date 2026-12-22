using System.Text.Json;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Compensation.Application;

/// <param name="EnterpriseLimit">Підприємства імпортера з областю «підприємство»; null — область «все».</param>
public sealed record PayrollApplyOptions(bool DryRun, bool ConfirmDeletes, Guid? ByUserId, IReadOnlySet<Guid>? EnterpriseLimit = null);

/// <summary>
/// Єдиний записувач бюджету й нарахувань (файл, заглушка, згодом 1С): одна транзакція під замком. Файл повністю замінює частини «вид × місяць × підприємство»,
/// які в ньому є; інші місяці, підприємства й вид не змінюються. Хоч одна помилка рядка — не застосовано нічого (часткові суми дали б хибне відхилення), але
/// запуск лишається в журналі. Втрата понад <c>comp.delete-max-percent</c> наявних рядків без <c>confirmDeletes</c> — 409.
/// </summary>
internal sealed class PayrollImporter(
    CompensationDbContext db, CompBulkWriter writer, IEmployeeDirectory employees, IMetricFacts org, CompSettings settings, TimeProvider time, ILogger<PayrollImporter> log)
{
    private const string Lock = "comp.payroll_line";
    private const int MaxErrors = 1000;

    private sealed record Key(string Kind, DateOnly Month, Guid DepartmentId, Guid? PositionId, string Article);

    public async Task<PayrollImportReportDto> Apply(IPayrollSource adapter, PayrollApplyOptions options, CancellationToken ct)
    {
        var batch = await adapter.Fetch(ct);
        var config = await settings.Read(ct);
        var enterpriseOf = (await org.ListDepartments(ct)).ToDictionary(d => d.Id, d => d.EnterpriseId);
        var departments = await Resolve(adapter.Source, OrgRefKinds.Department, batch.Rows.Where(r => r.DepartmentId is null).Select(r => r.DepartmentExtRef), ct);
        var positions = await Resolve(adapter.Source, OrgRefKinds.Position, batch.Rows.Where(r => r.PositionExtRef is not null).Select(r => r.PositionExtRef!), ct);

        var importId = Guid.CreateVersion7();
        var errors = new List<PayrollRowError>(batch.Errors);
        var lines = new Dictionary<Key, PayrollLine>();
        foreach (var row in batch.Rows)
        {
            void Error(string code) => errors.Add(new PayrollRowError(row.Kind == PayrollKinds.Budget ? PayrollFiles.BudgetSheet : PayrollFiles.AccrualSheet, row.Row, row.DepartmentExtRef, code));
            var department = row.DepartmentId ?? (departments.TryGetValue(row.DepartmentExtRef, out var d) ? d : null);
            if (department is not { } departmentId || !enterpriseOf.TryGetValue(departmentId, out var enterpriseId)) { Error(PayrollErrorCodes.DepartmentNotFound); continue; }
            // Чужий підрозділ — той самий код, що й відсутній: звіт не підказує, які коди існують в інших підприємствах.
            if (options.EnterpriseLimit is { } limit && !limit.Contains(enterpriseId)) { Error(PayrollErrorCodes.DepartmentNotFound); continue; }
            var positionId = row.PositionId;
            if (row.PositionExtRef is { } p)
            {
                if (!positions.TryGetValue(p, out var id)) { Error(PayrollErrorCodes.PositionNotFound); continue; }
                positionId = id;
            }
            var line = new PayrollLine
            {
                Kind = row.Kind, Month = row.Month, EnterpriseId = enterpriseId, DepartmentId = departmentId, PositionId = positionId, Article = row.Article, Amount = row.Amount,
                Rate = row.Rate, People = row.People, ImportId = importId
            };
            if (!lines.TryAdd(new Key(row.Kind, row.Month, departmentId, positionId, row.Article), line)) Error(PayrollErrorCodes.Duplicate);
        }

        var parts = lines.Values.Select(l => (l.Kind, l.Month, l.EnterpriseId)).Distinct().OrderBy(p => p.Month).ThenBy(p => p.Kind, StringComparer.Ordinal).ToList();
        var budgetRows = lines.Values.Count(l => l.Kind == PayrollKinds.Budget);
        var apply = !options.DryRun && errors.Count == 0;
        var report = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({Lock}))", ct);

            int existing = 0, lost = 0;
            foreach (var (kind, month, enterprise) in parts)
            {
                var keys = await db.PayrollLines.AsNoTracking().Where(l => l.Kind == kind && l.Month == month && l.EnterpriseId == enterprise)
                    .Select(l => new { l.DepartmentId, l.PositionId, l.Article }).ToListAsync(ct);
                existing += keys.Count;
                lost += keys.Count(k => !lines.ContainsKey(new Key(kind, month, k.DepartmentId, k.PositionId, k.Article)));
            }
            if (apply && !options.ConfirmDeletes && lost * 100L > (long)config.DeleteMaxPercent * existing)
                throw new AppException(SalaryRangeImporter.ConfirmationRequired,
                    $"Файл прибирає {lost} з {existing} наявних рядків ФОП (понад {config.DeleteMaxPercent} %): підтвердіть заміну (confirmDeletes=true).",
                    StatusCodes.Status409Conflict, new Dictionary<string, object?> { ["lost"] = lost, ["existing"] = existing, ["maxPercent"] = config.DeleteMaxPercent });

            if (apply) await writer.ReplacePayroll(parts, [.. lines.Values], ct);
            var shown = errors.OrderBy(e => e.Sheet, StringComparer.Ordinal).ThenBy(e => e.Row).Take(MaxErrors)
                .Select(e => new PayrollRowErrorDto(e.Sheet, e.Row, SalaryRangeRules.SafeExtRef(e.ExtRef), e.Code)).ToList();
            var months = parts.Select(p => p.Month).Distinct().Order().ToArray();
            var run = new PayrollImport(importId, adapter.Name, adapter.Source, time.GetUtcNow(), options.ByUserId, options.DryRun, apply, months,
                parts.Select(p => p.EnterpriseId).Distinct().Order().ToArray(), options.EnterpriseLimit is not null, budgetRows, lines.Count - budgetRows, apply ? existing : 0, errors.Count,
                JsonSerializer.Serialize(shown, JsonSerializerOptions.Web));
            db.PayrollImports.Add(run);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new PayrollImportReportDto(importId, adapter.Source, adapter.Name, options.DryRun, apply, months.Select(PayrollMonths.Format).ToList(), budgetRows,
                lines.Count - budgetRows, existing, lost, errors.Count, shown);
        });
        log.LogInformation("ФОП ({Adapter}): бюджет {Budget}, нарахування {Accruals}, помилок {Rejected}, застосовано: {Applied}",
            report.Adapter, report.BudgetRows, report.AccrualRows, report.Rejected, report.Applied);
        return report;
    }

    private async Task<Dictionary<string, Guid>> Resolve(string source, string kind, IEnumerable<string> refs, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var chunk in refs.Distinct(StringComparer.Ordinal).Chunk(1000))
            foreach (var r in await employees.FindByExtRef(source, kind, chunk, ct)) result[r.ExtRef] = r.Id;
        return result;
    }
}
