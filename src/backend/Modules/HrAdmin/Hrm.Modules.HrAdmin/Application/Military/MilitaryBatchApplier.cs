using System.Text.Json;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>Звіт імпорту військового обліку: лише кількості, номери рядків і коди помилок (значень полів немає).</summary>
public sealed record MilitaryImportReport(
    Guid ImportId, string Source, string Adapter, bool DryRun, int Created, int Updated, int Unchanged, int Removed, int Restored, int Rejected, int DetailsChanged,
    int TasksOpened, bool ConfirmationRequired, IReadOnlyList<MilitaryError> Errors);

public sealed record MilitaryApplyOptions(bool DryRun = false, bool ConfirmDeletes = false, Guid? ByUserId = null);

/// <summary>
/// Єдиний записувач знімка військового обліку (файл, заглушка, 1С): одна транзакція, один <c>military_import</c>. Знімок повний: запис, якого немає
/// у знімку, позначається <c>removed_from_source_at</c> (не видаляється до ретенції). Масове зняття без <c>confirmDeletes</c> нічого не змінює й
/// повертає звіт з <c>ConfirmationRequired</c>. Пробний запуск виконує все й відкочує транзакцію. Значень полів у звіті, логах і журналі імпорту немає.
/// </summary>
internal sealed class MilitaryBatchApplier(
    HrAdminDbContext db, MilitaryCrypto crypto, IEmployeeDirectory people, IEmploymentFacts facts, ISettings settings, TimeProvider time)
{
    private static readonly IReadOnlyDictionary<string, MilitaryChangeValue> NoValues = new Dictionary<string, MilitaryChangeValue>();

    private static readonly string[] Fields =
    [
        MilitaryFields.RegistrationStatus, MilitaryFields.ServiceStatus, MilitaryFields.Reserved, MilitaryFields.ReservedFrom, MilitaryFields.ReservedUntil,
        MilitaryFields.MobilizedOn, MilitaryFields.DemobilizedOn, MilitaryFields.Tcc, MilitaryFields.ReservationRef,
        MilitaryFields.Deferred, MilitaryFields.DeferredUntil
    ];

    public async Task<MilitaryImportReport> Apply(string adapter, string source, MilitaryBatch batch, MilitaryApplyOptions options, CancellationToken ct)
    {
        var maxRows = Math.Clamp(await settings.Get(HrControlSettings.DeleteMaxRows, HrControlSettings.DefaultDeleteMaxRows, ct), 0, 1_000_000);
        var maxPercent = Math.Clamp(await settings.Get(HrControlSettings.DeleteMaxPercent, HrControlSettings.DefaultDeleteMaxPercent, ct), 0, 100);
        var lookback = Math.Clamp(await settings.Get(HrControlSettings.EventLookbackDays, HrControlSettings.DefaultEventLookbackDays, ct), 1, 366);
        var today = Kyiv.Today(time);

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var lockKey = "hradmin.military:" + source;
            await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtext({lockKey}))", ct);

            var importId = Guid.CreateVersion7();
            var startedAt = time.GetUtcNow();
            var errors = new List<MilitaryError>(batch.Errors);
            var protectedRefs = new HashSet<string>(batch.Errors.Select(e => e.ExtRef).Where(r => r.Length > 0), StringComparer.Ordinal);

            // 1. Перевірка рядків і зіставлення з особами Org.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<MilitaryRow>();
            foreach (var row in batch.Rows)
            {
                if (MilitaryRowValidator.Validate(row) is { } code)
                {
                    errors.Add(new MilitaryError(row.Row, row.ExtRef, code));
                    if (row.ExtRef.Length > 0) protectedRefs.Add(row.ExtRef);
                    continue;
                }
                if (!seen.Add(row.ExtRef))
                {
                    errors.Add(new MilitaryError(row.Row, row.ExtRef, MilitaryErrorCodes.DuplicateExtRef));
                    continue;
                }
                candidates.Add(row);
            }
            var personByRef = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var chunk in candidates.Select(c => c.PersonExtRef).Distinct().Chunk(1000))
                foreach (var p in await people.FindPersonsByExtRef(source, chunk, ct)) personByRef[p.ExtRef] = p.PersonId;
            var valid = new List<(MilitaryRow Row, Guid PersonId)>();
            foreach (var row in candidates)
            {
                if (!personByRef.TryGetValue(row.PersonExtRef, out var personId))
                {
                    errors.Add(new MilitaryError(row.Row, row.ExtRef, MilitaryErrorCodes.PersonNotFound));
                    protectedRefs.Add(row.ExtRef);
                    continue;
                }
                valid.Add((row, personId));
            }

            var placements = new Dictionary<Guid, PersonPlacement>();
            foreach (var chunk in valid.Select(v => v.PersonId).Distinct().Chunk(500))
                foreach (var p in await facts.GetPlacements(chunk, today, ct)) placements[p.PersonId] = p;

            // 2. Застосування до записів джерела.
            var existing = (await db.MilitaryRecords.Where(r => r.Source == source).ToListAsync(ct)).ToDictionary(r => r.ExtRef, StringComparer.Ordinal);
            int created = 0, updated = 0, unchanged = 0, restored = 0, detailsChanged = 0, tasks = 0;
            var inBatch = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (given, personId) in valid)
            {
                var row = given;
                inBatch.Add(row.ExtRef);
                var department = placements.TryGetValue(personId, out var pl) ? pl.DepartmentId : null;
                if (!existing.TryGetValue(row.ExtRef, out var record))
                {
                    record = new MilitaryRecord(Guid.CreateVersion7(), source, row.ExtRef, importId);
                    record.Set(personId, department, row.RegistrationStatus, row.ServiceStatus, row.Reserved, row.ReservedFrom, row.ReservedUntil, row.MobilizedOn,
                        row.DemobilizedOn, crypto.ProtectField(record.Id, MilitaryFields.Tcc, row.Tcc), crypto.ProtectField(record.Id, MilitaryFields.ReservationRef, row.ReservationRef), importId);
                    record.SetDeferral(row.Deferred == true, row.DeferredUntil);
                    db.MilitaryRecords.Add(record);
                    existing[row.ExtRef] = record;
                    created++;
                    var values = Fields.Select(f => (Field: f, Value: Value(row, f))).Where(x => !string.IsNullOrEmpty(x.Value) && x.Value != "false" && x.Value != "none")
                        .ToDictionary(x => x.Field, x => new MilitaryChangeValue(null, x.Value));
                    AddChange(record.Id, importId, MilitaryChangeKinds.Created, values, startedAt);
                    if (row.ServiceStatus == ServiceStatuses.Mobilized)
                        tasks += await Event(ControlTaskKinds.MilitaryMobilized, record, today, ct);
                    else if (row.ServiceStatus == ServiceStatuses.Demobilized && row.DemobilizedOn is { } d && d >= today.AddDays(-lookback))
                        tasks += await Event(ControlTaskKinds.MilitaryDemobilized, record, today, ct);
                    continue;
                }

                // Файл без колонок відстрочки її не стирає.
                if (row.Deferred is null) row = row with { Deferred = record.Deferred, DeferredUntil = record.DeferredUntil };
                var was = Snapshot(record);
                var changed = Fields.Where(f => was[f] != Value(row, f)).ToList();
                var wasRemoved = !record.IsLive;
                if (changed.Count == 0 && !wasRemoved && record.PersonId == personId)
                {
                    if (record.DepartmentId != department) record.SetDepartment(department);
                    unchanged++;
                    continue;
                }

                var tccCipher = changed.Contains(MilitaryFields.Tcc) ? crypto.ProtectField(record.Id, MilitaryFields.Tcc, row.Tcc) : record.Tcc;
                var refCipher = changed.Contains(MilitaryFields.ReservationRef) ? crypto.ProtectField(record.Id, MilitaryFields.ReservationRef, row.ReservationRef) : record.ReservationRef;
                var wasReserved = record.Reserved;
                var wasUntil = record.ReservedUntil;
                var wasService = record.ServiceStatus;
                record.Set(personId, department, row.RegistrationStatus, row.ServiceStatus, row.Reserved, row.ReservedFrom, row.ReservedUntil, row.MobilizedOn,
                    row.DemobilizedOn, tccCipher, refCipher, importId);
                record.SetDeferral(row.Deferred == true, row.DeferredUntil);
                if (wasRemoved)
                {
                    record.Restore();
                    restored++;
                    AddChange(record.Id, importId, MilitaryChangeKinds.Restored, NoValues, startedAt);
                }
                if (changed.Count > 0)
                {
                    var values = changed.ToDictionary(f => f, f => new MilitaryChangeValue(was[f], Value(row, f)));
                    var kind = changed.Contains(MilitaryFields.ServiceStatus) && row.ServiceStatus == ServiceStatuses.Mobilized ? MilitaryChangeKinds.Mobilized
                        : changed.Contains(MilitaryFields.ServiceStatus) && row.ServiceStatus == ServiceStatuses.Demobilized ? MilitaryChangeKinds.Demobilized
                        : changed.Contains(MilitaryFields.RegistrationStatus) ? MilitaryChangeKinds.StatusChanged
                        : changed.Any(f => f is MilitaryFields.Reserved or MilitaryFields.ReservedFrom or MilitaryFields.ReservedUntil or MilitaryFields.ReservationRef) ? MilitaryChangeKinds.ReservationChanged
                        : changed.Any(f => f is MilitaryFields.Deferred or MilitaryFields.DeferredUntil) ? MilitaryChangeKinds.DeferralChanged
                        : MilitaryChangeKinds.Updated;
                    AddChange(record.Id, importId, kind, values, startedAt);
                    if (changed.Any(f => f is MilitaryFields.Tcc or MilitaryFields.ReservationRef or MilitaryFields.RegistrationStatus)) detailsChanged++;
                    if (wasService != ServiceStatuses.Mobilized && row.ServiceStatus == ServiceStatuses.Mobilized) tasks += await Event(ControlTaskKinds.MilitaryMobilized, record, today, ct);
                    if (wasService != ServiceStatuses.Demobilized && row.ServiceStatus == ServiceStatuses.Demobilized) tasks += await Event(ControlTaskKinds.MilitaryDemobilized, record, today, ct);
                    if (wasReserved && !row.Reserved && wasUntil is { } until && until >= today) tasks += await Event(ControlTaskKinds.MilitaryReservationRemoved, record, today, ct);
                }
                updated++;
            }

            // 3. Знімок повний: записи без рядка (і без помилкового рядка) знімаються з джерела.
            var toRemove = existing.Values.Where(r => r.IsLive && !inBatch.Contains(r.ExtRef) && !protectedRefs.Contains(r.ExtRef)).ToList();
            var liveCount = existing.Values.Count(r => r.IsLive);
            var confirmationRequired = toRemove.Count > maxRows || (liveCount >= 10 && (long)toRemove.Count * 100 > (long)liveCount * maxPercent);
            var rejected = errors.Count;
            if (confirmationRequired && !options.ConfirmDeletes && !options.DryRun)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return new MilitaryImportReport(importId, source, adapter, options.DryRun, created, updated, unchanged, toRemove.Count, restored, rejected, detailsChanged,
                    tasks, true, errors);
            }
            foreach (var record in toRemove)
            {
                record.MarkRemoved(startedAt);
                AddChange(record.Id, importId, MilitaryChangeKinds.Removed, NoValues, startedAt);
            }

            var report = new MilitaryImportReport(importId, source, adapter, options.DryRun, created, updated, unchanged, toRemove.Count, restored, rejected, detailsChanged,
                tasks, confirmationRequired, errors);
            var entry = new MilitaryImport(importId, adapter, source, startedAt, options.ByUserId, options.DryRun);
            entry.Finish(time.GetUtcNow(), created, updated, toRemove.Count, rejected, JsonSerializer.Serialize(errors.Select(e => new { row = e.Row, extRef = e.ExtRef, code = e.Code })));
            db.MilitaryImports.Add(entry);
            await db.SaveChangesAsync(ct);
            if (options.DryRun)
            {
                // Пробний запуск: усе виконано в транзакції (обмеження БД перевірено), звіт готовий, зміни відкочено.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return report;
            }
            await tx.CommitAsync(ct);
            return report;
        });
    }

    private void AddChange(Guid recordId, Guid importId, string kind, IReadOnlyDictionary<string, MilitaryChangeValue> values, DateTimeOffset at)
    {
        var id = Guid.CreateVersion7();
        db.MilitaryChanges.Add(new MilitaryChange(id, recordId, importId, at, kind, values.Keys.ToArray(), values.Count == 0 ? "" : crypto.ProtectChange(id, values)));
    }

    private async Task<int> Event(string kind, MilitaryRecord record, DateOnly today, CancellationToken ct)
    {
        var task = await ControlTaskFactory.EnsureLive(db, ControlAreas.Military, kind, $"military_record:{record.Id}", HrControlPermissionCodes.MilitaryHandle,
            record.DepartmentId, record.PersonId, null, record.Id, today, time.GetUtcNow(), raiseMilitary: true, ct: ct);
        return task is null ? 0 : 1;
    }

    private Dictionary<string, string> Snapshot(MilitaryRecord r) => new()
    {
        [MilitaryFields.RegistrationStatus] = r.RegistrationStatus,
        [MilitaryFields.ServiceStatus] = r.ServiceStatus,
        [MilitaryFields.Reserved] = r.Reserved ? "true" : "false",
        [MilitaryFields.ReservedFrom] = Date(r.ReservedFrom),
        [MilitaryFields.ReservedUntil] = Date(r.ReservedUntil),
        [MilitaryFields.MobilizedOn] = Date(r.MobilizedOn),
        [MilitaryFields.DemobilizedOn] = Date(r.DemobilizedOn),
        [MilitaryFields.Deferred] = r.Deferred ? "true" : "false",
        [MilitaryFields.DeferredUntil] = Date(r.DeferredUntil),
        [MilitaryFields.Tcc] = crypto.UnprotectField(r.Id, MilitaryFields.Tcc, r.Tcc),
        [MilitaryFields.ReservationRef] = crypto.UnprotectField(r.Id, MilitaryFields.ReservationRef, r.ReservationRef)
    };

    private static string Date(DateOnly? d) => d?.ToString("yyyy-MM-dd") ?? "";

    private static string Value(MilitaryRow row, string field) => field switch
    {
        MilitaryFields.RegistrationStatus => row.RegistrationStatus,
        MilitaryFields.ServiceStatus => row.ServiceStatus,
        MilitaryFields.Reserved => row.Reserved ? "true" : "false",
        MilitaryFields.ReservedFrom => Date(row.ReservedFrom),
        MilitaryFields.ReservedUntil => Date(row.ReservedUntil),
        MilitaryFields.MobilizedOn => Date(row.MobilizedOn),
        MilitaryFields.DemobilizedOn => Date(row.DemobilizedOn),
        MilitaryFields.Deferred => row.Deferred == true ? "true" : "false",
        MilitaryFields.DeferredUntil => Date(row.DeferredUntil),
        MilitaryFields.Tcc => (row.Tcc ?? "").Trim(),
        MilitaryFields.ReservationRef => (row.ReservationRef ?? "").Trim(),
        _ => ""
    };
}
