using System.Text.Json;
using FluentValidation;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Onboarding.Contracts;
using Hrm.Modules.Onboarding.Domain;
using Hrm.Modules.Onboarding.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Analytics;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Messaging;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Onboarding.Application;

internal static class ExitInterviewGuard
{
    public static async Task Enabled(IFeatureToggles toggles, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(OnboardingFeatureKeys.Offboarding, ct) || !await toggles.IsEnabled(OnboardingFeatureKeys.ExitInterview, ct))
            throw new NotFoundException("not_found", "Не знайдено.");
    }
}

public sealed record GetExitFormQuery(string Code) : IQuery<FormDto>;

internal sealed class GetExitFormHandler(OnboardingDbContext db, IFeatureToggles toggles) : IQueryHandler<GetExitFormQuery, FormDto>
{
    public async Task<FormDto> Handle(GetExitFormQuery query, CancellationToken ct)
    {
        await ExitInterviewGuard.Enabled(toggles, ct);
        if (!ExitFormCodes.All.Contains(query.Code)) throw new NotFoundException("form_not_found", "Анкету не знайдено.");
        var form = await db.Forms.AsNoTracking().Where(f => f.Code == query.Code && f.Active).OrderByDescending(f => f.Version).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("form_not_found", "Анкету не знайдено.");
        return new FormDto(form.Code, form.Version, form.Title, form.Respondent,
            form.Questions().Select(q => new FormQuestionDto(q.Key, q.Text, q.Type, q.Required)).ToList());
    }
}

/// <summary>
/// Збереження анкети звільнення: перевірка відповідей за шаблоном, створення чи правка (одна анкета кожної форми на справу). Правка — лише тим, хто
/// подав анкету (автор або HRBP, що вніс відповіді: <c>entered_by</c>), і лише до кінця останнього дня за Києвом; інакше 409
/// <c>interview_exists</c>, як для анкет точок адаптації. Одночасні перші подання тієї самої анкети — теж 409, а не 500.
/// </summary>
internal sealed class ExitInterviewWriter(OnboardingDbContext db, TimeProvider time)
{
    public async Task Save(
        ExitCase c, string formCode, Guid actor, Guid? author, Guid? enteredBy, string mode, bool declined, JsonElement answers, string? comment, CancellationToken ct)
    {
        var form = await db.Forms.AsNoTracking().Where(f => f.Code == formCode && f.Active).OrderByDescending(f => f.Version).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("form_not_found", "Анкету не знайдено.");
        if (!declined)
        {
            var reasons = (await db.Reasons.AsNoTracking().Where(r => r.Active).Select(r => r.Code).ToListAsync(ct)).ToHashSet();
            FormAnswers.Validate(form, answers, reasons);
        }
        var now = time.GetUtcNow();
        var raw = declined ? "{}" : answers.GetRawText();
        var existing = await db.ExitInterviews.FirstOrDefaultAsync(i => i.CaseId == c.Id && i.FormCode == formCode, ct);
        if (existing is null) db.ExitInterviews.Add(new ExitInterview(c.Id, form, author, enteredBy, mode, declined, raw, comment, now));
        else
        {
            if (existing.AnswersPurgedAt is not null) throw new AppException("interview_purged", "Відповіді вже видалено за строком зберігання.", 409);
            var editor = existing.EnteredByUserId ?? existing.AuthorUserId;
            if (editor != actor || Kyiv.Today(time) > c.LastDay)
                throw new AppException("interview_exists", "Анкету вже подано; правка можлива лише тим, хто її подав, і до кінця останнього робочого дня.", 409);
            existing.Replace(mode, declined, raw, comment, now);
        }
        // Історія: лише факт, форма й режим; ні відповідей, ні коментаря.
        ExitLog.Add(db, c.Id, existing is null ? "interview_submitted" : "interview_edited", actor, now, new { formCode, mode, declined });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            throw new AppException("interview_exists", "Анкету вже подано.", 409);
        }
    }
}

public sealed record SubmitExitInterviewCommand(Guid CaseId, string FormCode, string? Mode, bool Declined, JsonElement Answers, string? Comment)
    : ICommand<IReadOnlyList<ExitInterviewStatusDto>>;

