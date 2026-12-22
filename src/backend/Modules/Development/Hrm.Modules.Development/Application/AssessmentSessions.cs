using System.Security.Cryptography;
using System.Text.Json;
using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

// ---- DTO оціночних сесій ----

public sealed record AssessmentPersonDto(Guid PersonId, string FullName, string? PositionName, string? DepartmentName);

/// <summary>Анкети: відповіли / усього без відмов.</summary>
public sealed record AssessmentProgressDto(int Submitted, int Total, int Declined);

public sealed record AssessmentSessionSummaryDto(
    Guid Id, string Title, Guid ModelId, string ModelTitle, bool ModelIsSample, IReadOnlyList<string> Roles, DateOnly EndsOn, string Status, string? OwnerName, int Subjects,
    AssessmentProgressDto Progress);

/// <summary>Оцінюваний у списку сесії. Середню оцінку список не показує: вона — в картці з журналом доступу.</summary>
public sealed record AssessmentSubjectRowDto(Guid Id, AssessmentPersonDto Person, AssessmentProgressDto Progress, bool HasConclusion, DateTimeOffset? ReleasedAt);

/// <summary>Сесія з оцінюваними області. <c>CanManage</c> — власник або область «все»: змінювати, запускати, завершувати. <c>MinGroup</c> — поріг анонімності.</summary>
public sealed record AssessmentSessionDto(
    Guid Id, string Title, Guid ModelId, string ModelTitle, bool ModelIsSample, IReadOnlyList<string> Roles, DateOnly EndsOn, string Status, string? OwnerName, bool CanManage,
    int MinGroup, DateTimeOffset? ActivatedAt, DateTimeOffset? ClosedAt, IReadOnlyList<AssessmentSubjectRowDto> Subjects, uint Version);

public sealed record AssessmentSessionListDto(IReadOnlyList<AssessmentSessionSummaryDto> Items, string? NextCursor);

/// <summary>Оцінювач. <c>HasAccount</c> = false — відповісти не зможе: немає облікового запису HRM.</summary>
public sealed record AssessmentRaterDto(AssessmentPersonDto Person, string Role, string Status, bool HasAccount);

public sealed record AssessmentRaterOptionDto(AssessmentPersonDto Person, string? SuggestedRole);

public sealed record AssessmentRaterOptionsDto(IReadOnlyList<AssessmentRaterOptionDto> Items);

public sealed record AssessmentDepartmentDto(Guid Id, string Name, int Depth);

public sealed record AssessmentDepartmentListDto(IReadOnlyList<AssessmentDepartmentDto> Items);

/// <summary>Кого можна оцінити. <c>Truncated</c> — показано не всіх: уточніть пошук або підрозділ.</summary>
public sealed record AssessmentPeopleDto(IReadOnlyList<AssessmentPersonDto> Items, bool Truncated);

public sealed record AssessmentGroupScoreDto(string Group, decimal? Score);

public sealed record AssessmentCompetencyResultDto(Guid Id, string? Category, string Title, string? Description, IReadOnlyList<AssessmentGroupScoreDto> Scores, decimal? Overall);

/// <summary>
/// Результат за компетенціями й групами (<c>self</c>, <c>manager</c>, <c>peer</c>, <c>report</c> або <c>colleagues</c> — колеги й підлеглі разом). <c>Withheld</c> —
/// відповідей колег замало, щоб показати їх анонімно.
/// </summary>
public sealed record AssessmentResultDto(
    IReadOnlyList<string> Scale, IReadOnlyList<AssessmentCompetencyResultDto> Competencies, IReadOnlyList<AssessmentGroupScoreDto> Groups, decimal? Average, bool Withheld);

/// <summary>Іменний коментар: самооцінка чи керівник.</summary>
public sealed record AssessmentNamedCommentDto(string Role, string? Strengths, string? Growth);

/// <summary>Коментарі для HR: іменні й анонімні (без ролі, у довільному порядку, лише від порога).</summary>
public sealed record AssessmentCommentsDto(IReadOnlyList<AssessmentNamedCommentDto> Named, IReadOnlyList<string> Strengths, IReadOnlyList<string> Growth);

/// <summary>Картка оцінюваного для HR. <c>Result</c> і <c>Comments</c> — лише після завершення сесії.</summary>
public sealed record AssessmentCardDto(
    Guid Id, Guid SessionId, string SessionTitle, string SessionStatus, DateOnly EndsOn, IReadOnlyList<string> Roles, int MinGroup, AssessmentPersonDto Person,
    IReadOnlyList<AssessmentRaterDto> Raters, AssessmentProgressDto Progress, AssessmentResultDto? Result, AssessmentCommentsDto? Comments, string? Conclusion,
    DateTimeOffset? ReleasedAt, uint Version);

public sealed record AssessmentSessionBody(string? Title, Guid? ModelId, IReadOnlyList<string>? Roles, DateOnly? EndsOn, uint? Version);

public sealed record AssessmentSubjectsBody(IReadOnlyList<Guid>? PersonIds);

public sealed record AssessmentRaterBody(Guid PersonId, string? Role);

public sealed record AssessmentRatersBody(IReadOnlyList<AssessmentRaterBody>? Raters, uint? Version);

