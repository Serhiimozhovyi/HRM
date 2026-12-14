using Hrm.Modules.Access.Contracts;
using Hrm.Modules.Audit.Contracts;
using Hrm.Modules.Development.Contracts;
using Hrm.Modules.Development.Domain;
using Hrm.Modules.Development.Infrastructure;
using Hrm.Modules.Org.Contracts;
using Hrm.Platform.Domain;
using Hrm.Platform.Features;
using Hrm.Platform.Idempotency;
using Hrm.Platform.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hrm.Modules.Development.Application;

// ---- DTO ІПР (префікс DevelopmentPlan / MyDevelopmentPlan: імена OpenAPI унікальні) ----

public sealed record DevelopmentPlanPersonDto(Guid PersonId, string FullName, string? PositionName, string? DepartmentName);

/// <summary>Виконано / усього дій без вилучених.</summary>
public sealed record DevelopmentPlanProgressDto(int Done, int Total);

/// <summary>
/// Дія плану. Для курсу й програми — статус призначення чи запису PR 1; <c>DoneBy</c> — <c>user</c> або <c>learning</c>. <c>Blocked</c> — відкрита дія з навчання,
/// чиє призначення чи запис скасовано або курс чи програму архівовано: сама не закриється, її треба замінити (див. <see cref="IdpRules.Blocked"/>).
/// </summary>
public sealed record DevelopmentPlanActionDto(
    Guid Id, int Position, string Kind, string? Title, Guid? CourseId, string? CourseTitle, Guid? ProgramId, string? ProgramTitle, Guid? AssignmentId, string? AssignmentStatus,
    Guid? ProgramEnrolmentId, string? EnrolmentStatus, DateOnly? DueOn, string Status, DateOnly? DoneOn, string? DoneBy, string? DoneByUserName, bool Blocked);

public sealed record DevelopmentPlanGoalDto(Guid Id, int Position, string Title, DateOnly? DueOn, string Status, IReadOnlyList<DevelopmentPlanActionDto> Actions);

/// <summary>Перегляд або підсумковий запис закриття чи скасування (<c>Closing</c>): коментар, знімок прогресу, хто провів.</summary>
public sealed record DevelopmentPlanReviewDto(Guid Id, DateOnly ReviewedOn, bool Closing, string? Comment, int DoneActions, int TotalActions, string? ByUserName, DateTimeOffset CreatedAt);

/// <summary>
/// Картка ІПР для <c>development.idp.manage</c>. <c>NominationId</c> — лише якщо користувач сам бачить цю номінацію в резерві (інакше null). Без підсумкової
/// оцінки. <c>Warnings</c> — <c>idp_text_mentions_reserve</c>, коли назва, ціль, дія чи коментар перегляду або закриття (усе це бачить працівник) згадує резерв
/// (не блокує).
/// </summary>
public sealed record DevelopmentPlanDto(
    Guid Id, DevelopmentPlanPersonDto Person, Guid DepartmentId, string? DepartmentName, Guid? NominationId, string Title, DateOnly PeriodFrom, DateOnly PeriodTo,
    string Status, Guid OwnerUserId, string? OwnerName, bool IsOwner, DateTimeOffset? ActivatedAt, DateTimeOffset? ContentChangedAt, DateTimeOffset? AcknowledgedAt,
    bool ChangedSinceAcknowledged, DateOnly? NextReviewOn, bool ReviewDue, DateTimeOffset? ClosedAt, string? CancelReason, DevelopmentPlanProgressDto Progress,
    IReadOnlyList<DevelopmentPlanGoalDto> Goals, IReadOnlyList<DevelopmentPlanReviewDto> Reviews, IReadOnlyList<string> Warnings, DateTimeOffset CreatedAt, uint Version);

/// <summary>Рядок списку ІПР: без цілей, дій і коментарів (журнал доступу не пишеться).</summary>
public sealed record DevelopmentPlanSummaryDto(
    Guid Id, DevelopmentPlanPersonDto Person, Guid DepartmentId, string? DepartmentName, string Title, DateOnly PeriodFrom, DateOnly PeriodTo, string Status,
    string? OwnerName, bool IsOwner, DateOnly? NextReviewOn, bool ReviewDue, bool ChangedSinceAcknowledged, DevelopmentPlanProgressDto Progress, uint Version);

public sealed record DevelopmentPlanPageDto(IReadOnlyList<DevelopmentPlanSummaryDto> Items, string? NextCursor);

/// <summary>Свій ІПР працівника: без <c>nominationId</c>, попереджень і вилучених цілей та дій; <c>ChangedSinceAcknowledged</c> — «План змінено».</summary>
public sealed record MyDevelopmentPlanDto(
    Guid Id, string Title, DateOnly PeriodFrom, DateOnly PeriodTo, string Status, string? OwnerName, DateTimeOffset? ActivatedAt, DateTimeOffset? ContentChangedAt,
    DateTimeOffset? AcknowledgedAt, bool ChangedSinceAcknowledged, DateOnly? NextReviewOn, DateTimeOffset? ClosedAt, DevelopmentPlanProgressDto Progress,
    IReadOnlyList<DevelopmentPlanGoalDto> Goals, IReadOnlyList<DevelopmentPlanReviewDto> Reviews, uint Version);

/// <summary>«Мій план розвитку»: активний план (null — немає) і закриті (Q-180). Без зв'язку з особою — <c>Linked = false</c>.</summary>
public sealed record MyDevelopmentPlansDto(bool Linked, MyDevelopmentPlanDto? Current, IReadOnlyList<MyDevelopmentPlanDto> Closed);

public sealed record DevelopmentPlanBody(Guid? PersonId, string? Title, DateOnly? PeriodFrom, DateOnly? PeriodTo, Guid? NominationId);

public sealed record DevelopmentPlanActionBody(Guid? Id, string? Kind, [property: Sensitive] string? Title, Guid? CourseId, Guid? ProgramId, DateOnly? DueOn);

public sealed record DevelopmentPlanGoalBody(Guid? Id, [property: Sensitive] string? Title, DateOnly? DueOn, IReadOnlyList<DevelopmentPlanActionBody>? Actions);

public sealed record DevelopmentPlanUpdateBody(string? Title, DateOnly? PeriodFrom, DateOnly? PeriodTo, IReadOnlyList<DevelopmentPlanGoalBody>? Goals, uint? Version);

public sealed record DevelopmentPlanReviewBody([property: Sensitive] string? Comment, DateOnly? NextReviewOn, uint? Version);

/// <summary>Закриття (коментар обов'язковий) і скасування (коментар обов'язковий для активного плану).</summary>
public sealed record DevelopmentPlanCommentBody([property: Sensitive] string? Comment, uint? Version);

/// <summary>Прогрес активних ІПР осіб (для списку наступників резерву): виконано / усього дій без вилучених. Тогл <c>development.idp</c> вимкнено — порожньо.</summary>
internal sealed class PlanProgress(DevelopmentDbContext db, IFeatureToggles toggles)
{
    public async Task<Dictionary<Guid, ReserveIdpDto>> Active(IReadOnlyCollection<Guid> personIds, CancellationToken ct)
    {
        if (personIds.Count == 0 || !await toggles.IsEnabled(DevelopmentFeatureKeys.Idp, ct)) return [];
        var ids = personIds.Distinct().ToList();
        var rows = await db.Idps.AsNoTracking().Where(p => ids.Contains(p.PersonId) && p.Status == IdpStatuses.Active)
            .GroupJoin(db.IdpActions, p => p.Id, a => a.IdpId, (p, actions) => new { p.PersonId, Statuses = actions.Select(a => a.Status).ToList() }).ToListAsync(ct);
        return rows.ToDictionary(r => r.PersonId, r =>
        {
            var (done, total) = IdpRules.Progress(r.Statuses);
            return new ReserveIdpDto(done, total);
        });
    }
}

