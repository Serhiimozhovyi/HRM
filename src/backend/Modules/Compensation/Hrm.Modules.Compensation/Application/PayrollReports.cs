using System.Text.Json;
using Hrm.Modules.AiTasks.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Compensation.Contracts;
using Hrm.Modules.Compensation.Domain;
using Hrm.Modules.Compensation.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hrm.Modules.Compensation.Application;

/// <summary>Цифри звіту: найбільші відхилення підрозділів і посад підприємства з уже прихованими малими групами. Те саме бачать люди й отримує AI.</summary>
internal static class PayrollFigures
{
    public const int MaxRows = 30;
    public const string TotalRef = "t";

    public static PayrollFiguresDto? Of(PayrollView view, Guid enterprise)
    {
        var node = PayrollNodes.Enterprise(enterprise);
        if (view.Row(node) is not { } total) return null;
        var (departments, hiddenDepartments) = Top(view.Rows(view.TableOf(node)), "d");
        var (positions, hiddenPositions) = Top(view.Rows(PayrollTree.PositionsOf(enterprise)), "p");
        return new PayrollFiguresDto(PayrollMonths.Format(view.Month), total.Label, view.MinGroup, view.Tree.HasSnapshot, view.Tree.HasPrevious, view.TestData.Contains(enterprise),
            new PayrollFigureDto(TotalRef, total), departments, positions, hiddenDepartments, hiddenPositions);
    }

    private static (List<PayrollFigureDto> Rows, int Hidden) Top(IReadOnlyList<PayrollRowDto> rows, string prefix)
    {
        var shown = rows.Where(r => !r.Suppressed).OrderByDescending(r => Math.Abs(r.Deviation ?? 0)).ThenBy(r => r.Label, StringComparer.CurrentCulture).Take(MaxRows)
            .Select((r, i) => new PayrollFigureDto($"{prefix}{i + 1:00}", r)).ToList();
        return (shown, rows.Count(r => r.Suppressed));
    }

    public static PayrollFiguresDto Read(string json) => JsonSerializer.Deserialize<PayrollFiguresDto>(json, JsonSerializerOptions.Web)!;
    public static string Write(PayrollFiguresDto figures) => JsonSerializer.Serialize(figures, JsonSerializerOptions.Web);
}