internal sealed class SubmitExitInterviewValidator : AbstractValidator<SubmitExitInterviewCommand>
{
    public SubmitExitInterviewValidator()
    {
        RuleFor(x => x.FormCode).Must(ExitFormCodes.All.Contains).WithMessage("Невідома анкета звільнення.");
        RuleFor(x => x.Comment).MaximumLength(2000).WithMessage("Коментар не може бути довшим за 2000 символів.");
    }
}

/// <summary>
/// Анкета керівника (<c>exit-manager</c>) — керівник справи; анкета працівника зі слів чи на папері (<c>conversation</c>/<c>paper</c>) і
/// відмова працівника — HRBP підрозділу. Працівник свою анкету заповнює через «Мій вихід».
/// </summary>
internal sealed class SubmitExitInterviewHandler(
    ExitAccess access, ExitInterviewWriter writer, ExitViews views, IFeatureToggles toggles)
    : ICommandHandler<SubmitExitInterviewCommand, IReadOnlyList<ExitInterviewStatusDto>>
{
    public async Task<IReadOnlyList<ExitInterviewStatusDto>> Handle(SubmitExitInterviewCommand command, CancellationToken ct)
    {
        await ExitInterviewGuard.Enabled(toggles, ct);
        var c = await access.Load(command.CaseId, ct);
        c.EnsureActive();
        var me = access.Me;
        if (command.FormCode == ExitFormCodes.Manager)
        {
            if (!access.IsManager(c)) throw ExitAccess.NotFound();
            if (command.Declined) throw new AppException("validation", "Керівник відмовитися від анкети не може.");
            await writer.Save(c, command.FormCode, me, me, null, ExitInterviewModes.SelfFilled, false, command.Answers, command.Comment, ct);
        }
        else
        {
            if (!await access.CanReadInterview(c, ct)) throw ExitAccess.NotFound();
            var mode = command.Mode ?? "";
            if (mode is not (ExitInterviewModes.Conversation or ExitInterviewModes.Paper))
                throw new AppException("interview_mode_invalid", "Режим: conversation (зі слів) або paper (на папері).");
            await writer.Save(c, command.FormCode, me, c.LeaverUserId, me, mode, command.Declined, command.Answers, command.Comment, ct);
        }
        return await views.InterviewStatuses(c.Id, ct);
    }
}

public sealed record SubmitMyExitInterviewCommand(bool Declined, JsonElement Answers, string? Comment) : ICommand<MyExitDto>;

internal sealed class SubmitMyExitInterviewHandler(
    OnboardingDbContext db, ExitInterviewWriter writer, IFeatureToggles toggles, ICurrentUser user, IQueryHandler<GetMyExitQuery, MyExitDto> mine)
    : ICommandHandler<SubmitMyExitInterviewCommand, MyExitDto>
{
    public async Task<MyExitDto> Handle(SubmitMyExitInterviewCommand command, CancellationToken ct)
    {
        await ExitInterviewGuard.Enabled(toggles, ct);
        var me = user.UserId ?? throw new ForbiddenException();
        var c = await db.ExitCases.FirstOrDefaultAsync(x => x.LeaverUserId == me && x.Status == ExitStatuses.InProgress, ct)
            ?? throw new NotFoundException("exit_case_not_found", "Справи звільнення немає.");
        await writer.Save(c, ExitFormCodes.Leaver, me, me, null, ExitInterviewModes.SelfFilled, command.Declined, command.Answers, command.Comment, ct);
        return await mine.Handle(new GetMyExitQuery(), ct);
    }
}

/// <summary>Індивідуальні відповіді: лише HRBP підрозділу справи, кожен перегляд — рядок журналу доступу; решті справа відповіді «не існує».</summary>
public sealed record GetExitInterviewsQuery(Guid CaseId) : IQuery<ExitInterviewsDto>;

