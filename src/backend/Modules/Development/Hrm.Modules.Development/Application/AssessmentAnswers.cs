using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Modules.Development.Application;

// ---- DTO анкети й результатів ----

/// <summary>Анкета, яку просять заповнити. <c>Anonymous</c> — відповідь колеги чи підлеглого; самооцінка й оцінка керівника — іменні.</summary>
public sealed record MyAssessmentTaskDto(Guid Id, string SessionTitle, AssessmentPersonDto Person, string Role, bool Anonymous, DateOnly EndsOn, string Status);

public sealed record MyAssessmentResultRowDto(Guid Id, string SessionTitle, DateTimeOffset ReleasedAt);

/// <summary>«Оцінювання»: анкети активних сесій і мої відкриті результати. Без зв'язку з особою — <c>Linked = false</c>.</summary>
public sealed record MyAssessmentsDto(bool Linked, IReadOnlyList<MyAssessmentTaskDto> Tasks, IReadOnlyList<MyAssessmentResultRowDto> Results);

public sealed record MyAssessmentFormDto(MyAssessmentTaskDto Task, IReadOnlyList<string> Scale, IReadOnlyList<CompetencyDto> Competencies, int MinGroup);

/// <summary>Свій результат: оцінки за групами й висновок HR. Коментарів, переліку й кількості оцінювачів немає.</summary>
public sealed record MyAssessmentResultDto(Guid Id, string SessionTitle, DateTimeOffset ReleasedAt, AssessmentResultDto Result, string Conclusion);

public sealed record AssessmentScoreBody(Guid CompetencyId, [property: Sensitive] int? Score);

/// <summary>Відповідь: <c>TaskId</c> — у тілі, а не в шляху, щоб журнали запитів не зв'язували людину з анкетою (ADR-0029).</summary>
public sealed record AssessmentAnswerBody(
    Guid TaskId, IReadOnlyList<AssessmentScoreBody>? Scores, [property: Sensitive] string? Strengths, [property: Sensitive] string? Growth);

public sealed record AssessmentTaskBody(Guid TaskId);

/// <summary>Результат працівника області для керівника: без коментарів, оцінювачів і їх кількості.</summary>
public sealed record AssessmentTeamRowDto(Guid Id, AssessmentPersonDto Person, string SessionTitle, DateTimeOffset ClosedAt, decimal? Average, int Levels, bool Released);

public sealed record AssessmentTeamPageDto(IReadOnlyList<AssessmentTeamRowDto> Items, string? NextCursor);

public sealed record AssessmentTeamCardDto(
    Guid Id, AssessmentPersonDto Person, string SessionTitle, DateTimeOffset ClosedAt, AssessmentResultDto Result, string? Conclusion, bool Released);

/// <summary>
/// Відповіді оцінювачів і власні результати. Відповідь зберігається двома транзакціями (ADR-0029, як ADR-0027): спершу «відповів», потім зашифрований рядок без
/// людини й часу. Збій другої повертає анкету, щоб її можна було заповнити ще раз.
/// </summary>
internal sealed class AssessmentAnswers(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, LearningCrypto crypto, AssessmentScores scores)
{
    private static AppException NotSaved() =>
        new("assessment_not_saved", "Відповідь не збережено через збій. Спробуйте надіслати ще раз.", StatusCodes.Status503ServiceUnavailable);

    private static AppException Closed() => new("assessment_closed", "Збір відповідей завершено.", 409);

    public async Task<MyAssessmentsDto> Mine(CancellationToken ct)
    {
        if (access.Employee is not { } me) return new MyAssessmentsDto(false, [], []);
        var tasks = await db.AssessmentRaters.AsNoTracking().Where(r => r.PersonId == me)
            .Join(db.AssessmentSubjects, r => r.SubjectId, x => x.Id, (r, x) => new { r, x })
            .Join(db.AssessmentSessions.Where(s => s.Status == AssessmentSessionStatuses.Active), a => a.x.SessionId, s => s.Id, (a, s) => new { a.r, a.x.PersonId, s.Title, s.EndsOn })
            .ToListAsync(ct);
        var cards = await people.Cards(tasks.Select(t => t.PersonId), ct);
        var results = await db.AssessmentSubjects.AsNoTracking().Where(x => x.PersonId == me && x.ReleasedAt != null)
            .Join(db.AssessmentSessions, x => x.SessionId, s => s.Id, (x, s) => new { x.Id, s.Title, x.ReleasedAt }).OrderByDescending(x => x.ReleasedAt).Take(50).ToListAsync(ct);
        return new MyAssessmentsDto(true,
            tasks.Select(t => Task(t.r, t.Title, t.EndsOn, AssessmentSessions.Person(cards, t.PersonId)))
                .OrderBy(t => t.Status != AssessmentRaterStatuses.Invited).ThenBy(t => t.EndsOn).ThenBy(t => t.Role != AssessmentRoles.Self).ThenBy(t => t.Person.FullName, StringComparer.Ordinal).ToList(),
            results.Select(r => new MyAssessmentResultRowDto(r.Id, r.Title, r.ReleasedAt!.Value)).ToList());
    }