/// <summary>Побудова чернеток звіту й постановка AI-аналізу: нічна джоба <c>comp-payroll-report</c> і кнопка C&amp;B.</summary>
internal sealed class PayrollReportBuilder(
    CompensationDbContext db, PayrollReader reader, IAiTaskQueue queue, IFeatureToggles toggles, TimeProvider time, ILogger<PayrollReportBuilder> log)
{
    public async Task<int> RunNightly(CancellationToken ct)
    {
        if (!await CompGate.PayrollIsOn(toggles, ct)) return 0;
        var latest = await reader.LatestComplete(Kyiv.MonthOf(Kyiv.Today(time)), ct);
        if (latest.Count == 0) return 0;
        var stamps = await reader.Stamps([.. latest.Values.Distinct()], ct);
        var built = 0;
        foreach (var month in latest.GroupBy(x => x.Value, x => x.Key))
        {
            var known = (await db.PayrollReports.AsNoTracking().Where(r => r.Month == month.Key).Select(r => new { r.EnterpriseId, r.DataStamp }).ToListAsync(ct))
                .Select(r => (r.EnterpriseId, r.DataStamp)).ToHashSet();
            var due = month.Where(e => !known.Contains((e, stamps[(month.Key, e)]))).ToList();
            if (due.Count == 0) continue;
            var view = await reader.Load(month.Key, ct);
            foreach (var enterprise in due)
            {
                try
                {
                    var report = await Build(view, enterprise, stamps[(month.Key, enterprise)], ct);
                    if (report is not null) built++;
                }
                catch (DbUpdateException ex)
                {
                    // Чернетку саме змінює C&B: решта підприємств будується далі, це — наступної ночі або кнопкою.
                    db.ChangeTracker.Clear();
                    log.LogWarning("Звіт ФОП: підприємство {EnterpriseId}, місяць {Month} пропущено ({Error})", enterprise, PayrollMonths.Format(month.Key), ex.GetType().Name);
                }
            }
        }
        await AnalyzePending(latest, ct);
        return built;
    }

    /// <summary>Чернетки останніх місяців без аналізу й без висновку людини, зокрема ті, для яких черга AI минулої ночі відмовила.</summary>
    private async Task AnalyzePending(IReadOnlyDictionary<Guid, DateOnly> latest, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var months = latest.Values.Distinct().ToList();
        var drafts = await db.PayrollReports.AsNoTracking().Where(r => months.Contains(r.Month) && r.Status == PayrollReportStatuses.Draft
            && r.AnalysisStatus == PayrollAnalysisStatuses.None && !r.SummaryEdited).Select(r => new { r.Id, r.EnterpriseId, r.Month }).ToListAsync(ct);
        foreach (var draft in drafts.Where(d => latest.GetValueOrDefault(d.EnterpriseId) == d.Month))
        {
            try
            {
                if (await db.PayrollReports.FirstOrDefaultAsync(r => r.Id == draft.Id && r.Status == PayrollReportStatuses.Draft, ct) is { } report) await Analyze(report, null, ct);
            }
            catch (Exception ex) when (ex is DbUpdateException or AppException)
            {
                log.LogWarning("Звіт ФОП {ReportId}: AI-аналіз не поставлено в чергу ({Error})", draft.Id, ex.GetType().Name);
            }
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Нова чернетка або нові цифри наявної. null — даних підприємства немає.</summary>
    public async Task<PayrollReport?> Build(PayrollView view, Guid enterprise, string stamp, CancellationToken ct)
    {
        if (PayrollFigures.Of(view, enterprise) is not { } figures) return null;
        var report = await db.PayrollReports.FirstOrDefaultAsync(r => r.Month == view.Month && r.EnterpriseId == enterprise && r.Status == PayrollReportStatuses.Draft, ct);
        if (report is null) db.PayrollReports.Add(report = new PayrollReport(view.Month, enterprise));
        report.Build(PayrollFigures.Write(figures), stamp, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return report;
    }

    /// <summary>Ставить AI-аналіз чернетки. Нічна побудова (без автора) за вимкненого AI мовчки лишає звіт людині; кнопка отримує відмову черги.</summary>
    public async Task<bool> Analyze(PayrollReport report, Guid? requestedBy, CancellationToken ct)
    {
        if (requestedBy is null && !(await toggles.IsEnabled(AiFeatureKeys.Tasks, ct) && await toggles.IsEnabled(CompensationFeatureKeys.PayrollAi, ct))) return false;
        // Немає чого пояснювати: усе підприємство — мала група.
        if (PayrollFigures.Read(report.Figures).Total.Row.Suppressed) return false;
        var input = new PayrollAnalysisInputRef(report.Id, PayrollAnalysisInputRef.BuildOf(report));
        var handle = await queue.Enqueue(new EnqueueAiTask(PayrollAnalysisTaskType.TypeKey, PayrollAnalysisTaskType.SubjectReport, report.Id, null,
            JsonSerializer.SerializeToNode(input, JsonSerializerOptions.Web)!, $"{PayrollAnalysisTaskType.TypeKey}:{report.Id:N}:{input.Build}", requestedBy), ct);
        report.AnalysisQueued(handle.TaskId);
        await db.SaveChangesAsync(ct);
        return true;
    }
}

/// <summary>
/// Місячний звіт ФОП: цифри, AI-аналіз, висновок C&amp;B і публікація. Чернетки — лише <c>comp.payroll.review</c>; опубліковані — і <c>comp.payroll.read</c>.
/// Чуже, чернетка для читача й неіснуюче — однаковий 404. Перегляд звіту пишеться в журнал доступу до відповіді.
/// </summary>
internal sealed class PayrollReportService(
    CompensationDbContext db, PayrollReader reader, PayrollReportBuilder builder, CompAccess access, IMetricFacts org, IAccessLog accessLog, TimeProvider time)
{
    public const string AccessEntity = "comp_payroll_report";

    private sealed record Rights(EnterpriseAccess Read, EnterpriseAccess Review)
    {
        public bool Sees(PayrollReport r) => Review.Allows(r.EnterpriseId) || (!r.IsDraft && Read.Allows(r.EnterpriseId));
    }

    public async Task<PayrollReportListDto> List(string? month, Guid? enterpriseId, CancellationToken ct)
    {
        var rights = await GetRights(ct);
        var query = db.PayrollReports.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(month)) { var m = Month(month); query = query.Where(r => r.Month == m); }
        if (enterpriseId is { } e) query = query.Where(r => r.EnterpriseId == e);
        bool readAll = rights.Read.All, reviewAll = rights.Review.All;
        List<Guid> read = [.. rights.Read.Ids], review = [.. rights.Review.Ids];
        var rows = await query
            .Where(r => reviewAll || review.Contains(r.EnterpriseId) || (r.Status == PayrollReportStatuses.Published && (readAll || read.Contains(r.EnterpriseId))))
            .OrderByDescending(r => r.Month).ThenByDescending(r => r.BuiltAt).ThenBy(r => r.Id).Take(200)
            .Select(r => new { r.Id, r.Month, r.EnterpriseId, r.Status, r.BuiltAt, r.DataStamp, r.AnalysisStatus, r.PublishedAt }).ToListAsync(ct);
        var stamps = await reader.Stamps([.. rows.Select(r => r.Month).Distinct()], ct);
        var names = await Names(ct);
        return new PayrollReportListDto(rows.Select(r => new PayrollReportListItemDto(r.Id, PayrollMonths.Format(r.Month), r.EnterpriseId, names.GetValueOrDefault(r.EnterpriseId) ?? "—",
            r.Status, r.BuiltAt, stamps.GetValueOrDefault((r.Month, r.EnterpriseId)) != r.DataStamp,
            rights.Review.Allows(r.EnterpriseId) ? r.AnalysisStatus : PayrollAnalysisStatuses.None, r.PublishedAt)).ToList());
    }

    public async Task<PayrollReportDto> Get(Guid id, CancellationToken ct)
    {
        var rights = await GetRights(ct);
        // З відстеженням: версія (xmin) — тіньова властивість.
        var report = await db.PayrollReports.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report is null || !rights.Sees(report)) throw NotFound();
        return await Dto(report, rights, ct);
    }

    /// <summary>Чернетка за нинішніми даними місяця: нова або оновлена наявна (висновок, який написала людина, лишається).</summary>
    public async Task<PayrollReportDto> Create(PayrollReportCreateRequest body, CancellationToken ct)
    {
        var rights = await GetRights(ct);
        var month = Month(body.Month);
        if (!rights.Review.Allows(body.EnterpriseId)) throw new NotFoundException(CompErrors.EnterpriseNotFound, "Підприємство не знайдено.");
        var stamps = await reader.Stamps([month], ct);
        var view = await reader.Load(month, ct);
        if (!view.Enterprises.ContainsKey(body.EnterpriseId)) throw new NotFoundException(CompErrors.EnterpriseNotFound, "Підприємство не знайдено.");
        if (!view.Budgeted.Contains(body.EnterpriseId) || !view.Accrued.Contains(body.EnterpriseId))
            throw new AppException(PayrollErrors.ReportNoData, "Для звіту потрібні і бюджет, і нарахування підприємства за цей місяць.", StatusCodes.Status409Conflict);
        PayrollReport? report;
        // Перше завантаження саме між відбитком і читанням: порожній відбиток, тобто звіт одразу застарілий.
        try { report = await builder.Build(view, body.EnterpriseId, stamps.GetValueOrDefault((month, body.EnterpriseId)) ?? "", ct); }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { throw Conflict(); }
        return await Dto(report!, rights, ct);
    }

    public Task<PayrollReportDto> Edit(Guid id, PayrollReportSummaryRequest body, CancellationToken ct) => Change(id, body.Version, r =>
    {
        var text = (body.Summary ?? "").Trim();
        if (text.Length > PayrollReport.SummaryMax)
            throw new AppException("validation", $"Висновок — до {PayrollReport.SummaryMax} символів.");
        r.Edit(text);
        return Task.CompletedTask;
    }, ct);

    public Task<PayrollReportDto> Analyze(Guid id, PayrollReportVersionRequest body, CancellationToken ct) => Change(id, body.Version, async r =>
    {
        if (r.AnalysisStatus == PayrollAnalysisStatuses.Queued) return;
        if (!await builder.Analyze(r, access.Me ?? Guid.Empty, ct))
            throw new AppException(PayrollErrors.ReportNoData, "Підприємство — мала група: цифри приховано, аналізувати нічого.", StatusCodes.Status409Conflict);
    }, ct);

    public Task<PayrollReportDto> Publish(Guid id, PayrollReportVersionRequest body, CancellationToken ct) => Change(id, body.Version, r =>
    {
        // Звіт перевіряє людина (BRD): без її висновку не публікується.
        if (r.Summary.Trim().Length == 0) throw new AppException(PayrollErrors.SummaryRequired, "Перед публікацією напишіть висновок.");
        r.Publish(access.Me, time.GetUtcNow());
        return Task.CompletedTask;
    }, ct);

    private async Task<PayrollReportDto> Change(Guid id, uint version, Func<PayrollReport, Task> change, CancellationToken ct)
    {
        var rights = await GetRights(ct);
        var report = await db.PayrollReports.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (report is null || !rights.Sees(report)) throw NotFound();
        if (!rights.Review.Allows(report.EnterpriseId)) throw new ForbiddenException();
        if (!report.IsDraft) throw new AppException(PayrollErrors.ReportPublished, "Опублікований звіт не змінюється: побудуйте нову чернетку.", StatusCodes.Status409Conflict);
        if (db.Entry(report).Property<uint>("xmin").CurrentValue != version) throw Conflict();
        try
        {
            await change(report);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { throw Conflict(); }
        return await Dto(report, rights, ct);
    }

    private async Task<PayrollReportDto> Dto(PayrollReport r, Rights rights, CancellationToken ct)
    {
        await accessLog.RecordMany(AccessEntity, [r.Id], AccessActions.View, $"month={PayrollMonths.Format(r.Month)};enterpriseId={r.EnterpriseId};status={r.Status}", ct);
        var review = rights.Review.Allows(r.EnterpriseId);
        var stamps = await reader.Stamps([r.Month], ct);
        var analysis = review && r.Analysis is { } json ? JsonSerializer.Deserialize<PayrollAnalysisDto>(json, JsonSerializerOptions.Web) : null;
        return new PayrollReportDto(r.Id, PayrollMonths.Format(r.Month), r.EnterpriseId, (await Names(ct)).GetValueOrDefault(r.EnterpriseId) ?? "—", r.Status, r.BuiltAt,
            stamps.GetValueOrDefault((r.Month, r.EnterpriseId)) != r.DataStamp, PayrollFigures.Read(r.Figures), review ? r.AnalysisStatus : PayrollAnalysisStatuses.None, analysis,
            r.Summary, r.SummaryEdited, r.PublishedAt, review && r.IsDraft, db.Entry(r).Property<uint>("xmin").CurrentValue);
    }

    private async Task<Rights> GetRights(CancellationToken ct)
    {
        var rights = new Rights(await access.Enterprises(CompensationPermissionCodes.PayrollRead, ct), await access.Enterprises(CompensationPermissionCodes.PayrollReview, ct));
        return rights.Read.Any || rights.Review.Any ? rights : throw new ForbiddenException("Звіт ФОП: потрібна область «вся компанія» або «підприємство».");
    }

    private async Task<Dictionary<Guid, string>> Names(CancellationToken ct) => (await org.ListEnterprises(ct)).ToDictionary(e => e.Id, e => e.Name);

    private static DateOnly Month(string text) =>
        PayrollRowRules.TryMonth(text, out var m) ? m : throw new AppException(PayrollErrors.Invalid, "month — місяць YYYY-MM.", StatusCodes.Status400BadRequest);

    private static NotFoundException NotFound() => new(PayrollErrors.ReportNotFound, "Звіт не знайдено.");

    private static AppException Conflict() => new(PayrollErrors.ReportConflict, "Звіт саме змінили: оновіть сторінку.", StatusCodes.Status409Conflict);
}
