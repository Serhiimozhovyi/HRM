using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.HrAdmin.Contracts;
using Hrm.Modules.HrAdmin.Domain;
using Hrm.Modules.HrAdmin.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.HrAdmin.Application;

/// <summary>
/// Екрани військового обліку: реєстр, картка, журнал змін, плитки й імпорт. Видимість — за <c>hradmin.military.read</c> в області підрозділу запису,
/// чужий запис — 404. Кожен перегляд пишеться в <c>audit.access_log</c> (список — один рядок на запит). Реквізити розшифровуються лише в картці.
/// </summary>
internal sealed partial class MilitaryViews(
    HrAdminDbContext db, ControlAccess access, MilitaryCrypto crypto, IEmployeeDirectory people, IEmploymentFacts facts, IAccessDirectory directory, IAccessLog accessLog,
    MilitaryBatchApplier applier, IConfiguration configuration, TimeProvider time)
{
    private const int MaxLimit = 100;

    [GeneratedRegex("^[a-z0-9:_-]{1,50}$")]
    private static partial Regex SourcePattern();

    public async Task<MilitarySummaryDto> Summary(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var live = access.Records(s).AsNoTracking().Where(r => r.RemovedFromSourceAt == null);
        var due = today.AddDays(60);
        var total = await live.CountAsync(ct);
        var liable = await live.CountAsync(r => r.RegistrationStatus == RegistrationStatuses.Liable, ct);
        var reserved = await live.CountAsync(r => r.Reserved, ct);
        var soon = await live.CountAsync(r => r.Reserved && r.ReservedUntil != null && r.ReservedUntil <= due, ct);
        var deferred = await live.CountAsync(r => r.Deferred && (r.DeferredUntil == null || r.DeferredUntil >= today), ct);
        var mobilized = await live.CountAsync(r => r.ServiceStatus == ServiceStatuses.Mobilized, ct);
        var demobilized = await live.CountAsync(r => r.ServiceStatus == ServiceStatuses.Demobilized, ct);
        var since = time.GetUtcNow().AddDays(-7);
        var ids = access.Records(s).Select(r => r.Id);
        var changes = await db.MilitaryChanges.AsNoTracking().Where(c => c.At >= since && ids.Contains(c.RecordId))
            .GroupBy(c => c.Kind).Select(g => new MilitaryKindCountDto(g.Key, g.Count())).ToListAsync(ct);
        var details = changes.Where(c => c.Kind is MilitaryChangeKinds.StatusChanged or MilitaryChangeKinds.ReservationChanged or MilitaryChangeKinds.DeferralChanged or MilitaryChangeKinds.Updated).Sum(c => c.Count);
        // Плитки — агрегати без окремого запису: entity_id — нульовий UUID («список, без одного об'єкта»), область — у details.
        await accessLog.RecordMany("military_summary", [Guid.Empty], AccessActions.View, $"scope={(s.MilitaryRead.Unrestricted ? "all" : "departments")}", ct);
        return new MilitarySummaryDto(liable, reserved, total == 0 ? 0 : Math.Round(reserved * 100m / total, 1), soon, mobilized, demobilized, details, changes.OrderBy(c => c.Kind).ToList(),
            await LastRun(CheckJobs.MilitaryDeadlines, ct), await LastRun(CheckJobs.DataCheckMilitary, ct), total, deferred);
    }

    public async Task<MilitaryRecordPage> Records(
        string? q, string? status, string? service, bool? reserved, bool? deferred, int? dueWithin, Guid? departmentId, string? cursor, int limit, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var today = Kyiv.Today(time);
        var query = access.Records(s).Where(r => r.RemovedFromSourceAt == null);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var hits = (await people.Search(q.Trim(), 50, ct)).Select(h => h.PersonId).ToList();
            // Ліміт пошуку — 50 осіб на всю компанію: для обмеженої області шукаємо ще й у ній, інакше люди з поширеним прізвищем випадають.
            if (!s.MilitaryRead.Unrestricted)
                hits = hits.Union((await people.SearchInDepartments(q.Trim(), s.MilitaryRead.DepartmentIds, today, 50, ct)).Select(h => h.PersonId)).ToList();
            query = query.Where(r => hits.Contains(r.PersonId));
        }
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(r => r.RegistrationStatus == status);
        if (!string.IsNullOrWhiteSpace(service)) query = query.Where(r => r.ServiceStatus == service);
        if (reserved is { } res) query = query.Where(r => r.Reserved == res);
        if (deferred is { } def) query = query.Where(r => def == (r.Deferred && (r.DeferredUntil == null || r.DeferredUntil >= today)));
        if (dueWithin is { } days) { var to = today.AddDays(Math.Clamp(days, 0, 366)); query = query.Where(r => r.Reserved && r.ReservedUntil != null && r.ReservedUntil <= to); }
        if (departmentId is { } dep) query = query.Where(r => r.DepartmentId == dep);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            if (!Guid.TryParse(cursor, out var after)) throw new AppException("bad_cursor", "Невірний курсор.", 400);
            query = query.Where(r => r.Id.CompareTo(after) > 0);
        }
        limit = Math.Clamp(limit, 1, MaxLimit);
        var rows = await query.AsNoTracking().OrderBy(r => r.Id).Take(limit + 1).ToListAsync(ct);
        var next = rows.Count > limit ? rows[limit - 1].Id.ToString() : null;
        rows = rows.Take(limit).ToList();
        var items = await Items(rows, today, ct);
        // Один запит — рядок на кожен показаний запис (хто кого бачив) з кодами фільтра й кількістю; пошуковий текст не пишемо (це ПІБ).
        var filter = $"q={(string.IsNullOrWhiteSpace(q) ? "-" : "set")};status={status ?? "-"};service={service ?? "-"};reserved={reserved?.ToString().ToLowerInvariant() ?? "-"};"
                     + $"deferred={deferred?.ToString().ToLowerInvariant() ?? "-"};dueWithin={dueWithin?.ToString() ?? "-"};departmentId={departmentId?.ToString() ?? "-"};cursor={(cursor is null ? "-" : "set")};count={rows.Count}";
        await accessLog.RecordMany("military_record_list", rows.Count == 0 ? [Guid.Empty] : rows.Select(r => r.Id).ToList(), AccessActions.View, filter, ct);
        return new MilitaryRecordPage(items, next);
    }

    public async Task<MilitaryRecordCardDto> Card(Guid id, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var r = await access.Records(s).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw ControlAccess.RecordNotFound();
        // Fail-closed: рядок журналу зберігається до читання й розшифрування даних. Збій журналу дає 503 access_log_unavailable без даних.
        await accessLog.Record("military_record", id, AccessActions.View, ct);
        var today = Kyiv.Today(time);
        var item = (await Items([r], today, ct))[0];
        var changes = await db.MilitaryChanges.AsNoTracking().Where(c => c.RecordId == id).OrderByDescending(c => c.Id).Take(50).ToListAsync(ct);
        var tasks = await access.MilitaryTasks(s).AsNoTracking().Where(t => t.MilitaryRecordId == id).OrderByDescending(t => t.FirstSeenOn).Take(20).ToListAsync(ct);
        var taskItems = await TaskItems(tasks, s.Me, ct);
        return new MilitaryRecordCardDto(item, r.ReservedFrom, r.MobilizedOn, r.DemobilizedOn, crypto.UnprotectField(r.Id, MilitaryFields.Tcc, r.Tcc),
            crypto.UnprotectField(r.Id, MilitaryFields.ReservationRef, r.ReservationRef), r.Source, changes.Select(c => Change(c, item.PersonName)).ToList(), taskItems);
    }

    public async Task<MilitaryChangePage> Changes(DateOnly? from, DateOnly? to, string? kind, string? cursor, int limit, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        var ids = access.Records(s).Select(r => r.Id);
        var q = db.MilitaryChanges.AsNoTracking().Where(c => ids.Contains(c.RecordId));
        if (from is { } f) { var start = Kyiv.StartOf(f); q = q.Where(c => c.At >= start); }
        if (to is { } t) { var end = Kyiv.StartOf(t.AddDays(1)); q = q.Where(c => c.At < end); }
        if (!string.IsNullOrWhiteSpace(kind)) q = q.Where(c => c.Kind == kind);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            if (!Guid.TryParse(cursor, out var before)) throw new AppException("bad_cursor", "Невірний курсор.", 400);
            q = q.Where(c => c.Id.CompareTo(before) < 0);
        }
        limit = Math.Clamp(limit, 1, MaxLimit);
        var rows = await q.OrderByDescending(c => c.Id).Take(limit + 1).ToListAsync(ct);
        var next = rows.Count > limit ? rows[limit - 1].Id.ToString() : null;
        rows = rows.Take(limit).ToList();
        var recordIds = rows.Select(c => c.RecordId).ToList();
        var persons = (await db.MilitaryRecords.AsNoTracking().Where(r => recordIds.Contains(r.Id)).Select(r => new { r.Id, r.PersonId }).ToListAsync(ct)).ToDictionary(r => r.Id, r => r.PersonId);
        var cards = (await people.GetCards(persons.Values.Distinct().ToList(), ct)).ToDictionary(c => c.PersonId);
        var items = rows.Select(c => Change(c, persons.TryGetValue(c.RecordId, out var p) && cards.TryGetValue(p, out var card) ? card.FullName : null)).ToList();
        var filter = $"from={from?.ToString("yyyy-MM-dd") ?? "-"};to={to?.ToString("yyyy-MM-dd") ?? "-"};kind={kind ?? "-"};cursor={(cursor is null ? "-" : "set")};count={rows.Count}";
        await accessLog.RecordMany("military_change_list", rows.Count == 0 ? [Guid.Empty] : recordIds.Distinct().ToList(), AccessActions.View, filter, ct);
        return new MilitaryChangePage(items, next);
    }

    /// <summary>Журнал імпортів: лише з областю «все» (як сам імпорт) — помилки містять ext_ref рядків будь-якого джерела; перегляд — в access_log.</summary>
    public async Task<MilitaryImportPage> Imports(CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!s.MilitaryImport.Unrestricted) throw new ForbiddenException("Журнал імпортів — повні знімки джерел: потрібна область «вся компанія».");
        var rows = await db.MilitaryImports.AsNoTracking().OrderByDescending(i => i.StartedAt).Take(50).ToListAsync(ct);
        var users = (await directory.GetUsers(rows.Where(r => r.ByUserId != null).Select(r => r.ByUserId!.Value).Distinct().ToList(), ct)).ToDictionary(u => u.UserId);
        await accessLog.RecordMany("military_import", rows.Count == 0 ? [Guid.Empty] : rows.Select(r => r.Id).ToList(), AccessActions.View, $"count={rows.Count}", ct);
        return new MilitaryImportPage(rows.Select(i => new MilitaryImportItemDto(i.Id, i.Adapter, i.Source, i.StartedAt, i.FinishedAt, i.ByUserId,
            i.ByUserId is { } u && users.TryGetValue(u, out var user) ? user.Name : null, i.DryRun, i.Created, i.Updated, i.Removed, i.Rejected, Errors(i.ErrorsJson))).ToList());
    }

    /// <summary>Ручний адаптер: файл <c>.xlsx</c> чи <c>.json</c>. Знімок повний, тож імпорт доступний лише з областю «все».</summary>
    public async Task<MilitaryImportReport> Import(Stream file, string fileName, string? source, bool dryRun, bool confirmDeletes, CancellationToken ct)
    {
        var s = await access.Scopes(ct);
        if (!s.MilitaryImport.Unrestricted) throw new ForbiddenException("Імпорт — повний знімок джерела: потрібна область «вся компанія».");
        source = string.IsNullOrWhiteSpace(source) ? MilitarySourceSettings.Source(configuration) : source.Trim();
        if (!SourcePattern().IsMatch(source)) throw new AppException("military_import_bad_source", "Джерело має вигляд file:<код> (латиниця, цифри, дефіс).", 400);
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var batch = extension switch
        {
            ".xlsx" => MilitaryFiles.ReadXlsx(file),
            ".json" => MilitaryFiles.ReadJson(file),
            _ => throw new AppException("military_import_bad_file", "Очікується файл .xlsx чи .json.", 400)
        };
        var report = await applier.Apply(MilitaryAdapters.File, source, batch, new MilitaryApplyOptions(dryRun, confirmDeletes, s.Me), ct);
        // Застосований імпорт — рядок з id запису military_import. Пробний запуск і масове зняття без підтвердження нічого не зберегли (id
        // відкочено): окремий тип military_import_attempt з нульовим UUID і причиною в details, щоб id-привид не вказував на неіснуючий запис.
        var committed = !report.DryRun && (!report.ConfirmationRequired || confirmDeletes);
        if (committed) await accessLog.RecordMany("military_import", [report.ImportId], AccessActions.Import, $"source={source};rows={batch.Rows.Count}", ct);
        else await accessLog.RecordMany("military_import_attempt", [Guid.Empty], AccessActions.Import,
            $"source={source};rows={batch.Rows.Count};{(report.DryRun ? "dry_run" : "confirmation_required")}", ct);
        return report;
    }

    // ---- Спільне ----

    private async Task<HrControlRunInfoDto?> LastRun(string job, CancellationToken ct) =>
        await db.CheckRuns.AsNoTracking().Where(r => r.Job == job && r.FinishedAt != null).OrderByDescending(r => r.StartedAt)
            .Select(r => new HrControlRunInfoDto(r.Job, r.StartedAt, r.FinishedAt, r.Found, r.Opened, r.Closed, r.Failed, r.ErrorCode, r.Manual)).FirstOrDefaultAsync(ct);

    private async Task<IReadOnlyList<MilitaryRecordItemDto>> Items(IReadOnlyList<MilitaryRecord> rows, DateOnly today, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var refs = ids.Select(i => $"hradmin.military_record:{i}").ToList();
        var deadlines = (await db.Deadlines.AsNoTracking().Where(d => refs.Contains(d.SourceRef) && (d.Status == DeadlineStatuses.Active || d.Status == DeadlineStatuses.Expired)).ToListAsync(ct))
            .GroupBy(d => d.SourceRef).ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.DueOn).First());
        var deadlineIds = deadlines.Values.Select(d => d.Id).ToList();
        var steps = (await db.DeadlineSteps.AsNoTracking().Where(x => deadlineIds.Contains(x.DeadlineId)).ToListAsync(ct)).ToLookup(x => x.DeadlineId);
        var tasks = (await db.ControlTasks.AsNoTracking().Where(t => t.Kind == ControlTaskKinds.Reservation && t.MilitaryRecordId != null && ids.Contains(t.MilitaryRecordId.Value))
            .OrderByDescending(t => t.FirstSeenOn).ToListAsync(ct)).GroupBy(t => t.MilitaryRecordId!.Value).ToDictionary(g => g.Key, g => g.First());
        var cards = (await people.GetCards(rows.Select(r => r.PersonId).Distinct().ToList(), ct)).ToDictionary(c => c.PersonId);
        var departments = await facts.GetDepartmentNames(rows.Where(r => r.DepartmentId != null).Select(r => r.DepartmentId!.Value).Distinct().ToList(), ct);
        return rows.Select(r =>
        {
            cards.TryGetValue(r.PersonId, out var card);
            deadlines.TryGetValue($"hradmin.military_record:{r.Id}", out var deadline);
            tasks.TryGetValue(r.Id, out var task);
            return new MilitaryRecordItemDto(r.Id, r.PersonId, card?.FullName, card?.PositionName, r.DepartmentId, r.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null,
                r.RegistrationStatus, r.ServiceStatus, r.Reserved, r.ReservedUntil, r.ReservedUntil is { } until ? until.DayNumber - today.DayNumber : null, !r.IsLive,
                deadline is null ? [] : steps[deadline.Id].OrderByDescending(x => x.ThresholdDays).Select(x => new MilitaryStepDto(x.ThresholdDays, x.Status, x.Audiences, x.At)).ToList(),
                task?.Id, task?.Stage, r.Deferred, r.DeferredUntil);
        }).ToList();
    }

    private async Task<IReadOnlyList<HrControlTaskItemDto>> TaskItems(IReadOnlyList<ControlTask> tasks, Guid me, CancellationToken ct)
    {
        var departments = await facts.GetDepartmentNames(tasks.Where(t => t.DepartmentId != null).Select(t => t.DepartmentId!.Value).Distinct().ToList(), ct);
        return tasks.Select(t => new HrControlTaskItemDto(t.Id, t.Area, t.Kind, ControlTaskKinds.Name(t.Kind), t.Status, t.Stage, t.Resolution, t.DepartmentId,
            t.DepartmentId is { } d ? departments.GetValueOrDefault(d) : null, t.PersonId, null, null, t.DueOn, t.FirstSeenOn, t.LastSeenOn, t.AssigneeUserId, null, t.AssigneeUserId == me)).ToList();
    }

    private MilitaryChangeDto Change(MilitaryChange c, string? personName) =>
        new(c.Id, c.RecordId, personName, c.At, c.Kind, c.Fields, crypto.UnprotectChange(c.Id, c.Values));

    private static IReadOnlyList<MilitaryError> Errors(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<JsonElement>>(json)?.Select(e => new MilitaryError(
                e.TryGetProperty("row", out var r) ? r.GetInt32() : 0, e.TryGetProperty("extRef", out var x) ? x.GetString() ?? "" : "",
                e.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "")).ToList() ?? [];
        }
        catch (JsonException) { return []; }
    }
}