    private static MyAssessmentTaskDto Task(AssessmentRater r, string title, DateOnly endsOn, AssessmentPersonDto person) =>
        new(r.Id, title, person, r.Role, AssessmentRoles.IsAnonymous(r.Role), endsOn, r.Status);

    public async Task<MyAssessmentFormDto> Form(Guid taskId, CancellationToken ct)
    {
        var (r, x, s) = await Load(taskId, ct);
        if (!s.IsActive) throw Closed();
        var cards = await people.Cards([x.PersonId], ct);
        var scale = await db.CompetencyModels.AsNoTracking().Where(m => m.Id == s.ModelId).Select(m => m.Scale).FirstAsync(ct);
        return new MyAssessmentFormDto(Task(r, s.Title, s.EndsOn, AssessmentSessions.Person(cards, x.PersonId)), scale, await AssessmentModels.Competencies(db, s.ModelId, ct), s.MinGroup);
    }

    /// <summary>Своя анкета; чужа й неіснуюча — однаковий 404.</summary>
    private async Task<(AssessmentRater Rater, AssessmentSubject Subject, AssessmentSession Session)> Load(Guid taskId, CancellationToken ct)
    {
        if (access.Employee is not { } me) throw LearningAccess.AssessmentNotFound();
        var r = await db.AssessmentRaters.AsNoTracking().FirstOrDefaultAsync(a => a.Id == taskId && a.PersonId == me, ct) ?? throw LearningAccess.AssessmentNotFound();
        var x = await db.AssessmentSubjects.AsNoTracking().FirstAsync(a => a.Id == r.SubjectId, ct);
        var s = await db.AssessmentSessions.AsNoTracking().FirstAsync(a => a.Id == x.SessionId, ct);
        if (s.IsDraft) throw LearningAccess.AssessmentNotFound();
        return (r, x, s);
    }

    /// <summary>Чи триває збір: <c>for share</c> не дає завершити сесію, поки транзакція не закінчиться.</summary>
    private Task<bool> Open(Guid sessionId, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"select status as \"Value\" from develop.assessment_session where id = {sessionId} for share").AnyAsync(s => s == AssessmentSessionStatuses.Active, ct);