internal sealed class GetExitInterviewsHandler(
    OnboardingDbContext db, ExitAccess access, IAccessDirectory directory, IAccessLog log, IFeatureToggles toggles)
    : IQueryHandler<GetExitInterviewsQuery, ExitInterviewsDto>
{
    public async Task<ExitInterviewsDto> Handle(GetExitInterviewsQuery query, CancellationToken ct)
    {
        await ExitInterviewGuard.Enabled(toggles, ct);
        var c = await access.Load(query.CaseId, ct);
        if (!await access.CanReadInterview(c, ct)) throw ExitAccess.NotFound();
        var rows = await db.ExitInterviews.AsNoTracking().Where(i => i.CaseId == c.Id).OrderBy(i => i.SubmittedAt).ToListAsync(ct);
        var users = await UserNames.Load(directory, rows.SelectMany(r => new[] { r.AuthorUserId, r.EnteredByUserId }), ct);
        await log.Record("exit_case", c.Id, AccessActions.InterviewRead, ct);
        return new ExitInterviewsDto(rows.Select(r => new ExitInterviewAnswerDto(
            r.Id, r.FormCode, r.FormVersion, r.Respondent, r.Mode, r.Declined, r.AuthorUserId,
            r.AuthorUserId is { } a && users.TryGetValue(a, out var u) ? u.Name : null, r.EnteredByUserId,
            CaseViews.ParseObject(r.AnswersJson), r.Comment, r.SubmittedAt, r.AnswersPurgedAt is not null)).ToList());
    }
}

// ---- Агрегати ----

internal sealed record ExitRow(Guid CaseId, DateOnly LastDay, string Category, string? Reason);

/// <summary>
/// Агрегати причин і анкет (БВ-12): область <c>offboarding.analytics.read</c>, поріг малих груп із Settings (не менше 5), додаткове приховування
/// й віднімання періодів — платформний <see cref="SmallCellSuppression{TRow}"/>. Суб'єкт групи — справа. Захист від віднімання:
/// <list type="bullet">
/// <item>фільтр за підрозділом: доповнення (область мінус піддерево) теж має бути видимим — інакше ховається весь зріз, а клітинка ховається,
/// коли мала її пара в доповненні;</item>
/// <item>причини — окремим розрізом у кожній категорії (сума категорії видима), «причину не вказано» не показується й рахується невідомою;</item>
/// <item>середні шкали — лише коли відповідей на питання не менше за поріг.</item>
/// </list>
/// </summary>
public sealed record GetExitAnalyticsQuery(string? Period, DateOnly? From, Guid? DepartmentId) : IQuery<ExitAnalyticsDto>;

