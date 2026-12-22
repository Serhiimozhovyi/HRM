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

// ---- DTO резерву (префікс Reserve: імена OpenAPI унікальні) ----

public sealed record ReservePersonDto(Guid PersonId, string FullName, string? PositionName, string? DepartmentName);

/// <summary>Навчання наступника за правилами <c>listLearningTeam</c>: пройдено за рік, прострочено обов'язкових.</summary>
public sealed record ReserveLearningDto(int CompletedYear, int Overdue);

/// <summary>Виконано / усього дій активного ІПР особи (дії без вилучених); немає активного ІПР чи тогл <c>development.idp</c> вимкнено — поле <c>idp</c> null.</summary>
public sealed record ReserveIdpDto(int Done, int Total);

/// <summary>Остання завершена оціночна сесія (зріз 4): дата, загальна оцінка, рівнів шкали. Лише коли глядач має право на результати в області наступника.</summary>
public sealed record ReserveAssessmentDto(DateOnly ClosedOn, decimal Average, int Levels);

/// <summary>Наступник ключової посади. <c>Mentor</c> — лише для ролей ведення резерву (для керівника — null).</summary>
public sealed record ReserveSuccessorDto(
    Guid NominationId, ReservePersonDto Person, string Readiness, ReservePersonDto? Mentor, ReserveLearningDto Learning, ReserveIdpDto? Idp, DateOnly LastReviewOn,
    DateOnly NextReviewOn, bool ReviewOverdue, ReserveAssessmentDto? Assessment);

public sealed record ReserveKeyPositionDto(
    Guid Id, Guid PositionId, string PositionName, Guid DepartmentId, string DepartmentName, string Status, string? Note, int Successors, int ReadyNow,
    string? BestReadiness, string Coverage, DateOnly? NextReviewOn, bool CanManage, DateTimeOffset CreatedAt, uint Version);

/// <summary>Картка ключової посади: хто обіймає (знімок основного місця, стан на останній прохід) і наступники.</summary>
public sealed record ReserveKeyPositionDetailDto(
    Guid Id, Guid PositionId, string PositionName, Guid DepartmentId, string DepartmentName, string Status, string? Note, int Successors, int ReadyNow,
    string? BestReadiness, string Coverage, DateOnly? NextReviewOn, bool CanManage, DateTimeOffset CreatedAt, uint Version, IReadOnlyList<ReservePersonDto> Holders,
    IReadOnlyList<ReserveSuccessorDto> SuccessorList);

public sealed record ReserveKeyPositionPageDto(IReadOnlyList<ReserveKeyPositionDto> Items, string? NextCursor);

public sealed record ReserveKeyPositionBody(Guid? PositionId, Guid? DepartmentId, string? Note);

public sealed record ReserveNominationReviewDto(Guid Id, DateOnly ReviewedOn, string Readiness, string? Comment, string? ByUserName, DateTimeOffset CreatedAt);

/// <summary>
/// Номінація. <c>Justification</c>, <c>CloseComment</c>, <c>Reviews</c> і <c>Mentor</c> — лише в картці й лише для <c>reserve.manage</c> (інакше null).
/// </summary>
public sealed record ReserveNominationDto(
    Guid Id, Guid KeyPositionId, string PositionName, Guid KeyPositionDepartmentId, string KeyPositionDepartmentName, ReservePersonDto Person, string Readiness,
    ReservePersonDto? Mentor, string Source, string Status, string? ClosedReason, DateTimeOffset NominatedAt, DateOnly LastReviewOn, DateOnly NextReviewOn,
    bool ReviewOverdue, DateTimeOffset? ClosedAt, ReserveLearningDto Learning, ReserveIdpDto? Idp, bool CanManage, string? Justification, string? CloseComment,
    IReadOnlyList<ReserveNominationReviewDto>? Reviews, uint Version);

public sealed record ReserveNominationPageDto(IReadOnlyList<ReserveNominationDto> Items, string? NextCursor);

public sealed record ReserveNominationBody(Guid? KeyPositionId, Guid? PersonId, string? Readiness, [property: Sensitive] string? Justification, Guid? MentorPersonId);

public sealed record ReserveMentorBody(Guid? MentorPersonId, uint? Version);

public sealed record ReserveReviewBody(string? Readiness, [property: Sensitive] string? Comment, DateOnly? NextReviewOn, uint? Version);

public sealed record ReserveCloseBody([property: Sensitive] string? Comment, uint? Version);

/// <summary>
/// Лічильники резерву (БВ-6): ключові посади, з наступниками, з готовим зараз, без наступників, резервісти (різні особи), наставники (різні особи),
/// прострочені перегляди. Свої посади й себе не рахує ніхто.
/// </summary>
public sealed record ReserveSummaryDto(int KeyPositions, int Covered, int ReadyNow, int WithoutSuccessors, int Nominees, int Mentors, int ReviewOverdue);

/// <summary>
/// Хто яку посаду обіймає: рядок знімка основного місця (<c>placement_seen</c>, може відставати до проходу виявлення) і будь-які трудові відносини особи
/// в Org (основні й сумісництво) — одним запитом на сторінку осіб. З <c>includeFuture</c> — і відносини, що ще не почались (переведення наперед).
/// </summary>
internal sealed class ReserveHoldings(DevelopmentDbContext db, IEmploymentFacts facts, TimeProvider time)
{
    public async Task<Dictionary<Guid, HashSet<(Guid Position, Guid Department)>>> Of(IReadOnlyCollection<Guid> personIds, bool includeFuture, CancellationToken ct)
    {
        var ids = personIds.Distinct().ToList();
        var result = ids.ToDictionary(p => p, _ => new HashSet<(Guid Position, Guid Department)>());
        if (ids.Count == 0) return result;
        foreach (var chunk in ids.Chunk(500))
        {
            var part = chunk.ToList();
            foreach (var seen in await db.PlacementSeen.AsNoTracking().Where(p => part.Contains(p.PersonId)).Select(p => new { p.PersonId, p.PositionId, p.DepartmentId }).ToListAsync(ct))
                result[seen.PersonId].Add((seen.PositionId, seen.DepartmentId));
            foreach (var e in await facts.GetHeldPositions(part, Kyiv.Today(time), includeFuture, ct))
                result[e.PersonId].Add((e.PositionId, e.DepartmentId));
        }
        return result;
    }