    public async Task Submit(AssessmentAnswerBody b, CancellationToken ct)
    {
        var (r, x, s) = await Load(b.TaskId, ct);
        if (!s.IsActive) throw Closed();
        var levels = await db.CompetencyModels.AsNoTracking().Where(m => m.Id == s.ModelId).Select(m => m.Scale.Length).FirstAsync(ct);
        var competencies = await db.Competencies.AsNoTracking().Where(c => c.ModelId == s.ModelId).Select(c => c.Id).ToListAsync(ct);
        var given = b.Scores ?? [];
        if (given.Count != competencies.Count || !given.Select(g => g.CompetencyId).ToHashSet().SetEquals(competencies))
            throw new AppException("assessment_scores_incomplete", "Оцініть кожну компетенцію або оберіть «Не можу оцінити».");
        if (given.Any(g => g.Score is { } v && (v < 1 || v > levels))) throw new AppException("assessment_score_invalid", $"Оцінка — від 1 до {levels}.");
        if (given.All(g => g.Score is null)) throw new AppException("assessment_scores_incomplete", "Оцініть хоча б одну компетенцію або відмовтесь від анкети.");

        // Шифрування — до транзакцій: між ними не лишається роботи, що могла б упасти.
        var row = new AssessmentAnswerQueueRow { SubjectId = x.Id, Role = r.Role };
        row.Payload = scores.Protect(AssessmentScores.QueueTable, row.Id, new AssessmentPayload(given.ToDictionary(g => g.CompetencyId, g => g.Score), Text(b.Strengths), Text(b.Growth)));

        await SetStatus(s.Id, r.Id, a => a.Submit(), ct);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(CancellationToken.None);
            if (!await Open(s.Id, CancellationToken.None)) throw Closed();
            db.AssessmentAnswerQueue.Add(row);
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbUpdateException or Npgsql.NpgsqlException or TimeoutException or InvalidOperationException)
        {
            db.ChangeTracker.Clear();
            // Зв'язок міг обірватися вже після commit: збережену відповідь не повторюємо, інакше одна людина рахувалася б двічі й групу набрали б менше людей.
            if (await db.AssessmentAnswerQueue.AsNoTracking().AnyAsync(q => q.Id == row.Id, CancellationToken.None)) return;
            await SetStatus(s.Id, r.Id, a => a.Reopen(), CancellationToken.None);
            throw NotSaved();
        }
        finally { db.ChangeTracker.Clear(); }
    }

    public async Task Decline(Guid taskId, CancellationToken ct)
    {
        var (r, _, s) = await Load(taskId, ct);
        await SetStatus(s.Id, r.Id, a => a.Decline(), ct);
    }

    private async Task SetStatus(Guid sessionId, Guid raterId, Action<AssessmentRater> change, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Open(sessionId, ct)) throw Closed();
        // HR міг прибрати оцінювача між читанням і відповіддю; паралельну відповідь зупиняє версія рядка.
        var r = await db.AssessmentRaters.FirstOrDefaultAsync(a => a.Id == raterId, ct) ?? throw LearningAccess.AssessmentNotFound();
        change(r);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private static string? Text(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= AssessmentLimits.MaxAnswerText ? text : throw new AppException("assessment_comment_invalid", $"Коментар — до {AssessmentLimits.MaxAnswerText} символів.");
    }

    public async Task<MyAssessmentResultDto> MyResult(Guid id, CancellationToken ct)
    {
        if (access.Employee is not { } me) throw LearningAccess.AssessmentNotFound();
        var x = await db.AssessmentSubjects.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.PersonId == me && a.ReleasedAt != null, ct) ?? throw LearningAccess.AssessmentNotFound();
        var s = await db.AssessmentSessions.AsNoTracking().FirstAsync(a => a.Id == x.SessionId, ct);
        return new MyAssessmentResultDto(id, s.Title, x.ReleasedAt!.Value, await scores.Result(s, await scores.Answers(id, ct), s.MinGroup, ct), crypto.Conclusion(id, x.Conclusion));
    }
}

/// <summary>Результати завершених сесій для <c>development.assessment.read</c> (керівник): працівники області, крім себе; лише зі зв'язком з особою або підтвердженим email.</summary>
internal sealed class AssessmentTeam(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, LearningCrypto crypto, CursorProtector cursors, AssessmentScores scores, IOrgDirectory org, IAccessLog accessLog)
{
    private const int PageSize = 50;

    private sealed record Cursor(Guid Id);

    private async Task<IQueryable<AssessmentSubject>> Visible(CancellationToken ct)
    {
        var selves = (await access.Selves(ct)).ToList();
        // Без зв'язку з особою неможливо виключити самого себе: показувати нічого (як reserve.read).
        var linked = selves.Count > 0;
        var scope = await access.AssessmentRead(ct);
        var q = db.AssessmentSubjects.AsNoTracking().Where(x => linked && !selves.Contains(x.PersonId)
                                                               && db.AssessmentSessions.Any(s => s.Id == x.SessionId && s.Status == AssessmentSessionStatuses.Closed));
        if (scope.Unrestricted) return q;
        var ids = scope.DepartmentIds.ToList();
        return q.Where(x => ids.Contains(x.DepartmentId));
    }

    public async Task<AssessmentTeamPageDto> List(Guid? departmentId, string? cursor, CancellationToken ct)
    {
        var q = await Visible(ct);
        if (departmentId is { } d)
        {
            if (!(await access.AssessmentRead(ct)).Allows(d)) throw LearningAccess.DepartmentNotFound();
            var sub = (await org.GetSubtree(d, ct)).ToList();
            q = q.Where(x => sub.Contains(x.DepartmentId));
        }
        if (cursors.Unprotect<Cursor>(cursor) is { } c) q = q.Where(x => x.Id.CompareTo(c.Id) < 0);
        var rows = await q.OrderByDescending(x => x.Id).Take(PageSize + 1).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        if (page.Count == 0) return new AssessmentTeamPageDto([], null);
        await accessLog.RecordMany(AssessmentSessions.EntityType, page.Select(x => x.Id).ToList(), AccessActions.AssessmentList, ct);
        var sessionIds = page.Select(x => x.SessionId).Distinct().ToList();
        var sessions = await db.AssessmentSessions.AsNoTracking().Where(s => sessionIds.Contains(s.Id))
            .Join(db.CompetencyModels, s => s.ModelId, m => m.Id, (s, m) => new { s.Id, s.Title, s.ClosedAt, m.Scale }).ToDictionaryAsync(s => s.Id, ct);
        var cards = await people.Cards(page.Select(x => x.PersonId), ct);
        var answered = await scores.AnsweredAnonymously(await access.Selves(ct), page.Select(x => x.Id).ToList(), ct);
        return new AssessmentTeamPageDto(page.Select(x =>
        {
            var s = sessions[x.SessionId];
            return new AssessmentTeamRowDto(x.Id, AssessmentSessions.Person(cards, x.PersonId), s.Title, s.ClosedAt!.Value, answered.Contains(x.Id) ? null : x.Overall, s.Scale.Length, x.ReleasedAt is not null);
        }).ToList(), rows.Count > PageSize ? cursors.Protect(new Cursor(page[^1].Id)) : null);
    }

