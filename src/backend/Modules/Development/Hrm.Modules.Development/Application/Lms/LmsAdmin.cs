using System.Text.Json;
using ClosedXML.Excel;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

/// <summary>Екран «LMS»: імпорт файлу, вивантаження «очікує запису», «Внесено в LMS», стан адаптера, журнал обмінів, ручний/фоновий pull.</summary>
internal sealed class LmsAdmin(
    DevelopmentDbContext db, LearningAccess access, LmsBatchApplier applier, LmsPuller puller, ILmsGateway gateway, LearningPeople people, CursorProtector cursors,
    IAccessLog accessLog, IFeatureToggles toggles, IEmploymentFacts facts, IConfiguration configuration, TimeProvider time)
{
    private sealed record Cursor(DateTimeOffset At, Guid Id);

    private sealed record PendingCursor(DateOnly? Due, Guid Id);

    /// <summary>Найбільше рядків в одному вивантаженні «очікує запису» (і в одному «Внесено в LMS»).</summary>
    public const int MaxPendingRows = 10_000;

    public const int MaxImportBytes = 10 * 1024 * 1024;

    public async Task<LearningImportReportDto> Import(Stream file, string fileName, string? dataset, bool dryRun, bool confirmArchive, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var today = Kyiv.Today(time);
        var batch = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".xlsx" => LmsFiles.ReadXlsx(file, today),
            ".csv" => LmsFiles.ReadCsv(file, dataset ?? "", today),
            _ => throw new AppException("lms_import_bad_file", "Очікується файл .xlsx чи .csv.", 400)
        };
        var report = await applier.Apply(LmsAdapters.Manual, batch, new LmsApplyOptions(dryRun, confirmArchive, access.Me, ExchangeKinds.Import), ct);
        var committed = !report.DryRun && !report.ConfirmationRequired;
        if (committed) await accessLog.RecordMany("lms_import", [report.ExchangeId], AccessActions.Import, $"courses={batch.Courses?.Count ?? 0};completions={batch.Completions?.Count ?? 0}", ct);
        else await accessLog.RecordMany("lms_import_attempt", [report.ExchangeId], AccessActions.Import, report.DryRun ? "dry_run" : "confirmation_required", ct);
        return ToDto(report);
    }

    public static LearningImportReportDto ToDto(LmsApplyReport r) =>
        new(r.ExchangeId, r.Source, r.Adapter, r.DryRun, r.Created, r.Updated, r.Archived, r.Restored, r.Rejected, r.Unchanged, r.ConfirmationRequired,
            r.Errors.Select(e => new LearningRowErrorDto(e.Sheet, e.Row, e.Code)).ToList());

    public async Task<LearningLmsStatusDto> Status(CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var counts = await db.Assignments.AsNoTracking().Where(a => a.LmsEnrolStatus == EnrolStatuses.Pending || a.LmsEnrolStatus == EnrolStatuses.Failed
                                                                   || a.LmsEnrolStatus == EnrolStatuses.NoLearner || a.LmsEnrolStatus == EnrolStatuses.UnenrolPending)
            .GroupBy(a => a.LmsEnrolStatus).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        int Count(string s) => counts.FirstOrDefault(c => c.Key == s)?.N ?? 0;
        var recent = await db.Exchanges.AsNoTracking().OrderByDescending(e => e.StartedAt).Take(10).ToListAsync(ct);
        var cap = gateway.Capabilities;
        return new LearningLmsStatusDto(gateway.Name, cap.PullCourses, cap.PullCompletions, cap.Enrol, await toggles.IsEnabled(DevelopmentFeatureKeys.LmsSync, ct),
            Count(EnrolStatuses.Pending), Count(EnrolStatuses.Failed), Count(EnrolStatuses.NoLearner), Count(EnrolStatuses.UnenrolPending), recent.Select(Dto).ToList());
    }

    public async Task<LearningExchangePageDto> Exchanges(string? cursor, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var q = db.Exchanges.AsNoTracking().AsQueryable();
        if (cursors.Unprotect<Cursor>(cursor) is { } cur)
            q = q.Where(e => e.StartedAt < cur.At || (e.StartedAt == cur.At && e.Id.CompareTo(cur.Id) < 0));
        var rows = await q.OrderByDescending(e => e.StartedAt).ThenByDescending(e => e.Id).Take(51).ToListAsync(ct);
        var items = rows.Take(50).Select(Dto).ToList();
        return new LearningExchangePageDto(items, rows.Count > 50 ? cursors.Protect(new Cursor(rows[49].StartedAt, rows[49].Id)) : null);
    }

    private static LearningExchangeDto Dto(LmsExchange e) =>
        new(e.Id, e.Adapter, e.Source, e.Kind, e.StartedAt, e.FinishedAt, e.DryRun, e.Created, e.Updated, e.Archived, e.Restored, e.Rejected, e.Status);

    // ---- Запис на курс (manual) ----

    /// <summary>
    /// Список «очікує запису» (чи «зняти з курсу») для вибору рядків на екрані: id призначення, курс, особа, підрозділ, дедлайн. Ключа учня немає (він лише у
    /// файлі). Лише область «все»; кожен перегляд — запис у журналі доступу.
    /// </summary>
    public async Task<LearningPendingEnrolmentPageDto> Pending(string? kind, string? cursor, int? limit, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var status = Kind(kind) == "unenrol" ? EnrolStatuses.UnenrolPending : EnrolStatuses.Pending;
        var take = Math.Clamp(limit ?? 50, 1, 200);
        var q = db.Assignments.AsNoTracking().Where(a => a.LmsEnrolStatus == status);
        var total = await q.CountAsync(ct);
        if (cursors.Unprotect<PendingCursor>(cursor) is { } cur)
            q = cur.Due is null
                ? q.Where(a => a.DueOn == null && a.Id.CompareTo(cur.Id) > 0)
                : q.Where(a => a.DueOn == null || a.DueOn > cur.Due || (a.DueOn == cur.Due && a.Id.CompareTo(cur.Id) > 0));
        var rows = await q.OrderBy(a => a.DueOn).ThenBy(a => a.Id).Take(take + 1)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a.Id, a.PersonId, a.DepartmentId, a.DueOn, a.CourseId, c.Title, c.ExtRef }).ToListAsync(ct);
        var page = rows.Take(take).ToList();
        var cards = await people.Cards(page.Select(r => r.PersonId), ct);
        var depts = await facts.GetDepartmentNames(page.Select(r => r.DepartmentId).Distinct().ToList(), ct);
        if (page.Count > 0)
            await accessLog.RecordMany("learning_pending_view", [Guid.Empty], AccessActions.View, $"count={page.Count};kind={(status == EnrolStatuses.Pending ? "enrol" : "unenrol")}", ct);
        var items = page.Select(r => new LearningPendingEnrolmentDto(r.Id, r.CourseId, r.Title, r.ExtRef, r.PersonId, cards.TryGetValue(r.PersonId, out var c) ? c.FullName : "—",
            depts.GetValueOrDefault(r.DepartmentId), r.DueOn)).ToList();
        var last = page.Count > 0 ? page[^1] : null;
        return new LearningPendingEnrolmentPageDto(items, rows.Count > take && last is not null ? cursors.Protect(new PendingCursor(last.DueOn, last.Id)) : null, total);
    }

    private static string Kind(string? kind) => kind?.Trim().ToLowerInvariant() == "unenrol" ? "unenrol" : "enrol";

    /// <summary>
    /// Вивантаження «очікує запису» (<c>.xlsx</c>). Обмін <c>export_pending</c>/<c>export_unenrol</c> запам'ятовує id призначень у файлі: «Внесено в LMS» за
    /// цим обміном позначає саме їх, а не записи, що з'явилися після вивантаження. Id обміну — у заголовку <c>X-Lms-Exchange-Id</c> і в журналі обмінів.
    /// </summary>
    public async Task<(byte[] Content, string Name, Guid ExchangeId)> PendingExport(string? kind, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var unenrol = Kind(kind) == "unenrol";
        var status = unenrol ? EnrolStatuses.UnenrolPending : EnrolStatuses.Pending;
        var source = LmsAdapters.Source(configuration);
        var rows = await db.Assignments.AsNoTracking().Where(a => a.LmsEnrolStatus == status)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c.Title, c.ExtRef }).OrderBy(x => x.a.DueOn).ThenBy(x => x.a.Id).Take(MaxPendingRows).ToListAsync(ct);
        var personIds = rows.Select(r => r.a.PersonId).Distinct().ToList();
        var keys = await people.LearnerKeys(personIds, ct);
        var cards = await people.Cards(personIds, ct);
        var depts = await facts.GetDepartmentNames(rows.Select(r => r.a.DepartmentId).Distinct().ToList(), ct);
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("pending");
        string[] headers = ["ID призначення", "Курс (код)", "Курс", "Ключ учня", "ПІБ", "Підрозділ", "Дедлайн"];
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).Value = headers[i];
        var r0 = 2;
        foreach (var r in rows)
        {
            ws.Cell(r0, 1).Value = r.a.Id.ToString();
            ws.Cell(r0, 2).Value = r.ExtRef ?? "";
            ws.Cell(r0, 3).Value = r.Title;
            ws.Cell(r0, 4).Value = keys.GetValueOrDefault(r.a.PersonId) ?? "";
            ws.Cell(r0, 5).Value = cards.TryGetValue(r.a.PersonId, out var c) ? c.FullName : "—";
            ws.Cell(r0, 6).Value = depts.GetValueOrDefault(r.a.DepartmentId) ?? "";
            ws.Cell(r0, 7).Value = r.a.DueOn?.ToString("dd.MM.yyyy") ?? "";
            r0++;
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        var now = time.GetUtcNow();
        var exchange = new LmsExchange(gateway.Name, source, unenrol ? ExchangeKinds.ExportUnenrol : ExchangeKinds.ExportPending, now, access.Me, false);
        exchange.Finish(now, rows.Count, 0, 0, 0, 0, []);
        exchange.SetAssignments(rows.Select(r => r.a.Id));
        db.Exchanges.Add(exchange);
        await db.SaveChangesAsync(ct);
        await accessLog.RecordMany("learning_pending_export", [Guid.Empty], AccessActions.Export, $"count={rows.Count};kind={(unenrol ? "unenrol" : "enrol")}", ct);
        return (ms.ToArray(), $"lms-{(unenrol ? "unenrol" : "enrol")}-{Kyiv.Today(time):yyyy-MM-dd}.xlsx", exchange.Id);
    }

    /// <summary>
    /// «Внесено в LMS»: або рядки вивантаження (<c>exchangeId</c> обміну <c>export_pending</c>/<c>export_unenrol</c>; новіші записи не зачіпаються), або явно
    /// вибрані <c>ids</c>. Без жодного з них — 400 <c>mark_done_selection_required</c> (раніше позначалися всі очікувані, разом із новішими за файл).
    /// Позначаються лише ті, що досі чекають запису (повтор нічого не змінює).
    /// </summary>
    public async Task<int> MarkDone(LearningMarkDoneBody body, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        bool unenrol;
        IReadOnlyCollection<Guid> ids;
        if (body.ExchangeId is { } exchangeId)
        {
            var export = await db.Exchanges.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exchangeId && (e.Kind == ExchangeKinds.ExportPending || e.Kind == ExchangeKinds.ExportUnenrol), ct)
                         ?? throw new NotFoundException("exchange_not_found", "Вивантаження не знайдено.");
            unenrol = export.Kind == ExchangeKinds.ExportUnenrol;
            ids = export.AssignmentIds ?? [];
            if (body.Ids is { Count: > 0 } subset) ids = ids.Intersect(subset).ToList();
        }
        else if (body.Ids is { Count: > 0 } explicitIds)
        {
            if (explicitIds.Count > MaxPendingRows) throw new AppException("mark_done_too_many", $"Не більше {MaxPendingRows} записів за раз.");
            unenrol = Kind(body.Kind) == "unenrol";
            ids = explicitIds.Distinct().ToList();
        }
        else throw new AppException("mark_done_selection_required", "Оберіть записи або вкажіть вивантаження, яке внесено в LMS.");

        var status = unenrol ? EnrolStatuses.UnenrolPending : EnrolStatuses.Pending;
        var rows = new List<Assignment>();
        foreach (var chunk in ids.Chunk(1000))
            rows.AddRange(await db.Assignments.Where(a => a.LmsEnrolStatus == status && chunk.Contains(a.Id)).ToListAsync(ct));
        foreach (var a in rows)
        {
            if (unenrol) a.Unenrolled();
            else a.Enrolled();
            db.Touch(a);
        }
        var now = time.GetUtcNow();
        var exchange = new LmsExchange(gateway.Name, LmsAdapters.Source(configuration), ExchangeKinds.MarkEnrolled, now, access.Me, false);
        exchange.Finish(now, 0, rows.Count, 0, 0, 0, []);
        exchange.SetAssignments(rows.Select(a => a.Id));
        db.Exchanges.Add(exchange);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    public async Task<LearningImportReportDto> PullNow(bool confirmArchive, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var report = await puller.Pull(confirmArchive, access.Me, ct) ?? throw new AppException("lms_pull_unsupported", "Адаптер LMS не підтримує синхронізацію: завантажте файл.", 409);
        return ToDto(report);
    }
}