/// <summary>
/// ІПР (БВ-8): план, цілі й дії (курс і програма — через призначення й запис PR 1), активація, повторне ознайомлення, перегляди, закриття, скасування,
/// <c>/me/idp</c>. Видимість: <c>development.idp.manage</c> в області плану, лише зі зв'язком з особою (fail-closed), власного плану не бачить і не веде ніхто
/// (однаковий 404). Картка — з журналом доступу <c>idp_view</c> до відповіді, у змінах — до <c>SaveChanges</c> (збій — 503, нічого не збережено).
/// </summary>
internal sealed class LearningPlans(
    DevelopmentDbContext db, LearningAccess access, LearningPeople people, LearningCrypto crypto, CursorProtector cursors, AssignmentFactory factory,
    ProgramEnroller enroller, ReserveViewers reserveViewers, IOrgDirectory org, IEmploymentFacts facts, IAccessDirectory users, IAccessLog accessLog, ISettings settings,
    IFeatureToggles toggles, TimeProvider time, ILogger<LearningPlans> logger)
{
    public const string EntityType = "develop.idp";
    private const int PageSize = 50;
    private const string GoalTable = "idp_goal";
    private const string ActionTable = "idp_action";
    private const string ReviewTable = "idp_review";

    private sealed record Cursor(Guid Id);

    /// <summary>Me — особа глядача або null без зв'язку з працівником: область права idp.manage від зв'язку не залежить.</summary>
    private sealed record Viewer(Guid? Me, DepartmentScope Scope)
    {
        public bool Sees(Guid personId, Guid departmentId) => personId != Me && Scope.Allows(departmentId);
    }

    /// <summary>Глядач ІПР: область права idp.manage; без зв'язку з особою (Me = null) — та сама область (рішення 2026-12-14, адміністратор навчання).</summary>
    private async Task<Viewer> CurrentViewer(CancellationToken ct) => new(access.Employee, await access.Idp(ct));

    /// <summary>Створення вимагає зв'язку з особою: власний план не веде ніхто.</summary>
    private async Task<(Guid Me, DepartmentScope Scope)> LinkedViewer(CancellationToken ct) =>
        access.Employee is { } me ? (me, await access.Idp(ct)) : throw PersonLinkRequired();

    private static AppException PersonLinkRequired() =>
        new("person_link_required", "Ваш обліковий запис не пов'язано з працівником: план розвитку створити не можна (власний план не веде ніхто).");

    private static uint RequireVersion(uint? version) =>
        version ?? throw new AppException("version_required", "Вкажіть версію плану (version): зміна не повинна перезаписати чужу.");

    private Task<int> Setting(string key, int defaultValue, int min, int max, CancellationToken ct) => DevelopmentSettings.Bounded(settings, key, defaultValue, min, max, logger, ct);

    private Task<int> ReviewMonths(CancellationToken ct) => Setting(DevelopmentSettings.IdpReviewMonths, DevelopmentSettings.DefaultIdpReviewMonths, 1, 12, ct);

    private Task<int> NoticeDays(CancellationToken ct) => Setting(DevelopmentSettings.IdpReviewNoticeDays, DevelopmentSettings.DefaultIdpReviewNoticeDays, 0, 90, ct);

    /// <summary>Рядок <c>idp_view</c>: для змін — до <c>SaveChanges</c> (збій — 503 без збережених змін).</summary>
    private Task LogView(Guid id, CancellationToken ct) => accessLog.Record(EntityType, id, AccessActions.IdpView, ct);

    // ---- Читання ----

    public async Task<DevelopmentPlanPageDto> List(Guid? departmentId, string? status, bool? reviewDue, string? cursor, CancellationToken ct)
    {
        if (status is not (null or "" or "open" or "all") && !IdpStatuses.All.Contains(status))
            throw new AppException("validation", "status — draft, active, closed, cancelled, open або all.");
        var v = await CurrentViewer(ct);
        var q = db.Idps.AsNoTracking();
        if (v.Me is { } me) q = q.Where(p => p.PersonId != me);
        if (!v.Scope.Unrestricted)
        {
            var allowed = v.Scope.DepartmentIds.ToList();
            q = q.Where(p => allowed.Contains(p.DepartmentId));
        }
        if (departmentId is { } d)
        {
            if (!v.Scope.Allows(d)) throw LearningAccess.DepartmentNotFound();
            var sub = (await org.GetSubtree(d, ct)).ToList();
            q = q.Where(p => sub.Contains(p.DepartmentId));
        }
        q = status switch
        {
            null or "" or "open" => q.Where(p => p.Status == IdpStatuses.Draft || p.Status == IdpStatuses.Active),
            "all" => q,
            _ => q.Where(p => p.Status == status)
        };
        var today = Kyiv.Today(time);
        var notice = await NoticeDays(ct);
        if (reviewDue == true)
        {
            var edge = today.AddDays(notice);
            q = q.Where(p => p.Status == IdpStatuses.Active && p.NextReviewOn != null && p.NextReviewOn <= edge);
        }
        if (cursors.Unprotect<Cursor>(cursor) is { } c) q = q.Where(p => p.Id.CompareTo(c.Id) < 0);
        var rows = await q.OrderByDescending(p => p.Id).Take(PageSize + 1).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        if (page.Count == 0) return new DevelopmentPlanPageDto([], null);
        var ids = page.Select(p => p.Id).ToList();
        var statuses = (await db.IdpActions.AsNoTracking().Where(a => ids.Contains(a.IdpId)).Select(a => new { a.IdpId, a.Status }).ToListAsync(ct))
            .GroupBy(a => a.IdpId).ToDictionary(g => g.Key, g => g.Select(a => a.Status).ToList());
        var versions = await Versions(ids, ct);
        var cards = await people.Cards(page.Select(p => p.PersonId), ct);
        var depts = await facts.GetDepartmentNames(page.Select(p => p.DepartmentId).Distinct().ToList(), ct);
        var names = await UserNames(page.Select(p => p.OwnerUserId), ct);
        var items = page.Select(p =>
        {
            var (done, total) = IdpRules.Progress(statuses.GetValueOrDefault(p.Id) ?? []);
            return new DevelopmentPlanSummaryDto(p.Id, Person(cards, p.PersonId), p.DepartmentId, depts.GetValueOrDefault(p.DepartmentId), p.Title, p.PeriodFrom, p.PeriodTo,
                p.Status, names.GetValueOrDefault(p.OwnerUserId), p.OwnerUserId == access.Me, p.NextReviewOn,
                p.IsActive && IdpRules.ReviewDue(p.NextReviewOn, today, notice), p.ChangedSinceAcknowledged, new DevelopmentPlanProgressDto(done, total),
                versions.GetValueOrDefault(p.Id));
        }).ToList();
        return new DevelopmentPlanPageDto(items, rows.Count > PageSize ? cursors.Protect(new Cursor(page[^1].Id)) : null);
    }

    public Task<DevelopmentPlanDto> Get(Guid id, CancellationToken ct) => Card(id, log: true, ct);

    /// <summary>Картка. <paramref name="log"/> = false — лише для відповіді зміни, яка вже записала <c>idp_view</c> до <c>SaveChanges</c>.</summary>
    private async Task<DevelopmentPlanDto> Card(Guid id, bool log, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        var p = await db.Idps.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || !v.Sees(p.PersonId, p.DepartmentId)) throw LearningAccess.IdpNotFound();
        // Журнал доступу до читання й розшифрування (fail-closed): збій — 503 без даних.
        if (log) await LogView(id, ct);
        var content = await Content(p, includeDropped: true, ct);
        var cards = await people.Cards([p.PersonId], ct);
        var dept = (await facts.GetDepartmentNames([p.DepartmentId], ct)).GetValueOrDefault(p.DepartmentId);
        var owner = (await UserNames([p.OwnerUserId], ct)).GetValueOrDefault(p.OwnerUserId);
        var today = Kyiv.Today(time);
        var notice = await NoticeDays(ct);
        var texts = new List<string?> { p.Title };
        foreach (var g in content.Goals.Where(g => g.Status != IdpItemStatuses.Dropped))
        {
            texts.Add(g.Title);
            texts.AddRange(g.Actions.Where(a => a.Status != IdpItemStatuses.Dropped).Select(a => a.Title));
        }
        // Коментарі переглядів і підсумок закриття чи скасування працівник теж бачить (/me/idp): перевіряються так само.
        texts.AddRange(content.Reviews.Select(r => r.Comment));
        return new DevelopmentPlanDto(p.Id, Person(cards, p.PersonId), p.DepartmentId, dept, await VisibleNomination(p, ct), p.Title, p.PeriodFrom, p.PeriodTo, p.Status,
            p.OwnerUserId, owner, p.OwnerUserId == access.Me, p.ActivatedAt, p.ContentChangedAt, p.AcknowledgedAt, p.ChangedSinceAcknowledged, p.NextReviewOn,
            p.IsActive && IdpRules.ReviewDue(p.NextReviewOn, today, notice), p.ClosedAt, p.CancelReason, content.Progress, content.Goals, content.Reviews,
            IdpRules.Warnings(texts), p.CreatedAt, (await Versions([p.Id], ct)).GetValueOrDefault(p.Id));
    }

    /// <summary>Номінація плану — лише якщо користувач сам бачить її в резерві (тогл, область, без своєї номінації й своєї посади); інакше null.</summary>
    private async Task<Guid?> VisibleNomination(Idp p, CancellationToken ct)
    {
        if (p.NominationId is not { } nid || !await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct)) return null;
        var n = await db.Nominations.AsNoTracking().Where(x => x.Id == nid)
            .Join(db.KeyPositions, x => x.KeyPositionId, k => k.Id, (x, k) => new { x.PersonId, x.DepartmentId, KeyId = k.Id, KeyDepartmentId = k.DepartmentId }).FirstOrDefaultAsync(ct);
        if (n is null) return null;
        var rv = await reserveViewers.Current(ct);
        return ReserveVisibility.Nomination(rv, n.KeyId, n.KeyDepartmentId, n.PersonId, n.DepartmentId) == ReserveAccessLevel.None ? null : nid;
    }

    private sealed record PlanContent(List<DevelopmentPlanGoalDto> Goals, List<DevelopmentPlanReviewDto> Reviews, DevelopmentPlanProgressDto Progress);

    /// <summary>Цілі, дії (з розшифрованими текстами, назвами курсів і програм, станом навчання) і перегляди плану.</summary>
    private async Task<PlanContent> Content(Idp p, bool includeDropped, CancellationToken ct)
    {
        var goals = await db.IdpGoals.AsNoTracking().Where(g => g.IdpId == p.Id).OrderBy(g => g.Position).ThenBy(g => g.Id).ToListAsync(ct);
        var actions = await db.IdpActions.AsNoTracking().Where(a => a.IdpId == p.Id).OrderBy(a => a.Position).ThenBy(a => a.Id).ToListAsync(ct);
        var reviews = await db.IdpReviews.AsNoTracking().Where(r => r.IdpId == p.Id).OrderByDescending(r => r.ReviewedOn).ThenByDescending(r => r.Id).Take(100).ToListAsync(ct);
        var courseIds = actions.Where(a => a.CourseId is not null).Select(a => a.CourseId!.Value).Distinct().ToList();
        var programIds = actions.Where(a => a.ProgramId is not null).Select(a => a.ProgramId!.Value).Distinct().ToList();
        var assignmentIds = actions.Where(a => a.AssignmentId is not null).Select(a => a.AssignmentId!.Value).ToList();
        var enrolmentIds = actions.Where(a => a.ProgramEnrolmentId is not null).Select(a => a.ProgramEnrolmentId!.Value).ToList();
        var courses = await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id)).Select(c => new { c.Id, c.Title, c.Status }).ToDictionaryAsync(c => c.Id, ct);
        var programs = await db.Programs.AsNoTracking().Where(x => programIds.Contains(x.Id)).Select(x => new { x.Id, x.Title, x.Status }).ToDictionaryAsync(x => x.Id, ct);
        var assignments = await db.Assignments.AsNoTracking().Where(a => assignmentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Status, ct);
        var enrolments = await db.Enrolments.AsNoTracking().Where(e => enrolmentIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Status, ct);
        var names = await UserNames(actions.Where(a => a.DoneByUserId is not null).Select(a => a.DoneByUserId!.Value).Concat(reviews.Select(r => r.ByUserId)), ct);
        var goalDtos = goals.Where(g => includeDropped || !g.IsDropped).Select(g => new DevelopmentPlanGoalDto(g.Id, g.Position, crypto.Idp(GoalTable, g.Id, "title", g.Title), g.DueOn,
            g.Status, actions.Where(a => a.GoalId == g.Id && (includeDropped || !a.IsDropped)).Select(a => new DevelopmentPlanActionDto(a.Id, a.Position, a.Kind,
                NullIfEmpty(crypto.Idp(ActionTable, a.Id, "title", a.Title)), a.CourseId, a.CourseId is { } cid ? courses.GetValueOrDefault(cid)?.Title : null, a.ProgramId,
                a.ProgramId is { } pid ? programs.GetValueOrDefault(pid)?.Title : null, a.AssignmentId, a.AssignmentId is { } aid ? assignments.GetValueOrDefault(aid) : null,
                a.ProgramEnrolmentId, a.ProgramEnrolmentId is { } eid ? enrolments.GetValueOrDefault(eid) : null, a.DueOn, a.Status, a.DoneOn, a.DoneBy,
                a.DoneByUserId is { } u ? names.GetValueOrDefault(u) : null,
                IdpRules.Blocked(a.Status, a.Kind, a.AssignmentId is { } ba ? assignments.GetValueOrDefault(ba) : null,
                    a.ProgramEnrolmentId is { } be ? enrolments.GetValueOrDefault(be) : null, a.CourseId is { } bc ? courses.GetValueOrDefault(bc)?.Status : null,
                    a.ProgramId is { } bp ? programs.GetValueOrDefault(bp)?.Status : null))).ToList())).ToList();
        var reviewDtos = reviews.Select(r => new DevelopmentPlanReviewDto(r.Id, r.ReviewedOn, r.Closing, NullIfEmpty(crypto.Idp(ReviewTable, r.Id, "comment", r.Comment)),
            r.DoneActions, r.TotalActions, names.GetValueOrDefault(r.ByUserId), r.CreatedAt)).ToList();
        var (done, total) = IdpRules.Progress(actions.Select(a => a.Status));
        return new PlanContent(goalDtos, reviewDtos, new DevelopmentPlanProgressDto(done, total));
    }

    private async Task<Dictionary<Guid, uint>> Versions(List<Guid> ids, CancellationToken ct) =>
        await db.Idps.AsNoTracking().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, V = EF.Property<uint>(p, "xmin") }).ToDictionaryAsync(x => x.Id, x => x.V, ct);

    private async Task<Dictionary<Guid, string>> UserNames(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        if (list.Count == 0) return [];
        return (await users.GetUsers(list, ct)).ToDictionary(u => u.UserId, u => u.Name);
    }

    private static DevelopmentPlanPersonDto Person(IReadOnlyDictionary<Guid, EmployeeCard> cards, Guid personId) =>
        cards.TryGetValue(personId, out var c) ? new DevelopmentPlanPersonDto(personId, c.FullName, c.PositionName, c.DepartmentName) : new DevelopmentPlanPersonDto(personId, "—", null, null);

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    // ---- Свій план ----

    public async Task<MyDevelopmentPlansDto> Mine(CancellationToken ct)
    {
        if (access.Employee is not { } me) return new MyDevelopmentPlansDto(false, null, []);
        var plans = await db.Idps.AsNoTracking().Where(p => p.PersonId == me && (p.Status == IdpStatuses.Active || p.Status == IdpStatuses.Closed))
            .OrderByDescending(p => p.Status == IdpStatuses.Active).ThenByDescending(p => p.ClosedAt).Take(21).ToListAsync(ct);
        var versions = await Versions(plans.Select(p => p.Id).ToList(), ct);
        var owners = await UserNames(plans.Select(p => p.OwnerUserId), ct);
        var result = new List<MyDevelopmentPlanDto>();
        foreach (var p in plans)
        {
            var c = await Content(p, includeDropped: false, ct);
            result.Add(new MyDevelopmentPlanDto(p.Id, p.Title, p.PeriodFrom, p.PeriodTo, p.Status, owners.GetValueOrDefault(p.OwnerUserId), p.ActivatedAt, p.ContentChangedAt,
                p.AcknowledgedAt, p.ChangedSinceAcknowledged, p.NextReviewOn, p.ClosedAt, c.Progress, c.Goals, c.Reviews, versions.GetValueOrDefault(p.Id)));
        }
        return new MyDevelopmentPlansDto(true, result.FirstOrDefault(x => x.Status == IdpStatuses.Active), result.Where(x => x.Status == IdpStatuses.Closed).ToList());
    }

    /// <summary>
    /// Ознайомлення з активним планом; <c>version</c> обов'язкова (422 <c>version_required</c>) — версія, яку бачив працівник: план змінили — 409 <c>concurrency</c>
    /// (інакше працівник «підтвердив» би зміст, якого не бачив).
    /// </summary>
    public async Task<MyDevelopmentPlansDto> Acknowledge(LearningVersionBody? body, CancellationToken ct)
    {
        if (access.Employee is not { } me) throw LearningAccess.IdpNotFound();
        var p = await db.Idps.FirstOrDefaultAsync(x => x.PersonId == me && x.Status == IdpStatuses.Active, ct) ?? throw LearningAccess.IdpNotFound();
        db.Entry(p).Property<uint>("xmin").OriginalValue = RequireVersion(body?.Version);
        p.Acknowledge(time.GetUtcNow());
        db.Touch(p);
        await db.SaveChangesAsync(ct);
        return await Mine(ct);
    }

    // ---- Створення й зміст ----

    public async Task<DevelopmentPlanDto> Create(DevelopmentPlanBody b, CancellationToken ct)
    {
        var v = await LinkedViewer(ct);
        if (b.PersonId is not { } personId) throw LearningAccess.PersonNotFound();
        if (personId == v.Me) throw new AppException("idp_self_forbidden", "Власний план розвитку веде інший керівник, HRBP чи адміністратор навчання.");
        var title = CheckTitle(b.Title);
        var (from, to) = CheckPeriod(b.PeriodFrom, b.PeriodTo);
        var placement = (await people.Placements([personId], ct)).GetValueOrDefault(personId);
        // Особа поза областю (за основним місцем), невідома чи неактивна — 404, як відсутня.
        if (placement is not { Active: true, DepartmentId: { } dept } || !v.Scope.Allows(dept)) throw LearningAccess.PersonNotFound();
        var existing = await db.Idps.AsNoTracking().Where(p => p.PersonId == personId && (p.Status == IdpStatuses.Draft || p.Status == IdpStatuses.Active))
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (existing is { } eid) throw AlreadyOpen(eid);
        if (b.NominationId is { } nid) await CheckNomination(nid, personId, ct);
        var id = Guid.CreateVersion7();
        db.Idps.Add(new Idp(id, personId, dept, b.NominationId, title, from, to, access.Me));
        await LogView(id, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            var raced = await db.Idps.AsNoTracking().Where(p => p.PersonId == personId && (p.Status == IdpStatuses.Draft || p.Status == IdpStatuses.Active)).Select(p => p.Id).FirstAsync(ct);
            throw AlreadyOpen(raced);
        }
        return await Card(id, log: false, ct);
    }

    private static AppException AlreadyOpen(Guid id) =>
        new("idp_already_open", "У працівника вже є чернетка чи активний план розвитку.", 409, new Dictionary<string, object?> { ["idpId"] = id });

    /// <summary>Номінація — лише цієї особи, активна й видима автору в резерві (тогл, область); інакше 404 <c>nomination_not_found</c>, як відсутня.</summary>
    private async Task CheckNomination(Guid nominationId, Guid personId, CancellationToken ct)
    {
        if (!await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct)) throw LearningAccess.NominationNotFound();
        var n = await db.Nominations.AsNoTracking().Where(x => x.Id == nominationId && x.Status == NominationStatuses.Active)
            .Join(db.KeyPositions, x => x.KeyPositionId, k => k.Id, (x, k) => new { x.PersonId, x.DepartmentId, KeyId = k.Id, KeyDepartmentId = k.DepartmentId }).FirstOrDefaultAsync(ct);
        if (n is null || n.PersonId != personId
            || ReserveVisibility.Nomination(await reserveViewers.Current(ct), n.KeyId, n.KeyDepartmentId, n.PersonId, n.DepartmentId) == ReserveAccessLevel.None)
            throw LearningAccess.NominationNotFound();
    }

    private static string CheckTitle(string? title)
    {
        var t = title?.Trim() ?? "";
        if (t.Length == 0 || t.Length > IdpRules.MaxTitle) throw new AppException("idp_title_invalid", $"Назва плану — від 1 до {IdpRules.MaxTitle} символів, без персональних даних.");
        return t;
    }

    private static (DateOnly From, DateOnly To) CheckPeriod(DateOnly? from, DateOnly? to)
    {
        if (from is not { } f || to is not { } t || !IdpRules.PeriodValid(f, t))
            throw new AppException("idp_period_invalid", $"Період плану: початок не пізніше кінця, не довше {IdpRules.MaxPeriodMonths} місяців.");
        return (f, t);
    }

    /// <summary>План для зміни: видимий глядачу (інакше 404), з перевіркою версії (<c>xmin</c>), якщо її передано.</summary>
    private async Task<Idp> ForManage(Guid id, uint? version, CancellationToken ct)
    {
        var v = await CurrentViewer(ct);
        var p = await db.Idps.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || !v.Sees(p.PersonId, p.DepartmentId)) throw LearningAccess.IdpNotFound();
        if (version is { } ver) db.Entry(p).Property<uint>("xmin").OriginalValue = ver;
        return p;
    }

    private IdpContentGoal ContentOf(IdpGoal g, IEnumerable<IdpAction> actions) =>
        new(g.Id, crypto.Idp(GoalTable, g.Id, "title", g.Title), g.DueOn, g.IsDropped,
            actions.Where(a => a.GoalId == g.Id).Select(a => new IdpContentAction(a.Id, a.Kind, crypto.Idp(ActionTable, a.Id, "title", a.Title), a.CourseId, a.ProgramId, a.DueOn,
                a.IsDropped)).ToList());

    /// <summary>
    /// Уся структура одним PUT з версією. Елемент без id створюється; відсутній — у чернетці видаляється, в активному плані стає <c>dropped</c> (дія курсу
    /// скасовує незавершене призначення ІПР — <c>idp_removed</c>, програми — запис ІПР). Нова дія курсу чи програми в активному плані — призначення одразу.
    /// Зміна змісту активного плану скидає ознайомлення (<c>development.idp-updated</c>, лише в застосунку).
    /// </summary>
    public async Task<DevelopmentPlanDto> Update(Guid id, DevelopmentPlanUpdateBody b, CancellationToken ct)
    {
        var p = await ForManage(id, b.Version, ct);
        RequireVersion(b.Version);
        p.EnsureOpen();
        var title = CheckTitle(b.Title);
        var (from, to) = CheckPeriod(b.PeriodFrom, b.PeriodTo);
        var today = Kyiv.Today(time);
        var maxGoals = await Setting(DevelopmentSettings.IdpMaxGoals, DevelopmentSettings.DefaultIdpMaxGoals, 1, 50, ct);
        var maxActions = await Setting(DevelopmentSettings.IdpMaxActionsPerGoal, DevelopmentSettings.DefaultIdpMaxActionsPerGoal, 1, 50, ct);
        var goals = await db.IdpGoals.Where(g => g.IdpId == id).ToListAsync(ct);
        var actions = await db.IdpActions.Where(a => a.IdpId == id).ToListAsync(ct);
        var before = IdpRules.Fingerprint(p.Title, p.PeriodFrom, p.PeriodTo, goals.Select(g => ContentOf(g, actions)).ToList());
        var bodyGoals = b.Goals ?? [];
        var goalById = goals.ToDictionary(g => g.Id);
        var actionById = actions.ToDictionary(a => a.Id);
        var liveGoals = bodyGoals.Count(g => g.Id is not { } gid || !goalById.TryGetValue(gid, out var eg) || !eg.IsDropped);
        if (liveGoals > maxGoals) throw new AppException("idp_too_many_goals", $"У плані — не більше {maxGoals} цілей.");
        var active = p.IsActive;
        var keptGoals = new HashSet<Guid>();
        var keptActions = new HashSet<Guid>();
        var added = new List<IdpAction>();
        var refs = await References(bodyGoals, actionById, ct);
        for (var gi = 0; gi < bodyGoals.Count; gi++)
        {
            var gb = bodyGoals[gi];
            IdpGoal goal;
            if (gb.Id is { } gid)
            {
                if (!goalById.TryGetValue(gid, out goal!)) throw new AppException("idp_goal_invalid", "Ціль не належить цьому плану.");
                if (!keptGoals.Add(gid)) throw new AppException("idp_goal_invalid", "Ціль повторюється.");
                // Вилучена ціль лишається вилученою (зміни ігноруються) разом з діями.
                if (goal.IsDropped)
                {
                    foreach (var a in actions.Where(a => a.GoalId == gid)) keptActions.Add(a.Id);
                    continue;
                }
                goal.Edit(gi, crypto.ProtectIdp(GoalTable, gid, "title", CheckGoalTitle(gb.Title)), gb.DueOn);
            }
            else
            {
                var newId = Guid.CreateVersion7();
                goal = new IdpGoal(newId, id, gi, crypto.ProtectIdp(GoalTable, newId, "title", CheckGoalTitle(gb.Title)), gb.DueOn);
                db.IdpGoals.Add(goal);
                keptGoals.Add(newId);
            }
            var bodyActions = gb.Actions ?? [];
            var liveActions = bodyActions.Count(a => a.Id is not { } aid || !actionById.TryGetValue(aid, out var ea) || !ea.IsDropped);
            if (liveActions > maxActions) throw new AppException("idp_too_many_actions", $"У цілі — не більше {maxActions} дій.");
            for (var ai = 0; ai < bodyActions.Count; ai++)
            {
                var ab = bodyActions[ai];
                if (ab.Id is { } aid)
                {
                    if (!actionById.TryGetValue(aid, out var action) || action.GoalId != goal.Id || !keptActions.Add(aid))
                        throw new AppException("idp_action_invalid", "Дія не належить цій цілі або повторюється.");
                    if (action.IsDropped) continue;
                    // Вид і ціль навчання наявної дії незмінні: іншу ціль — новою дією.
                    if ((ab.Kind is not null && ab.Kind != action.Kind) || (ab.CourseId is not null && ab.CourseId != action.CourseId)
                        || (ab.ProgramId is not null && ab.ProgramId != action.ProgramId))
                        throw new AppException("idp_action_invalid", "Вид, курс і програму наявної дії змінити не можна: вилучіть її й додайте нову.");
                    if (ab.DueOn != action.DueOn) CheckActionDue(ab.DueOn, from, to, today, isNew: false);
                    action.Edit(ai, crypto.ProtectIdp(ActionTable, aid, "title", CheckActionTitle(action.Kind, ab.Title)), ab.DueOn);
                }
                else
                {
                    var kind = ab.Kind ?? "";
                    if (!IdpActionKinds.All.Contains(kind)) throw new AppException("idp_action_invalid", "Вид дії — course, program, task, mentoring або project.");
                    Guid? courseId = kind == IdpActionKinds.Course ? ab.CourseId : null;
                    Guid? programId = kind == IdpActionKinds.Program ? ab.ProgramId : null;
                    if (kind == IdpActionKinds.Course && (courseId is not { } c || !refs.Courses.Contains(c)))
                        throw new AppException("idp_action_invalid", "Курс не знайдено або він в архіві.");
                    if (kind == IdpActionKinds.Program && (programId is not { } pr || !refs.Programs.Contains(pr)))
                        throw new AppException("idp_action_invalid", "Програму не знайдено, вона в архіві або без активних курсів.");
                    CheckActionDue(ab.DueOn, from, to, today, isNew: true);
                    var newId = Guid.CreateVersion7();
                    var action = new IdpAction(newId, id, goal.Id, ai, kind, crypto.ProtectIdp(ActionTable, newId, "title", CheckActionTitle(kind, ab.Title)), courseId, programId,
                        ab.DueOn);
                    db.IdpActions.Add(action);
                    actions.Add(action);
                    keptActions.Add(newId);
                    added.Add(action);
                }
            }
        }
        var now = time.GetUtcNow();
        // Відсутні цілі й дії: чернетка — видалити, активний план — вилучити (dropped) і звільнити навчання.
        var released = new List<IdpAction>();
        foreach (var a in actions.Where(a => !keptActions.Contains(a.Id) || !keptGoals.Contains(a.GoalId)).ToList())
        {
            if (!active)
            {
                db.IdpActions.Remove(a);
                actions.Remove(a);
            }
            else if (!a.IsDropped)
            {
                a.Drop();
                released.Add(a);
            }
        }
        foreach (var g in goals.Where(g => !keptGoals.Contains(g.Id)))
        {
            if (!active) db.IdpGoals.Remove(g);
            else g.Drop();
        }
        // Новий період — до призначень: строк нових призначень курсу — строк дії або новий кінець періоду.
        p.Update(title, from, to);
        if (active)
        {
            // Спершу зв'язати нові дії, потім звільнити вилучені: курс чи програма, перенесені в іншу ціль, лишаються за наявним призначенням чи записом
            // (Release не скасовує те, на що посилається невилучена дія), а не зв'язуються з призначенням, яке щойно скасовано.
            await LinkLearning(p, added.Where(a => IdpActionKinds.IsLearning(a.Kind)).ToList(), ct);
            await Release(p, released, actions, now, ct);
            await SyncDues(p, actions, ct);
            foreach (var g in goals.Where(g => keptGoals.Contains(g.Id)))
                g.SetStatus(IdpRules.GoalStatus(g.Status, actions.Where(a => a.GoalId == g.Id).Select(a => a.Status).ToList()));
        }
        var allGoals = goals.Concat(db.ChangeTracker.Entries<IdpGoal>().Where(e => e.State == EntityState.Added).Select(e => e.Entity)).Distinct()
            .Where(g => db.Entry(g).State != EntityState.Deleted).ToList();
        var after = IdpRules.Fingerprint(p.Title, p.PeriodFrom, p.PeriodTo, allGoals.Select(g => ContentOf(g, actions)).ToList());
        if (active && after != before) p.ContentChanged(now, Kyiv.Today(time));
        db.Touch(p);
        await LogView(id, ct);
        await Save(ct);
        return await Card(id, log: false, ct);
    }

    private sealed record Refs(HashSet<Guid> Courses, HashSet<Guid> Programs);

    private static void CheckActionDue(DateOnly? due, DateOnly from, DateOnly to, DateOnly today, bool isNew)
    {
        if (!IdpRules.ActionDueValid(due, from, to, today, isNew))
            throw new AppException("idp_action_invalid", "Строк дії — у межах періоду плану, а для нової дії — не в минулому.");
    }

    /// <summary>
    /// Строк активних призначень, створених цим планом (<c>source = idp</c>, <c>source_ref</c> — id плану), іде за планом: строк дії або кінець періоду (кілька
    /// дій з одним призначенням — найраніший). Наявні до плану призначення й курси записів на програму не чіпаємо. Без збереження.
    /// </summary>
    private async Task SyncDues(Idp p, IReadOnlyCollection<IdpAction> all, CancellationToken ct)
    {
        var wanted = all.Where(a => a.IsOpen && a.Kind == IdpActionKinds.Course && a.AssignmentId is not null)
            .GroupBy(a => a.AssignmentId!.Value).ToDictionary(g => g.Key, g => g.Min(a => IdpRules.CourseDue(a.DueOn, p.PeriodTo)));
        if (wanted.Count == 0) return;
        var ids = wanted.Keys.ToList();
        var planRef = p.Id.ToString();
        // Відстежувані екземпляри: щойно скасоване в цьому запиті має в пам'яті статус cancelled — його пропускає IsActive.
        foreach (var a in await db.Assignments.Where(x => ids.Contains(x.Id) && x.Source == AssignmentSources.Idp && x.SourceRef == planRef).ToListAsync(ct))
        {
            if (!a.IsActive || a.DueOn == wanted[a.Id]) continue;
            a.SetDue(wanted[a.Id]);
            db.Touch(a);
        }
    }

    /// <summary>Курси й програми нових дій: лише активні (програма — з хоч одним активним курсом).</summary>
    private async Task<Refs> References(IReadOnlyList<DevelopmentPlanGoalBody> goals, IReadOnlyDictionary<Guid, IdpAction> existing, CancellationToken ct)
    {
        var fresh = goals.SelectMany(g => g.Actions ?? []).Where(a => a.Id is null || !existing.ContainsKey(a.Id.Value)).ToList();
        var courseIds = fresh.Where(a => a.Kind == IdpActionKinds.Course && a.CourseId is not null).Select(a => a.CourseId!.Value).Distinct().ToList();
        var programIds = fresh.Where(a => a.Kind == IdpActionKinds.Program && a.ProgramId is not null).Select(a => a.ProgramId!.Value).Distinct().ToList();
        var courses = (await db.Courses.AsNoTracking().Where(c => courseIds.Contains(c.Id) && c.Status == CourseStatuses.Active).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var programs = (await db.Programs.AsNoTracking().Where(x => programIds.Contains(x.Id) && x.Status == ProgramStatuses.Active
                                                                    && db.ProgramCourses.Any(pc => pc.ProgramId == x.Id && db.Courses.Any(c => c.Id == pc.CourseId && c.Status == CourseStatuses.Active)))
            .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        return new Refs(courses, programs);
    }

    private static string CheckGoalTitle(string? title)
    {
        var t = title?.Trim() ?? "";
        if (t.Length == 0 || t.Length > IdpRules.MaxText) throw new AppException("idp_goal_invalid", $"Назва цілі — від 1 до {IdpRules.MaxText} символів.");
        return t;
    }

    /// <summary>Назва дії: для завдання, наставництва й проєкту — обов'язкова; для курсу й програми — необов'язкова. До 500 символів.</summary>
    private static string? CheckActionTitle(string kind, string? title)
    {
        var t = title?.Trim();
        if (t is { Length: > IdpRules.MaxText }) throw new AppException("idp_action_invalid", $"Назва дії — до {IdpRules.MaxText} символів.");
        if (!IdpActionKinds.IsLearning(kind) && string.IsNullOrEmpty(t)) throw new AppException("idp_action_invalid", "Опишіть завдання, наставництво чи проєкт.");
        return t;
    }

    /// <summary>
    /// Дії курсу й програми — через шляхи PR 1: курс, уже активно призначений особі, не дублюється (дія посилається на наявне призначення); інакше нове
    /// призначення (<c>source = idp</c>, <c>source_ref</c> — id плану, обов'язковий, строк — строк дії або кінець періоду). Програма — наявний активний запис
    /// або новий (<c>source = idp</c>). Без збереження.
    /// </summary>
    private async Task LinkLearning(Idp p, List<IdpAction> learning, CancellationToken ct)
    {
        learning = learning.Where(a => a.IsOpen && a.AssignmentId is null && a.ProgramEnrolmentId is null).ToList();
        if (learning.Count == 0) return;
        var placement = (await people.Placements([p.PersonId], ct)).GetValueOrDefault(p.PersonId);
        if (placement is not { Active: true, DepartmentId: not null }) throw LearningAccess.PersonNotFound();
        Guid? user = (await people.Users([p.PersonId], ct)).TryGetValue(p.PersonId, out var u) ? u : null;
        var hasKey = (await people.LearnerKeys([p.PersonId], ct)).ContainsKey(p.PersonId);
        var cx = await factory.Begin(ct);
        // Спершу програми (запис перевіряє вже призначені курси в БД), потім курси (з урахуванням щойно доданих призначень).
        foreach (var a in learning.Where(a => a.Kind == IdpActionKinds.Program))
        {
            var existing = await db.Enrolments.AsNoTracking().Where(e => e.ProgramId == a.ProgramId && e.PersonId == p.PersonId && e.Status == EnrolmentStatuses.Active)
                .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct)
                ?? db.ChangeTracker.Entries<ProgramEnrolment>().Where(e => e.State == EntityState.Added && e.Entity.ProgramId == a.ProgramId && e.Entity.PersonId == p.PersonId)
                    .Select(e => (Guid?)e.Entity.Id).FirstOrDefault();
            if (existing is { } eid)
            {
                a.LinkEnrolment(eid);
                continue;
            }
            var prepared = await enroller.Prepare(a.ProgramId!.Value, ct);
            if (prepared.Program.Status != ProgramStatuses.Active || prepared.Courses.Count == 0)
                throw new AppException("idp_action_invalid", "Програму не знайдено, вона в архіві або без активних курсів.");
            var outcome = await enroller.Enrol(cx, prepared, p.PersonId, placement, user, hasKey, cx.Today, EnrolmentSources.Idp, p.Id.ToString(), access.Me, ct);
            a.LinkEnrolment(outcome.Enrolment.Id);
        }
        var courseIds = learning.Where(a => a.Kind == IdpActionKinds.Course).Select(a => a.CourseId!.Value).Distinct().ToList();
        var courses = await db.Courses.Where(c => courseIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        foreach (var a in learning.Where(a => a.Kind == IdpActionKinds.Course))
        {
            var cid = a.CourseId!.Value;
            var existing = await db.Assignments.AsNoTracking().Where(x => x.PersonId == p.PersonId && x.CourseId == cid
                    && (x.Status == AssignmentStatuses.Assigned || x.Status == AssignmentStatuses.InProgress)).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct)
                ?? db.ChangeTracker.Entries<Assignment>().Where(e => e.State == EntityState.Added && e.Entity.PersonId == p.PersonId && e.Entity.CourseId == cid)
                    .Select(e => (Guid?)e.Entity.Id).FirstOrDefault();
            if (existing is { } aid)
            {
                a.LinkAssignment(aid);
                continue;
            }
            if (!courses.TryGetValue(cid, out var course) || course.Status != CourseStatuses.Active) throw new AppException("idp_action_invalid", "Курс не знайдено або він в архіві.");
            var created = factory.Add(cx, course, p.PersonId, placement, user, hasKey, AssignmentKinds.Mandatory, AssignmentSources.Idp, p.Id.ToString(), access.Me,
                IdpRules.CourseDue(a.DueOn, p.PeriodTo), null, null);
            a.LinkAssignment(created.Id);
        }
    }

    /// <summary>
    /// Вилучені дії курсу й програми: незавершене призначення чи запис, створені цим планом (<c>source = idp</c>, <c>source_ref</c> — id плану), скасовуються,
    /// якщо на них не посилається інша невилучена дія плану. Призначення, які існували до плану, не чіпаємо.
    /// </summary>
    private async Task Release(Idp p, IReadOnlyCollection<IdpAction> released, IReadOnlyCollection<IdpAction> all, DateTimeOffset now, CancellationToken ct)
    {
        var planRef = p.Id.ToString();
        var stillUsedAssignments = all.Where(a => !a.IsDropped && a.AssignmentId is not null).Select(a => a.AssignmentId!.Value).ToHashSet();
        var stillUsedEnrolments = all.Where(a => !a.IsDropped && a.ProgramEnrolmentId is not null).Select(a => a.ProgramEnrolmentId!.Value).ToHashSet();
        var assignmentIds = released.Where(a => a.AssignmentId is not null && a.Status != IdpItemStatuses.Done).Select(a => a.AssignmentId!.Value)
            .Where(x => !stillUsedAssignments.Contains(x)).Distinct().ToList();
        foreach (var a in await db.Assignments.Where(x => assignmentIds.Contains(x.Id) && x.Source == AssignmentSources.Idp && x.SourceRef == planRef
                                                          && (x.Status == AssignmentStatuses.Assigned || x.Status == AssignmentStatuses.InProgress)).ToListAsync(ct))
        {
            a.Cancel(now, CancelReasons.IdpRemoved);
            db.Touch(a);
        }
        var enrolmentIds = released.Where(a => a.ProgramEnrolmentId is not null).Select(a => a.ProgramEnrolmentId!.Value).Where(x => !stillUsedEnrolments.Contains(x)).Distinct().ToList();
        foreach (var e in await db.Enrolments.Where(x => enrolmentIds.Contains(x.Id) && x.Source == EnrolmentSources.Idp && x.SourceRef == planRef && x.Status == EnrolmentStatuses.Active)
                     .ToListAsync(ct))
        {
            e.Cancel(now, EnrolmentCancelReasons.IdpRemoved, access.Me);
            db.Touch(e);
            foreach (var a in await db.Assignments.Where(x => x.ProgramEnrolmentId == e.Id && (x.Status == AssignmentStatuses.Assigned || x.Status == AssignmentStatuses.InProgress))
                         .ToListAsync(ct))
            {
                // Курс запису, на який посилається невилучена дія «курс» плану, лишається.
                if (stillUsedAssignments.Contains(a.Id)) continue;
                a.Cancel(now, CancelReasons.ProgramCancelled);
                db.Touch(a);
            }
        }
    }

    private async Task Save(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            // Паралельне призначення того самого курсу чи запис на ту саму програму: повтор запиту зв'яже дію з наявним.
            throw new AppException("concurrency", "Курс чи програму щойно призначено паралельно: повторіть запит.", 409);
        }
    }

    // ---- Стан плану ----

    /// <summary>Активація: ≥ 1 ціль і ≥ 1 дія; наступний перегляд — сьогодні + <c>development.idp.review-months</c>; дії курсу й програми — призначення й записи PR 1.</summary>
    public async Task<DevelopmentPlanDto> Activate(Guid id, LearningVersionBody? body, CancellationToken ct)
    {
        var p = await ForManage(id, body?.Version, ct);
        if (p.Status != IdpStatuses.Draft) throw new AppException("idp_status_invalid", "Активувати можна лише чернетку.", 409);
        var goals = await db.IdpGoals.Where(g => g.IdpId == id && g.Status != IdpItemStatuses.Dropped).Select(g => g.Id).ToListAsync(ct);
        var actions = await db.IdpActions.Where(a => a.IdpId == id && a.Status != IdpItemStatuses.Dropped).ToListAsync(ct);
        if (goals.Count == 0 || actions.Count == 0) throw new AppException("idp_empty", "Додайте хоча б одну ціль і одну дію.");
        await LinkLearning(p, actions.Where(a => IdpActionKinds.IsLearning(a.Kind)).ToList(), ct);
        p.Activate(time.GetUtcNow(), Kyiv.Today(time).AddMonths(await ReviewMonths(ct)));
        db.Touch(p);
        await LogView(id, ct);
        await Save(ct);
        return await Card(id, log: false, ct);
    }

    /// <summary>Скасування: чернетка — без коментаря; активний план — з коментарем (підсумковий запис), незавершене навчання плану скасовується.</summary>
    public async Task<DevelopmentPlanDto> Cancel(Guid id, DevelopmentPlanCommentBody? b, CancellationToken ct)
    {
        var p = await ForManage(id, b?.Version, ct);
        RequireVersion(b?.Version);
        p.EnsureOpen();
        var comment = b?.Comment?.Trim() ?? "";
        if (comment.Length > IdpRules.MaxComment) throw new AppException("comment_invalid", $"Коментар — до {IdpRules.MaxComment} символів.");
        if (p.IsActive && comment.Length == 0) throw new AppException("comment_required", "Скасування активного плану — з коментарем.");
        var now = time.GetUtcNow();
        if (p.IsActive)
        {
            var actions = await db.IdpActions.Where(a => a.IdpId == id).ToListAsync(ct);
            var open = actions.Where(a => a.IsOpen).ToList();
            await Release(p, open, [], now, ct);
        }
        if (comment.Length > 0) await AddReview(p, closing: true, comment, ct);
        p.Cancel(now, access.Me, IdpCancelReasons.ByUser);
        db.Touch(p);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    /// <summary>Закриття активного плану з обов'язковим коментарем (підсумковий запис <c>closing = true</c>). Навчання не скасовується. Підсумкової оцінки немає.</summary>
    public async Task<DevelopmentPlanDto> Close(Guid id, DevelopmentPlanCommentBody? b, CancellationToken ct)
    {
        var p = await ForManage(id, b?.Version, ct);
        RequireVersion(b?.Version);
        p.EnsureActive();
        var comment = CheckComment(b?.Comment);
        await AddReview(p, closing: true, comment, ct);
        p.Close(time.GetUtcNow(), access.Me);
        db.Touch(p);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    /// <summary>Перегляд: коментар, наступний перегляд (+review-months або явна дата до +12 міс.), знімок прогресу; хто провів, стає власником.</summary>
    public async Task<DevelopmentPlanDto> Review(Guid id, DevelopmentPlanReviewBody b, CancellationToken ct)
    {
        var p = await ForManage(id, b.Version, ct);
        RequireVersion(b.Version);
        p.EnsureActive();
        var comment = CheckComment(b.Comment);
        var next = IdpRules.NextReview(Kyiv.Today(time), await ReviewMonths(ct), b.NextReviewOn)
                   ?? throw new AppException("next_review_invalid", "Дата наступного перегляду — від завтра й не пізніше ніж за 12 місяців.");
        await AddReview(p, closing: false, comment, ct);
        p.Review(access.Me, next);
        db.Touch(p);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    private static string CheckComment(string? comment)
    {
        var c = comment?.Trim() ?? "";
        if (c.Length == 0) throw new AppException("comment_required", "Додайте коментар.");
        if (c.Length > IdpRules.MaxComment) throw new AppException("comment_invalid", $"Коментар — до {IdpRules.MaxComment} символів.");
        return c;
    }

    private async Task AddReview(Idp p, bool closing, string comment, CancellationToken ct)
    {
        var statuses = await db.IdpActions.AsNoTracking().Where(a => a.IdpId == p.Id).Select(a => a.Status).ToListAsync(ct);
        var (done, total) = IdpRules.Progress(statuses);
        var reviewId = Guid.CreateVersion7();
        db.IdpReviews.Add(new IdpReview(reviewId, p.Id, Kyiv.Today(time), closing, crypto.ProtectIdp(ReviewTable, reviewId, "comment", comment), done, total, access.Me));
    }

    // ---- Дії ----

    /// <summary>Завдання, наставництво, проєкт позначає будь-хто з <c>development.idp.manage</c> в області; курс і програму — лише навчання (409).</summary>
    public async Task<DevelopmentPlanDto> CompleteAction(Guid id, Guid actionId, LearningVersionBody? body, CancellationToken ct)
    {
        var p = await ForManage(id, body?.Version, ct);
        p.EnsureActive();
        var action = await db.IdpActions.FirstOrDefaultAsync(a => a.Id == actionId && a.IdpId == id, ct) ?? throw LearningAccess.IdpNotFound();
        action.CompleteByUser(access.Me, Kyiv.Today(time));
        await RefreshGoal(action.GoalId, ct);
        db.Touch(p);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    /// <summary>Повернути помилково позначену вручну дію: лише <c>done_by = user</c> в активному плані (інакше 409 <c>idp_action_not_reopenable</c>).</summary>
    public async Task<DevelopmentPlanDto> ReopenAction(Guid id, Guid actionId, LearningVersionBody? body, CancellationToken ct)
    {
        var p = await ForManage(id, body?.Version, ct);
        var action = await db.IdpActions.FirstOrDefaultAsync(a => a.Id == actionId && a.IdpId == id, ct) ?? throw LearningAccess.IdpNotFound();
        if (!p.IsActive) throw new AppException("idp_action_not_reopenable", "Повернути дію можна лише в активному плані.", 409);
        action.Reopen();
        await RefreshGoal(action.GoalId, ct);
        db.Touch(p);
        await LogView(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    private async Task RefreshGoal(Guid goalId, CancellationToken ct)
    {
        var goal = await db.IdpGoals.FirstAsync(g => g.Id == goalId, ct);
        // Запит повертає вже відстежувані екземпляри (зі зміненим станом дії).
        var rows = await db.IdpActions.Where(a => a.GoalId == goalId).ToListAsync(ct);
        goal.SetStatus(IdpRules.GoalStatus(goal.Status, rows.Select(a => a.Status).ToList()));
    }

    // ---- Повтор за Idempotency-Key (ADR-0019) ----

    /// <summary>
    /// Перед повтором збереженої відповіді: план знову має бути видимим (втрачена область, власний план — 404, як у першого запиту), а відповідь з карткою
    /// пише журнал доступу (fail-closed). Без цього повтор віддав би збережені цілі й коментарі тому, хто їх уже не бачить, і без рядка журналу. Повертає id
    /// плану, чию картку треба віддати замість збереженої (успішна відповідь): збережена могла містити <c>nominationId</c>, якого глядач уже не бачить.
    /// </summary>
    public async Task<Guid?> EnsureVisibleBeforeReplay(string operation, Guid? routeId, StoredResponse stored, CancellationToken ct)
    {
        var ok = stored.Status is >= 200 and < 300;
        var planId = operation switch
        {
            "createDevelopmentPlan" => ok ? StoredGuid(stored, "id") : StoredGuid(stored, "idpId"),
            "reviewDevelopmentPlan" => routeId ?? throw LearningAccess.IdpNotFound(),
            _ => null
        };
        if (planId is not { } pid) return null;
        var v = await CurrentViewer(ct);
        var p = await db.Idps.AsNoTracking().Where(x => x.Id == pid).Select(x => new { x.PersonId, x.DepartmentId }).FirstOrDefaultAsync(ct);
        if (p is null || !v.Sees(p.PersonId, p.DepartmentId)) throw LearningAccess.IdpNotFound();
        if (!ok) return null;
        await LogView(pid, ct);
        return pid;
    }

    /// <summary>Картка для повтору за <c>Idempotency-Key</c> (поточний стан, <c>nominationId</c> — за поточною видимістю); <c>idp_view</c> уже записано.</summary>
    public Task<DevelopmentPlanDto> ReplayCard(Guid id, CancellationToken ct) => Card(id, log: false, ct);

    private static Guid? StoredGuid(StoredResponse stored, string field)
    {
        try
        {
            var node = stored.Body.Length == 0 ? null : System.Text.Json.Nodes.JsonNode.Parse(stored.Body);
            return node?[field] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var g) ? g : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
