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
    DevelopmentDbContext db, LearningAccess access, LmsBatchApplier applier, ILmsGateway gateway, LearningPeople people, CursorProtector cursors, IAccessLog accessLog,
    IFeatureToggles toggles, IEmploymentFacts facts, IConfiguration configuration, TimeProvider time)
{
    private sealed record Cursor(DateTimeOffset At, Guid Id);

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
        else await accessLog.RecordMany("lms_import_attempt", [Guid.Empty], AccessActions.Import, report.DryRun ? "dry_run" : "confirmation_required", ct);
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
        new(e.Id, e.Adapter, e.Source, e.Kind, e.StartedAt, e.FinishedAt, e.DryRun, e.Created, e.Updated, e.Archived, e.Restored, e.Rejected);

    // ---- Запис на курс (manual) ----

    public async Task<(byte[] Content, string Name)> PendingExport(string? kind, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var unenrol = kind == "unenrol";
        var status = unenrol ? EnrolStatuses.UnenrolPending : EnrolStatuses.Pending;
        var source = LmsAdapters.Source(configuration);
        var rows = await db.Assignments.AsNoTracking().Where(a => a.LmsEnrolStatus == status)
            .Join(db.Courses, a => a.CourseId, c => c.Id, (a, c) => new { a, c.Title, c.ExtRef }).OrderBy(x => x.a.DueOn).ThenBy(x => x.a.Id).Take(10_000).ToListAsync(ct);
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
        var exchange = new LmsExchange(gateway.Name, source, ExchangeKinds.ExportPending, now, access.Me, false);
        exchange.Finish(now, rows.Count, 0, 0, 0, 0, []);
        db.Exchanges.Add(exchange);
        await db.SaveChangesAsync(ct);
        await accessLog.RecordMany("learning_pending_export", [Guid.Empty], AccessActions.Export, $"count={rows.Count};kind={(unenrol ? "unenrol" : "enrol")}", ct);
        return (ms.ToArray(), $"lms-{(unenrol ? "unenrol" : "enrol")}-{Kyiv.Today(time):yyyy-MM-dd}.xlsx");
    }

    public async Task<int> MarkDone(LearningMarkDoneBody body, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var unenrol = body.Kind == "unenrol";
        var status = unenrol ? EnrolStatuses.UnenrolPending : EnrolStatuses.Pending;
        var q = db.Assignments.Where(a => a.LmsEnrolStatus == status);
        if (body.Ids is { Count: > 0 } ids) q = q.Where(a => ids.Contains(a.Id));
        var rows = await q.OrderBy(a => a.Id).Take(10_000).ToListAsync(ct);
        foreach (var a in rows)
        {
            if (unenrol) a.Unenrolled();
            else a.Enrolled();
            db.Touch(a);
        }
        var now = time.GetUtcNow();
        var exchange = new LmsExchange(gateway.Name, LmsAdapters.Source(configuration), ExchangeKinds.MarkEnrolled, now, access.Me, false);
        exchange.Finish(now, 0, rows.Count, 0, 0, 0, []);
        db.Exchanges.Add(exchange);
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    // ---- Pull (заглушка, пізніше openLMS) ----

    /// <summary>Знімок каталогу й нові проходження через адаптер. Повертає звіт курсів (або null, якщо адаптер не тягне).</summary>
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
            report = await applier.Apply(gateway.Name, new LmsBatch(rows, null, []), new LmsApplyOptions(false, confirmArchive, by, ExchangeKinds.PullCourses), ct);
            if (report.ConfirmationRequired) await RecordConfirmation(gateway.Name, by, ct);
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

    /// <summary>Знімок вимагає підтвердження архівування: рядок журналу з кодом (вхідна дія <c>development.lms-attention</c> до підтвердження).</summary>
    private async Task RecordConfirmation(string adapter, Guid? by, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var e = new LmsExchange(adapter, LmsAdapters.Source(configuration), ExchangeKinds.PullCourses, now, by, false);
        e.Finish(now, 0, 0, 0, 0, 1, [new { sheet = LmsFiles.CoursesSheet, row = 0, code = "confirmation_required" }]);
        db.Exchanges.Add(e);
        await db.SaveChangesAsync(ct);
    }

    public async Task<LearningImportReportDto> PullNow(bool confirmArchive, CancellationToken ct)
    {
        await access.EnsureLmsAll(ct);
        var report = await Pull(confirmArchive, access.Me, ct) ?? throw new AppException("lms_pull_unsupported", "Адаптер LMS не підтримує синхронізацію: завантажте файл.", 409);
        return ToDto(report);
    }
}