    public async Task<HashSet<(Guid Position, Guid Department)>> Of(Guid personId, bool includeFuture, CancellationToken ct) =>
        (await Of([personId], includeFuture, ct))[personId];
}

/// <summary>
/// Глядач резерву: області, особа, ключові посади, які він обіймає, і ключові посади, на які він сам номінований. «Обіймає» для виключення —
/// <see cref="ReserveHoldings"/> з майбутніми відносинами: власна посада випадає, навіть якщо прохід виявлення ще не бачив переведення чи сумісництва.
/// </summary>
internal sealed class ReserveViewers(DevelopmentDbContext db, LearningAccess access, ReserveHoldings holdings)
{
    private ReserveViewer? _current;

    public async Task<ReserveViewer> Current(CancellationToken ct)
    {
        if (_current is not null) return _current;
        var manage = access.Has(DevelopmentPermissionCodes.ReserveManage) ? await access.ReserveManage(ct) : null;
        var read = access.Has(DevelopmentPermissionCodes.ReserveRead) ? await access.ReserveRead(ct) : null;
        var me = access.Employee;
        var held = me is { } person ? await HeldKeyPositions(person, ct) : new HashSet<Guid>();
        var nominated = me is { } p2
            ? (await db.Nominations.AsNoTracking().Where(n => n.PersonId == p2 && n.Status == NominationStatuses.Active).Select(n => n.KeyPositionId).ToListAsync(ct)).ToHashSet()
            : new HashSet<Guid>();
        return _current = new ReserveViewer(me, manage, read, held, nominated);
    }

    /// <summary>Пари (посада, підрозділ), які обіймає особа, зокрема з майбутніми відносинами.</summary>
    public Task<HashSet<(Guid Position, Guid Department)>> HeldPairs(Guid personId, CancellationToken ct) => holdings.Of(personId, includeFuture: true, ct);

    /// <summary>Ключові посади (будь-якого статусу), які обіймає особа.</summary>
    public async Task<HashSet<Guid>> HeldKeyPositions(Guid personId, CancellationToken ct)
    {
        var pairs = await HeldPairs(personId, ct);
        if (pairs.Count == 0) return [];
        var positions = pairs.Select(p => p.Position).Distinct().ToList();
        var candidates = await db.KeyPositions.AsNoTracking().Where(k => positions.Contains(k.PositionId)).Select(k => new { k.Id, k.PositionId, k.DepartmentId }).ToListAsync(ct);
        return candidates.Where(k => pairs.Contains((k.PositionId, k.DepartmentId))).Select(k => k.Id).ToHashSet();
    }
}