/// <summary>
/// Pull через адаптер (заглушка, пізніше openLMS): знімок каталогу й нові проходження. Без залежностей веб-хоста (курсори, поточний користувач), тому працює
/// й у Worker, і в Migrator (сід Local). Раніше <c>RunLmsPull</c> брав <see cref="LmsAdmin"/>, якому потрібен <c>IDataProtectionProvider</c> — у Worker і
/// Migrator його немає, тож знімок падав з <c>InvalidOperationException</c> (TDD, «Зміни після рев'ю», a).
/// </summary>
internal sealed class LmsPuller(DevelopmentDbContext db, LmsBatchApplier applier, ILmsGateway gateway, TimeProvider time)
{
    /// <summary>Повертає звіт курсів (або проходжень, якщо курсів адаптер не тягне); null — адаптер нічого не тягне.</summary>
    public async Task<LmsApplyReport?> Pull(bool confirmArchive, Guid? by, CancellationToken ct)
    {
        var cap = gateway.Capabilities;
        if (!cap.PullCourses && !cap.PullCompletions) return null;
        LmsApplyReport? report = null;
        if (cap.PullCourses)
        {
            var rows = new List<LmsCourseRow>();
            string? cursor = null;
            var n = 0;
            do
            {
                var page = await gateway.ListCourses(cursor, ct);
                foreach (var c in page.Items)
                    rows.Add(new LmsCourseRow(++n, c.ExtRef, c.Title, c.Direction ?? CourseDirections.Other, c.Format, c.Direction is not null, c.Hours, c.Url, c.Active));
                cursor = page.NextCursor;
            } while (cursor is not null);
            // Застосування знімка, що чекає підтвердження, пише обмін зі статусом «refused» (вхідна дія development.lms-attention).
            report = await applier.Apply(gateway.Name, new LmsBatch(rows, null, []), new LmsApplyOptions(false, confirmArchive, by, ExchangeKinds.PullCourses), ct);
        }
        if (cap.PullCompletions && report is not { ConfirmationRequired: true })
        {
            var since = await db.Exchanges.AsNoTracking().Where(e => e.Kind == ExchangeKinds.PullCompletions && e.Watermark != null).OrderByDescending(e => e.StartedAt)
                .Select(e => e.Watermark).FirstOrDefaultAsync(ct) ?? DateTimeOffset.MinValue;
            var started = time.GetUtcNow();
            var rows = new List<LmsCompletionRow>();
            string? cursor = null;
            var n = 0;
            do
            {
                var page = await gateway.ListCompletions(since, cursor, ct);
                foreach (var c in page.Items) rows.Add(new LmsCompletionRow(++n, c.CourseExtRef, c.LearnerKey, c.CompletedOn, c.Score, c.Hours));
                cursor = page.NextCursor;
            } while (cursor is not null);
            var done = await applier.Apply(gateway.Name, new LmsBatch(null, rows, []), new LmsApplyOptions(false, false, by, ExchangeKinds.PullCompletions), ct);
            await SetWatermark(done.ExchangeId, started, ct);
            report ??= done;
        }
        return report;
    }

    private async Task SetWatermark(Guid exchangeId, DateTimeOffset at, CancellationToken ct)
    {
        var e = await db.Exchanges.FirstOrDefaultAsync(x => x.Id == exchangeId, ct);
        if (e is null) return;
        e.Finish(e.FinishedAt ?? at, e.Created, e.Updated, e.Archived, e.Restored, e.Rejected, JsonSerializer.Deserialize<List<JsonElement>>(e.ErrorsJson) is { } errs ? errs.Select(x => (object)x) : [], at);
        await db.SaveChangesAsync(ct);
    }
}