public sealed record AssessmentConclusionBody([property: Sensitive] string? Conclusion, uint? Version);

/// <summary>Зміст відповіді в шифротексті: оцінки за id компетенції й два коментарі.</summary>
internal sealed record AssessmentPayload(Dictionary<Guid, int?> Scores, string? Strengths, string? Growth);

/// <summary>Відповіді й результат завершеної сесії. Прав не перевіряє.</summary>
internal sealed class AssessmentScores(DevelopmentDbContext db, LearningCrypto crypto)
{
    public const string QueueTable = "assessment_answer_queue";
    public const string AnswerTable = "assessment_answer";

    public string Protect(string table, Guid id, AssessmentPayload p) => crypto.ProtectAnswer(table, id, JsonSerializer.Serialize(p));

    public AssessmentAnswer Read(string table, Guid id, string role, string payload)
    {
        var p = JsonSerializer.Deserialize<AssessmentPayload>(crypto.Answer(table, id, payload))!;
        return new AssessmentAnswer(role, p.Scores, p.Strengths, p.Growth);
    }

    public async Task<List<AssessmentAnswer>> Answers(Guid subjectId, CancellationToken ct) =>
        // Порядок — за випадковим id: порядок рядків у таблиці нічого не каже про порядок відповідей.
        (await db.AssessmentAnswers.AsNoTracking().Where(a => a.SubjectId == subjectId).OrderBy(a => a.Id).ToListAsync(ct)).Select(a => Read(AnswerTable, a.Id, a.Role, a.Payload)).ToList();

    /// <summary>
    /// Оцінювані, яким глядач сам відповів анонімно. Свою відповідь він знає й може відняти від середнього групи, тому для нього поріг на одну відповідь вищий
    /// (<see cref="Threshold"/>), а збережену загальну оцінку, пораховану за звичайним порогом, не показуємо (ADR-0029).
    /// </summary>
    public async Task<IReadOnlySet<Guid>> AnsweredAnonymously(IReadOnlySet<Guid> selves, IReadOnlyCollection<Guid> subjectIds, CancellationToken ct)
    {
        var me = selves.ToList();
        var ids = subjectIds.ToList();
        return me.Count == 0 || ids.Count == 0 ? new HashSet<Guid>()
            : (await db.AssessmentRaters.AsNoTracking().Where(r => ids.Contains(r.SubjectId) && me.Contains(r.PersonId) && r.Status == AssessmentRaterStatuses.Submitted
                                                                    && (r.Role == AssessmentRoles.Peer || r.Role == AssessmentRoles.Report)).Select(r => r.SubjectId).ToListAsync(ct)).ToHashSet();
    }

    public async Task<int> Threshold(AssessmentSession s, Guid subjectId, IReadOnlySet<Guid> selves, CancellationToken ct) =>
        (await AnsweredAnonymously(selves, [subjectId], ct)).Count > 0 ? s.MinGroup + 1 : s.MinGroup;

    public async Task<AssessmentResultDto> Result(AssessmentSession s, IReadOnlyCollection<AssessmentAnswer> answers, int minGroup, CancellationToken ct)
    {
        var scale = await db.CompetencyModels.AsNoTracking().Where(m => m.Id == s.ModelId).Select(m => m.Scale).FirstAsync(ct);
        var competencies = await AssessmentModels.Competencies(db, s.ModelId, ct);
        var r = AssessmentScoring.Compute(answers, competencies.Select(c => c.Id).ToList(), minGroup);
        return new AssessmentResultDto(scale,
            competencies.Select(c => new AssessmentCompetencyResultDto(c.Id, c.Category, c.Title, c.Description,
                r.Groups.Select(g => new AssessmentGroupScoreDto(g.Group, g.Scores[c.Id])).ToList(), r.Overall[c.Id])).ToList(),
            r.Groups.Select(g => new AssessmentGroupScoreDto(g.Group, g.Average)).ToList(), r.Average, r.Withheld);
    }
}

/// <summary>Завершення сесії вручну або джобою (ADR-0029): відповіді всієї сесії перемішуються й переносяться однією транзакцією з новими id.</summary>
internal sealed class AssessmentCloser(DevelopmentDbContext db, AssessmentScores scores, TimeProvider time)
{
    /// <summary>Рядок сесії під замком: <c>for update</c> чекає на відповіді, що саме зберігаються (<c>for share</c>). Потребує відкритої транзакції.</summary>
    public static async Task<bool> Lock(DevelopmentDbContext db, Guid sessionId, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid>($"select id as \"Value\" from develop.assessment_session where id = {sessionId} for update").AnyAsync(ct);

    public async Task Close(Guid sessionId, uint? version, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Lock(db, sessionId, ct)) throw LearningAccess.SessionNotFound();
        var s = await db.AssessmentSessions.FirstAsync(x => x.Id == sessionId, ct);
        if (version is { } v) db.Entry(s).Property<uint>("xmin").OriginalValue = v;
        s.Close(time.GetUtcNow());
        var subjects = await db.AssessmentSubjects.Where(x => x.SessionId == sessionId).ToListAsync(ct);
        var ids = subjects.Select(x => x.Id).ToList();
        var queue = (await db.AssessmentAnswerQueue.Where(q => ids.Contains(q.SubjectId)).ToListAsync(ct)).ToArray();
        RandomNumberGenerator.Shuffle(queue.AsSpan());
        var competencies = await db.Competencies.AsNoTracking().Where(c => c.ModelId == s.ModelId).Select(c => c.Id).ToListAsync(ct);
        var answers = new List<(Guid Subject, AssessmentAnswer Answer)>();
        foreach (var q in queue)
        {
            var a = scores.Read(AssessmentScores.QueueTable, q.Id, q.Role, q.Payload);
            var row = new AssessmentAnswerRow { SubjectId = q.SubjectId, Role = q.Role };
            row.Payload = scores.Protect(AssessmentScores.AnswerTable, row.Id, new AssessmentPayload(a.Scores.ToDictionary(), a.Strengths, a.Growth));
            db.AssessmentAnswers.Add(row);
            answers.Add((q.SubjectId, a));
        }
        db.AssessmentAnswerQueue.RemoveRange(queue);
        foreach (var x in subjects)
            x.SetOverall(AssessmentScoring.Compute(answers.Where(a => a.Subject == x.Id).Select(a => a.Answer).ToList(), competencies, s.MinGroup).Average);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }
}

