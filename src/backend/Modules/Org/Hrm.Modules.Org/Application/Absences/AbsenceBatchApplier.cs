using System.Text.Json;
using Hrm.Modules.Org.Contracts;
using Hrm.Modules.Org.Domain;
using Hrm.Modules.Org.Infrastructure;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Persistence;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Org.Application.Absences;

/// <summary>
/// Єдиний записувач відсутностей (TDD «AbsenceBatchApplier»): одна транзакція на пакет, спільна для файлу й адаптерів.
/// Заміна у вікні [From, To]: відсутності джерела з <c>start_date</c> у вікні, яких немає в пакеті, видаляються (скасовані в 1С
/// відпустки). Невідомий код виду — помилка рядка, а не <c>other</c>. Звіт і аудит імпорту містять ext_ref і текст помилки, без ПІБ і без
/// коду виду.
/// </summary>
internal sealed class AbsenceBatchApplier(
    OrgDbContext db, ISettings settings, TimeProvider time, ICurrentUser user, ICorrelation correlation)
{
    public async Task<AbsenceImportReport> Apply(
        string source, AbsenceBatch batch, IReadOnlyList<ImportError>? preErrors = null, IReadOnlySet<string>? protectedRefs = null,
        CancellationToken ct = default)
    {
        if (batch.To < batch.From) throw new AppException("org_absence_bad_window", "Вікно заміни: кінець раніше за початок.", 400);
        if (batch.Balances is not null && batch.BalancesAsOf is null)
            throw new AppException("org_absence_bad_meta", "Для залишків потрібна дата, на яку їх пораховано.", 400);
        var kindMap = await LoadKindMap(ct);
        var retentionMonths = Math.Clamp(await settings.Get(OrgAbsenceSettings.RetentionMonths, OrgAbsenceSettings.DefaultRetentionMonths, ct), 1, 240);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            var errors = new List<ImportError>(preErrors ?? []);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Два одночасні пакети одного джерела не змагаються за унікальний ключ (source, ext_ref).
            var lockKey = "org.absence:" + source;
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({lockKey}))", ct);

            var importId = Guid.CreateVersion7();
            var startedAt = time.GetUtcNow();
            var today = Kyiv.Today(time);
            var cutoff = today.AddMonths(-retentionMonths);

            var employments = (await db.Employments.AsNoTracking().Where(e => e.Source == source)
                .Select(e => new { e.ExtRef, e.Id, e.PersonId }).ToListAsync(ct)).ToDictionary(e => e.ExtRef, e => (e.Id, e.PersonId));

            var batchRefs = batch.Absences.Select(a => a.ExtRef).Where(r => r.Length > 0).Concat(protectedRefs ?? new HashSet<string>())
                .Where(r => !r.StartsWith("bal:", StringComparison.Ordinal)).Distinct().ToArray();
            var existing = (await db.Absences.Where(a => a.Source == source
                    && ((a.StartDate >= batch.From && a.StartDate <= batch.To) || batchRefs.Contains(a.ExtRef)))
                .ToListAsync(ct)).ToDictionary(a => a.ExtRef);

            int created = 0, updated = 0, unchanged = 0, deleted = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in batch.Absences)
            {
                var label = r.ExtRef.Length == 0 ? "(без ext_ref)" : r.ExtRef;
                void Fail(string message) => errors.Add(new ImportError("absences", r.Row, $"Відсутність {label}: {message}"));
                if (r.ExtRef.Length == 0) { Fail("потрібен ext_ref."); continue; }
                if (!seen.Add(r.ExtRef)) { Fail("ext_ref повторюється в пакеті."); continue; }
                if (r.End < r.Start) { Fail("end_date раніше за start_date."); continue; }
                if (r.Start < batch.From || r.Start > batch.To)
                { Fail($"start_date поза вікном заміни {batch.From:yyyy-MM-dd}…{batch.To:yyyy-MM-dd}."); continue; }
                if (!TryKind(kindMap, r.KindCode, out var kind))
                { Fail("невідомий код виду відсутності: додайте його в мапу org.absence-kind-map."); continue; }
                if (!employments.TryGetValue(r.EmploymentExtRef, out var employment))
                { Fail($"трудові відносини {r.EmploymentExtRef} не знайдено."); continue; }
                if (r.End < cutoff)
                { Fail($"відсутність старша за строк зберігання ({retentionMonths} міс.) і не імпортується."); continue; }

                if (existing.TryGetValue(r.ExtRef, out var row))
                {
                    if (!row.Differs(employment.Id, kind, r.Planned, r.Start, r.End)) { unchanged++; continue; }
                    row.Update(employment.Id, employment.PersonId, kind, r.Planned, r.Start, r.End, importId);
                    updated++;
                }
                else
                {
                    var added = new Absence(source, r.ExtRef, employment.Id, employment.PersonId, kind, r.Planned, r.Start, r.End, importId);
                    existing[r.ExtRef] = added;
                    db.Absences.Add(added);
                    created++;
                }
            }

            // Заміна у вікні: скасовані в 1С відпустки. Рядки з помилкою (їхній ext_ref є в пакеті) не видаляємо: лишається попередній стан.
            var keep = new HashSet<string>(batchRefs, StringComparer.Ordinal);
            foreach (var row in existing.Values.Where(a => a.StartDate >= batch.From && a.StartDate <= batch.To && !keep.Contains(a.ExtRef)).ToList())
            {
                db.Absences.Remove(row);
                deleted++;
            }

            var loaded = batch.Balances is null ? 0 : await ReplaceBalances(source, batch, employments, protectedRefs, importId, errors, ct);

            // Ретенція: відсутності джерела, що закінчились раніше за межу зберігання.
            var expired = (await db.Absences.Where(a => a.Source == source && a.EndDate < cutoff).ToListAsync(ct))
                .Where(a => db.Entry(a).State != EntityState.Deleted).ToList();
            db.Absences.RemoveRange(expired);
            deleted += expired.Count;

            var report = new AbsenceImportReport(importId, source, batch.From, batch.To, created, updated, unchanged, deleted, loaded,
                batch.Balances is null ? null : batch.BalancesAsOf, errors);
            db.ImportRuns.Add(new ImportRun(importId, source, startedAt, time.GetUtcNow(), report.Processed + loaded, report.Failed,
                ImportRun.Datasets.Absences));
            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.CreateVersion7(),
                Module = db.Schema,
                EntityType = "AbsenceImport",
                EntityId = importId,
                Action = "import",
                Changes = JsonSerializer.Serialize(new
                {
                    report.Source, From = batch.From.ToString("yyyy-MM-dd"), To = batch.To.ToString("yyyy-MM-dd"),
                    report.Created, report.Updated, report.Unchanged, report.Deleted, report.BalancesLoaded, report.Errors
                }),
                UserId = user.UserId?.ToString() ?? "system",
                OccurredAt = time.GetUtcNow(),
                CorrelationId = correlation.Id
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return report;
        });
    }

    private async Task<int> ReplaceBalances(
        string source, AbsenceBatch batch, Dictionary<string, (Guid Id, Guid PersonId)> employments, IReadOnlySet<string>? protectedRefs,
        Guid importId, List<ImportError> errors, CancellationToken ct)
    {
        var existing = await db.VacationBalances.Where(b => b.Source == source).ToDictionaryAsync(b => b.Id, ct);
        var kept = new HashSet<Guid>();
        var loaded = 0;
        foreach (var r in batch.Balances!)
        {
            void Fail(string message) => errors.Add(new ImportError("vacation_balances", r.Row, $"Залишок {r.EmploymentExtRef}: {message}"));
            if (!employments.TryGetValue(r.EmploymentExtRef, out var employment)) { Fail("трудові відносини не знайдено."); continue; }
            if (r.AnnualDaysLeft is < 0 or > 9999.99m) { Fail("days_left має бути від 0 до 9999,99."); continue; }
            if (!kept.Add(employment.Id)) { Fail("залишок повторюється в пакеті."); continue; }
            var days = Math.Round(r.AnnualDaysLeft, 2);
            if (existing.TryGetValue(employment.Id, out var balance)) balance.Update(batch.BalancesAsOf!.Value, days, importId);
            else db.VacationBalances.Add(new VacationBalance(employment.Id, source, batch.BalancesAsOf!.Value, days, importId));
            loaded++;
        }
        // Знімок: залишки джерела, яких немає в пакеті, видаляються (крім рядків із помилкою значення).
        var protectedEmployments = (protectedRefs ?? new HashSet<string>()).Where(k => k.StartsWith("bal:", StringComparison.Ordinal))
            .Select(k => employments.TryGetValue(k[4..], out var e) ? e.Id : Guid.Empty).ToHashSet();
        foreach (var (id, balance) in existing.Where(x => !kept.Contains(x.Key) && !protectedEmployments.Contains(x.Key)))
            db.VacationBalances.Remove(balance);
        return loaded;
    }

    private async Task<Dictionary<string, string>> LoadKindMap(CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var json = await settings.Get(OrgAbsenceSettings.KindMap, OrgAbsenceSettings.DefaultKindMap, ct);
        Dictionary<string, string>? parsed;
        try { parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(json); }
        catch (JsonException)
        {
            throw new AppException("org_absence_bad_kind_map", "Налаштування org.absence-kind-map: некоректний JSON (код → вид).", 422);
        }
        foreach (var (code, kind) in parsed ?? [])
            if (AbsenceKinds.IsKnown(kind) && code.Trim().Length > 0) map[code.Trim()] = kind;
        return map;
    }

    private static bool TryKind(Dictionary<string, string> map, string code, out string kind)
    {
        var trimmed = code.Trim();
        if (AbsenceKinds.IsKnown(trimmed)) { kind = trimmed; return true; }
        return map.TryGetValue(trimmed, out kind!);
    }
}