/// <summary>
/// Кадровий резерв (БВ-8): ключові посади, номінації наступників, наставник (запис для HR), перегляди готовності, закриття. Видимість — <see cref="ReserveVisibility"/>;
/// читання наступників — з журналом доступу до відповіді (fail-closed, 503). Жодних подій, повідомлень чи призначень (SDR-0001).
/// </summary>
internal sealed class LearningReserve(
    DevelopmentDbContext db, LearningAccess access, ReserveViewers viewers, LearningPeople people, LearningCrypto crypto, CursorProtector cursors, IOrgDirectory org,
    IOrgOverview overview, IEmploymentFacts facts, IAccessDirectory users, IAccessLog accessLog, ISettings settings, PlanProgress plans, AssessmentLatest assessments, TimeProvider time, ILogger<LearningReserve> logger)
{
    public const string EntityType = "develop.nomination";
    private const int PageSize = 50;

    private sealed record KeyPositionCursor(string Department, string Position, Guid Id);

    private sealed record NominationCursor(DateOnly NextReviewOn, Guid Id);

    private sealed record KeyStats(int Successors, int ReadyNow, string? Best, string Coverage, DateOnly? NextReviewOn);

    // ---- Видимі ключові посади й наступники ----

    /// <summary>Підрозділи фільтра: піддерево вибраного (в області ведення чи читання) або null — уся область. Чужий — 404.</summary>
    private async Task<List<Guid>?> DepartmentFilter(ReserveViewer v, Guid? departmentId, CancellationToken ct)
    {
        if (departmentId is not { } d) return null;
        // Без доступу (зокрема reserve.read без зв'язку з особою) — порожньо, а не 404: fail-closed без підказок про області.
        if (!v.CanManage && !v.CanRead) return [];
        var allowed = (v.Manage?.Allows(d) ?? false) || (v.CanRead && v.Read!.Allows(d));
        if (!allowed) throw LearningAccess.DepartmentNotFound();
        return (await org.GetSubtree(d, ct)).ToList();
    }

    /// <summary>Активні ключові посади, видимі глядачу: область ведення або читання (зі зв'язком з особою), без посад, які він обіймає чи куди номінований.</summary>
    private async Task<List<KeyPosition>> VisibleKeyPositions(ReserveViewer v, List<Guid>? departments, CancellationToken ct)
    {
        if (!v.CanManage && !v.CanRead) return [];
        var q = db.KeyPositions.AsNoTracking().Where(k => k.Status == KeyPositionStatuses.Active);
        var all = (v.Manage?.Unrestricted ?? false) || (v.CanRead && v.Read!.Unrestricted);
        if (!all)
        {
            var allowed = (v.Manage?.DepartmentIds ?? new HashSet<Guid>()).Union(v.CanRead ? v.Read!.DepartmentIds : new HashSet<Guid>()).ToList();
            q = q.Where(k => allowed.Contains(k.DepartmentId));
        }
        var held = v.HiddenKeyPositionIds.ToList();
        if (held.Count > 0) q = q.Where(k => !held.Contains(k.Id));
        if (departments is not null) q = q.Where(k => departments.Contains(k.DepartmentId));
        return await q.ToListAsync(ct);
    }

    /// <summary>Активні номінації на ці посади без власної номінації глядача (фільтр у SQL).</summary>
    private async Task<List<Nomination>> Successors(ReserveViewer v, IReadOnlyCollection<Guid> keyPositionIds, CancellationToken ct)
    {
        if (keyPositionIds.Count == 0) return [];
        var ids = keyPositionIds.ToList();
        var q = db.Nominations.AsNoTracking().Where(n => n.Status == NominationStatuses.Active && ids.Contains(n.KeyPositionId));
        if (v.EmployeeId is { } me) q = q.Where(n => n.PersonId != me);
        return await q.ToListAsync(ct);
    }

    private static KeyStats Stats(IReadOnlyCollection<Nomination> successors)
    {
        var readiness = successors.Select(s => s.Readiness).ToList();
        return new KeyStats(successors.Count, readiness.Count(r => r == ReserveReadiness.ReadyNow), ReserveReadiness.Best(readiness), ReserveCoverage.Of(readiness),
            successors.Count == 0 ? null : successors.Min(s => s.NextReviewOn));
    }

    public async Task<ReserveSummaryDto> Summary(Guid? departmentId, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var kps = await VisibleKeyPositions(v, await DepartmentFilter(v, departmentId, ct), ct);
        var noms = await Successors(v, kps.Select(k => k.Id).ToList(), ct);
        var today = Kyiv.Today(time);
        var byKey = noms.GroupBy(n => n.KeyPositionId).ToDictionary(g => g.Key, g => g.ToList());
        var covered = kps.Count(k => byKey.ContainsKey(k.Id));
        var ready = kps.Count(k => byKey.TryGetValue(k.Id, out var list) && list.Any(n => n.Readiness == ReserveReadiness.ReadyNow));
        // Наставник — запис для HR (Q-188): лічильник лише за посадами, які глядач веде; керівнику (reserve.read) — 0.
        var managed = kps.Where(k => ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) == ReserveAccessLevel.Manage).Select(k => k.Id).ToHashSet();
        return new ReserveSummaryDto(kps.Count, covered, ready, kps.Count - covered, noms.Select(n => n.PersonId).Distinct().Count(),
            noms.Where(n => n.MentorPersonId is not null && managed.Contains(n.KeyPositionId)).Select(n => n.MentorPersonId!.Value).Distinct().Count(),
            noms.Count(n => n.NextReviewOn < today));
    }

    /// <summary>Огляд для кабінету керівника: ті самі правила видимості, лише кількості. null — дозволу резерву немає.</summary>
    public async Task<ReserveOverview?> Overview(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        if (!v.CanManage && !v.CanRead) return null;
        var kps = await VisibleKeyPositions(v, departmentIds.ToList(), ct);
        var noms = (await Successors(v, kps.Select(k => k.Id).ToList(), ct)).ToLookup(n => n.KeyPositionId);
        var (depts, positions) = await Names(kps, ct);
        var items = kps.Select(k =>
        {
            int Count(string readiness) => noms[k.Id].Count(n => n.Readiness == readiness);
            return new ReservePositionOverview(k.Id, positions.GetValueOrDefault(k.PositionId) ?? "", k.DepartmentId, depts.GetValueOrDefault(k.DepartmentId) ?? "",
                noms[k.Id].Count(), Count(ReserveReadiness.ReadyNow), Count(ReserveReadiness.OneYear), Count(ReserveReadiness.OverOneYear));
        }).OrderBy(i => i.Successors > 0).ThenBy(i => i.DepartmentName, StringComparer.CurrentCulture).ThenBy(i => i.PositionName, StringComparer.CurrentCulture)
            .ThenBy(i => i.KeyPositionId).ToList();
        return new ReserveOverview(items.Count, items.Count(i => i.Successors > 0), items.Count(i => i.ReadyNow > 0), items);
    }

    public async Task<ReserveKeyPositionPageDto> KeyPositions(Guid? departmentId, string? coverage, string? cursor, CancellationToken ct)
    {
        if (coverage is not null && !ReserveCoverage.All.Contains(coverage)) throw new AppException("validation", "coverage — none, not_ready або ready.");
        var v = await viewers.Current(ct);
        var kps = await VisibleKeyPositions(v, await DepartmentFilter(v, departmentId, ct), ct);
        var noms = await Successors(v, kps.Select(k => k.Id).ToList(), ct);
        var stats = kps.ToDictionary(k => k.Id, k => Stats(noms.Where(n => n.KeyPositionId == k.Id).ToList()));
        if (coverage is not null) kps = kps.Where(k => stats[k.Id].Coverage == coverage).ToList();
        var (depts, positions) = await Names(kps, ct);
        var sorted = kps.Select(k => (k, Dept: depts.GetValueOrDefault(k.DepartmentId) ?? "", Pos: positions.GetValueOrDefault(k.PositionId) ?? ""))
            .OrderBy(x => x.Dept, StringComparer.Ordinal).ThenBy(x => x.Pos, StringComparer.Ordinal).ThenBy(x => x.k.Id).ToList();
        if (cursors.Unprotect<KeyPositionCursor>(cursor) is { } c)
            sorted = sorted.Where(x => string.CompareOrdinal(x.Dept, c.Department) > 0
                                       || (x.Dept == c.Department && (string.CompareOrdinal(x.Pos, c.Position) > 0 || (x.Pos == c.Position && x.k.Id.CompareTo(c.Id) > 0))))
                .ToList();
        var page = sorted.Take(PageSize).ToList();
        var versions = await KeyVersions(page.Select(p => p.k.Id).ToList(), ct);
        var items = page.Select(x => KeyDto(v, x.k, x.Dept, x.Pos, stats[x.k.Id], versions.GetValueOrDefault(x.k.Id))).ToList();
        var last = page.LastOrDefault();
        return new ReserveKeyPositionPageDto(items, sorted.Count > PageSize ? cursors.Protect(new KeyPositionCursor(last.Dept, last.Pos, last.k.Id)) : null);
    }

    private static ReserveKeyPositionDto KeyDto(ReserveViewer v, KeyPosition k, string dept, string pos, KeyStats s, uint version) =>
        new(k.Id, k.PositionId, pos, k.DepartmentId, dept, k.Status, k.Note, s.Successors, s.ReadyNow, s.Best, s.Coverage, s.NextReviewOn,
            ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) == ReserveAccessLevel.Manage, k.CreatedAt, version);

    private async Task<Dictionary<Guid, uint>> KeyVersions(List<Guid> ids, CancellationToken ct) =>
        await db.KeyPositions.AsNoTracking().Where(k => ids.Contains(k.Id)).Select(k => new { k.Id, V = EF.Property<uint>(k, "xmin") }).ToDictionaryAsync(x => x.Id, x => x.V, ct);

    private async Task<(IReadOnlyDictionary<Guid, string> Departments, IReadOnlyDictionary<Guid, string> Positions)> Names(IReadOnlyCollection<KeyPosition> kps, CancellationToken ct) =>
        (await facts.GetDepartmentNames(kps.Select(k => k.DepartmentId).Distinct().ToList(), ct), await facts.GetPositionNames(kps.Select(k => k.PositionId).Distinct().ToList(), ct));

    public async Task<ReserveKeyPositionDetailDto> KeyPosition(Guid id, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var k = await db.KeyPositions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null) throw LearningAccess.KeyPositionNotFound();
        var level = ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId);
        if (level == ReserveAccessLevel.None) throw LearningAccess.KeyPositionNotFound();
        var successors = await Successors(v, [k.Id], ct);
        // Журнал доступу до відповіді (fail-closed): збій — 503 access_log_unavailable без даних.
        if (successors.Count > 0) await accessLog.RecordMany(EntityType, successors.Select(s => s.Id).ToList(), AccessActions.ReserveList, $"key_position;count={successors.Count}", ct);
        var holders = await db.PlacementSeen.AsNoTracking().Where(p => p.PositionId == k.PositionId && p.DepartmentId == k.DepartmentId).OrderBy(p => p.PersonId).Select(p => p.PersonId).Take(50).ToListAsync(ct);
        var manage = level == ReserveAccessLevel.Manage;
        var persons = successors.Select(s => s.PersonId).Concat(holders).Concat(manage ? successors.Where(s => s.MentorPersonId is not null).Select(s => s.MentorPersonId!.Value) : []).ToList();
        var cards = await people.Cards(persons, ct);
        var learning = await Learning(successors.Select(s => s.PersonId).ToList(), ct);
        var idps = await plans.Active(successors.Select(s => s.PersonId).ToList(), ct);
        var assessed = await assessments.Of(successors.Select(s => s.PersonId), ct);
        var (depts, positions) = await Names([k], ct);
        var today = Kyiv.Today(time);
        var s = Stats(successors);
        var list = successors.OrderBy(n => ReserveReadiness.Rank(n.Readiness)).ThenBy(n => n.NextReviewOn).ThenBy(n => n.Id)
            .Select(n => new ReserveSuccessorDto(n.Id, Person(cards, n.PersonId), n.Readiness, manage && n.MentorPersonId is { } m ? Person(cards, m) : null,
                learning.GetValueOrDefault(n.PersonId) ?? new ReserveLearningDto(0, 0), idps.GetValueOrDefault(n.PersonId), n.LastReviewOn, n.NextReviewOn,
                n.NextReviewOn < today, assessed.GetValueOrDefault(n.PersonId))).ToList();
        var version = (await KeyVersions([k.Id], ct)).GetValueOrDefault(k.Id);
        return new ReserveKeyPositionDetailDto(k.Id, k.PositionId, positions.GetValueOrDefault(k.PositionId) ?? "", k.DepartmentId, depts.GetValueOrDefault(k.DepartmentId) ?? "",
            k.Status, k.Note, s.Successors, s.ReadyNow, s.Best, s.Coverage, s.NextReviewOn, manage, k.CreatedAt, version,
            holders.Select(h => Person(cards, h)).ToList(), list);
    }

    private static ReservePersonDto Person(IReadOnlyDictionary<Guid, EmployeeCard> cards, Guid personId) =>
        cards.TryGetValue(personId, out var c) ? new ReservePersonDto(personId, c.FullName, c.PositionName, c.DepartmentName) : new ReservePersonDto(personId, "—", null, null);

    /// <summary>Навчання наступників: пройдено за рік і прострочено обов'язкових (як у <c>listLearningTeam</c>), лише кількості.</summary>
    private async Task<Dictionary<Guid, ReserveLearningDto>> Learning(List<Guid> persons, CancellationToken ct)
    {
        if (persons.Count == 0) return [];
        var today = Kyiv.Today(time);
        var since = today.AddDays(-365);
        var rows = await db.Assignments.AsNoTracking().Where(a => persons.Contains(a.PersonId)).Select(a => new { a.PersonId, a.Kind, a.Status, a.DueOn, a.CompletedOn })
            .ToListAsync(ct);
        return persons.Distinct().ToDictionary(p => p, p =>
        {
            var mine = rows.Where(r => r.PersonId == p).ToList();
            return new ReserveLearningDto(mine.Count(a => a.Status == AssignmentStatuses.Completed && a.CompletedOn >= since),
                mine.Count(a => AssignmentDeadlines.IsOverdue(a.Kind, a.Status, a.DueOn, today)));
        });
    }

    // ---- Ключові посади: створення й архів ----

    public async Task<ReserveKeyPositionDetailDto> CreateKeyPosition(ReserveKeyPositionBody b, CancellationToken ct)
    {
        if (b.PositionId is not { } positionId || b.DepartmentId is not { } departmentId) throw new AppException("key_position_invalid", "Оберіть посаду й підрозділ.");
        if (b.Note is { Length: > Domain.KeyPosition.MaxNote }) throw new AppException("key_position_invalid", $"Примітка — до {Domain.KeyPosition.MaxNote} символів.");
        var scope = await access.ReserveManage(ct);
        if (!scope.Allows(departmentId)) throw LearningAccess.DepartmentNotFound();
        var staffing = await overview.GetStaffing([departmentId], Kyiv.Today(time), ct);
        if (!staffing.Any(r => r.DepartmentId == departmentId && r.PositionId == positionId))
            throw new AppException("key_position_invalid", "У підрозділі немає штатної одиниці з цією посадою.");
        // Свою посаду не веде ніхто: інакше автор бачив би власних наступників.
        var v = await viewers.Current(ct);
        if (v.EmployeeId is { } me && (await viewers.HeldPairs(me, ct)).Contains((positionId, departmentId)))
            throw new AppException("key_position_invalid", "Ви обіймаєте цю посаду: ключову посаду веде інший HRBP чи адміністратор навчання.");
        var existing = await db.KeyPositions.AsNoTracking().Where(k => k.PositionId == positionId && k.DepartmentId == departmentId && k.Status == KeyPositionStatuses.Active)
            .Select(k => (Guid?)k.Id).FirstOrDefaultAsync(ct);
        // Посада, куди номінований сам автор, — без id (інакше 409 вів би до прихованої картки).
        if (existing is { } id) throw Exists(v.HiddenKeyPositionIds.Contains(id) ? null : id);
        var k = new KeyPosition(positionId, departmentId, b.Note, access.Me);
        db.KeyPositions.Add(k);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            var raced = await db.KeyPositions.AsNoTracking().Where(x => x.PositionId == positionId && x.DepartmentId == departmentId && x.Status == KeyPositionStatuses.Active)
                .Select(x => x.Id).FirstAsync(ct);
            throw Exists(v.HiddenKeyPositionIds.Contains(raced) ? null : raced);
        }
        return await KeyPosition(k.Id, ct);
    }

    private static AppException Exists(Guid? id) =>
        new("key_position_exists", "Ця посада в підрозділі вже ключова.", 409, id is { } k ? new Dictionary<string, object?> { ["keyPositionId"] = k } : null);

    /// <summary>Архів ключової посади: активні номінації закриваються (<c>key_position_archived</c>).</summary>
    public async Task<ReserveKeyPositionDetailDto> ArchiveKeyPosition(Guid id, LearningVersionBody? body, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var k = await db.KeyPositions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null || ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) != ReserveAccessLevel.Manage) throw LearningAccess.KeyPositionNotFound();
        if (body?.Version is { } version) db.Entry(k).Property<uint>("xmin").OriginalValue = version;
        var now = time.GetUtcNow();
        k.Archive(access.Me, now);
        foreach (var n in await db.Nominations.Where(n => n.KeyPositionId == id && n.Status == NominationStatuses.Active).ToListAsync(ct))
        {
            n.Close(NominationCloseReasons.KeyPositionArchived, now, access.Me);
            db.Touch(n);
        }
        db.Touch(k);
        await db.SaveChangesAsync(ct);
        return await KeyPosition(id, ct);
    }

    // ---- Номінації: читання ----

    public async Task<ReserveNominationPageDto> Nominations(Guid? departmentId, string? readiness, bool? reviewDue, string? cursor, CancellationToken ct)
    {
        if (readiness is not null && !ReserveReadiness.IsValid(readiness)) throw new AppException("readiness_invalid", "Готовність — ready_now, one_year або over_one_year.");
        var v = await viewers.Current(ct);
        if (!v.CanManage && !v.CanRead) return new ReserveNominationPageDto([], null);
        var departments = await DepartmentFilter(v, departmentId, ct);
        var today = Kyiv.Today(time);
        var q = db.Nominations.AsNoTracking().Where(n => n.Status == NominationStatuses.Active)
            .Join(db.KeyPositions, n => n.KeyPositionId, k => k.Id, (n, k) => new { n, KeyDepartmentId = k.DepartmentId });
        if (v.EmployeeId is { } me) q = q.Where(x => x.n.PersonId != me);
        var held = v.HiddenKeyPositionIds.ToList();
        if (held.Count > 0) q = q.Where(x => !held.Contains(x.n.KeyPositionId));
        bool canManage = v.CanManage, manageAll = v.Manage?.Unrestricted ?? false, canRead = v.CanRead, readAll = v.CanRead && v.Read!.Unrestricted;
        var manageIds = (v.Manage?.DepartmentIds ?? new HashSet<Guid>()).ToList();
        var readIds = (canRead ? v.Read!.DepartmentIds : new HashSet<Guid>()).ToList();
        if (!manageAll && !readAll)
            q = q.Where(x => (canManage && manageIds.Contains(x.KeyDepartmentId)) || (canRead && (readIds.Contains(x.n.DepartmentId) || readIds.Contains(x.KeyDepartmentId))));
        if (departments is not null) q = q.Where(x => departments.Contains(x.n.DepartmentId) || departments.Contains(x.KeyDepartmentId));
        if (readiness is not null) q = q.Where(x => x.n.Readiness == readiness);
        if (reviewDue == true)
        {
            var edge = today.AddDays(await NoticeDays(ct));
            q = q.Where(x => x.n.NextReviewOn <= edge);
        }
        if (cursors.Unprotect<NominationCursor>(cursor) is { } c)
            q = q.Where(x => x.n.NextReviewOn > c.NextReviewOn || (x.n.NextReviewOn == c.NextReviewOn && x.n.Id.CompareTo(c.Id) > 0));
        var rows = await q.OrderBy(x => x.n.NextReviewOn).ThenBy(x => x.n.Id).Select(x => x.n).Take(PageSize + 1).ToListAsync(ct);
        var page = rows.Take(PageSize).ToList();
        if (page.Count == 0) return new ReserveNominationPageDto([], null);
        // Журнал доступу до відповіді (fail-closed).
        await accessLog.RecordMany(EntityType, page.Select(n => n.Id).ToList(), AccessActions.ReserveList, $"nominations;count={page.Count}", ct);
        var items = await Dtos(v, page, false, ct);
        return new ReserveNominationPageDto(items, rows.Count > PageSize ? cursors.Protect(new NominationCursor(page[^1].NextReviewOn, page[^1].Id)) : null);
    }

    public Task<ReserveNominationDto> Nomination(Guid id, CancellationToken ct) => Card(id, log: true, ct);

    /// <summary>
    /// Картка номінації. <paramref name="log"/> = false — лише для відповіді зміни, яка вже записала <c>reserve_view</c> до <c>SaveChanges</c>: збій журналу
    /// там означає 503 без збережених змін.
    /// </summary>
    private async Task<ReserveNominationDto> Card(Guid id, bool log, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var n = await db.Nominations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.NominationNotFound();
        var k = await db.KeyPositions.AsNoTracking().FirstAsync(x => x.Id == n.KeyPositionId, ct);
        if (ReserveVisibility.Nomination(v, k.Id, k.DepartmentId, n.PersonId, n.DepartmentId) == ReserveAccessLevel.None) throw LearningAccess.NominationNotFound();
        // Журнал доступу до читання й розшифрування (fail-closed): збій — 503 без даних.
        if (log) await accessLog.Record(EntityType, id, AccessActions.ReserveView, ct);
        return (await Dtos(v, [n], true, ct))[0];
    }

    /// <summary>Рядок <c>reserve_view</c> для відповіді зміни — до <c>SaveChanges</c>: збій журналу — 503, і нічого не збережено.</summary>
    private Task LogChange(Guid nominationId, CancellationToken ct) => accessLog.Record(EntityType, nominationId, AccessActions.ReserveView, ct);

    private async Task<List<ReserveNominationDto>> Dtos(ReserveViewer v, List<Nomination> noms, bool card, CancellationToken ct)
    {
        var keyIds = noms.Select(n => n.KeyPositionId).Distinct().ToList();
        var kps = await db.KeyPositions.AsNoTracking().Where(k => keyIds.Contains(k.Id)).ToDictionaryAsync(k => k.Id, ct);
        var (depts, positions) = await Names(kps.Values.ToList(), ct);
        var levels = noms.ToDictionary(n => n.Id, n => ReserveVisibility.Nomination(v, n.KeyPositionId, kps[n.KeyPositionId].DepartmentId, n.PersonId, n.DepartmentId));
        var persons = noms.Select(n => n.PersonId)
            .Concat(noms.Where(n => levels[n.Id] == ReserveAccessLevel.Manage && n.MentorPersonId is not null).Select(n => n.MentorPersonId!.Value)).ToList();
        var cards = await people.Cards(persons, ct);
        var learning = await Learning(noms.Select(n => n.PersonId).ToList(), ct);
        var idps = await plans.Active(noms.Select(n => n.PersonId).ToList(), ct);
        var ids = noms.Select(n => n.Id).ToList();
        var versions = await db.Nominations.AsNoTracking().Where(n => ids.Contains(n.Id)).Select(n => new { n.Id, V = EF.Property<uint>(n, "xmin") }).ToDictionaryAsync(x => x.Id, x => x.V, ct);
        var reviews = new Dictionary<Guid, List<ReserveNominationReviewDto>>();
        if (card)
        {
            var managed = noms.Where(n => levels[n.Id] == ReserveAccessLevel.Manage).Select(n => n.Id).ToList();
            var rows = await db.NominationReviews.AsNoTracking().Where(r => managed.Contains(r.NominationId)).OrderByDescending(r => r.ReviewedOn).ThenByDescending(r => r.Id)
                .Take(200).ToListAsync(ct);
            var names = (await users.GetUsers(rows.Select(r => r.ByUserId).Distinct().ToList(), ct)).ToDictionary(u => u.UserId, u => u.Name);
            foreach (var g in rows.GroupBy(r => r.NominationId))
                reviews[g.Key] = g.Select(r => new ReserveNominationReviewDto(r.Id, r.ReviewedOn, r.Readiness, NullIfEmpty(crypto.ReviewComment(r.Id, r.Comment)),
                    names.GetValueOrDefault(r.ByUserId), r.CreatedAt)).ToList();
        }
        var today = Kyiv.Today(time);
        return noms.Select(n =>
        {
            var k = kps[n.KeyPositionId];
            var manage = levels[n.Id] == ReserveAccessLevel.Manage;
            var full = card && manage;
            return new ReserveNominationDto(n.Id, k.Id, positions.GetValueOrDefault(k.PositionId) ?? "", k.DepartmentId, depts.GetValueOrDefault(k.DepartmentId) ?? "",
                Person(cards, n.PersonId), n.Readiness, manage && n.MentorPersonId is { } m ? Person(cards, m) : null, n.Source, n.Status, n.ClosedReason, n.NominatedAt,
                n.LastReviewOn, n.NextReviewOn, n.IsActive && n.NextReviewOn < today, n.ClosedAt, learning.GetValueOrDefault(n.PersonId) ?? new ReserveLearningDto(0, 0),
                idps.GetValueOrDefault(n.PersonId), manage, full ? crypto.Nomination(n.Id, "justification", n.Justification) : null,
                full ? NullIfEmpty(crypto.Nomination(n.Id, "close_comment", n.CloseComment)) : null,
                full ? reviews.GetValueOrDefault(n.Id) ?? [] : null, versions.GetValueOrDefault(n.Id));
        }).ToList();
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    // ---- Номінації: зміни (лише reserve.manage в області ключової посади; свою номінацію й номінації на свою посаду не веде ніхто) ----

    public async Task<ReserveNominationDto> Nominate(ReserveNominationBody b, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        if (b.KeyPositionId is not { } keyId) throw LearningAccess.KeyPositionNotFound();
        var k = await db.KeyPositions.FirstOrDefaultAsync(x => x.Id == keyId && x.Status == KeyPositionStatuses.Active, ct);
        if (k is null || ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) != ReserveAccessLevel.Manage) throw LearningAccess.KeyPositionNotFound();
        if (b.PersonId is not { } personId) throw new AppException("reserve_person_invalid", "Оберіть працівника.");
        if (!ReserveReadiness.IsValid(b.Readiness)) throw new AppException("readiness_invalid", "Готовність — ready_now, one_year або over_one_year.");
        var justification = b.Justification?.Trim() ?? "";
        if (justification.Length == 0 || justification.Length > NominationRules.MaxJustification)
            throw new AppException("justification_required", $"Обґрунтування обов'язкове, до {NominationRules.MaxJustification} символів.");
        var manage = v.Manage!;
        var placements = await people.Placements(b.MentorPersonId is { } mp ? [personId, mp] : [personId], ct);
        // Особа поза областю ведення (за основним місцем) чи невідома — 404, як відсутня.
        if (!placements.TryGetValue(personId, out var pl) || pl.DepartmentId is not { } personDept || !manage.Allows(personDept)) throw LearningAccess.PersonNotFound();
        var enterprise = await org.GetEnterpriseDepartments(k.DepartmentId, ct);
        // «Обіймає» — як для глядача: знімок основного місця або будь-які відносини Org (сумісництво, переведення наперед).
        var holds = (await viewers.HeldPairs(personId, ct)).Contains((k.PositionId, k.DepartmentId));
        if (NominationRules.CheckNominee(personId, v.EmployeeId, pl.Active, holds, enterprise.Contains(personDept)) is { } code)
            throw new AppException(code, "Працівника не можна номінувати: він має працювати на підприємстві ключової посади, не обіймати її й не бути автором номінації.");
        if (b.MentorPersonId is { } mentor) CheckMentor(manage, placements, mentor, personId);
        var existing = await db.Nominations.AsNoTracking().Where(n => n.KeyPositionId == keyId && n.PersonId == personId && n.Status == NominationStatuses.Active)
            .Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
        if (existing is { } nid) throw NominationExists(nid);
        var max = await DevelopmentSettings.Bounded(settings, DevelopmentSettings.ReserveMaxSuccessors, DevelopmentSettings.DefaultReserveMaxSuccessors, 1, 20, logger, ct);
        var active = await db.Nominations.CountAsync(n => n.KeyPositionId == keyId && n.Status == NominationStatuses.Active, ct);
        if (NominationRules.LimitReached(active, max)) throw new AppException("reserve_successors_limit", $"На посаду вже максимальна кількість наступників ({max}).");
        var today = Kyiv.Today(time);
        var months = await ReviewMonths(ct);
        var id = Guid.CreateVersion7();
        var n = new Nomination(id, keyId, personId, personDept, b.Readiness!, b.MentorPersonId, crypto.ProtectNomination(id, "justification", justification), access.Me,
            time.GetUtcNow(), today, today.AddMonths(months));
        db.Nominations.Add(n);
        var reviewId = Guid.CreateVersion7();
        db.NominationReviews.Add(new NominationReview(reviewId, id, today, n.Readiness, "", access.Me));
        // Версія ключової посади: паралельні номінації не перевищать ліміт (одна з них — 409 concurrency).
        db.Touch(k);
        await LogChange(id, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.ChangeTracker.Clear();
            var raced = await db.Nominations.AsNoTracking().Where(x => x.KeyPositionId == keyId && x.PersonId == personId && x.Status == NominationStatuses.Active)
                .Select(x => x.Id).FirstAsync(ct);
            throw NominationExists(raced);
        }
        return await Card(id, log: false, ct);
    }

    private static AppException NominationExists(Guid id) =>
        new("nomination_exists", "Працівник уже наступник на цю посаду.", 409, new Dictionary<string, object?> { ["nominationId"] = id });

    private static void CheckMentor(DepartmentScope manage, IReadOnlyDictionary<Guid, PersonPlacement> placements, Guid mentor, Guid nominee)
    {
        var known = placements.TryGetValue(mentor, out var mpl) && mpl.DepartmentId is { } d && manage.Allows(d);
        if (!known || NominationRules.CheckMentor(mentor, nominee, mpl!.Active) is not null)
            throw new AppException("reserve_mentor_invalid", "Наставник — активний працівник області, не сам резервіст.");
    }

    private async Task<(Nomination N, KeyPosition K)> ForManage(Guid id, uint? version, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var n = await db.Nominations.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw LearningAccess.NominationNotFound();
        var k = await db.KeyPositions.AsNoTracking().FirstAsync(x => x.Id == n.KeyPositionId, ct);
        if (ReserveVisibility.Nomination(v, k.Id, k.DepartmentId, n.PersonId, n.DepartmentId) != ReserveAccessLevel.Manage) throw LearningAccess.NominationNotFound();
        if (version is { } ver) db.Entry(n).Property<uint>("xmin").OriginalValue = ver;
        return (n, k);
    }

    private static uint RequireVersion(uint? version) =>
        version ?? throw new AppException("version_required", "Вкажіть версію номінації (version): зміна не повинна перезаписати чужу.", 422);

    public async Task<ReserveNominationDto> SetMentor(Guid id, ReserveMentorBody b, CancellationToken ct)
    {
        var (n, _) = await ForManage(id, b.Version, ct);
        if (!n.IsActive) throw new AppException("nomination_closed", "Номінацію закрито.", 409);
        RequireVersion(b.Version);
        if (b.MentorPersonId is { } mentor)
            CheckMentor((await viewers.Current(ct)).Manage!, await people.Placements([mentor], ct), mentor, n.PersonId);
        n.SetMentor(b.MentorPersonId, access.Me, time.GetUtcNow());
        db.Touch(n);
        await LogChange(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    public async Task<ReserveNominationDto> Review(Guid id, ReserveReviewBody b, CancellationToken ct)
    {
        var (n, _) = await ForManage(id, b.Version, ct);
        if (!n.IsActive) throw new AppException("nomination_closed", "Номінацію закрито.", 409);
        RequireVersion(b.Version);
        if (!ReserveReadiness.IsValid(b.Readiness)) throw new AppException("readiness_invalid", "Готовність — ready_now, one_year або over_one_year.");
        if (b.Comment is { Length: > NominationRules.MaxComment }) throw new AppException("comment_invalid", $"Коментар — до {NominationRules.MaxComment} символів.");
        var today = Kyiv.Today(time);
        var next = NominationRules.NextReview(today, await ReviewMonths(ct), b.NextReviewOn)
                   ?? throw new AppException("next_review_invalid", "Дата наступного перегляду — від завтра й не пізніше ніж за 36 місяців.");
        n.Review(b.Readiness!, today, next);
        var reviewId = Guid.CreateVersion7();
        db.NominationReviews.Add(new NominationReview(reviewId, n.Id, today, b.Readiness!, crypto.ProtectReviewComment(reviewId, b.Comment), access.Me));
        db.Touch(n);
        await LogChange(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    public async Task<ReserveNominationDto> Close(Guid id, ReserveCloseBody? b, CancellationToken ct)
    {
        var (n, _) = await ForManage(id, b?.Version, ct);
        if (b?.Comment is { Length: > NominationRules.MaxComment }) throw new AppException("comment_invalid", $"Коментар — до {NominationRules.MaxComment} символів.");
        n.Close(NominationCloseReasons.ByHr, time.GetUtcNow(), access.Me, crypto.ProtectNomination(n.Id, "close_comment", b?.Comment));
        db.Touch(n);
        await LogChange(id, ct);
        await db.SaveChangesAsync(ct);
        return await Card(id, log: false, ct);
    }

    // ---- Повтор за Idempotency-Key (ADR-0019) ----

    /// <summary>
    /// Перед повтором збереженої відповіді зміни: видимість перевіряється знову (втрачена область, власна номінація, посада, яку тепер обіймає
    /// користувач, — 404, як у першого запиту), а відповідь з картками пише журнал доступу (fail-closed, 503). Без цього повтор віддав би збережені
    /// обґрунтування й наступників тому, хто їх уже не бачить, і без рядка журналу.
    /// </summary>
    public async Task EnsureVisibleBeforeReplay(string operation, Guid? routeId, object? body, StoredResponse stored, CancellationToken ct)
    {
        var v = await viewers.Current(ct);
        var ok = stored.Status is >= 200 and < 300;
        switch (operation)
        {
            case "createReserveKeyPosition":
            {
                if (ok)
                {
                    var keyId = StoredGuid(stored, "id") ?? throw LearningAccess.KeyPositionNotFound();
                    var k = await db.KeyPositions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == keyId, ct);
                    if (k is null || ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) != ReserveAccessLevel.Manage) throw LearningAccess.KeyPositionNotFound();
                    var successors = StoredSuccessors(stored);
                    if (successors.Count > 0) await accessLog.RecordMany(EntityType, successors, AccessActions.ReserveList, $"key_position;count={successors.Count}", ct);
                }
                else
                {
                    if (body is not ReserveKeyPositionBody { DepartmentId: { } d } || v.Manage is not { } m || !m.Allows(d)) throw LearningAccess.DepartmentNotFound();
                    if (StoredGuid(stored, "keyPositionId") is { } existing && await ManagedKeyPosition(v, existing, ct) is null) throw LearningAccess.KeyPositionNotFound();
                }
                break;
            }
            case "createReserveNomination":
            {
                if (body is not ReserveNominationBody { KeyPositionId: { } keyId } || await ManagedKeyPosition(v, keyId, ct) is null) throw LearningAccess.KeyPositionNotFound();
                var nominationId = ok ? StoredGuid(stored, "id") : StoredGuid(stored, "nominationId");
                if (nominationId is { } nid)
                {
                    await EnsureManagedNomination(v, nid, ct);
                    if (ok) await LogChange(nid, ct);
                }
                break;
            }
            case "reviewReserveNomination":
            {
                if (routeId is not { } nid) throw LearningAccess.NominationNotFound();
                await EnsureManagedNomination(v, nid, ct);
                if (ok) await LogChange(nid, ct);
                break;
            }
        }
    }

    private async Task<KeyPosition?> ManagedKeyPosition(ReserveViewer v, Guid id, CancellationToken ct)
    {
        var k = await db.KeyPositions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return k is not null && ReserveVisibility.KeyPosition(v, k.Id, k.DepartmentId) == ReserveAccessLevel.Manage ? k : null;
    }

    private async Task EnsureManagedNomination(ReserveViewer v, Guid id, CancellationToken ct)
    {
        var n = await db.Nominations.AsNoTracking().Where(x => x.Id == id)
            .Join(db.KeyPositions, x => x.KeyPositionId, k => k.Id, (x, k) => new { x.PersonId, x.DepartmentId, KeyId = k.Id, KeyDepartmentId = k.DepartmentId }).FirstOrDefaultAsync(ct);
        if (n is null || ReserveVisibility.Nomination(v, n.KeyId, n.KeyDepartmentId, n.PersonId, n.DepartmentId) != ReserveAccessLevel.Manage)
            throw LearningAccess.NominationNotFound();
    }

    private static System.Text.Json.Nodes.JsonNode? StoredBody(StoredResponse stored)
    {
        try { return stored.Body.Length == 0 ? null : System.Text.Json.Nodes.JsonNode.Parse(stored.Body); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static Guid? StoredGuid(StoredResponse stored, string field) =>
        StoredBody(stored)?[field] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var g) ? g : null;

    private static List<Guid> StoredSuccessors(StoredResponse stored) =>
        (StoredBody(stored)?["successorList"] as System.Text.Json.Nodes.JsonArray ?? [])
        .Select(s => s?["nominationId"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var g) ? g : (Guid?)null)
        .Where(g => g is not null).Select(g => g!.Value).ToList();

    private Task<int> ReviewMonths(CancellationToken ct) =>
        DevelopmentSettings.Bounded(settings, DevelopmentSettings.ReserveReviewMonths, DevelopmentSettings.DefaultReserveReviewMonths, 1, 36, logger, ct);

    private Task<int> NoticeDays(CancellationToken ct) =>
        DevelopmentSettings.Bounded(settings, DevelopmentSettings.ReserveReviewNoticeDays, DevelopmentSettings.DefaultReserveReviewNoticeDays, 0, 90, logger, ct);
}

/// <summary><see cref="IReserveOverview"/> для кабінету керівника: тогли Development і правила видимості резерву.</summary>
internal sealed class ReserveOverviewReader(LearningReserve reserve, IFeatureToggles toggles) : IReserveOverview
{
    public async Task<ReserveOverview?> ForCurrentUser(IReadOnlyCollection<Guid> departmentIds, CancellationToken ct = default) =>
        await toggles.IsEnabled(DevelopmentFeatureKeys.Module, ct) && await toggles.IsEnabled(DevelopmentFeatureKeys.Reserve, ct)
            ? await reserve.Overview(departmentIds, ct)
            : null;
}