/// <summary>
/// Оціночні сесії (БВ-8, ADR-0029) для <c>development.assessment.manage</c>. Оцінюваного бачить роль, у чиїй області його підрозділ; самого себе — ніхто
/// (однаковий 404). Сесію змінює, запускає й завершує власник або область «все». Результати й коментарі — лише після завершення.
/// </summary>
internal sealed class AssessmentSessions(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, LearningCrypto crypto, CursorProtector cursors, AssessmentScores scores, AssessmentCloser closer,
    IOrgDirectory org, IOrgOverview overview, IEmploymentFacts facts, IAccessDirectory users, IAccessLog accessLog, ISettings settings, TimeProvider time,
    ILogger<AssessmentSessions> logger)
{
    public const string EntityType = "develop.assessment_subject";
    private const int PageSize = 50;
    private const int OptionsMax = 300;

    private sealed record Cursor(Guid Id);

    private sealed record Viewer(IReadOnlySet<Guid> Selves, DepartmentScope Scope, Guid UserId)
    {
        public bool Sees(AssessmentSubject x) => !Selves.Contains(x.PersonId) && Scope.Allows(x.DepartmentId);
        public bool Manages(AssessmentSession s) => Scope.Unrestricted || s.OwnerUserId == UserId;
    }

    private async Task<Viewer> CurrentViewer(CancellationToken ct) => new(await access.Selves(ct), await access.AssessmentManage(ct), access.Me);

    private IQueryable<AssessmentSubject> Visible(Viewer v)
    {
        var selves = v.Selves.ToList();
        var q = db.AssessmentSubjects.Where(x => !selves.Contains(x.PersonId));
        if (v.Scope.Unrestricted) return q;
        var ids = v.Scope.DepartmentIds.ToList();
        return q.Where(x => ids.Contains(x.DepartmentId));
    }

    private Task<int> MinGroup(CancellationToken ct) => DevelopmentSettings.Bounded(settings, DevelopmentSettings.AssessmentMinGroup,
        DevelopmentSettings.DefaultAssessmentMinGroup, AssessmentLimits.MinGroupFloor, AssessmentLimits.MaxGroup, logger, ct);

    // ---- Сесії ----

    public async Task<AssessmentSessionListDto> List(string? status, string? cursor, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(status) && !AssessmentSessionStatuses.All.Contains(status)) throw new AppException("validation", "status — draft, active, closed або cancelled.");
        var v = await CurrentViewer(ct);
        var q = db.AssessmentSessions.AsNoTracking();
        if (!v.Scope.Unrestricted)
        {
            var visible = Visible(v);
            q = q.Where(s => s.OwnerUserId == v.UserId || visible.Any(x => x.SessionId == s.Id));
        }
        if (!string.IsNullOrEmpty(status)) q = q.Where(s => s.Status == status);
        if (cursors.Unprotect<Cursor>(cursor) is { } c) q = q.Where(s => s.Id.CompareTo(c.Id) < 0);
        var rows = await q.OrderByDescending(s => s.Id).Take(PageSize + 1).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        var ids = page.Select(s => s.Id).ToList();
        var subjects = await Visible(v).AsNoTracking().Where(x => ids.Contains(x.SessionId)).Select(x => new { x.Id, x.SessionId }).ToListAsync(ct);
        var progress = await Progress(subjects.Select(x => x.Id).ToList(), ct);
        var models = await Models(page.Select(s => s.ModelId), ct);
        var names = await UserNames(page.Select(s => s.OwnerUserId), ct);
        var items = page.Select(s =>
        {
            var mine = subjects.Where(x => x.SessionId == s.Id).Select(x => progress.GetValueOrDefault(x.Id) ?? Empty).ToList();
            var m = models[s.ModelId];
            return new AssessmentSessionSummaryDto(s.Id, s.Title, s.ModelId, m.Title, m.IsSample, s.Roles, s.EndsOn, s.Status, names.GetValueOrDefault(s.OwnerUserId), mine.Count,
                new AssessmentProgressDto(mine.Sum(p => p.Submitted), mine.Sum(p => p.Total), mine.Sum(p => p.Declined)));
        }).ToList();
        return new AssessmentSessionListDto(items, rows.Count > PageSize ? cursors.Protect(new Cursor(page[^1].Id)) : null);
    }

    public async Task<AssessmentSessionDto> Get(Guid id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var v = await CurrentViewer(ct);
        var s = await db.AssessmentSessions.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.SessionNotFound();
        var subjects = await Visible(v).AsNoTracking().Where(x => x.SessionId == id).ToListAsync(ct);
        if (!v.Manages(s) && subjects.Count == 0) throw LearningAccess.SessionNotFound();
        var m = (await Models([s.ModelId], ct))[s.ModelId];
        var progress = await Progress(subjects.Select(x => x.Id).ToList(), ct);
        var cards = await people.Cards(subjects.Select(x => x.PersonId), ct);
        var rows = subjects.Select(x => new AssessmentSubjectRowDto(x.Id, Person(cards, x.PersonId), progress.GetValueOrDefault(x.Id) ?? Empty, x.Conclusion.Length > 0, x.ReleasedAt))
            .OrderBy(r => r.Person.FullName, StringComparer.Create(new System.Globalization.CultureInfo("uk-UA"), true)).ThenBy(r => r.Id).ToList();
        return new AssessmentSessionDto(s.Id, s.Title, s.ModelId, m.Title, m.IsSample, s.Roles, s.EndsOn, s.Status, (await UserNames([s.OwnerUserId], ct)).GetValueOrDefault(s.OwnerUserId),
            v.Manages(s), s.IsDraft ? await MinGroup(ct) : s.MinGroup, s.ActivatedAt, s.ClosedAt, rows, db.Entry(s).Property<uint>("xmin").CurrentValue);
    }

    public async Task<AssessmentSessionDto> Create(AssessmentSessionBody b, CancellationToken ct)
    {
        var (model, roles, endsOn) = await Validate(b, null, ct);
        var s = new AssessmentSession(b.Title!, model, roles, endsOn, access.Me);
        db.AssessmentSessions.Add(s);
        await db.SaveChangesAsync(ct);
        return await Get(s.Id, ct);
    }

    public async Task<AssessmentSessionDto> Update(Guid id, AssessmentSessionBody b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var s = await ForManage(id, AssessmentInput.Version(b.Version), ct);
        s.EnsureOpen();
        var (model, roles, endsOn) = await Validate(b, s, ct);
        var before = s.Roles;
        s.Update(b.Title!, model, roles, endsOn);
        db.Touch(s);
        if (!before.SequenceEqual(s.Roles))
        {
            var subjects = await db.AssessmentSubjects.Where(x => x.SessionId == id).ToListAsync(ct);
            var ids = subjects.Select(x => x.Id).ToList();
            var raters = await db.AssessmentRaters.Where(r => ids.Contains(r.SubjectId)).ToListAsync(ct);
            db.AssessmentRaters.RemoveRange(raters.Where(r => !s.Roles.Contains(r.Role)));
            await AddDefaultRaters(s, subjects, raters.Where(r => s.Roles.Contains(r.Role)).ToList(), ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(id, ct);
    }

    private async Task<(Guid Model, IReadOnlyList<string> Roles, DateOnly EndsOn)> Validate(AssessmentSessionBody b, AssessmentSession? current, CancellationToken ct)
    {
        AssessmentInput.Title(b.Title);
        var roles = (b.Roles ?? []).Distinct().ToList();
        if (roles.Count == 0 || roles.Any(r => !AssessmentRoles.All.Contains(r))) throw new AppException("assessment_roles_invalid", "Оберіть, хто оцінює: self, manager, peer, report.");
        var today = Kyiv.Today(time);
        if (b.EndsOn is not { } ends || ends < today || ends > today.AddDays(AssessmentLimits.MaxPeriodDays))
            throw new AppException("assessment_dates_invalid", $"Дата завершення — від сьогодні й не пізніше ніж за {AssessmentLimits.MaxPeriodDays} днів.");
        var modelId = b.ModelId ?? Guid.Empty;
        // Модель, яку архівували після вибору, сесія зберігає; нову обирають лише серед чинних.
        if (modelId != current?.ModelId && !await db.CompetencyModels.AnyAsync(m => m.Id == modelId && m.Status == CompetencyModelStatuses.Active, ct))
            throw new AppException("model_not_active", "Оберіть чинну модель компетенцій.");
        return (modelId, roles, ends);
    }

    public async Task<AssessmentSessionDto> Activate(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var s = await ForManage(id, AssessmentInput.Version(b?.Version), ct);
        if (s.EndsOn < Kyiv.Today(time)) throw new AppException("assessment_dates_invalid", "Дата завершення вже минула: змініть її.");
        var subjects = await db.AssessmentSubjects.AsNoTracking().Where(x => x.SessionId == id).Select(x => x.Id).ToListAsync(ct);
        if (subjects.Count == 0) throw new AppException("assessment_empty", "Додайте хоча б одну людину для оцінювання.");
        var raters = await db.AssessmentRaters.AsNoTracking().Where(r => subjects.Contains(r.SubjectId)).ToListAsync(ct);
        var missing = subjects.Count - raters.Select(r => r.SubjectId).Distinct().Count();
        if (missing > 0)
            throw new AppException("assessment_raters_missing", $"Без жодного оцінювача: {missing}. Додайте оцінювачів.", 422, new Dictionary<string, object?> { ["subjects"] = missing });
        s.Activate(time.GetUtcNow(), await MinGroup(ct));
        await Invite(id, raters.Select(r => r.PersonId), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(id, ct);
    }

    public async Task<AssessmentSessionDto> Close(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        var version = AssessmentInput.Version(b?.Version);
        var v = await CurrentViewer(ct);
        var s = await db.AssessmentSessions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.SessionNotFound();
        await EnsureManages(v, s, ct);
        await closer.Close(id, version, ct);
        return await Get(id, ct);
    }

    /// <summary>Скасування: зібрані відповіді видаляються, ніхто їх не бачить.</summary>
    public async Task<AssessmentSessionDto> Cancel(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var s = await ForManage(id, AssessmentInput.Version(b?.Version), ct);
        s.Cancel(time.GetUtcNow());
        var ids = await db.AssessmentSubjects.Where(x => x.SessionId == id).Select(x => x.Id).ToListAsync(ct);
        db.AssessmentAnswerQueue.RemoveRange(await db.AssessmentAnswerQueue.Where(q => ids.Contains(q.SubjectId)).ToListAsync(ct));
        db.Publish(new AssessmentsPurged([id], []), time);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(id, ct);
    }

    /// <summary>Сесія для зміни, під замком рядка: власник або область «все»; інші, хто її бачить, — 403, решта — 404.</summary>
    private async Task<AssessmentSession> ForManage(Guid id, uint version, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        if (!await AssessmentCloser.Lock(db, id, ct)) throw LearningAccess.SessionNotFound();
        var s = await db.AssessmentSessions.FirstAsync(x => x.Id == id, ct);
        await EnsureManages(v, s, ct);
        db.Entry(s).Property<uint>("xmin").OriginalValue = version;
        return s;
    }

    private async Task EnsureManages(Viewer v, AssessmentSession s, CancellationToken ct)
    {
        if (v.Manages(s)) return;
        if (await Visible(v).AnyAsync(x => x.SessionId == s.Id, ct)) throw new ForbiddenException("Сесію змінює її автор або роль з областю «вся компанія».");
        throw LearningAccess.SessionNotFound();
    }

    // ---- Оцінювані ----

    private const int PeopleMax = 100;

    /// <summary>Підрозділи області для вибору людей.</summary>
    public async Task<AssessmentDepartmentListDto> Departments(CancellationToken ct)
    {
        var scope = await access.AssessmentManage(ct);
        var tree = await overview.GetDepartmentTree(scope.Unrestricted ? null : scope.DepartmentIds.ToList(), ct);
        return new AssessmentDepartmentListDto(tree.Select(d => new AssessmentDepartmentDto(d.Id, d.Name, Math.Max(0, d.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Length - 1))).ToList());
    }

    /// <summary>Активні працівники області без самого користувача: підрозділ з підлеглими, пошук за ПІБ або обидва.</summary>
    public async Task<AssessmentPeopleDto> People(Guid? departmentId, string? q, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        if (departmentId is null && (q?.Trim().Length ?? 0) < 3) throw new AppException("validation", "Оберіть підрозділ або введіть щонайменше 3 літери прізвища.");
        if (departmentId is { } d && !v.Scope.Allows(d)) throw LearningAccess.DepartmentNotFound();
        var ids = departmentId is { } root ? (await org.GetSubtree(root, ct)).Append(root).Distinct().Where(v.Scope.Allows).ToList()
            : v.Scope.Unrestricted ? (await overview.GetDepartmentTree(null, ct)).Select(n => n.Id).ToList() : v.Scope.DepartmentIds.ToList();
        var page = await overview.ListEmployees(ids, Kyiv.Today(time), string.IsNullOrWhiteSpace(q) ? null : q.Trim(), null, PeopleMax, ct);
        return new AssessmentPeopleDto(page.Items.Where(e => !v.Selves.Contains(e.PersonId)).Select(e => new AssessmentPersonDto(e.PersonId, e.FullName, e.PositionName, e.DepartmentName)).ToList(),
            page.NextCursor is not null);
    }

    /// <summary>Додає працівників області; самооцінка й керівник додаються одразу (за ролями сесії). Уже додані пропускаються.</summary>
    public async Task<AssessmentSessionDto> AddSubjects(Guid id, AssessmentSubjectsBody b, CancellationToken ct)
    {
        var wanted = (b.PersonIds ?? []).Distinct().ToList();
        if (wanted.Count is 0 or > 100) throw new AppException("validation", "Оберіть від 1 до 100 працівників.");
        var v = await CurrentViewer(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await AssessmentCloser.Lock(db, id, ct)) throw LearningAccess.SessionNotFound();
        var s = await db.AssessmentSessions.FirstAsync(x => x.Id == id, ct);
        await EnsureManages(v, s, ct);
        s.EnsureOpen();
        var placements = await people.Placements(wanted, ct);
        foreach (var p in wanted)
            if (v.Selves.Contains(p) || placements.GetValueOrDefault(p) is not { Active: true, DepartmentId: { } d } || !v.Scope.Allows(d)) throw LearningAccess.PersonNotFound();
        var existing = await db.AssessmentSubjects.Where(x => x.SessionId == id).Select(x => x.PersonId).ToListAsync(ct);
        var added = wanted.Except(existing).Select(p => new AssessmentSubject(id, p, placements[p].DepartmentId!.Value)).ToList();
        if (existing.Count + added.Count > AssessmentLimits.MaxSubjects) throw new AppException("assessment_too_many", $"У сесії — до {AssessmentLimits.MaxSubjects} людей.");
        db.AssessmentSubjects.AddRange(added);
        var raters = await AddDefaultRaters(s, added, [], ct);
        if (s.IsActive) await Invite(id, raters.Select(r => r.PersonId), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(id, ct);
    }

    private static Guid? ManagerOf(PersonPlacement? p) =>
        p is null ? null : p.ManagerPersonId is { } m && m != p.PersonId ? m : p.DepartmentHeadPersonId is { } h && h != p.PersonId ? h : null;

    private async Task<List<AssessmentRater>> AddDefaultRaters(AssessmentSession s, IReadOnlyCollection<AssessmentSubject> subjects, IReadOnlyCollection<AssessmentRater> existing, CancellationToken ct)
    {
        var placements = await people.Placements(subjects.Select(x => x.PersonId), ct);
        var managers = subjects.ToDictionary(x => x.Id, x => ManagerOf(placements.GetValueOrDefault(x.PersonId)));
        var active = await people.Placements(managers.Values.OfType<Guid>(), ct);
        var result = new List<AssessmentRater>();
        foreach (var x in subjects)
        {
            var mine = existing.Where(r => r.SubjectId == x.Id).ToList();
            if (s.Roles.Contains(AssessmentRoles.Self) && mine.All(r => r.PersonId != x.PersonId)) result.Add(new AssessmentRater(x.Id, x.PersonId, AssessmentRoles.Self));
            if (s.Roles.Contains(AssessmentRoles.Manager) && mine.All(r => r.Role != AssessmentRoles.Manager) && managers[x.Id] is { } m && mine.All(r => r.PersonId != m)
                && active.GetValueOrDefault(m) is { Active: true })
                result.Add(new AssessmentRater(x.Id, m, AssessmentRoles.Manager));
        }
        db.AssessmentRaters.AddRange(result);
        return result;
    }

    /// <summary>Одна подія на користувача сесії. Повторне запрошення тієї ж людини лист не дублює (ключ повідомлення — сесія й користувач).</summary>
    private async Task Invite(Guid sessionId, IEnumerable<Guid> personIds, CancellationToken ct)
    {
        foreach (var user in (await people.Users(personIds, ct)).Values.Distinct()) db.Publish(new AssessmentRequested(sessionId, user), time);
    }

    // ---- Картка оцінюваного ----

    public Task<AssessmentCardDto> Card(Guid id, CancellationToken ct) => Card(id, log: true, ct);

    private async Task<AssessmentCardDto> Card(Guid id, bool log, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var v = await CurrentViewer(ct);
        var x = await db.AssessmentSubjects.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (x is null || !v.Sees(x)) throw LearningAccess.AssessmentNotFound();
        if (log) await LogView(id, ct);
        var s = await db.AssessmentSessions.AsNoTracking().FirstAsync(a => a.Id == x.SessionId, ct);
        var raters = await db.AssessmentRaters.AsNoTracking().Where(r => r.SubjectId == id).ToListAsync(ct);
        var cards = await people.Cards(raters.Select(r => r.PersonId).Append(x.PersonId), ct);
        var accounts = await people.Users(raters.Select(r => r.PersonId), ct);
        AssessmentResultDto? result = null;
        AssessmentCommentsDto? comments = null;
        if (s.IsClosed)
        {
            var answers = await scores.Answers(id, ct);
            var minGroup = await scores.Threshold(s, id, v.Selves, ct);
            result = await scores.Result(s, answers, minGroup, ct);
            comments = new AssessmentCommentsDto(
                answers.Where(a => !AssessmentRoles.IsAnonymous(a.Role) && (a.Strengths ?? a.Growth) is not null).OrderByDescending(a => a.Role, StringComparer.Ordinal)
                    .Select(a => new AssessmentNamedCommentDto(a.Role, a.Strengths, a.Growth)).ToList(),
                Shuffled(AssessmentScoring.AnonymousComments(answers, a => a.Strengths, minGroup)), Shuffled(AssessmentScoring.AnonymousComments(answers, a => a.Growth, minGroup)));
        }
        var roles = AssessmentRoles.All.ToList();
        return new AssessmentCardDto(id, s.Id, s.Title, s.Status, s.EndsOn, s.Roles, s.IsDraft ? await MinGroup(ct) : s.MinGroup, Person(cards, x.PersonId),
            raters.Select(r => new AssessmentRaterDto(Person(cards, r.PersonId), r.Role, r.Status, accounts.ContainsKey(r.PersonId)))
                .OrderBy(r => roles.IndexOf(r.Role)).ThenBy(r => r.Person.FullName, StringComparer.Ordinal).ToList(),
            Count(raters.Select(r => r.Status)), result, comments, x.Conclusion.Length == 0 ? null : crypto.Conclusion(id, x.Conclusion), x.ReleasedAt,
            db.Entry(x).Property<uint>("xmin").CurrentValue);
    }

    /// <summary>Два питання перемішуються окремо: однаковий порядок зв'язав би дві відповіді однієї людини.</summary>
    private static IReadOnlyList<string> Shuffled(IReadOnlyList<string> texts)
    {
        var copy = texts.ToArray();
        RandomNumberGenerator.Shuffle(copy.AsSpan());
        return copy;
    }

    private Task LogView(Guid id, CancellationToken ct) => accessLog.Record(EntityType, id, AccessActions.AssessmentView, ct);

    /// <summary>Оцінюваний для зміни: видимий, сесія під замком.</summary>
    private async Task<(AssessmentSubject Subject, AssessmentSession Session)> Load(Guid id, uint? version, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        var sessionId = await db.AssessmentSubjects.Where(a => a.Id == id).Select(a => (Guid?)a.SessionId).FirstOrDefaultAsync(ct) ?? throw LearningAccess.AssessmentNotFound();
        await AssessmentCloser.Lock(db, sessionId, ct);
        var x = await db.AssessmentSubjects.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (x is null || !v.Sees(x)) throw LearningAccess.AssessmentNotFound();
        db.Entry(x).Property<uint>("xmin").OriginalValue = AssessmentInput.Version(version);
        return (x, await db.AssessmentSessions.FirstAsync(a => a.Id == sessionId, ct));
    }

    /// <summary>
    /// Увесь перелік оцінювачів одним PUT. Тих, хто вже відповів чи відмовився, прибрати або змінити не можна: інакше склад групи навколо однієї відповіді
    /// можна було б звузити. Новий оцінювач — активний працівник області або керівник оцінюваного.
    /// </summary>
    public async Task<AssessmentCardDto> SetRaters(Guid id, AssessmentRatersBody b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (x, s) = await Load(id, b.Version, ct);
        s.EnsureOpen();
        var wanted = b.Raters ?? [];
        if (wanted.Count > AssessmentLimits.MaxRaters) throw Invalid($"Оцінювачів — до {AssessmentLimits.MaxRaters}.");
        if (wanted.Select(r => r.PersonId).Distinct().Count() != wanted.Count) throw Invalid("Одна людина оцінює лише в одній ролі.");
        if (wanted.Any(r => r.Role is null || !s.Roles.Contains(r.Role))) throw Invalid("Цієї ролі в сесії немає.");
        if (wanted.Any(r => r.Role == AssessmentRoles.Self != (r.PersonId == x.PersonId))) throw Invalid("Самооцінку дає лише сам працівник.");
        if (wanted.Count(r => r.Role == AssessmentRoles.Manager) > 1) throw Invalid("Керівник — один: його оцінка не анонімна.");

        var current = await db.AssessmentRaters.Where(r => r.SubjectId == id).ToListAsync(ct);
        var keep = wanted.Select(r => (r.PersonId, r.Role!)).ToHashSet();
        var removed = current.Where(r => !keep.Contains((r.PersonId, r.Role))).ToList();
        if (removed.Any(r => !r.IsInvited)) throw new AppException("assessment_rater_locked", "Оцінювача, який уже відповів або відмовився, змінити не можна.", 409);
        var fresh = keep.Where(k => current.All(r => (r.PersonId, r.Role) != k)).ToList();
        var known = current.Select(r => r.PersonId).ToHashSet();
        var scope = await access.AssessmentManage(ct);
        var placements = await people.Placements(fresh.Select(f => f.PersonId).Append(x.PersonId), ct);
        var manager = ManagerOf(placements.GetValueOrDefault(x.PersonId));
        foreach (var (person, _) in fresh)
        {
            if (placements.GetValueOrDefault(person) is not { Active: true, DepartmentId: { } d }) throw LearningAccess.PersonNotFound();
            if (!scope.Allows(d) && person != manager && person != x.PersonId && !known.Contains(person)) throw LearningAccess.PersonNotFound();
        }
        db.AssessmentRaters.RemoveRange(removed);
        // Зміна ролі — видалення й новий рядок з тим самим (оцінюваний, особа): спершу видалення, інакше спрацює унікальність.
        db.Touch(x);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        db.AssessmentRaters.AddRange(fresh.Select(f => new AssessmentRater(id, f.PersonId, f.Item2)));
        if (s.IsActive) await Invite(s.Id, fresh.Select(f => f.PersonId), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Card(id, log: false, ct);
    }

    private static AppException Invalid(string message) => new("assessment_raters_invalid", message);

    /// <summary>Кого можна запросити: без пошуку — керівник, підлеглі й колеги з підрозділу з підказаною роллю; з пошуком — працівники області.</summary>
    public async Task<AssessmentRaterOptionsDto> RaterOptions(Guid id, string? q, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        var x = await db.AssessmentSubjects.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (x is null || !v.Sees(x)) throw LearningAccess.AssessmentNotFound();
        var today = Kyiv.Today(time);
        var own = (await people.Placements([x.PersonId], ct)).GetValueOrDefault(x.PersonId);
        var manager = ManagerOf(own);
        var roles = new Dictionary<Guid, string?>();
        if (manager is { } m) roles[m] = AssessmentRoles.Manager;
        if (own?.DepartmentId is { } dept)
        {
            var departments = (await org.GetSubtree(dept, ct)).Append(dept).Distinct().Where(v.Scope.Allows).ToList();
            var near = departments.Count == 0 ? [] : await facts.ListActiveEmployments(departments, null, null, OptionsMax, ct);
            foreach (var p in (await people.Placements(near.Select(e => e.PersonId), ct)).Values.Where(p => p.Active && p.PersonId != x.PersonId && p.PersonId != manager))
                if (ManagerOf(p) == x.PersonId) roles[p.PersonId] = AssessmentRoles.Report;
                else if (p.DepartmentId == dept) roles[p.PersonId] = AssessmentRoles.Peer;
        }
        if (string.IsNullOrWhiteSpace(q))
        {
            var cards = await people.Cards(roles.Keys, ct);
            var order = AssessmentRoles.All.ToList();
            return new AssessmentRaterOptionsDto(roles.Select(r => new AssessmentRaterOptionDto(Person(cards, r.Key), r.Value))
                .OrderBy(o => order.IndexOf(o.SuggestedRole!)).ThenBy(o => o.Person.FullName, StringComparer.Ordinal).ToList());
        }
        var scope = v.Scope.Unrestricted ? (await overview.GetDepartmentTree(null, ct)).Select(n => n.Id).ToList() : v.Scope.DepartmentIds.ToList();
        var found = await overview.ListEmployees(scope, today, q.Trim(), null, 25, ct);
        return new AssessmentRaterOptionsDto(found.Items.Where(e => e.PersonId != x.PersonId)
            .Select(e => new AssessmentRaterOptionDto(new AssessmentPersonDto(e.PersonId, e.FullName, e.PositionName, e.DepartmentName), roles.GetValueOrDefault(e.PersonId))).ToList());
    }

    /// <summary>Прибрати людину із сесії до завершення: її анкети й зібрані відповіді видаляються.</summary>
    public async Task<AssessmentSessionDto> RemoveSubject(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (x, s) = await Load(id, b?.Version, ct);
        await EnsureManages(await CurrentViewer(ct), s, ct);
        s.EnsureOpen();
        db.AssessmentSubjects.Remove(x);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Get(s.Id, ct);
    }

    public async Task<AssessmentCardDto> SetConclusion(Guid id, AssessmentConclusionBody b, CancellationToken ct)
    {
        var text = b.Conclusion?.Trim() ?? "";
        if (text.Length is 0 or > AssessmentLimits.MaxConclusion) throw new AppException("conclusion_invalid", $"Висновок — обов'язковий, до {AssessmentLimits.MaxConclusion} символів.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (x, s) = await Load(id, b.Version, ct);
        EnsureClosed(s);
        x.SetConclusion(crypto.ProtectConclusion(id, text), access.Me);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Card(id, log: false, ct);
    }

    /// <summary>Відкрити результат працівнику: оцінки за групами й висновок, без коментарів. Після цього висновок не змінюється.</summary>
    public async Task<AssessmentCardDto> Release(Guid id, LearningVersionBody? b, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (x, s) = await Load(id, b?.Version, ct);
        EnsureClosed(s);
        x.Release(time.GetUtcNow(), access.Me);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await Card(id, log: false, ct);
    }

    private static void EnsureClosed(AssessmentSession s)
    {
        if (!s.IsClosed) throw AssessmentSession.StatusInvalid("Спершу завершіть сесію: до того результатів немає.");
    }

    // ---- Допоміжне ----

    private static readonly AssessmentProgressDto Empty = new(0, 0, 0);

    private static AssessmentProgressDto Count(IEnumerable<string> statuses)
    {
        var list = statuses.ToList();
        var declined = list.Count(s => s == AssessmentRaterStatuses.Declined);
        return new AssessmentProgressDto(list.Count(s => s == AssessmentRaterStatuses.Submitted), list.Count - declined, declined);
    }

    private async Task<Dictionary<Guid, AssessmentProgressDto>> Progress(List<Guid> subjectIds, CancellationToken ct) =>
        (await db.AssessmentRaters.AsNoTracking().Where(r => subjectIds.Contains(r.SubjectId)).Select(r => new { r.SubjectId, r.Status }).ToListAsync(ct))
        .GroupBy(r => r.SubjectId).ToDictionary(g => g.Key, g => Count(g.Select(r => r.Status)));

    private async Task<Dictionary<Guid, (string Title, bool IsSample)>> Models(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return (await db.CompetencyModels.AsNoTracking().Where(m => list.Contains(m.Id)).Select(m => new { m.Id, m.Title, m.IsSample }).ToListAsync(ct))
            .ToDictionary(m => m.Id, m => (m.Title, m.IsSample));
    }

    private async Task<Dictionary<Guid, string>> UserNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return list.Count == 0 ? [] : (await users.GetUsers(list, ct)).ToDictionary(u => u.UserId, u => u.Name);
    }

    internal static AssessmentPersonDto Person(IReadOnlyDictionary<Guid, EmployeeCard> cards, Guid personId) =>
        cards.TryGetValue(personId, out var c) ? new AssessmentPersonDto(personId, c.FullName, c.PositionName, c.DepartmentName) : new AssessmentPersonDto(personId, "—", null, null);
}