    public async Task<AssessmentTeamCardDto> Get(Guid id, CancellationToken ct)
    {
        var x = await (await Visible(ct)).FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw LearningAccess.AssessmentNotFound();
        await accessLog.Record(AssessmentSessions.EntityType, id, AccessActions.AssessmentView, ct);
        var s = await db.AssessmentSessions.AsNoTracking().FirstAsync(a => a.Id == x.SessionId, ct);
        var cards = await people.Cards([x.PersonId], ct);
        return new AssessmentTeamCardDto(id, AssessmentSessions.Person(cards, x.PersonId), s.Title, s.ClosedAt!.Value,
            await scores.Result(s, await scores.Answers(id, ct), await scores.Threshold(s, id, await access.Selves(ct), ct), ct),
            x.Conclusion.Length == 0 ? null : crypto.Conclusion(id, x.Conclusion), x.ReleasedAt is not null);
    }
}

/// <summary>
/// Остання завершена оцінка осіб для списку наступників резерву (БВ-8) — за тими самими правилами, що й картка результату: підрозділ самої оцінки (а не номінації) в
/// області <c>development.assessment.manage</c> чи <c>.read</c> (зі зв'язком з особою), без самого глядача й без тих, кому він відповів анонімно. Саме право на резерв
/// оцінок не відкриває. Тогл вимкнено — порожньо.
/// </summary>
internal sealed class AssessmentLatest(DevelopmentDbContext db, LearningAccess access, AssessmentScores scores, IFeatureToggles toggles)
{
    public async Task<Dictionary<Guid, ReserveAssessmentDto>> Of(IEnumerable<Guid> personIds, CancellationToken ct)
    {
        var selves = await access.Selves(ct);
        var ids = personIds.Where(p => !selves.Contains(p)).Distinct().ToList();
        if (ids.Count == 0 || !await toggles.IsEnabled(DevelopmentFeatureKeys.Assessment, ct)) return [];
        var manage = access.Has(DevelopmentPermissionCodes.AssessmentManage) ? await access.AssessmentManage(ct) : null;
        var read = selves.Count > 0 && access.Has(DevelopmentPermissionCodes.AssessmentRead) ? await access.AssessmentRead(ct) : null;
        if (manage is null && read is null) return [];
        var rows = (await db.AssessmentSubjects.AsNoTracking().Where(x => ids.Contains(x.PersonId) && x.Overall != null)
            .Join(db.AssessmentSessions.Where(s => s.Status == AssessmentSessionStatuses.Closed), x => x.SessionId, s => s.Id, (x, s) => new { x.Id, x.PersonId, x.DepartmentId, x.Overall, s.ClosedAt, s.ModelId })
            .Join(db.CompetencyModels, x => x.ModelId, m => m.Id, (x, m) => new { x.Id, x.PersonId, x.DepartmentId, x.Overall, x.ClosedAt, m.Scale }).ToListAsync(ct))
            .Where(r => (manage?.Allows(r.DepartmentId) ?? false) || (read?.Allows(r.DepartmentId) ?? false)).ToList();
        var answered = await scores.AnsweredAnonymously(selves, rows.Select(r => r.Id).ToList(), ct);
        return rows.Where(r => !answered.Contains(r.Id)).GroupBy(r => r.PersonId).ToDictionary(g => g.Key, g =>
        {
            var last = g.MaxBy(r => r.ClosedAt)!;
            return new ReserveAssessmentDto(Kyiv.DateOf(last.ClosedAt!.Value), last.Overall!.Value, last.Scale.Length);
        });
    }
}