internal sealed class GetExitAnalyticsHandler(
    OnboardingDbContext db, IDataScope scope, IOrgDirectory org, ISettings settings, IFeatureToggles toggles, IAccessLog log, ICurrentUser user,
    TimeProvider time) : IQueryHandler<GetExitAnalyticsQuery, ExitAnalyticsDto>
{
    private const string NoReason = "";
    private static readonly IReadOnlySet<string> Undisclosed = new HashSet<string> { NoReason };

    public async Task<ExitAnalyticsDto> Handle(GetExitAnalyticsQuery query, CancellationToken ct)
    {
        await ExitInterviewGuard.Enabled(toggles, ct);
        var period = query.Period ?? "quarter";
        var (start, end) = SmallCellSuppression.Period(period, query.From ?? Kyiv.Today(time));
        var min = await OffboardingSettings.ReadMinGroup(settings, ct);
        var allowed = await scope.DepartmentIds(OffboardingPermissions.AnalyticsRead, ct);

        IQueryable<ExitCase> cases = db.ExitCases.AsNoTracking().Where(c => (c.Status == ExitStatuses.Separated || c.Status == ExitStatuses.Closed)
            && c.LastDay >= start && c.LastDay < end && c.ReasonCategory != null);
        if (!allowed.Unrestricted)
        {
            var ids = allowed.DepartmentIds.ToList();
            cases = cases.Where(c => ids.Contains(c.DepartmentId));
        }
        var all = await cases.Select(c => new { Row = new ExitRow(c.Id, c.LastDay, c.ReasonCategory!, c.ReasonCode), c.DepartmentId }).ToListAsync(ct);
        var rows = all.Select(x => x.Row).ToList();
        List<ExitRow>? complement = null;
        if (query.DepartmentId is { } department)
        {
            if (!allowed.Allows(department)) throw new NotFoundException("department_not_found", "Підрозділ не знайдено.");
            var subtree = (await org.GetSubtree(department, ct)).ToHashSet();
            rows = all.Where(x => subtree.Contains(x.DepartmentId)).Select(x => x.Row).ToList();
            complement = all.Where(x => !subtree.Contains(x.DepartmentId)).Select(x => x.Row).ToList();
            // Звуження до підрозділу — окремий розріз; факт запиту журналюється (захист від підбору підрозділів).
            await log.Record("exit_analytics", department, AccessActions.View, ct);
        }

        var rule = new SmallCellSuppression<ExitRow>(period, start, min, r => r.CaseId, r => r.LastDay);
        if (rows.Count == 0 || rule.Hidden(rows, complement))
            return new ExitAnalyticsDto(period, start, end, min, rows.Count > 0, null, null, null, null, null);

        static ExitAnalyticsCell Cell(SuppressedCell c) => new(c.Value, c.Suppressed);
        var byCategory = rule.Cells(rows, r => r.Category, complement).ToDictionary(x => x.Key, x => Cell(x.Value));
        Dictionary<string, ExitAnalyticsCell>? byReason = null;
        if (user.Has(OffboardingPermissions.ReasonRead))
        {
            // Сума категорії видима, тож додаткове приховування рахується всередині категорії, а не по всіх причинах разом.
            byReason = [];
            foreach (var group in rows.GroupBy(r => r.Category))
            {
                var outside = complement?.Where(r => r.Category == group.Key).ToList();
                foreach (var (code, cell) in rule.Cells(group.ToList(), r => r.Reason ?? NoReason, outside, Undisclosed))
                    byReason[code] = byCategory[group.Key].Suppressed ? new ExitAnalyticsCell(null, true) : Cell(cell);
            }
        }

        // Анкети працівників (без відмов і стертих): окрема група зі своїм порогом і своїм доповненням.
        var byId = all.ToDictionary(x => x.Row.CaseId, x => x.Row);
        var scopeIds = byId.Keys.ToList();
        var interviews = await db.ExitInterviews.AsNoTracking()
            .Where(i => scopeIds.Contains(i.CaseId) && i.FormCode == ExitFormCodes.Leaver && !i.Declined && i.AnswersPurgedAt == null)
            .Select(i => new { i.CaseId, i.AnswersJson }).ToListAsync(ct);
        var inSlice = rows.ToDictionary(r => r.CaseId);
        var sliceInterviews = interviews.Where(i => inSlice.ContainsKey(i.CaseId)).ToList();
        var outsideInterviews = complement is null ? null : interviews.Where(i => !inSlice.ContainsKey(i.CaseId)).Select(i => byId[i.CaseId]).ToList();
        ExitAnalyticsCell? interviewCell = null;
        List<ExitScoreDto>? scores = null;
        if (sliceInterviews.Count > 0)
        {
            var hidden = rule.Hidden(sliceInterviews.Select(i => inSlice[i.CaseId]).ToList(), outsideInterviews);
            interviewCell = hidden ? new ExitAnalyticsCell(null, true) : new ExitAnalyticsCell(sliceInterviews.Count, false);
            if (!hidden)
            {
                var form = await db.Forms.AsNoTracking().Where(f => f.Code == ExitFormCodes.Leaver && f.Active).OrderByDescending(f => f.Version).FirstOrDefaultAsync(ct);
                scores = [];
                foreach (var q in form?.Questions().Where(q => q.Type == QuestionTypes.Scale5) ?? [])
                {
                    var values = sliceInterviews.Select(i => Score(i.AnswersJson, q.Key)).Where(v => v is not null).Select(v => v!.Value).ToList();
                    // Середнє з малої кількості відповідей розкриває окремі оцінки: поріг діє й на кожне питання.
                    scores.Add(SmallCellSuppression.Suppressed(values.Count, min)
                        ? new ExitScoreDto(q.Key, q.Text, null, true)
                        : new ExitScoreDto(q.Key, q.Text, Math.Round((decimal)values.Average(), 1), false));
                }
            }
        }
        return new ExitAnalyticsDto(period, start, end, min, false, rows.Count, byCategory, byReason, interviewCell, scores);
    }

    private static int? Score(string json, string key)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
        }
        catch (JsonException) { return null; }
    }
}
