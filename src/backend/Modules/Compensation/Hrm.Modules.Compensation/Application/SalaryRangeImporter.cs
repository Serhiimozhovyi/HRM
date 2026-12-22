using System.Text.Json;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Compensation.Application;

/// <param name="EnterpriseLimit">Заміна лише діапазонів цих підприємств (імпортер з областю «підприємство»); null — усе джерело (область «все»).</param>
public sealed record SalaryRangeApplyOptions(bool DryRun, bool ConfirmDeletes, Guid? ByUserId, IReadOnlySet<Guid>? EnterpriseLimit = null);

/// <summary>
/// Єдиний записувач діапазонів (файл, заглушка, згодом 1С): одна транзакція з замком джерела, один <c>import_run</c>. Файл повністю замінює чинні діапазони
/// джерела (у межах підприємств імпортера): старі отримують <c>replaced_at</c>. Втрата понад <c>comp.delete-max-percent</c> чинних ключів без
/// <c>confirmDeletes</c> — 409 <c>confirmation_required</c>, нічого не змінено. Хоч одна помилка рядка — не застосовано нічого, як і в імпорті ФОП (Q-362):
/// інакше вилки пропущених посад зникли б. Пробний запуск і відхилений файл лише пишуть журнал імпорту. Після заміни відповідність діапазону
/// перераховується в усіх збережених місяцях знімка (пізній файл з минулою датою змінює й закриті місяці), але лише для рядків змінених ключів (посада,
/// підприємство замінених і нових діапазонів). Сум немає ні в звіті, ні в логах; ключ у помилці — лише схожий на код (<see cref="SalaryRangeRules.SafeExtRef"/>).
/// </summary>
internal sealed class SalaryRangeImporter(
    CompensationDbContext db, CompBulkWriter writer, IEmployeeDirectory employees, CompSettings settings, TimeProvider time, ILogger<SalaryRangeImporter> log)
{
    public const string ConfirmationRequired = "confirmation_required";

    private sealed record Key(Guid? PositionId, string? Grade, Guid? EnterpriseId, DateOnly ValidFrom);

    public async Task<SalaryRangeImportReportDto> Apply(ISalaryRangeSource adapter, SalaryRangeApplyOptions options, CancellationToken ct)
    {
        var batch = await adapter.Fetch(ct);
        var source = adapter.Source;
        var config = await settings.Read(ct);
        var (report, touched, grades) = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var lockKey = "comp.salary_range:" + source;
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({lockKey}))", ct);

            var importId = Guid.CreateVersion7();
            var now = time.GetUtcNow();
            var errors = new List<SalaryRangeError>(batch.Errors);

            var positions = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var chunk in batch.Rows.Where(r => r.PositionExtRef is not null).Select(r => r.PositionExtRef!).Distinct().Chunk(1000))
                foreach (var p in await employees.FindByExtRef(source, OrgRefKinds.Position, chunk, ct)) positions[p.ExtRef] = p.Id;
            var enterprises = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var chunk in batch.Rows.Where(r => r.EnterpriseExtRef is not null).Select(r => r.EnterpriseExtRef!).Distinct().Chunk(1000))
                foreach (var e in await employees.FindByExtRef(source, OrgRefKinds.Enterprise, chunk, ct)) enterprises[e.ExtRef] = e.Id;

            var fresh = new Dictionary<Key, SalaryRangeRow>();
            var resolved = new List<(SalaryRangeRow Row, Key Key)>();
            foreach (var row in batch.Rows)
            {
                Guid? positionId = null, enterpriseId = null;
                if (row.PositionExtRef is { } pr)
                {
                    if (!positions.TryGetValue(pr, out var pid)) { errors.Add(new SalaryRangeError(row.Row, row.Key, SalaryRangeErrorCodes.PositionNotFound)); continue; }
                    positionId = pid;
                }
                if (row.EnterpriseExtRef is { } er)
                {
                    if (!enterprises.TryGetValue(er, out var eid)) { errors.Add(new SalaryRangeError(row.Row, row.Key, SalaryRangeErrorCodes.EnterpriseNotFound)); continue; }
                    enterpriseId = eid;
                }
                if (options.EnterpriseLimit is { } limit && (enterpriseId is not { } e || !limit.Contains(e)))
                {
                    errors.Add(new SalaryRangeError(row.Row, row.Key, SalaryRangeErrorCodes.EnterpriseOutOfScope));
                    continue;
                }
                var key = new Key(positionId, positionId is null ? row.Grade : null, enterpriseId, row.ValidFrom);
                if (!fresh.TryAdd(key, row)) { errors.Add(new SalaryRangeError(row.Row, row.Key, SalaryRangeErrorCodes.Duplicate)); continue; }
                resolved.Add((row, key));
            }

            var existingQuery = db.Ranges.Where(r => r.Source == source && r.ReplacedAt == null);
            if (options.EnterpriseLimit is { } scope)
            {
                var ids = scope.ToList();
                existingQuery = existingQuery.Where(r => r.EnterpriseId != null && ids.Contains(r.EnterpriseId.Value));
            }
            var existing = await existingQuery.ToListAsync(ct);
            var lost = existing.Count(r => !fresh.ContainsKey(new Key(r.PositionId, r.PositionId is null ? r.Grade : null, r.EnterpriseId, r.ValidFrom)));
            var apply = !options.DryRun && errors.Count == 0;
            var dto = new SalaryRangeImportReportDto(importId, source, adapter.Name, options.DryRun, apply, resolved.Count, existing.Count,
                errors.Select(e => e.Row).Distinct().Count(), lost,
                errors.OrderBy(e => e.Row).Select(e => new SalaryRangeRowErrorDto(e.Row, SalaryRangeRules.SafeExtRef(e.ExtRef), e.Code)).ToList());

            if (apply && !options.ConfirmDeletes && existing.Count > 0 && lost * 100L > (long)config.DeleteMaxPercent * existing.Count)
            {
                await tx.RollbackAsync(ct);
                throw new AppException(ConfirmationRequired,
                    $"Файл прибирає {lost} з {existing.Count} чинних діапазонів (понад {config.DeleteMaxPercent} %): підтвердіть заміну (confirmDeletes=true).",
                    StatusCodes.Status409Conflict,
                    new Dictionary<string, object?> { ["lost"] = lost, ["existing"] = existing.Count, ["maxPercent"] = config.DeleteMaxPercent });
            }

            var run = new ImportRun(importId, adapter.Name, source, now, options.ByUserId, options.DryRun,
                options.EnterpriseLimit?.Order().ToArray());
            if (apply)
            {
                // Спершу заміна чинних (частковий унікальний індекс лише над чинними), потім нові — окремими збереженнями в одній транзакції.
                foreach (var r in existing) r.Replace(importId, now);
                await db.SaveChangesAsync(ct);
                foreach (var (row, key) in resolved)
                    db.Ranges.Add(new SalaryRange(source, key.PositionId, key.Grade, key.EnterpriseId, row.ValidFrom, row.Min, row.Mid, row.Max, importId));
            }
            run.Finish(apply ? resolved.Count : 0, apply ? existing.Count : 0, dto.Rejected, "[]",
                JsonSerializer.Serialize(dto.Errors, JsonSerializerOptions.Web), time.GetUtcNow());
            db.Imports.Add(run);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            // Ключі знімка, яких торкнулась заміна: загальний діапазон (без підприємства) — усі підприємства посади (Guid.Empty).
            var keys = !apply
                ? []
                : existing.Select(r => (r.PositionId, r.EnterpriseId)).Concat(resolved.Select(x => (x.Key.PositionId, x.Key.EnterpriseId)))
                    .Where(k => k.PositionId is not null).Select(k => (k.PositionId!.Value, k.EnterpriseId ?? Guid.Empty)).ToHashSet();
            var byGrade = !apply
                ? []
                : existing.Select(r => (r.PositionId, r.Grade, r.EnterpriseId)).Concat(resolved.Select(x => (x.Key.PositionId, x.Key.Grade, x.Key.EnterpriseId)))
                    .Where(k => k.PositionId is null && k.Grade is not null).Select(k => (k.Grade!, k.EnterpriseId ?? Guid.Empty)).ToHashSet();
            return (dto, keys, byGrade);
        });
        if (report.Applied)
        {
            var changed = await writer.RecomputeRanges(touched, ct, grades, source);
            log.LogInformation("Діапазони окладів ({Adapter}): нових {Inserted}, замінено {Replaced}, відхилено {Rejected}, перераховано рядків знімка {Changed}",
                report.Adapter, report.Inserted, report.Replaced, report.Rejected, changed);
        }
        return report;
    }
}
